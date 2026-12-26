//! Inclusive metadata budgets: 512 KiB for one MODINFO.INI/manifest.json and
//! 8 MiB for their sum. These synthetic archives exercise only the exact edge:
//! equality is admitted, one more byte is refused without partial data.
use serde_json::{Value, json};
use sevenz_rust2::{ArchiveEntry, ArchiveWriter, EncoderMethod};
use sha2::{Digest, Sha256};
use std::fmt::Write as _;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::PathBuf;
use std::process::{Command, Output, Stdio};
use std::sync::atomic::{AtomicUsize, Ordering};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipWriter};

const INSPECT: &str = "--inspect-package";
const COVER: &str = "--read-cover";
const KIB: usize = 1024;
const MIB: usize = 1024 * KIB;
const MANIFEST: usize = 512 * KIB;
const TOTAL: usize = 8 * MIB;
const INCOMPLETE: u8 = 4;
const PNG: &[u8] = b"\x89PNG\r\n\x1a\nsynthetic";
static NEXT: AtomicUsize = AtomicUsize::new(0);

fn hex(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 2);
    for byte in bytes {
        write!(&mut out, "{byte:02x}").unwrap();
    }
    out
}

fn digest(bytes: &[u8]) -> String {
    hex(&Sha256::digest(bytes))
}

struct Package {
    path: PathBuf,
    request: Value,
}

impl Drop for Package {
    fn drop(&mut self) {
        fs::remove_file(&self.path).unwrap();
    }
}

impl Package {
    fn new(format: &str, bytes: &[u8]) -> Self {
        let index = NEXT.fetch_add(1, Ordering::Relaxed);
        let path =
            std::env::temp_dir().join(format!("nma2-meta-{}-{index}.{format}", std::process::id()));
        File::create_new(&path).unwrap().write_all(bytes).unwrap();
        let request = json!({"version":1,"path":path,"format":format,"sha256":digest(bytes)});
        Self { path, request }
    }

    fn inspect(&self) -> Value {
        let out = worker(INSPECT, &self.request);
        assert!(out.status.success(), "{out:?}");
        assert!(out.stderr.is_empty());
        assert!(out.stdout.len() <= 32 * MIB);
        let report: Value = serde_json::from_slice(&out.stdout).unwrap();
        assert_eq!(report["version"], 1);
        assert_eq!(report["sha256"], self.request["sha256"]);
        assert_eq!(report["inputSize"], fs::metadata(&self.path).unwrap().len());
        report
    }

    fn cover_request(&self, ordinal: usize, bytes: &[u8]) -> Value {
        let mut request = self.request.clone();
        request["ordinal"] = json!(ordinal);
        request["entrySha256"] = json!(digest(bytes));
        request
    }
}

fn worker(command: &str, request: &Value) -> Output {
    let mut child = Command::new(env!("CARGO_BIN_EXE_nma2-engine"))
        .arg(command)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    child
        .stdin
        .take()
        .unwrap()
        .write_all(&serde_json::to_vec(request).unwrap())
        .unwrap();
    child.wait_with_output().unwrap()
}

fn rejected(command: &str, request: &Value, exit: i32, code: &str) {
    let out = worker(command, request);
    assert_eq!(out.status.code(), Some(exit), "{out:?}");
    assert!(out.stdout.is_empty());
    assert_eq!(
        String::from_utf8(out.stderr).unwrap().trim(),
        format!("nma2-engine: {code}")
    );
}

// Deflate keeps the 8 MiB fixtures tiny on disk while the declared sizes stay
// exact. Nothing here is extracted.
fn zip_bytes(entries: &[(&str, &[u8])]) -> Vec<u8> {
    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    let options = SimpleFileOptions::default().compression_method(CompressionMethod::Deflated);
    for &(name, bytes) in entries {
        writer.start_file(name, options).unwrap();
        writer.write_all(bytes).unwrap();
    }
    writer.finish().unwrap().into_inner()
}

fn seven_file(name: &str, bytes: &[u8]) -> Vec<u8> {
    let mut writer = ArchiveWriter::new(Cursor::new(Vec::new())).unwrap();
    writer.set_content_methods(vec![EncoderMethod::COPY.into()]);
    writer
        .push_archive_entry(ArchiveEntry::new_file(name), Some(bytes))
        .unwrap();
    writer.finish().unwrap().into_inner()
}

