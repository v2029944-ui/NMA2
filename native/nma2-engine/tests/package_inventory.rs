//! Exercise the actual, bounded CLI. All archives are built locally, including
//! multi-block and solid 7z streams. No test extracts any member.
use serde_json::{Value, json};
use sevenz_rust2::{ArchiveEntry, ArchiveWriter, EncoderMethod, SourceReader};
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
const MIB: usize = 1024 * 1024;
const INI: &[u8] = b"name=Compass\nscreenshot=icon.png\n";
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
        let path = std::env::temp_dir().join(format!(
            "nma2-inventory-{}-{index}.{format}",
            std::process::id()
        ));
        File::create_new(&path).unwrap().write_all(bytes).unwrap();
        let request = json!({"version":1,"path":path,"format":format,"sha256":digest(bytes)});
        Self { path, request }
    }

    fn inspect(&self) -> Value {
        let report = success(INSPECT, &self.request);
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

fn worker(command: Option<&str>, input: &[u8]) -> Output {
    let mut child = Command::new(env!("CARGO_BIN_EXE_nma2-engine"))
        .args(command)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    child.stdin.take().unwrap().write_all(input).unwrap();
    child.wait_with_output().unwrap()
}

fn success(command: &str, request: &Value) -> Value {
    let output = worker(Some(command), &serde_json::to_vec(request).unwrap());
    assert!(output.status.success(), "{output:?}");
    assert!(output.stderr.is_empty());
    assert!(output.stdout.len() <= 32 * MIB);
    serde_json::from_slice(&output.stdout).unwrap()
}

fn rejected(command: &str, request: &Value, exit: i32, code: &str) {
    let out = worker(Some(command), &serde_json::to_vec(request).unwrap());
    assert_eq!(out.status.code(), Some(exit));
    assert!(out.stdout.is_empty());
    assert_eq!(
        String::from_utf8(out.stderr).unwrap().trim(),
        format!("nma2-engine: {code}")
    );
}

fn incomplete(report: &Value, reason: &str) {
    assert_eq!(report["complete"], false);
    assert_eq!(report["reason"], reason);
}

fn zip_bytes(entries: &[(&str, &[u8])]) -> Vec<u8> {
    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    let options = SimpleFileOptions::default().compression_method(CompressionMethod::Stored);
    for &(name, bytes) in entries {
        if name.ends_with('/') {
            writer.add_directory(name, options).unwrap();
        } else {
            writer.start_file(name, options).unwrap();
            writer.write_all(bytes).unwrap();
        }
    }
    writer.finish().unwrap().into_inner()
}

fn seven_writer() -> ArchiveWriter<Cursor<Vec<u8>>> {
    let mut writer = ArchiveWriter::new(Cursor::new(Vec::new())).unwrap();
    writer.set_content_methods(vec![EncoderMethod::COPY.into()]);
    writer
}

fn locate(bytes: &[u8], needle: &[u8]) -> usize {
    bytes
        .windows(needle.len())
        .position(|s| s == needle)
        .unwrap()
}

#[test]
fn zip_preserves_names_directories_and_hashes_before_path_policy() {
    let names = [
        "Ёж/",
        "Ёж\\ModInfo.ini",
        "Ёж/reframework/autorun/a.lua",
        "Ёж/Icon.png",
        "../Icon.png",
    ];
    let data: [&[u8]; 5] = [b"", INI, b"return 1", PNG, b"external"];
    let bytes = zip_bytes(&names.into_iter().zip(data).collect::<Vec<_>>());
    let package = Package::new("zip", &bytes);
    let report = package.inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["reason"], Value::Null);
    assert_eq!(report["declaredEntries"], names.len());
    assert_eq!(
        report["expandedSize"],
        data.iter().map(|b| b.len()).sum::<usize>()
    );
    let entries = report["entries"].as_array().unwrap();
    assert_eq!(entries.len(), names.len());
    for (ordinal, item) in entries.iter().enumerate() {
        assert_eq!(
            *item,
            json!({
                "ordinal": ordinal, "name": names[ordinal], "kind": if ordinal == 0 {2} else {1},
                "flags": 0, "size": data[ordinal].len(), "packedSize": data[ordinal].len(),
                "sha256": (ordinal != 0).then(||digest(data[ordinal])),
                "descriptionHex": (ordinal == 1).then(||hex(INI)),
            })
        );
    }
    assert_eq!(fs::read(&package.path).unwrap(), bytes);
    rejected(COVER, &package.cover_request(4, data[4]), 2, "unsupported");
}

