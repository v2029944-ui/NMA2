use crate::manifest;
use crate::paths;
use crate::report::{Issue, Kind, Package, Report};
use sevenz_rust2::{Archive, ArchiveEntry, ArchiveReader, EntryDecision, Password};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};
use std::fs::File;
use std::io::{self, BufReader, Read, Seek, SeekFrom};
use std::path::Path;
use zip::ZipArchive;

pub mod package;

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

impl Budget {
    fn reserve_input(&mut self, size: u64) -> Fallible<()> {
        if size > MAX_TOTAL - self.input {
            return Err("limit");
        }
        self.input += size;
        Ok(())
    }

    fn reserve_entries(&mut self, count: usize) -> Fallible<()> {
        if count > MAX_ENTRIES - self.entries {
            return Err("limit");
        }
        self.entries += count;
        Ok(())
    }

    fn expanded_size(&self) -> u64 {
        self.unpacked
    }

    fn reserve(&mut self, size: u64) -> Fallible<()> {
        if size > MAX_FILE || size > MAX_TOTAL - self.unpacked {
            return Err("limit");
        }
        self.unpacked += size;
        Ok(())
    }

    fn reserve_manifest(&mut self, size: u64) -> Fallible<()> {
        if size > MAX_MANIFEST_SIZE || size > 8 * MIB - self.manifests {
            return Err("limit");
        }
        self.manifests += size;
        Ok(())
    }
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

struct ZipDirectory {
    count: usize,
    bytes: u64,
    end: u64,
}

/// Bound central-directory allocations before opening the archive. zip-rs maps
/// repeated raw names to a single entry, so check its final count as well.
fn check_directory(file: &mut File, length: u64) -> Fallible<ZipDirectory> {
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
    let mut end = pos as u64 + offset;
    let mut buf = [0_u8; 56];
    // zip-rs also recognizes an optional ZIP64 locator when the classic
    // values fit. Bound its extensible data sector before zip-rs allocates it.
    if let Some(locator) = end.checked_sub(20) {
        file.seek(SeekFrom::Start(locator)).map_err(|_| "read")?;
        file.read_exact(&mut buf[..20]).map_err(|_| "read")?;
    }
    let mut extra = 0;
    if &buf[..4] == b"PK\x06\x07" {
        let locator = end - 20;
        let zip64 = u64::from_le_bytes(integer(&buf, 8)?);
        if zip64 >= locator {
            return Err("invalidZip");
        }
        end = zip64;
        file.seek(SeekFrom::Start(zip64)).map_err(|_| "read")?;
        file.read_exact(&mut buf).map_err(|_| "read")?;
        let record = u64::from_le_bytes(integer(&buf, 4)?);
        if &buf[..4] != b"PK\x06\x06" || record.checked_add(12) != Some(locator - zip64) {
            return Err("invalidZip");
        }
        extra = record.checked_sub(44).ok_or("invalidZip")?;
        count = u64::from_le_bytes(integer(&buf, 32)?);
        bytes = u64::from_le_bytes(integer(&buf, 40)?);
    } else if count == 65535 || bytes == u32::MAX as u64 || start == u32::MAX {
        return Err("invalidZip");
    }
    if count > MAX_ENTRIES as u64 || bytes.saturating_add(extra) > 32 * MIB || bytes < count * 46 {
        return Err("limit");
    }
    file.rewind().map_err(|_| "read")?;
    Ok(ZipDirectory {
        count: count as usize,
        bytes,
        end,
    })
}

struct Member {
    hash: [u8; 32],
    data: Vec<u8>,
    prefix: [u8; 8],
}

/// Hash the exact decoded stream through EOF (including its checksum probe).
/// Only explicit, independently bounded captures are retained.
fn read_member(
    stream: &mut dyn Read,
    size: u64,
    buffer: &mut [u8],
    capture: bool,
) -> Fallible<Member> {
    let mut data = Vec::new();
    let mut prefix = [0_u8; 8];
    let mut digest = Sha256::new();
    let mut actual = 0_u64;
    loop {
        let n = stream.read(buffer).map_err(|_| "badData")?;
        if n == 0 {
            break;
        }
        if n as u64 > size - actual {
            return Err("badData");
        }
        if actual < prefix.len() as u64 {
            let start = actual as usize;
            let count = n.min(prefix.len() - start);
            prefix[start..start + count].copy_from_slice(&buffer[..count]);
        }
        actual += n as u64;
        digest.update(&buffer[..n]);
        if capture {
            data.extend_from_slice(&buffer[..n]);
        }
    }
    if actual != size {
        return Err("badData");
    }
    Ok(Member {
        hash: digest.finalize().into(),
        data,
        prefix,
    })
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
            self.budget.reserve_manifest(size)?;
        }
        let Member { hash, data, .. } = read_member(stream, size, &mut self.buffer, inspect)?;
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
                hash,
            },
        ));
        self.package.files += 1;
        self.package.bytes += size;
        Ok(())
    }

    fn zip(&mut self, file: &mut File, length: u64) -> Fallible<()> {
        let count = check_directory(file, length)?.count;
        self.budget.reserve_entries(count)?;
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
            self.budget.reserve(entry.size())?;
            let link = entry.is_symlink() || entry.unix_mode().is_some_and(is_special);
            let name = entry.name().map_err(|_| "invalidZip")?.into_owned();
            self.accept(&name, entry.size(), entry.is_dir(), link, &mut entry)?;
        }
        Ok(())
    }

    fn seven_zip(&mut self, file: &mut File) -> Fallible<()> {
        let mut source = BufReader::new(file);
        let metadata = seven_index(&mut source).map_err(seven_error)?;
        let mut archive = open_seven(source, metadata);
        let files = &archive.archive().files;
        self.budget.reserve_entries(files.len())?;
        // Solid blocks also decode preceding files whose paths we may reject.
        for item in files {
            if item.is_anti_item {
                return Err("unsupported");
            }
            self.budget.reserve(item.size)?;
        }
        let expected = files.len();
        let mut visited = 0;
        visit_seven(&mut archive, |item, reader| {
            visited += 1;
            self.accept(
                &item.name,
                item.size,
                item.is_directory,
                seven_link(item),
                reader,
            )?;
            Ok(EntryDecision::Continue)
        })?;
        if expected != visited {
            return Err("badData");
        }
        Ok(())
    }
}

