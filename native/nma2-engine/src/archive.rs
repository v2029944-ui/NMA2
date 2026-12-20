use crate::manifest;
use crate::paths;
use crate::report::{Issue, Kind, Package, Report};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};
use std::fs::File;
use std::io::{self, BufReader, Read, Seek, SeekFrom};
use std::path::Path;
use zip::ZipArchive;

const MIB: u64 = 1024 * 1024;
const MAX_FILE: u64 = 4 * 1024 * MIB;
const MAX_TOTAL: u64 = 16 * 1024 * MIB;
const MAX_ENTRIES: usize = 100_000;
const MAX_MANIFEST_SIZE: u64 = 512 * 1024;
type Fallible<T> = Result<T, &'static str>;

#[derive(Default)]
pub struct Budget {
    entries: usize,
    input: u64,
    unpacked: u64,
    manifests: u64,
}

pub struct Entry {
    name: String,
    source: usize,
    hash: [u8; 32],
}

pub type FileIndex = BTreeMap<String, Vec<Entry>>;

fn integer<const N: usize>(bytes: &[u8], offset: usize) -> Fallible<[u8; N]> {
    bytes
        .get(offset..offset + N)
        .and_then(|b| b.try_into().ok())
        .ok_or("invalidZip")
}

/// Bound central-directory allocations before opening the archive. zip-rs maps
/// repeated raw names to a single entry, so check its final count as well.
fn check_directory(file: &mut File, length: u64, budget: &mut Budget) -> Fallible<usize> {
    let mut tail = vec![0; length.min(65535 + 22) as usize];
    let offset = length - tail.len() as u64;
    file.seek(SeekFrom::Start(offset)).map_err(|_| "read")?;
    file.read_exact(&mut tail).map_err(|_| "read")?;
    let pos = tail
        .windows(4)
        .enumerate()
        .rev()
        .find_map(|(i, sig)| {
            if sig != b"PK\x05\x06" {
                return None;
            }
            let comment = u16::from_le_bytes(integer(&tail, i + 20).ok()?) as usize;
            (i + 22 + comment == tail.len()).then_some(i)
        })
        .ok_or("invalidZip")?;
    let mut count = u16::from_le_bytes(integer(&tail, pos + 10)?) as u64;
    let mut bytes = u32::from_le_bytes(integer(&tail, pos + 12)?) as u64;
    let start = u32::from_le_bytes(integer(&tail, pos + 16)?);
    if count == 65535 || bytes == u32::MAX as u64 || start == u32::MAX {
        let locator = (pos as u64 + offset).checked_sub(20).ok_or("invalidZip")?;
        let mut buf = [0_u8; 56];
        file.seek(SeekFrom::Start(locator)).map_err(|_| "read")?;
        file.read_exact(&mut buf[..20]).map_err(|_| "read")?;
        if &buf[..4] != b"PK\x06\x07" {
            return Err("invalidZip");
        }
        let zip64 = u64::from_le_bytes(integer(&buf, 8)?);
        file.seek(SeekFrom::Start(zip64)).map_err(|_| "read")?;
        file.read_exact(&mut buf).map_err(|_| "read")?;
        if &buf[..4] != b"PK\x06\x06" {
            return Err("invalidZip");
        }
        count = u64::from_le_bytes(integer(&buf, 32)?);
        bytes = u64::from_le_bytes(integer(&buf, 40)?);
    }
    if count > (MAX_ENTRIES - budget.entries) as u64 || bytes > 32 * MIB || bytes < count * 46 {
        return Err("limit");
    }
    budget.entries += count as usize;
    file.rewind().map_err(|_| "read")?;
    Ok(count as usize)
}

/// Both readers feed one streaming index. Publish its entries only after
/// successfully decoding the entire archive and hashing the original file.
struct Scanner<'a> {
    source: usize,
    report: &'a mut Report,
    budget: &'a mut Budget,
    package: Package,
    // A listed directory can be empty and therefore absent from the file index.
    names: BTreeMap<String, bool>,
    pending: Vec<(String, Entry)>,
    buffer: Vec<u8>,
}