#[test]
fn cover_is_bound_to_current_archive_ordinal_and_member_digest() {
    let bytes = zip_bytes(&[
        ("icon.png", PNG),
        ("other.jpg", b"different"),
        ("readme.txt", PNG),
    ]);
    let package = Package::new("zip", &bytes);
    let good = package.cover_request(0, PNG);
    let cover = success(COVER, &good);
    assert_eq!(
        cover,
        json!({"version":1,"sha256":digest(&bytes),"ordinal":0,
        "entrySha256":digest(PNG),"bytesHex":hex(PNG)})
    );
    rejected(COVER, &package.cover_request(1, PNG), 3, "changed");
    rejected(COVER, &package.cover_request(2, PNG), 2, "unsupported");
    rejected(COVER, &package.cover_request(3, PNG), 2, "unsupported");
    rejected(COVER, &package.request, 2, "request");
    rejected(INSPECT, &good, 2, "request");
    fs::write(&package.path, zip_bytes(&[("icon.png", PNG)])).unwrap();
    rejected(COVER, &good, 3, "changed");
    rejected(INSPECT, &package.request, 3, "changed");
}

#[test]
fn zip_reports_both_raw_duplicates_past_the_findings_limit() {
    let names = (0..1001).map(|i| format!("file{i}")).collect::<Vec<_>>();
    let mut entries = names
        .iter()
        .map(|s| (s.as_str(), &b"x"[..]))
        .collect::<Vec<_>>();
    entries.extend([("first.lua", &b"data"[..]), ("other.lua", &b"data"[..])]);
    let mut bytes = zip_bytes(&entries);
    for _ in 0..2 {
        let pos = locate(&bytes, b"other.lua");
        bytes[pos..pos + 9].copy_from_slice(b"first.lua");
    }
    let package = Package::new("zip", &bytes);
    let report = package.inspect();
    incomplete(&report, "repeatedName");
    assert_eq!(report["declaredEntries"], 1003);
    assert_eq!(report["entries"].as_array().unwrap().len(), 1003);
    for ordinal in [1001_usize, 1002] {
        let entry = &report["entries"][ordinal];
        assert_eq!(entry["name"], "first.lua");
        assert_eq!(entry["ordinal"], ordinal);
        assert_eq!(entry["sha256"], Value::Null);
    }
}

#[test]
fn contradictory_headers_and_data_damage_cannot_publish_success() {
    let original = zip_bytes(&[("modinfo.ini", INI), ("icon.png", PNG)]);
    let mut bad = original.clone();
    let local = locate(&bad, b"modinfo.ini");
    bad[local] = b'X';
    incomplete(&Package::new("zip", &bad).inspect(), "invalidZip");
    let mut bad = original.clone();
    let body = locate(&bad, INI);
    bad[body] ^= 1;
    let report = Package::new("zip", &bad).inspect();
    incomplete(&report, "badData");
    assert_eq!(report["entries"][0]["sha256"], Value::Null);
    assert_eq!(report["entries"][0]["descriptionHex"], Value::Null);
    assert_eq!(report["entries"][0]["flags"], 4 | 8);
    assert_eq!(Package::new("zip", &original).inspect()["complete"], true);
}

#[test]
fn encrypted_links_and_unknown_zip_encoding_stop_before_payloads() {
    let mut bytes = zip_bytes(&[("x.lua", b"secret-placeholder")]);
    let central = locate(&bytes, b"PK\x01\x02");
    bytes[6] |= 1;
    bytes[central + 8] |= 1;
    let report = Package::new("zip", &bytes).inspect();
    incomplete(&report, "encrypted");
    assert_eq!(report["entries"][0]["flags"], 2 | 4);

    let mut bytes = zip_bytes(&[("x.lua", b"data")]);
    for _ in 0..2 {
        let pos = locate(&bytes, b"x.lua");
        bytes[pos] = 0xff;
    }
    let report = Package::new("zip", &bytes).inspect();
    incomplete(&report, "ambiguousName");
    assert_eq!(report["entries"][0]["name"], "hex:ff2e6c7561");
    assert_eq!(report["entries"][0]["flags"], 1 | 4);

    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    writer
        .add_symlink("icon.png", "../outside", SimpleFileOptions::default())
        .unwrap();
    let package = Package::new("zip", &writer.finish().unwrap().into_inner());
    let report = package.inspect();
    incomplete(&report, "link");
    assert_eq!(report["entries"][0]["kind"], 3);
    assert_eq!(report["entries"][0]["sha256"], Value::Null);
    rejected(COVER, &package.cover_request(0, b"../outside"), 2, "link");
}

