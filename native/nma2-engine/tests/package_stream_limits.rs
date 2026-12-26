//! Defensive checks around the ZIP and 7z library readers. These fixtures
//! mutate only generated archive metadata, never any deployed files.
use serde_json::{Value, json};
use sevenz_rust2::{ArchiveEntry, ArchiveWriter, EncoderMethod};
use sha2::{Digest, Sha256};
use std::fmt::Write as _;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicUsize, Ordering};
use zip::ZipWriter;
use zip::write::SimpleFileOptions;

const MIB: usize = 1024 * 1024;
static NEXT: AtomicUsize = AtomicUsize::new(0);

fn inspect(format: &str, bytes: &[u8]) -> Value {
    let index = NEXT.fetch_add(1, Ordering::Relaxed);
    let path = std::env::temp_dir().join(format!(
        "nma2-stream-{}-{index}.{format}",
        std::process::id()
    ));
    File::create_new(&path).unwrap().write_all(bytes).unwrap();
    let mut hash = String::with_capacity(64);
    for byte in Sha256::digest(bytes) {
        write!(&mut hash, "{byte:02x}").unwrap();
    }
    let mut child = Command::new(env!("CARGO_BIN_EXE_nma2-engine"))
        .arg("--inspect-package")
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    serde_json::to_writer(
        child.stdin.take().unwrap(),
        &json!({
            "version":1,"path":path,"sha256":hash,"format":format
        }),
    )
    .unwrap();
    let out = child.wait_with_output().unwrap();
    fs::remove_file(path).unwrap();
    assert!(out.status.success());
    assert!(out.stderr.is_empty());
    serde_json::from_slice(&out.stdout).unwrap()
}

fn offset(bytes: &[u8], marker: &[u8; 4]) -> usize {
    bytes.windows(4).position(|s| s == marker).unwrap()
}

#[test]
fn streamed_zip_must_match_descriptor_crc_and_both_lengths() {
    let mut writer = ZipWriter::new_stream(Vec::new());
    writer
        .start_file("test.lua", SimpleFileOptions::default())
        .unwrap();
    writer.write_all(b"return true").unwrap();
    let bytes = writer.finish().unwrap().into_inner();
    let descriptor = offset(&bytes, b"PK\x07\x08");
    assert_eq!(inspect("zip", &bytes)["complete"], true);
    for field in [4, 8, 12] {
        let mut changed = bytes.clone();
        changed[descriptor + field] ^= 1;
        let result = inspect("zip", &changed);
        assert_eq!(result["complete"], false);
        assert_eq!(result["reason"], "invalidZip");
        assert_eq!(result["entries"][0]["sha256"], Value::Null);
    }
}

#[test]
fn optional_zip64_locator_cannot_override_budgeted_classic_counts() {
    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    writer
        .start_file("test.lua", SimpleFileOptions::default())
        .unwrap();
    writer.write_all(b"return true").unwrap();
    writer.set_raw_zip64_extensible_data_sector(vec![0; 8].into_boxed_slice());
    let mut bytes = writer.finish().unwrap().into_inner();
    let zip64 = offset(&bytes, b"PK\x06\x06");
    let classic = offset(&bytes, b"PK\x05\x06");
    let length = u64::from_le_bytes(bytes[zip64 + 40..zip64 + 48].try_into().unwrap());
    bytes[classic + 12..classic + 16]
        .copy_from_slice(&u32::try_from(length).unwrap().to_le_bytes());
    assert_eq!(inspect("zip", &bytes)["complete"], true);
    for (field, value) in [(32, 100_001_u64), (40, 32 * MIB as u64)] {
        let mut changed = bytes.clone();
        changed[zip64 + field..zip64 + field + 8].copy_from_slice(&value.to_le_bytes());
        let result = inspect("zip", &changed);
        assert_eq!(result["complete"], false);
        assert_eq!(result["reason"], "limit");
        assert_eq!(result["declaredEntries"], Value::Null);
        assert_eq!(result["expandedSize"], Value::Null);
        assert_eq!(result["entries"], json!([]));
    }
}

#[test]
fn seven_zip_name_limit_counts_escaped_utf8_bytes_without_quotes() {
    let at_limit = "\x01".repeat(MIB / 6) + "abcd";
    for (name, ok) in [(&at_limit[..], true), (&format!("{at_limit}x")[..], false)] {
        let mut writer = ArchiveWriter::new(Cursor::new(Vec::new())).unwrap();
        writer.set_content_methods(vec![EncoderMethod::COPY.into()]);
        writer
            .push_archive_entry(ArchiveEntry::new_file(name), Some(&b"data"[..]))
            .unwrap();
        let bytes = writer.finish().unwrap().into_inner();
        let result = inspect("7z", &bytes);
        assert_eq!(result["complete"], ok);
        if ok {
            assert_eq!(result["entries"][0]["name"], name);
        } else {
            assert_eq!(result["reason"], "limit");
            assert_eq!(result["entries"], json!([]));
        }
    }
}

#[test]
fn seven_zip_duplicate_names_are_not_mistaken_for_decoder_order() {
    let mut writer = ArchiveWriter::new(Cursor::new(Vec::new())).unwrap();
    writer.set_content_methods(vec![EncoderMethod::COPY.into()]);
    for data in *b"ab" {
        writer
            .push_archive_entry(ArchiveEntry::new_file("same.lua"), Some(&[data][..]))
            .unwrap();
    }
    let result = inspect("7z", &writer.finish().unwrap().into_inner());
    assert_eq!(result["complete"], false);
    assert_eq!(result["reason"], "repeatedName");
    assert_eq!(result["declaredEntries"], 2);
    for ordinal in [0_usize, 1] {
        assert_eq!(result["entries"][ordinal]["name"], "same.lua");
        assert_eq!(result["entries"][ordinal]["ordinal"], ordinal);
        assert_eq!(result["entries"][ordinal]["sha256"], Value::Null);
    }
}