fn is_ini(name: &str) -> bool {
    name.rsplit(['/', '\\'])
        .next()
        .unwrap()
        .eq_ignore_ascii_case("modinfo.ini")
}

fn refused_metadata(report: &Value, ordinal: usize, name: &str, size: usize) {
    assert_eq!(report["complete"], false);
    assert_eq!(report["reason"], "limit");
    assert_eq!(report["declaredEntries"], ordinal + 1);
    assert_eq!(report["expandedSize"], Value::Null);
    let entries = report["entries"].as_array().unwrap();
    assert_eq!(entries.len(), ordinal + 1);
    let offender = &entries[ordinal];
    assert_eq!(offender["ordinal"], ordinal);
    assert_eq!(offender["name"], name);
    assert_eq!(offender["size"], size);
    assert_eq!(offender["kind"], 1);
    assert_eq!(offender["flags"], INCOMPLETE);
    assert_eq!(offender["sha256"], Value::Null);
    assert_eq!(offender["descriptionHex"], Value::Null);
    for earlier in &entries[..ordinal] {
        assert_eq!(earlier["flags"], INCOMPLETE);
        assert_eq!(earlier["sha256"], Value::Null);
        assert_eq!(earlier["descriptionHex"], Value::Null);
    }
}

#[test]
fn one_metadata_file_is_admitted_at_512_kib_and_refused_one_byte_over() {
    let exact = vec![b'm'; MANIFEST];
    let over = vec![b'm'; MANIFEST + 1];
    for name in [
        "manifest.json",
        "MODINFO.INI",
        "nested/MANIFEST.JSON",
        "deep/ModInfo.ini",
    ] {
        let report = Package::new("zip", &zip_bytes(&[(name, &exact)])).inspect();
        assert_eq!(report["complete"], true);
        assert_eq!(report["reason"], Value::Null);
        assert_eq!(report["declaredEntries"], 1);
        assert_eq!(report["expandedSize"], MANIFEST);
        let entry = &report["entries"][0];
        assert_eq!(entry["ordinal"], 0);
        assert_eq!(entry["name"], name);
        assert_eq!(entry["size"], MANIFEST);
        assert_eq!(entry["kind"], 1);
        assert_eq!(entry["flags"], 0);
        assert_eq!(entry["sha256"], digest(&exact));
        if is_ini(name) {
            assert_eq!(entry["descriptionHex"], hex(&exact));
        } else {
            assert_eq!(entry["descriptionHex"], Value::Null);
        }

        let report = Package::new("zip", &zip_bytes(&[(name, &over)])).inspect();
        refused_metadata(&report, 0, name, MANIFEST + 1);
    }
}

#[test]
fn manifest_only_total_is_inclusive_at_exactly_8_mib() {
    let block = vec![b'm'; MANIFEST];
    let names = (0..(TOTAL / MANIFEST))
        .map(|i| format!("{i}/manifest.json"))
        .collect::<Vec<_>>();
    assert_eq!(names.len(), 16);
    let rows = names
        .iter()
        .map(|name| (name.as_str(), block.as_slice()))
        .collect::<Vec<_>>();
    let report = Package::new("zip", &zip_bytes(&rows)).inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["reason"], Value::Null);
    assert_eq!(report["declaredEntries"], 16);
    assert_eq!(report["expandedSize"], TOTAL);
    let entries = report["entries"].as_array().unwrap();
    assert_eq!(entries.len(), 16);
    for (ordinal, entry) in entries.iter().enumerate() {
        assert_eq!(entry["ordinal"], ordinal);
        assert_eq!(entry["name"], names[ordinal].as_str());
        assert_eq!(entry["size"], MANIFEST);
        assert_eq!(entry["kind"], 1);
        assert_eq!(entry["flags"], 0);
        assert_eq!(entry["sha256"], digest(&block));
        assert_eq!(entry["descriptionHex"], Value::Null);
    }

    let mut rows = rows;
    rows.push(("modinfo.ini", b"x"));
    let report = Package::new("zip", &zip_bytes(&rows)).inspect();
    refused_metadata(&report, 16, "modinfo.ini", 1);
}