#[test]
fn magic_and_extension_flag_hidden_archives_and_executables_without_recursing() {
    let bytes = zip_bytes(&[
        ("a.lua", b"PK\x03\x04body"),
        ("b.jpeg", b"MZbody"),
        ("c.7Z", b"text"),
        ("d.DLL", b"text"),
        ("e.lua", b"return 1"),
    ]);
    let package = Package::new("zip", &bytes);
    let report = package.inspect();
    assert_eq!(report["complete"], true);
    for (index, flag) in [16, 32, 16, 32, 0].into_iter().enumerate() {
        assert_eq!(report["entries"][index]["flags"], flag);
    }
    rejected(
        COVER,
        &package.cover_request(1, b"MZbody"),
        2,
        "unsupported",
    );
}

#[test]
fn solid_seven_zip_preserves_source_order_and_reads_only_the_selected_cover() {
    let mut writer = seven_writer();
    writer
        .push_archive_entry(ArchiveEntry::new_directory("wrapper"), None::<&[u8]>)
        .unwrap();
    writer
        .push_archive_entry(
            ArchiveEntry::new_file("wrapper/previous.txt"),
            Some(&b"before"[..]),
        )
        .unwrap();
    let names = [
        "wrapper/modinfo.ini",
        "wrapper/icon.png",
        "wrapper/after.txt",
    ];
    let data: [&[u8]; 3] = [INI, PNG, b"after"];
    writer
        .push_archive_entries(
            names
                .iter()
                .map(|name| ArchiveEntry::new_file(name))
                .collect(),
            data.into_iter().map(SourceReader::new).collect(),
        )
        .unwrap();
    let package = Package::new("7z", &writer.finish().unwrap().into_inner());
    let report = package.inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["declaredEntries"], 5);
    assert_eq!(report["expandedSize"], 6 + INI.len() + PNG.len() + 5);
    let entries = report["entries"].as_array().unwrap();
    assert_eq!(entries.len(), 5);
    assert_eq!(entries[0]["name"], "wrapper");
    assert_eq!(entries[0]["kind"], 2);
    assert_eq!(entries[0]["sha256"], Value::Null);
    assert_eq!(entries[1]["sha256"], digest(b"before"));
    for (n, name) in names.iter().enumerate() {
        let entry = &entries[n + 2];
        assert_eq!(entry["ordinal"], n + 2);
        assert_eq!(entry["name"], *name);
        assert_eq!(entry["packedSize"], Value::Null);
        assert_eq!(entry["sha256"], digest(data[n]));
    }
    assert_eq!(entries[2]["descriptionHex"], hex(INI));
    assert_eq!(entries[3]["descriptionHex"], Value::Null);
    assert_eq!(
        success(COVER, &package.cover_request(3, PNG))["bytesHex"],
        hex(PNG)
    );
    rejected(COVER, &package.cover_request(3, b"wrong"), 3, "changed");
}

#[test]
fn seven_zip_error_in_an_earlier_block_is_not_overwritten_by_a_later_success() {
    let mut writer = seven_writer();
    let data = vec![b' '; MIB / 2];
    for i in 0..17 {
        let name = format!("{i}/manifest.json");
        writer
            .push_archive_entry(ArchiveEntry::new_file(&name), Some(data.as_slice()))
            .unwrap();
    }
    writer
        .push_archive_entry(ArchiveEntry::new_file("safe.lua"), Some(&b"return 1"[..]))
        .unwrap();
    let package = Package::new("7z", &writer.finish().unwrap().into_inner());
    incomplete(&package.inspect(), "limit");
    let input = serde_json::to_vec(&json!({"version":1,"paths":[package.path]})).unwrap();
    let out = worker(None, &input);
    assert!(out.status.success());
    let report: Value = serde_json::from_slice(&out.stdout).unwrap();
    assert_eq!(report["totals"]["errors"], 1);
    assert_eq!(report["findings"][0]["code"], "limit");
    assert_eq!(report["packages"][0]["files"], 0);
    assert_eq!(report["packages"][0]["fingerprint"], "");
}

