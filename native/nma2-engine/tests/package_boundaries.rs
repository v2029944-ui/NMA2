//! Independent, locally-generated range checks for the complete package view.
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::fmt::Write as _;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicUsize, Ordering};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipWriter};

const SOLID: &[u8] =
    include_bytes!("../../../tests/NexusMods.UI.Tests/Resources/data_7zip_lzma2.7z");
static NEXT: AtomicUsize = AtomicUsize::new(0);

fn inventory(format: &str, bytes: &[u8]) -> Value {
    let nonce = NEXT.fetch_add(1, Ordering::Relaxed);
    let path = std::env::temp_dir().join(format!(
        "nma2-range-{}-{nonce}.{format}",
        std::process::id()
    ));
    File::create_new(&path).unwrap().write_all(bytes).unwrap();
    let mut sha = String::with_capacity(64);
    for byte in Sha256::digest(bytes) {
        write!(&mut sha, "{byte:02x}").unwrap();
    }
    let mut worker = Command::new(env!("CARGO_BIN_EXE_nma2-engine"))
        .arg("--inspect-package")
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    serde_json::to_writer(
        worker.stdin.take().unwrap(),
        &json!({
           "version":1,"path":path,"format":format,"sha256":sha
        }),
    )
    .unwrap();
    let out = worker.wait_with_output().unwrap();
    fs::remove_file(path).unwrap();
    assert!(out.status.success());
    assert!(out.stderr.is_empty());
    let reply: Value = serde_json::from_slice(&out.stdout).unwrap();
    assert_eq!(reply["sha256"], sha);
    reply
}

fn stored(data: &[u8], second: bool) -> Vec<u8> {
    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    let options = SimpleFileOptions::default().compression_method(CompressionMethod::Stored);
    writer.start_file("a.lua", options).unwrap();
    writer.write_all(data).unwrap();
    if second {
        writer.start_file("b.lua", options).unwrap();
        writer.write_all(b"data").unwrap();
    }
    writer.finish().unwrap().into_inner()
}

#[test]
fn matching_zip_sizes_and_crc_cannot_overlap_the_next_header_or_directory() {
    // The next signature begins with 'P'. Both size declarations and the CRC
    // are valid for exactly the bytes the modified first entry claims.
    let reference = stored(b"xP", false);
    for second in [false, true] {
        let mut archive = stored(b"x", second);
        assert_eq!(inventory("zip", &archive)["complete"], true);
        let central = archive.windows(4).position(|h| h == b"PK\x01\x02").unwrap();
        archive[14..26].copy_from_slice(&reference[14..26]);
        archive[central + 16..central + 28].copy_from_slice(&reference[14..26]);
        let report = inventory("zip", &archive);
        assert_eq!(report["complete"], false);
        assert_eq!(report["reason"], "invalidZip");
        assert_eq!(report["entries"][0]["sha256"], Value::Null);
    }
}

fn invalid_seven(bytes: &[u8]) {
    let report = inventory("7z", bytes);
    assert_eq!(report["complete"], false);
    assert_eq!(report["reason"], "invalid7z");
    assert_eq!(report["declaredEntries"], Value::Null);
    assert_eq!(report["entries"], json!([]));
}

#[test]
fn recovered_or_trailing_seven_zip_data_is_never_a_verified_inventory() {
    let valid = inventory("7z", SOLID);
    assert_eq!(valid["complete"], true);
    assert_eq!(valid["declaredEntries"], 8);
    assert_eq!(valid["expandedSize"], 39);
    let mut data = SOLID.to_vec();
    data[8..32].fill(0);
    invalid_seven(&data);
    let mut data = SOLID.to_vec();
    data.extend_from_slice(b"tail");
    invalid_seven(&data);
}

// Use the ZIP writer's standard CRC-32 in the generated 7z start record.
fn crc(bytes: &[u8]) -> [u8; 4] {
    stored(bytes, false)[14..18].try_into().unwrap()
}

#[test]
fn packed_data_must_end_where_the_compressed_seven_zip_index_begins() {
    let mut bytes = SOLID.to_vec();
    let offset = u64::from_le_bytes(bytes[12..20].try_into().unwrap());
    let start = 32 + usize::try_from(offset).unwrap();
    // This repository fixture has a one-byte index stream position of 39.
    assert_eq!(&bytes[start..start + 3], b"\x17\x06\x27");
    bytes[start + 2] += 1;
    bytes.insert(32 + 39, 0);
    bytes[12..20].copy_from_slice(&(offset + 1).to_le_bytes());
    let next_crc = crc(&bytes[start + 1..]);
    bytes[28..32].copy_from_slice(&next_crc);
    let start_crc = crc(&bytes[12..32]);
    bytes[8..12].copy_from_slice(&start_crc);
    // It is still decodable. Only the range check can spot the unclaimed byte.
    let reader = sevenz_rust2::ArchiveReader::new_with_memory_limit(
        Cursor::new(&bytes),
        sevenz_rust2::Password::empty(),
        256 * 1024,
    )
    .unwrap();
    assert_eq!(reader.archive().files.len(), 8);
    invalid_seven(&bytes);
}