fn seven_index(source: &mut (impl Read + Seek)) -> Result<Archive, sevenz_rust2::Error> {
    Archive::read_with_memory_limit(source, &Password::empty(), 256 * 1024)
}

fn open_seven(
    source: BufReader<&mut File>,
    metadata: Archive,
) -> ArchiveReader<BufReader<&mut File>> {
    // from_archive carries the same memory limit into every block decoder.
    let mut archive = ArchiveReader::from_archive(metadata, source, Password::empty());
    archive.set_thread_count(1);
    archive
}

fn seven_link(item: &ArchiveEntry) -> bool {
    let attrs = item.windows_attributes;
    item.has_windows_attributes
        && (attrs & 0x400 != 0 || (attrs & 0x8000 != 0 && is_special(attrs >> 16)))
}

fn visit_seven(
    archive: &mut ArchiveReader<BufReader<&mut File>>,
    mut visit: impl FnMut(&ArchiveEntry, &mut dyn Read) -> Fallible<EntryDecision>,
) -> Fallible<()> {
    let mut result = Ok(());
    archive
        .for_each_entries_with_decision(|item, reader| {
            Ok(match visit(item, reader) {
                Ok(decision) => decision,
                Err(code) => {
                    // The bool API's false skips just one block. A later block
                    // must never overwrite a failure in an earlier one.
                    result = Err(code);
                    EntryDecision::Stop
                }
            })
        })
        .map_err(seven_error)?;
    result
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

fn fingerprint(mut file: impl Read + Seek, size: u64, buffer: &mut [u8]) -> Fallible<String> {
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

    Ok(hex(&digest.finalize()))
}

fn hex(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789abcdef";
    let mut hex = String::with_capacity(bytes.len() * 2);
    for &byte in bytes {
        hex.push(HEX[(byte >> 4) as usize] as char);
        hex.push(HEX[(byte & 0x0f) as usize] as char);
    }
    hex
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
    budget.reserve_input(meta.len())?;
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