#[test]
fn a_truncated_seven_zip_has_no_invented_counts() {
    let report = Package::new("7z", b"7z\xbc\xaf\x27\x1c").inspect();
    assert_eq!(report["complete"], false);
    assert!(matches!(
        report["reason"].as_str(),
        Some("badData" | "invalid7z")
    ));
    assert_eq!(report["declaredEntries"], Value::Null);
    assert_eq!(report["expandedSize"], Value::Null);
    assert_eq!(report["entries"], json!([]));
}

#[test]
fn empty_and_directory_only_packages_have_distinct_counts() {
    let report = Package::new("zip", &zip_bytes(&[])).inspect();
    incomplete(&report, "empty");
    assert_eq!(report["declaredEntries"], 0);
    assert_eq!(report["expandedSize"], 0);
    let report = Package::new("zip", &zip_bytes(&[("only/", b"")])).inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["declaredEntries"], 1);
    assert_eq!(report["expandedSize"], 0);
    assert_eq!(report["entries"][0]["kind"], 2);
}

#[test]
fn ini_and_manifest_share_the_inclusive_per_file_and_total_budgets() {
    let data = vec![b'x'; MIB / 2 + 1];
    let half = &data[..MIB / 2];
    let report = Package::new("zip", &zip_bytes(&[("modinfo.ini", &data)])).inspect();
    incomplete(&report, "limit");
    assert_eq!(report["entries"][0]["descriptionHex"], Value::Null);
    let names = (0..15)
        .map(|n| format!("{n}/manifest.json"))
        .collect::<Vec<_>>();
    let mut entries = names.iter().map(|s| (s.as_str(), half)).collect::<Vec<_>>();
    entries.push(("modinfo.ini", half));
    let report = Package::new("zip", &zip_bytes(&entries)).inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["expandedSize"], 8 * MIB);
    assert_eq!(
        report["entries"][15]["descriptionHex"]
            .as_str()
            .unwrap()
            .len(),
        MIB
    );
    entries.push(("extra/manifest.json", b"x"));
    incomplete(
        &Package::new("zip", &zip_bytes(&entries)).inspect(),
        "limit",
    );
}

#[test]
fn an_oversized_cover_never_breaks_inspection_or_leaks_partial_bytes() {
    let data = vec![b'a'; 8 * MIB + 1];
    let package = Package::new("zip", &zip_bytes(&[("icon.png", &data)]));
    let report = package.inspect();
    assert_eq!(report["complete"], true);
    assert_eq!(report["entries"][0]["sha256"], digest(&data));
    assert_eq!(report["entries"][0]["descriptionHex"], Value::Null);
    rejected(COVER, &package.cover_request(0, &data), 2, "unsupported");
}

#[test]
fn escaped_json_response_limit_is_enforced_before_any_success_is_written() {
    // Each raw name fits a ZIP record, but its control characters require six
    // bytes each in JSON. The reply would exceed 32 MiB.
    let names = (0..96)
        .map(|i| format!("{i}{}", "\x01".repeat(60_000)))
        .collect::<Vec<_>>();
    let entries = names
        .iter()
        .map(|s| (s.as_str(), &b"x"[..]))
        .collect::<Vec<_>>();
    let report = Package::new("zip", &zip_bytes(&entries)).inspect();
    incomplete(&report, "limit");
    assert_eq!(report["declaredEntries"], 96);
    assert_eq!(report["entries"], json!([]));
}

#[test]
fn protocol_limits_and_unknown_fields_do_not_echo_input() {
    let package = Package::new("zip", &zip_bytes(&[("a.lua", b"x")]));
    let mut request = package.request.clone();
    request["secret"] = json!("not-for-stderr");
    rejected(INSPECT, &request, 2, "json");
    let mut input = serde_json::to_vec(&package.request).unwrap();
    input.resize(MIB, b' ');
    let out = worker(Some(INSPECT), &input);
    assert!(out.status.success());
    let report: Value = serde_json::from_slice(&out.stdout).unwrap();
    assert_eq!(report["complete"], true);
    input.push(b' ');
    let out = worker(Some(INSPECT), &input);
    assert_eq!(out.status.code(), Some(2));
    assert!(out.stdout.is_empty());
    assert_eq!(
        String::from_utf8(out.stderr).unwrap().trim(),
        "nma2-engine: inputLimit"
    );
}
