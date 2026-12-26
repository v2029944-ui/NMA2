//! A complete, source-ordered inventory is separate from the ordinary bounded
//! findings report. It never maps a member name to a filesystem path.
mod seven;
mod zip;

use super::{Budget, Fallible, MAX_ENTRIES, MIB, fingerprint, hex, read_member};
use crate::{PROTOCOL, paths, read_request};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::fs::File;
use std::io::{self, Read, Seek, Write};
use std::path::PathBuf;

const MAX_COVER: u64 = 8 * MIB;
const MAX_RESPONSE: usize = 32 * MIB as usize;
const MAX_ENCODED_NAME: usize = MIB as usize;

// ReEntryKind and ReEntryTraits on the managed side. Complete means every
// member was checked; the game policy can still reject names and content.
const UNKNOWN: u8 = 0;
const FILE: u8 = 1;
const DIRECTORY: u8 = 2;
const LINK: u8 = 3;
const AMBIGUOUS: u8 = 1;
const ENCRYPTED: u8 = 2;
const INCOMPLETE: u8 = 4;
const CORRUPTED: u8 = 8;
const NESTED: u8 = 16;
const EXECUTABLE: u8 = 32;

#[derive(Deserialize)]
enum Format {
    #[serde(rename = "zip")]
    Zip,
    #[serde(rename = "7z")]
    SevenZip,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Request {
    version: u8,
    path: PathBuf,
    format: Format,
    sha256: String,
    ordinal: Option<usize>,
    entry_sha256: Option<String>,
}

fn is_digest(value: &str) -> bool {
    value.len() == 64
        && value
            .bytes()
            .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Entry {
    ordinal: usize,
    name: String,
    size: u64,
    packed_size: Option<u64>,
    kind: u8,
    flags: u8,
    sha256: Option<String>,
    description_hex: Option<String>,
}

impl Entry {
    fn new(ordinal: usize, name: String, size: u64, directory: bool, link: bool) -> Self {
        Self {
            ordinal,
            name,
            size,
            packed_size: None,
            kind: if link {
                LINK
            } else if directory {
                DIRECTORY
            } else {
                FILE
            },
            flags: INCOMPLETE,
            sha256: None,
            description_hex: None,
        }
    }

    fn basename(&self) -> &str {
        self.name.rsplit(['/', '\\']).next().unwrap_or_default()
    }

    fn is_description(&self) -> bool {
        self.basename().eq_ignore_ascii_case("modinfo.ini")
    }

    fn is_cover(&self) -> bool {
        let parts = self.name.split(['/', '\\']);
        self.kind == FILE
            && (1..=MAX_COVER).contains(&self.size)
            && parts.clone().take(33).count() <= 32
            && !parts.into_iter().any(|part| part == ".")
            && paths::normalize(&self.name, false).is_some()
            && self.basename().rsplit_once('.').is_some_and(|(_, ext)| {
                ["png", "jpg", "jpeg"]
                    .iter()
                    .any(|v| ext.eq_ignore_ascii_case(v))
            })
    }

    fn classify(&mut self, prefix: &[u8]) {
        // Do not recursively open an embedded package or execute content.
        let ext = self.basename().rsplit_once('.').map_or("", |(_, ext)| ext);
        let nested = ["zip", "7z", "rar"]
            .iter()
            .any(|v| ext.eq_ignore_ascii_case(v))
            || prefix.starts_with(b"PK\x03\x04")
            || prefix.starts_with(b"PK\x05\x06")
            || prefix.starts_with(b"PK\x07\x08")
            || prefix.starts_with(b"7z\xbc\xaf\x27\x1c")
            || prefix.starts_with(b"Rar!\x1a\x07");
        let executable = [
            "dll", "exe", "com", "bat", "cmd", "msi", "ps1", "scr", "sys",
        ]
        .iter()
        .any(|v| ext.eq_ignore_ascii_case(v))
            || prefix.starts_with(b"MZ")
            || prefix.starts_with(b"\x7fELF");
        if nested {
            self.flags |= NESTED;
        }
        if executable {
            self.flags |= EXECUTABLE;
        }
    }
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Inspection<'a> {
    version: u8,
    sha256: &'a str,
    input_size: u64,
    expanded_size: Option<u64>,
    declared_entries: Option<usize>,
    complete: bool,
    reason: Option<&'static str>,
    entries: &'a [Entry],
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Cover<'a> {
    version: u8,
    sha256: &'a str,
    ordinal: usize,
    entry_sha256: &'a str,
    bytes_hex: String,
}

struct Inventory {
    budget: Budget,
    declared: Option<usize>,
    expanded: Option<u64>,
    name_bytes: usize,
    entries: Vec<Entry>,
    selected: Option<usize>,
    cover: Option<Vec<u8>>,
    buffer: Vec<u8>,
}

impl Inventory {
    fn begin(&mut self, count: usize) -> Fallible<()> {
        self.budget.reserve_entries(count)?;
        self.declared = Some(count);
        self.entries.reserve(count);
        Ok(())
    }

    fn declare(&mut self, mut item: Entry) -> Fallible<()> {
        if item.ordinal != self.entries.len() {
            return Err("badData");
        }
        // The client's JSON reader bounds a string token without its quotes.
        // A single byte needs at most six bytes after JSON escaping.
        if item.name.len() > (MAX_RESPONSE - self.name_bytes).min(MAX_ENCODED_NAME)
            || (item.name.len() > MAX_ENCODED_NAME / 6
                && serde_json::to_vec(&item.name).map_err(|_| "badData")?.len()
                    > MAX_ENCODED_NAME + 2)
        {
            return Err("limit");
        }
        self.name_bytes += item.name.len();
        self.budget.reserve(item.size)?;
        if item.name.is_empty() {
            item.flags |= AMBIGUOUS;
        }
        if item.kind == DIRECTORY && item.size != 0 {
            item.flags |= CORRUPTED;
        }
        self.entries.push(item);
        let item = self.entries.last().ok_or("badData")?;
        if item.flags & AMBIGUOUS != 0 {
            return Err("ambiguousName");
        }
        if item.flags & ENCRYPTED != 0 {
            return Err("encrypted");
        }
        if item.flags & CORRUPTED != 0 {
            return Err("badData");
        }
        if item.kind == LINK {
            return Err("link");
        }
        if item.kind == FILE
            && (item.is_description() || item.basename().eq_ignore_ascii_case("manifest.json"))
        {
            self.budget.reserve_manifest(item.size)?;
        }
        Ok(())
    }

    fn headers_complete(&mut self) -> Fallible<()> {
        if self.declared != Some(self.entries.len()) {
            return Err("badData");
        }
        self.expanded = Some(self.budget.expanded_size());
        let mut names = HashSet::with_capacity(self.entries.len());
        if self
            .entries
            .iter()
            .any(|item| !names.insert(item.name.as_str()))
        {
            return Err("repeatedName");
        }
        if self.entries.is_empty() {
            return Err("empty");
        }
        if let Some(index) = self.selected
            && !self.entries.get(index).is_some_and(Entry::is_cover)
        {
            return Err("unsupported");
        }
        Ok(())
    }

    fn visit(&mut self, index: usize, stream: &mut dyn Read) -> Fallible<()> {
        let item = self.entries.get_mut(index).ok_or("badData")?;
        if item.flags & INCOMPLETE == 0 {
            return Err("badData");
        }
        let capture =
            self.selected == Some(index) || (self.selected.is_none() && item.is_description());
        let member = read_member(stream, item.size, &mut self.buffer, capture)
            .inspect_err(|_| item.flags |= CORRUPTED)?;
        if item.kind == FILE {
            item.sha256 = Some(hex(&member.hash));
            item.classify(&member.prefix[..member.prefix.len().min(item.size as usize)]);
            if self.selected == Some(index) {
                if item.flags & (NESTED | EXECUTABLE) != 0 {
                    return Err("unsupported");
                }
                self.cover = Some(member.data);
            } else if capture {
                item.description_hex = Some(hex(&member.data));
            }
        }
        item.flags &= !INCOMPLETE;
        Ok(())
    }

    fn finish(&self) -> Fallible<()> {
        if self.declared != Some(self.entries.len()) || self.expanded.is_none() {
            return Err("badData");
        }
        if let Some(index) = self.selected {
            if self.cover.is_none() || !self.entries.get(index).is_some_and(|e| e.sha256.is_some())
            {
                return Err("badData");
            }
        } else if self.entries.iter().any(|item| {
            item.flags & INCOMPLETE != 0 || (item.kind == FILE && item.sha256.is_none())
        }) {
            return Err("badData");
        }
        Ok(())
    }
}

// Count the encoded bytes (including JSON escapes). Never commit a partial
// success to stdout if the output limit is reached.
#[derive(Default)]
struct Response(Vec<u8>);

impl Write for Response {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if bytes.len() > MAX_RESPONSE - self.0.len() {
            return Err(io::Error::other("limit"));
        }
        self.0.extend_from_slice(bytes);
        Ok(bytes.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

pub fn run(input: impl Read, mut output: impl Write, cover: bool) -> Fallible<()> {
    let request: Request = read_request(input)?;
    if request.version != PROTOCOL
        || !request.path.is_absolute()
        || !is_digest(&request.sha256)
        || cover != request.ordinal.is_some()
        || cover != request.entry_sha256.is_some()
        || request.ordinal.is_some_and(|index| index >= MAX_ENTRIES)
        || request
            .entry_sha256
            .as_deref()
            .is_some_and(|s| !is_digest(s))
    {
        return Err("request");
    }
    let mut file = File::open(request.path).map_err(|_| "read")?;
    let meta = file.metadata().map_err(|_| "read")?;
    if !meta.is_file() {
        return Err("read");
    }
    let mut budget = Budget::default();
    budget.reserve_input(meta.len())?;
    let mut scan = Inventory {
        budget,
        declared: None,
        expanded: None,
        name_bytes: 0,
        entries: Vec::new(),
        selected: request.ordinal,
        cover: None,
        buffer: vec![0; 64 * 1024],
    };
    if fingerprint(&mut file, meta.len(), &mut scan.buffer)? != request.sha256 {
        return Err("changed");
    }
    file.rewind().map_err(|_| "read")?;
    let result = match request.format {
        Format::Zip => zip::inspect(&mut file, meta.len(), &mut scan),
        Format::SevenZip => seven::inspect(&mut file, meta.len(), &mut scan),
    }
    .and_then(|()| scan.finish());
    // The client keeps its handle and validates identity too. Rehash the same
    // open handle even on archive errors before returning any member data.
    if file.metadata().map_err(|_| "read")?.len() != meta.len()
        || fingerprint(&mut file, meta.len(), &mut scan.buffer)? != request.sha256
    {
        return Err("changed");
    }
    let mut response = Response::default();
    if let (Some(ordinal), Some(expected)) = (request.ordinal, request.entry_sha256) {
        result?;
        if scan.entries[ordinal].sha256.as_ref() != Some(&expected) {
            return Err("changed");
        }
        let info = Cover {
            version: PROTOCOL,
            sha256: &request.sha256,
            ordinal,
            entry_sha256: &expected,
            bytes_hex: hex(&scan.cover.ok_or("badData")?),
        };
        serde_json::to_writer(&mut response, &info).map_err(|_| "output")?;
    } else {
        let mut info = Inspection {
            version: PROTOCOL,
            sha256: &request.sha256,
            input_size: meta.len(),
            expanded_size: scan.expanded,
            declared_entries: scan.declared,
            complete: result.is_ok(),
            reason: result.err(),
            entries: &scan.entries,
        };
        if serde_json::to_writer(&mut response, &info).is_err() {
            response.0.clear();
            info.complete = false;
            info.reason = Some("limit");
            info.entries = &[];
            serde_json::to_writer(&mut response, &info).map_err(|_| "output")?;
        }
    }
    output
        .write_all(&response.0)
        .and_then(|()| output.flush())
        .map_err(|_| "output")
}
