use super::*;
use crate::paths::normalize;
use std::fs::{self, File};
use std::sync::atomic::{AtomicUsize, Ordering};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipWriter};

static NEXT_ID: AtomicUsize = AtomicUsize::new(1);

struct Set(PathBuf);

impl Set {
    fn new() -> Set {
        let dir = std::env::temp_dir().join(format!(
            "nma2-{}-{}",
            std::process::id(),
            NEXT_ID.fetch_add(1, Ordering::Relaxed)
        ));
        fs::create_dir(&dir).unwrap();
        Set(dir)
    }

    fn zip(&self, name: &str, items: &[(&str, &str)]) -> PathBuf {
        let path = self.0.join(format!("{name}.zip"));
        let mut writer = ZipWriter::new(File::create(&path).unwrap());
        for (i, &(entry, text)) in items.iter().enumerate() {
            let method = if i % 2 == 0 {
                CompressionMethod::Stored
            } else {
                CompressionMethod::Deflated
            };
            writer
                .start_file(
                    entry,
                    SimpleFileOptions::default().compression_method(method),
                )
                .unwrap();
            writer.write_all(text.as_bytes()).unwrap();
        }
        writer.finish().unwrap();
        path
    }
}

impl Drop for Set {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn run_files(paths: Vec<PathBuf>) -> Report {
    analyze(
        &Request {
            version: PROTOCOL,
            paths,
        },
        |_| {},
    )
}

#[test]
fn compare_by_content_not_length() {
    let set = Set::new();
    let a = set.zip(
        "Первый",
        &[("Mods/A.ini", "a"), ("Mod/readme.txt", "same"), ("a", "x")],
    );
    let b = set.zip(
        "Второй",
        &[("mod/ReadMe.TXT", "same"), ("mods\\a.ini", "b")],
    );
    let r = run_files(vec![a, b]);
    assert_eq!(r.totals.errors, 0);
    assert_eq!(r.totals.conflicts, 1);
    assert_eq!(r.totals.duplicates, 1);
    assert_eq!(r.packages[0].files, 3);
    assert_eq!(r.packages[0].bytes, 6);
    assert_eq!(r.packages[1].fingerprint.len(), 64);
    assert_eq!(r.findings[0].sources, [0, 1]);
    assert_eq!(fs::read_dir(&set.0).unwrap().count(), 2);
}

#[test]
fn portable_keys() {
    for invalid in [
        "../a",
        "D:folder",
        "/tmp",
        "\\\\nas\\a",
        "a:b",
        "x/../y",
        "nul.txt",
        "AUX",
        "COM2.dll",
        "a/. ",
        "a..",
        "a/",
        "CON .txt",
        "a//b",
        "..\\file",
        "a\0b",
    ] {
        assert!(normalize(invalid, false).is_none(), "{invalid}");
    }
    assert_eq!(normalize("./Е\u{308}ж\\Файл", false).unwrap().0, "ёж/файл");
    assert_eq!(normalize("A/", true).unwrap().0, "a");
}

#[test]
fn ambiguous_paths_are_errors() {
    let set = Set::new();
    let a = set.zip(
        "a",
        &[
            ("data", "a"),
            ("dAtA", "b"),
            ("data/file", "c"),
            ("../escape", "text"),
            ("LPT1.txt", "x"),
        ],
    );
    let r = run_files(vec![a]);
    assert_eq!(r.totals.errors, 4);
    assert!(r.findings.iter().any(|f| f.code == "fileAsDirectory"));
    assert!(r.findings.iter().any(|f| f.code == "repeatedName"));
}

#[test]
fn ids_and_dependencies() {
    let set = Set::new();
    let a=set.zip("a",&[("mod/manifest.json",r#"{"Name":"A","UniqueID":"test.a","Version":"1.0","ContentPackFor":{"UniqueID":"test.b","MinimumVersion":"2.0"},"Dependencies":[{"UniqueID":"test.c"},{"UniqueID":"test.d","IsRequired":false}]}"#)]);
    let b = set.zip(
        "b",
        &[(
            "b/MANIFEST.JSON",
            r#"{"uniqueID":"Test.B","version":"1.9.1"}"#,
        )],
    );
    let c = set.zip("c", &[("c/manifest.json", r#"{"UniqueID":"test.A"}"#)]);
    let r = run_files(vec![a, b, c]);
    assert_eq!(r.totals.errors, 0);
    assert_eq!(r.totals.dependencies, 2);
    assert_eq!(r.totals.conflicts, 1);
    assert!(
        r.findings
            .iter()
            .any(|f| f.path == "test.c" && f.code == "missing")
    );
    assert!(
        r.findings
            .iter()
            .any(|f| f.path == "test.b" && f.code == "outdated" && f.detail == "2.0")
    );
    assert!(
        r.findings
            .iter()
            .any(|f| f.code == "sameId" && f.sources == [0, 2])
    );
}

#[test]
fn newer_version_and_utf8_bom() {
    let set = Set::new();
    let a=set.zip("a",&[("a/manifest.json","\u{feff}{\"UniqueID\":\"a\",\"Dependencies\":[{\"UniqueID\":\"b\",\"MinimumVersion\":\"2.9\"}]}")]);
    let b = set.zip(
        "b",
        &[("b/manifest.json", r#"{"UniqueID":"b","Version":"2.10.0"}"#)],
    );
    let r = run_files(vec![a, b]);
    assert_eq!(r.packages[0].mods.len(), 1);
    assert!(r.findings.is_empty());
}

#[test]
fn empty_and_broken_are_isolated() {
    let set = Set::new();
    let empty = set.zip("empty", &[]);
    let bad = set.0.join("bad.zip");
    fs::write(&bad, "invalid").unwrap();
    let good = set.zip("good", &[("good", "valid")]);
    let r = run_files(vec![empty, bad, good]);
    assert_eq!(r.totals.errors, 2);
    assert_eq!(r.packages[2].files, 1);
}

#[test]
fn checksum_detects_corruption() {
    let set = Set::new();
    let path = set.zip("bad", &[("name", "raw_text")]);
    let mut data = fs::read(&path).unwrap();
    let pos = data.windows(8).position(|s| s == b"raw_text").unwrap();
    data[pos] = b'x';
    fs::write(&path, data).unwrap();
    let r = run_files(vec![path]);
    assert_eq!(r.findings[0].code, "badData");
    assert!(r.packages[0].fingerprint.is_empty());
}

#[test]
fn identical_files_in_three_archives_do_not_hide_a_conflict() {
    let set = Set::new();
    let a = set.zip("a", &[("a.txt", "x")]);
    let b = set.zip("b", &[("a.txt", "x")]);
    let c = set.zip("c", &[("a.txt", "y")]);
    let r = run_files(vec![a, b, c]);
    assert_eq!(r.totals.conflicts, 1);
    assert_eq!(r.totals.duplicates, 0);
    assert_eq!(r.findings[0].sources, [0, 1, 2]);
}

#[test]
fn protocol_is_bounded_and_versioned() {
    let mut out = Vec::new();
    for input in [
        r#"{"version":1,"paths":[]}"#,
        r#"{"version":2,"paths":["x"]}"#,
        r#"{"version":1,"paths":["a"],"extra":2}"#,
        "no",
    ] {
        assert!(run(input.as_bytes(), &mut out).is_err());
    }
    assert_eq!(run(io::repeat(0), &mut out), Err("inputLimit"));
    assert!(out.is_empty());
}

#[test]
fn report_keeps_counts_and_bounds_details_per_kind() {
    let mut r = Report::new(1);
    for _ in 0..1200 {
        r.add(Issue::error("invalidZip", 0, ""));
    }
    assert_eq!(r.totals.errors, 1200);
    assert_eq!(r.findings.len(), 1000);
}

#[test]
fn no_absolute_paths_in_report() {
    let set = Set::new();
    let zip = set.zip("мод", &[("test.txt", "ok")]);
    let json = serde_json::json!({"version":1,"paths":[zip]}).to_string();
    let mut out = Vec::new();
    run(json.as_bytes(), &mut out).unwrap();
    let s = String::from_utf8(out).unwrap();
    assert!(!s.contains("мод"));
    assert!(!s.contains("nma2-"));
    assert!(s.contains("\"files\":1"));
}

#[test]
fn one_shared_dependency_lists_all_consumers() {
    let set = Set::new();
    let a = set.zip(
        "a",
        &[(
            "A/manifest.json",
            r#"{"UniqueID":"A","ContentPackFor":{"UniqueID":"Core","MinimumVersion":"2"}}"#,
        )],
    );
    let b = set.zip("b",&[("B/manifest.json",r#"{"UniqueID":"B","Dependencies":[{"UniqueID":"core","MinimumVersion":"2"},{"UniqueID":"core","MinimumVersion":"3"}]}"#)]);
    let r = run_files(vec![a, b]);
    assert_eq!(r.totals.dependencies, 2);
    assert_eq!(r.findings[0].sources, [0, 1]);
    assert_eq!(r.findings[0].detail, "2");
    assert_eq!(r.findings[1].sources, [1]);
    assert_eq!(r.findings[1].detail, "3");
}

#[test]
fn unknown_version_and_unreadable_manifest_are_reported() {
    let set = Set::new();
    let a = set.zip(
        "a",
        &[(
            "A/manifest.json",
            r#"{"UniqueID":"A","ContentPackFor":{"UniqueID":"Core","MinimumVersion":"2"}}"#,
        )],
    );
    let b = set.zip(
        "b",
        &[(
            "B/manifest.json",
            r#"{"UniqueID":"core","Version":"nightly"}"#,
        )],
    );
    let c = set.zip("c", &[("C/manifest.json", r#"{"UniqueID":"C""#)]);
    let d = set.zip("d", &[("D/manifest.json", r#"{"not":"SMAPI"}"#)]);
    let r = run_files(vec![a, b, c, d]);
    assert_eq!(r.totals.dependencies, 2);
    assert!(
        r.findings
            .iter()
            .any(|f| f.code == "unknownVersion" && f.sources == [0, 1])
    );
    assert!(
        r.findings
            .iter()
            .any(|f| f.code == "uncheckedManifest" && f.sources == [2])
    );
}

#[test]
fn displayed_paths_do_not_hide_their_file_extension() {
    assert_eq!(normalize("module/\u{202e}abc.txt", false), None);
}

#[test]
fn reads_seven_zip_solid_without_extracting() {
    let set = Set::new();
    let fixture = include_bytes!("../../../tests/NexusMods.UI.Tests/Resources/data_7zip_lzma2.7z");
    let a = set.0.join("Архив 1.7z");
    let b = set.0.join("Архив 2.7Z");
    fs::write(&a, fixture).unwrap();
    fs::write(&b, fixture).unwrap();
    let r = run_files(vec![a, b]);
    assert_eq!(r.totals.errors, 0);
    assert!(r.packages[0].files > 0);
    assert_eq!(r.packages[0].fingerprint.len(), 64);
    assert_eq!(r.totals.duplicates, r.packages[0].files);
    assert_eq!(fs::read_dir(&set.0).unwrap().count(), 2);
}

#[test]
fn incomplete_seven_zip_is_not_indexed() {
    let set = Set::new();
    let bad = set.0.join("Мод.7z");
    let fixture = include_bytes!("../../../tests/NexusMods.UI.Tests/Resources/data_7zip_lzma2.7z");
    fs::write(&bad, &fixture[..fixture.len() - 8]).unwrap();
    let r = run_files(vec![bad, set.zip("OK", &[("file.txt", "data")])]);
    assert_eq!(r.totals.errors, 1);
    assert_eq!(r.packages[0].files, 0);
    assert_eq!(r.packages[1].files, 1);
    assert!(r.packages[0].fingerprint.is_empty());
}
