//! A 7z archive replaced in place by another valid 7z of exactly the same
//! length is a new revision: stale inspect and cover requests must fail with
//! "changed" before any member bytes, and only the digest of the new archive
//! may read its cover at the same path, name and ordinal.
use serde_json::{Value, json};
use sevenz_rust2::{ArchiveEntry, ArchiveWriter, EncoderMethod};
use sha2::{Digest, Sha256};
use std::fmt::Write as _;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::PathBuf;
use std::process::{Command, Output, Stdio};
use std::sync::atomic::{AtomicUsize, Ordering};

const INSPECT: &str = "--inspect-package";
const COVER: &str = "--read-cover";
const MIB: usize = 1024 * 1024;
const INI_NAME: &str = "wrapper/modinfo.ini";
const PNG_NAME: &str = "wrapper/icon.png";
const PNG_ORDINAL: usize = 1;
// All three revisions carry metadata and a cover of identical sizes; only the
// bytes differ, so COPY-encoded 7z headers and archive lengths stay equal.
const INI_A: &[u8] = b"name=Alpha\nscreenshot=icon.png\n";
const INI_B: &[u8] = b"name=Beta!\nscreenshot=icon.png\n";
const INI_C: &[u8] = b"name=Gamma\nscreenshot=icon.png\n";
const PNG_A: &[u8] = b"\x89PNG\r\n\x1a\nversion-a";
const PNG_B: &[u8] = b"\x89PNG\r\n\x1a\nversion-b";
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

// Uncompressed (COPY) entries remove any compression randomness; the header
// length depends only on names, sizes and kinds, which are shared across
// revisions.
fn seven_bytes(entries: &[(&str, &[u8])]) -> Vec<u8> {
    let mut writer = ArchiveWriter::new(Cursor::new(Vec::new())).unwrap();
    writer.set_content_methods(vec![EncoderMethod::COPY.into()]);
    for &(name, bytes) in entries {
        writer
            .push_archive_entry(ArchiveEntry::new_file(name), Some(bytes))
            .unwrap();
    }
    writer.finish().unwrap().into_inner()
}

struct Archive {
    path: PathBuf,
}

impl Drop for Archive {
    fn drop(&mut self) {
        fs::remove_file(&self.path).unwrap();
    }
}

impl Archive {
    fn new(bytes: &[u8]) -> Self {
        let index = NEXT.fetch_add(1, Ordering::Relaxed);
        let path =
            std::env::temp_dir().join(format!("nma2-revision-{}-{index}.7z", std::process::id()));
        File::create_new(&path).unwrap().write_all(bytes).unwrap();
        Self { path }
    }

    fn replace(&self, bytes: &[u8]) {
        fs::write(&self.path, bytes).unwrap();
    }

    fn inspect_request(&self, sha: &str) -> Value {
        json!({"version":1,"path":self.path.clone(),"format":"7z","sha256":sha})
    }