impl Scanner<'_> {
    fn reserve(&mut self, size: u64) -> Fallible<()> {
        if size > MAX_FILE || size > MAX_TOTAL - self.budget.unpacked {
            return Err("limit");
        }
        self.budget.unpacked += size;
        Ok(())
    }

    fn accept(
        &mut self,
        name: &str,
        size: u64,
        directory: bool,
        link: bool,
        stream: &mut dyn Read,
    ) -> Fallible<()> {
        let i = self.source;
        // An empty root marker is common in archives created from a whole folder.
        if directory && !link && size == 0 && matches!(name, "." | "./" | ".\\") {
            return Ok(());
        }
        let Some((key, display)) = paths::normalize(name, directory) else {
            self.report.add(Issue::error("unsafePath", i, name));
            return Ok(());
        };
        if link {
            self.report.add(Issue::error("link", i, &display));
            return Ok(());
        }
        if directory && size != 0 {
            return Err("badData");
        }
        if let Some(was_dir) = self.names.get(&key) {
            if *was_dir != directory {
                self.report
                    .add(Issue::error("fileAsDirectory", i, &display));
            } else if !directory {
                self.report.add(Issue::error("repeatedName", i, &display));
            }
            return Ok(());
        }
        self.names.insert(key.clone(), directory);
        if directory {
            return Ok(());
        }
        let manifest_file = key.rsplit('/').next() == Some("manifest.json");
        let inspect = manifest_file && size <= MAX_MANIFEST_SIZE;
        if inspect {
            if size > 8 * MIB - self.budget.manifests {
                return Err("limit");
            }
            self.budget.manifests += size;
        }
        let mut data = Vec::new();
        let mut digest = Sha256::new();
        let mut actual = 0;
        loop {
            let n = stream.read(&mut self.buffer).map_err(|_| "badData")?;
            if n == 0 {
                break;
            }
            actual += n as u64;
            if actual > size {
                return Err("badData");
            }
            digest.update(&self.buffer[..n]);
            if inspect {
                data.extend_from_slice(&self.buffer[..n]);
            }
        }
        if actual != size {
            return Err("badData");
        }
        if manifest_file {
            if let Some(info) = manifest::parse(&data) {
                self.package.mods.push(info);
                if self.package.mods.len() > 128 {
                    return Err("limit");
                }
            } else if !inspect
                || data
                    .windows(8)
                    .any(|key| key.eq_ignore_ascii_case(b"uniqueid"))
            {
                // Do not imply that every dependency was checked if a likely SMAPI
                // file was unreadable. Other games use manifest.json as well.
                self.report.add(Issue {
                    kind: Kind::Dependency,
                    code: "uncheckedManifest",
                    path: display.clone(),
                    sources: vec![i],
                    detail: String::new(),
                });
            }
        }
        self.pending.push((
            key,
            Entry {
                name: display,
                source: i,
                hash: digest.finalize().into(),
            },
        ));
        self.package.files += 1;
        self.package.bytes += size;
        Ok(())
    }

    fn zip(&mut self, file: &mut File, length: u64) -> Fallible<()> {
        let count = check_directory(file, length, self.budget)?;
        let mut zip = ZipArchive::new(BufReader::new(file)).map_err(|_| "invalidZip")?;
        if zip.len() != count {
            return Err("repeatedName");
        }
        // Two central records must not share any local header or compressed data.
        if zip.has_overlapping_entries().map_err(|_| "invalidZip")? {
            return Err("invalidZip");
        }
        for n in 0..zip.len() {
            let mut entry = zip.by_index(n).map_err(|e| match e {
                zip::result::ZipError::UnsupportedArchive(_) => "unsupported",
                _ => "invalidZip",
            })?;
            self.reserve(entry.size())?;
            let link = entry.is_symlink() || entry.unix_mode().is_some_and(is_special);
            let name = entry.name().map_err(|_| "invalidZip")?.into_owned();
            self.accept(&name, entry.size(), entry.is_dir(), link, &mut entry)?;
        }
        Ok(())
    }

    fn seven_zip(&mut self, file: &mut File) -> Fallible<()> {
        const MEMORY_KIB: usize = 256 * 1024;
        let mut archive = sevenz_rust2::ArchiveReader::new_with_memory_limit(
            BufReader::new(file),
            sevenz_rust2::Password::empty(),
            MEMORY_KIB,
        )
        .map_err(seven_error)?;
        archive.set_thread_count(1);
        let files = &archive.archive().files;
        if files.len() > MAX_ENTRIES - self.budget.entries {
            return Err("limit");
        }
        self.budget.entries += files.len();
        // Solid blocks also decode preceding files whose paths we may reject.
        for item in files {
            if item.is_anti_item {
                return Err("unsupported");
            }
            self.reserve(item.size)?;
        }
        let expected = files.len();
        let mut visited = 0;
        let mut result = Ok(());
        archive
            .for_each_entries(|item, reader| {
                visited += 1;
                let attrs = item.windows_attributes;
                let link = item.has_windows_attributes
                    && (attrs & 0x400 != 0 || (attrs & 0x8000 != 0 && is_special(attrs >> 16)));
                result = self.accept(&item.name, item.size, item.is_directory, link, reader);
                Ok(result.is_ok())
            })
            .map_err(seven_error)?;
        result?;
        if expected != visited {
            return Err("badData");
        }
        Ok(())
    }
}