#[test]
fn ini_and_manifest_share_one_case_insensitive_total() {
    let block = vec![b'm'; MANIFEST];
    let manifests = (0..15)
        .map(|i| format!("{i}/Manifest.JSON"))
        .collect::<Vec<_>>();
    let mut rows: Vec<(&str, &[u8])> = vec![("nested/MODINFO.INI", block.as_slice())];
    rows.extend(
        manifests
            .iter()
            .map(|name| (name.as_str(), block.as_slice())),
    );
    let report = Package::new("zip", &zip_bytes(&rows)).inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["reason"], Value::Null);
    assert_eq!(report["declaredEntries"], 16);
    assert_eq!(report["expandedSize"], TOTAL);
    let entries = report["entries"].as_array().unwrap();
    assert_eq!(entries.len(), 16);
    assert_eq!(entries[0]["name"], "nested/MODINFO.INI");
    assert_eq!(entries[0]["sha256"], digest(&block));
    assert_eq!(entries[0]["descriptionHex"], hex(&block));
    for ordinal in 1..16 {
        let entry = &entries[ordinal];
        assert_eq!(entry["ordinal"], ordinal);
        assert_eq!(entry["name"], manifests[ordinal - 1].as_str());
        assert_eq!(entry["size"], MANIFEST);
        assert_eq!(entry["flags"], 0);
        assert_eq!(entry["sha256"], digest(&block));
        assert_eq!(entry["descriptionHex"], Value::Null);
    }

    let mut rows = rows;
    rows.push(("plain/modinfo.ini", b"x"));
    let report = Package::new("zip", &zip_bytes(&rows)).inspect();
    refused_metadata(&report, 16, "plain/modinfo.ini", 1);
}

#[test]
fn overflowing_metadata_never_yields_partial_cover_bytes() {
    let exact = vec![b'm'; MANIFEST];
    let over = vec![b'm'; MANIFEST + 1];

    let accepted = Package::new(
        "zip",
        &zip_bytes(&[("icon.png", PNG), ("manifest.json", &exact)]),
    );
    let out = worker(COVER, &accepted.cover_request(0, PNG));
    assert!(out.status.success(), "{out:?}");
    assert!(out.stderr.is_empty());
    let reply: Value = serde_json::from_slice(&out.stdout).unwrap();
    let archive_sha = accepted.request["sha256"].clone();
    assert_eq!(
        reply,
        json!({
            "version": 1,
            "sha256": archive_sha,
            "ordinal": 0,
            "entrySha256": digest(PNG),
            "bytesHex": hex(PNG),
        })
    );

    let refused = Package::new(
        "zip",
        &zip_bytes(&[("icon.png", PNG), ("manifest.json", &over)]),
    );
    // Scan errors other than "changed" use exit code 2 like the sibling
    // rejection paths; the answer itself must stay empty.
    rejected(COVER, &refused.cover_request(0, PNG), 2, "limit");
    let report = refused.inspect();
    assert_eq!(report["complete"], false);
    assert_eq!(report["reason"], "limit");
    assert_eq!(report["declaredEntries"], 2);
    assert_eq!(report["expandedSize"], Value::Null);
    let entries = report["entries"].as_array().unwrap();
    assert_eq!(entries.len(), 2);
    for (ordinal, name) in [(0, "icon.png"), (1, "manifest.json")] {
        assert_eq!(entries[ordinal]["ordinal"], ordinal);
        assert_eq!(entries[ordinal]["name"], name);
        assert_eq!(entries[ordinal]["flags"], INCOMPLETE);
        assert_eq!(entries[ordinal]["sha256"], Value::Null);
        assert_eq!(entries[ordinal]["descriptionHex"], Value::Null);
    }
    assert_eq!(entries[1]["size"], MANIFEST + 1);
}

#[test]
fn seven_zip_uses_the_same_manifest_budget_at_512_kib() {
    let exact = vec![b'm'; MANIFEST];
    let report = Package::new("7z", &seven_file("manifest.json", &exact)).inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["reason"], Value::Null);
    assert_eq!(report["declaredEntries"], 1);
    assert_eq!(report["expandedSize"], MANIFEST);
    let entry = &report["entries"][0];
    assert_eq!(entry["ordinal"], 0);
    assert_eq!(entry["name"], "manifest.json");
    assert_eq!(entry["size"], MANIFEST);
    assert_eq!(entry["kind"], 1);
    assert_eq!(entry["flags"], 0);
    assert_eq!(entry["sha256"], digest(&exact));
    assert_eq!(entry["descriptionHex"], Value::Null);

    let over = vec![b'm'; MANIFEST + 1];
    let report = Package::new("7z", &seven_file("manifest.json", &over)).inspect();
    refused_metadata(&report, 0, "manifest.json", MANIFEST + 1);
}