    fn cover_request(&self, sha: &str, ordinal: usize, member: &[u8]) -> Value {
        json!({"version":1,"path":self.path.clone(),"format":"7z","sha256":sha,
        "ordinal":ordinal,"entrySha256":digest(member)})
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

fn success(command: &str, request: &Value) -> Value {
    let output = worker(command, request);
    assert!(output.status.success(), "{output:?}");
    assert!(output.stderr.is_empty());
    assert!(output.stdout.len() <= 32 * MIB);
    serde_json::from_slice(&output.stdout).unwrap()
}

fn rejected(command: &str, request: &Value, exit: i32, code: &str) {
    let output = worker(command, request);
    assert_eq!(output.status.code(), Some(exit), "{output:?}");
    assert!(output.stdout.is_empty(), "{output:?}");
    assert_eq!(
        String::from_utf8(output.stderr).unwrap().trim(),
        format!("nma2-engine: {code}")
    );
}

#[test]
fn same_length_seven_zip_swap_invalidates_stale_requests_and_binds_new_answer() {
    assert_eq!(INI_A.len(), INI_B.len());
    assert_eq!(INI_A.len(), INI_C.len());
    assert_eq!(PNG_A.len(), PNG_B.len());
    let first = seven_bytes(&[(INI_NAME, INI_A), (PNG_NAME, PNG_A)]);
    let second = seven_bytes(&[(INI_NAME, INI_B), (PNG_NAME, PNG_B)]);
    let third = seven_bytes(&[(INI_NAME, INI_C), (PNG_NAME, PNG_A)]);
    assert_eq!(first.len(), second.len());
    assert_eq!(first.len(), third.len());
    // Identical entries serialize identically: no clock and no compression
    // randomness can move bytes between runs.
    assert_eq!(seven_bytes(&[(INI_NAME, INI_B), (PNG_NAME, PNG_B)]), second);
    assert_ne!(first, second);
    assert_ne!(first, third);
    let first_sha = digest(&first);
    let second_sha = digest(&second);
    let third_sha = digest(&third);
    assert_ne!(first_sha, second_sha);
    assert_ne!(first_sha, third_sha);

    let archive = Archive::new(&first);
    let report = success(INSPECT, &archive.inspect_request(&first_sha));
    assert_eq!(report["complete"], true);
    assert_eq!(report["sha256"], first_sha.as_str());
    assert_eq!(report["inputSize"], first.len());
    assert_eq!(report["declaredEntries"], 2);
    assert_eq!(report["expandedSize"], INI_A.len() + PNG_A.len());
    assert_eq!(report["entries"][0]["ordinal"], 0);
    assert_eq!(report["entries"][0]["name"], INI_NAME);
    assert_eq!(report["entries"][0]["sha256"], digest(INI_A));
    assert_eq!(report["entries"][0]["descriptionHex"], hex(INI_A));
    assert_eq!(report["entries"][1]["ordinal"], PNG_ORDINAL);
    assert_eq!(report["entries"][1]["name"], PNG_NAME);
    assert_eq!(report["entries"][1]["sha256"], digest(PNG_A));
    assert_eq!(report["entries"][1]["descriptionHex"], Value::Null);
    let stale_cover = archive.cover_request(&first_sha, PNG_ORDINAL, PNG_A);
    assert_eq!(success(COVER, &stale_cover)["bytesHex"], hex(PNG_A));

    // Same path, same byte length, different archive: the old revision dies.
    archive.replace(&second);
    assert_eq!(
        fs::metadata(&archive.path).unwrap().len(),
        first.len() as u64
    );
    rejected(INSPECT, &archive.inspect_request(&first_sha), 3, "changed");
    rejected(COVER, &stale_cover, 3, "changed");

    let second_report = success(INSPECT, &archive.inspect_request(&second_sha));
    assert_eq!(second_report["complete"], true);
    assert_eq!(second_report["sha256"], second_sha.as_str());
    assert_eq!(second_report["inputSize"], second.len());
    assert_eq!(second_report["declaredEntries"], 2);
    assert_eq!(second_report["expandedSize"], INI_B.len() + PNG_B.len());
    assert_eq!(second_report["entries"][0]["sha256"], digest(INI_B));
    assert_eq!(second_report["entries"][0]["descriptionHex"], hex(INI_B));
    assert_eq!(second_report["entries"][1]["sha256"], digest(PNG_B));
    let fresh_cover = archive.cover_request(&second_sha, PNG_ORDINAL, PNG_B);
    let cover = success(COVER, &fresh_cover);
    assert_eq!(
        cover,
        json!({
            "version": 1,
            "sha256": second_sha.as_str(),
            "ordinal": PNG_ORDINAL,
            "entrySha256": digest(PNG_B),
            "bytesHex": hex(PNG_B),
        })
    );
    assert_ne!(cover["bytesHex"], hex(PNG_A));
    // A stale archive digest with the new member digest, and the reverse, fail.
    rejected(
        COVER,
        &archive.cover_request(&first_sha, PNG_ORDINAL, PNG_B),
        3,
        "changed",
    );
    rejected(
        COVER,
        &archive.cover_request(&second_sha, PNG_ORDINAL, PNG_A),
        3,
        "changed",
    );

    // A third equal-length revision repeats the first cover bytes at the same
    // name and ordinal; they are readable only under the third digest.
    archive.replace(&third);
    assert_eq!(
        fs::metadata(&archive.path).unwrap().len(),
        first.len() as u64
    );
    rejected(INSPECT, &archive.inspect_request(&second_sha), 3, "changed");
    rejected(COVER, &fresh_cover, 3, "changed");
    rejected(INSPECT, &archive.inspect_request(&first_sha), 3, "changed");
    rejected(COVER, &stale_cover, 3, "changed");
    let third_report = success(INSPECT, &archive.inspect_request(&third_sha));
    assert_eq!(third_report["complete"], true);
    assert_eq!(third_report["sha256"], third_sha.as_str());
    assert_eq!(third_report["inputSize"], third.len());
    assert_eq!(third_report["declaredEntries"], 2);
    assert_eq!(third_report["entries"][0]["sha256"], digest(INI_C));
    assert_eq!(third_report["entries"][0]["descriptionHex"], hex(INI_C));
    assert_eq!(third_report["entries"][1]["sha256"], digest(PNG_A));
    let third_cover = archive.cover_request(&third_sha, PNG_ORDINAL, PNG_A);
    assert_eq!(
        success(COVER, &third_cover),
        json!({
            "version": 1,
            "sha256": third_sha.as_str(),
            "ordinal": PNG_ORDINAL,
            "entrySha256": digest(PNG_A),
            "bytesHex": hex(PNG_A),
        })
    );
}