fn is_special(mode: u32) -> bool {
    !matches!(mode & 0o170000, 0 | 0o040000 | 0o100000)
}

fn seven_error(error: sevenz_rust2::Error) -> &'static str {
    use sevenz_rust2::Error::*;
    match error {
        PasswordRequired
        | MaybeBadPassword(_)
        | Unsupported(_)
        | ExternalUnsupported
        | UnsupportedVersion { .. }
        | UnsupportedCompressionMethod(_) => "unsupported",
        MaxMemLimited { .. } | EntryLimitExceeded { .. } | TotalSizeLimitExceeded { .. } => "limit",
        ChecksumVerificationFailed | NextHeaderCrcMismatch | Io(_, _) => "badData",
        _ => "invalid7z",
    }
}

fn fingerprint(mut file: File, size: u64, buffer: &mut [u8]) -> Fallible<String> {
    file.rewind().map_err(|_| "read")?;
    // A stable file leaves exactly the extra probe byte unused, even at a buffer boundary.
    let mut reader = file.take(size + 1);
    let mut digest = Sha256::new();
    loop {
        match reader.read(buffer) {
            Ok(0) => break,
            Ok(n) => digest.update(&buffer[..n]),
            Err(e) if e.kind() == io::ErrorKind::Interrupted => continue,
            Err(_) => return Err("read"),
        }
    }
    if reader.limit() != 1 {
        return Err("read");
    }

    const HEX: &[u8; 16] = b"0123456789abcdef";
    let mut hex = String::with_capacity(64);
    for byte in digest.finalize() {
        hex.push(HEX[(byte >> 4) as usize] as char);
        hex.push(HEX[(byte & 0x0f) as usize] as char);
    }
    Ok(hex)
}

pub fn scan(
    path: &Path,
    i: usize,
    index: &mut FileIndex,
    budget: &mut Budget,
    report: &mut Report,
) -> Fallible<Package> {
    if !path.is_absolute()
        || !path
            .extension()
            .is_some_and(|e| e.eq_ignore_ascii_case("zip") || e.eq_ignore_ascii_case("7z"))
    {
        return Err("unsupported");
    }
    let mut file = File::open(path).map_err(|_| "read")?;
    let meta = file.metadata().map_err(|_| "read")?;
    if !meta.is_file() {
        return Err("read");
    }
    if meta.len() > MAX_TOTAL - budget.input {
        return Err("limit");
    }
    budget.input += meta.len();
    let mut scanner = Scanner {
        source: i,
        report,
        budget,
        package: Package::default(),
        names: BTreeMap::new(),
        pending: Vec::new(),
        buffer: vec![0_u8; 64 * 1024],
    };
    if path
        .extension()
        .is_some_and(|e| e.eq_ignore_ascii_case("7z"))
    {
        scanner.seven_zip(&mut file)?;
    } else {
        scanner.zip(&mut file, meta.len())?;
    }
    let Scanner {
        mut package,
        pending,
        mut buffer,
        ..
    } = scanner;
    if package.files == 0 && !report.findings.iter().any(|f| f.sources.contains(&i)) {
        return Err("empty");
    }
    package.fingerprint = fingerprint(file, meta.len(), &mut buffer)?;
    for (key, entry) in pending {
        index.entry(key).or_default().push(entry);
    }
    Ok(package)
}

pub fn compare(index: FileIndex, report: &mut Report) {
    for (key, group) in &index {
        // A file used as a directory by another entry cannot coexist on disk.
        if let Some(parent) = key
            .match_indices('/')
            .find_map(|(n, _)| index.get(&key[..n]))
        {
            let sources = parent
                .iter()
                .chain(group)
                .map(|e| e.source)
                .collect::<BTreeSet<_>>()
                .into_iter()
                .collect();
            report.add(Issue {
                kind: Kind::Error,
                code: "fileAsDirectory",
                path: group[0].name.clone(),
                sources,
                detail: String::new(),
            });
        }
        if group.len() < 2 {
            continue;
        }
        let identical = group.iter().all(|e| e.hash == group[0].hash);
        let (kind, code) = if identical {
            (Kind::Duplicate, "identical")
        } else {
            (Kind::Conflict, "different")
        };
        report.add(Issue {
            kind,
            code,
            path: group[0].name.clone(),
            sources: group.iter().map(|e| e.source).collect(),
            detail: String::new(),
        });
    }
}
