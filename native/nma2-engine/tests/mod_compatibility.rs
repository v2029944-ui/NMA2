//! End-to-end compatibility of normal mod filenames and the release worker.
use std::ffi::CString;
use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};

use nma2_match::nma2_match_update_v1;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipWriter};

fn match_upload(a: &str, av: &str, b: &str, bv: &str) -> u8 {
    let [a, av, b, bv] = [a, av, b, bv].map(|s| CString::new(s).unwrap());
    // SAFETY: all four UTF-8 buffers stay live for this synchronous call.
    unsafe { nma2_match_update_v1(a.as_ptr(), av.as_ptr(), b.as_ptr(), bv.as_ptr()) }
}

#[test]
fn localized_names_retain_variant_and_upgrade_direction() {
    for title in ["Été", "Ночной город", "日本語", "Łódź", "Işık", "Vento"] {
        for (a, b) in [
            ("RU", "EN"),
            ("2K", "4K"),
            ("Part 1", "Part 2"),
            ("Lite", "Full"),
            ("x64", "x86"),
        ] {
            let before = format!("{title}_{a}_v1.9.zip");
            let after = format!("{title} {a} v1.10.7z");
            let alternate = format!("{title} {b} v1.10.7z");
            let renamed = format!("{title} — {a} v1.10.7z");
            assert_eq!(match_upload(&before, "v1.9", &after, "v1.10"), 1);
            assert_eq!(match_upload(&before, "v1.9", &alternate, "v1.10"), 0);
            assert_eq!(match_upload(&before, "v1.9", &renamed, "v1.10"), 2);
            assert_eq!(match_upload(&renamed, "v1.10", &before, "v1.9"), 3);
        }
    }
}

struct Fixture(PathBuf);

impl Drop for Fixture {
    fn drop(&mut self) {
        fs::remove_file(&self.0).unwrap();
    }
}

fn package(name: &str, alternate: bool) -> Fixture {
    let path = std::env::temp_dir().join(format!("nma2-{}-{name}.zip", std::process::id()));
    let file = File::create_new(&path).unwrap();
    let archive = Fixture(path);
    let mut zip = ZipWriter::new(file);
    let method = if alternate {
        CompressionMethod::Deflated
    } else {
        CompressionMethod::Stored
    };
    let options = SimpleFileOptions::default().compression_method(method);
    for i in 0..96 {
        let entry = if alternate {
            format!("mods\\Е\u{308}ж\\e\u{301}te\u{301} {i}.INI")
        } else {
            format!("Mods/Ёж/Été {i}.ini")
        };
        zip.start_file(entry, options).unwrap();
        let edition = if alternate && i % 3 == 0 { 2 } else { 1 };
        write!(zip, "version={edition}\nitem={i}").unwrap();
    }
    zip.finish().unwrap();
    archive
}

fn fingerprint(path: &Path) -> String {
    use std::fmt::Write as _;

    let mut hex = String::with_capacity(64);
    for byte in Sha256::digest(fs::read(path).unwrap()) {
        write!(&mut hex, "{byte:02x}").unwrap();
    }
    hex
}

#[test]
fn worker_uses_canonical_paths_and_preserves_package_order() {
    let first = package("Лето", false);
    let second = package("Утро", true);
    let seven = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("../../tests/NexusMods.UI.Tests/Resources/data_7zip_lzma2.7z");
    let paths = [&first.0, &seven, &second.0];
    let fingerprints = paths.map(|p| fingerprint(p));
    let mut child = Command::new(env!("CARGO_BIN_EXE_nma2-engine"))
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    serde_json::to_writer(
        child.stdin.take().unwrap(),
        &json!({ "version": 1, "paths": paths }),
    )
    .unwrap();
    let result = child.wait_with_output().unwrap();
    assert!(result.status.success());
    assert_eq!(
        String::from_utf8(result.stderr)
            .unwrap()
            .lines()
            .collect::<Vec<_>>(),
        ["progress 0", "progress 1", "progress 2", "progress 3"]
    );
    let report: Value = serde_json::from_slice(&result.stdout).unwrap();
    assert_eq!(report["version"], 1);
    assert_eq!(
        report["totals"],
        json!({"errors": 0, "conflicts": 32, "dependencies": 0, "duplicates": 64})
    );
    let findings = report["findings"].as_array().unwrap();
    assert_eq!(findings.len(), 96);
    for item in findings {
        assert_eq!(item["sources"], json!([0, 2]));
    }
    let packages = report["packages"].as_array().unwrap();
    assert_eq!(packages.len(), 3);
    for (i, files) in [96, 3, 96].into_iter().enumerate() {
        assert_eq!(packages[i]["files"], files);
        assert_eq!(packages[i]["fingerprint"], fingerprints[i]);
        assert_eq!(fingerprint(paths[i]), fingerprints[i]);
    }
}
