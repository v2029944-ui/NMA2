//! File lineage matching for NMA2. Called only for uploads on the same mod page.
//! 0 = different, 1 = same name, 2 = newer rename, 3 = older rename.
mod requirement;
pub use requirement::meets_version;

use std::cmp::Ordering;
use std::ffi::{CStr, c_char};
use unicode_normalization::UnicodeNormalization;

fn stem(raw: &str) -> String {
    let lower = raw.trim().to_lowercase().nfc().collect::<String>();
    for ext in [".zip", ".7z", ".rar", ".exe", ".omod", ".nx"] {
        if let Some(name) = lower.strip_suffix(ext) {
            return name.to_owned();
        }
    }
    lower
}

// Keep unmarked numbers and variant names (e.g. Part 2, 4K, x64, RU).
fn strict(raw: &str, version: &str) -> String {
    let mut s = stem(raw);
    let version = version.trim().to_lowercase();
    let Some((last_digit, _)) = version
        .char_indices()
        .rev()
        .find(|(_, c)| c.is_ascii_digit())
    else {
        return s
            .replace('_', " ")
            .split_whitespace()
            .collect::<Vec<_>>()
            .join(" ");
    };
    let numeric_end = &version[..=last_digit];
    let mut tags = Vec::new();
    for suffix in [version.as_str(), numeric_end] {
        for tag in [
            suffix,
            suffix.strip_prefix(['v', 'a', 'b']).unwrap_or(suffix),
        ] {
            if tag.is_empty() || tag.chars().all(|ch| ch.is_ascii_digit()) {
                continue;
            }
            tags.push(tag.to_owned());
            tags.push(tag.replace('.', "_"));
        }
    }
    tags.sort_by_key(|s| std::cmp::Reverse(s.len()));
    tags.dedup();
    for tag in tags {
        let mut out = String::new();
        let mut last = 0;
        for (i, value) in s.match_indices(&tag) {
            let end = i + value.len();
            if s[..i]
                .chars()
                .next_back()
                .is_some_and(|c| c.is_alphanumeric())
                || s[end..].chars().next().is_some_and(|c| c.is_alphanumeric())
            {
                continue;
            }
            out.push_str(&s[last..i]);
            last = end;
        }
        if last > 0 {
            out.push_str(&s[last..]);
            s = out;
        }
    }
    s.replace('_', " ")
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}

fn version_tag(token: &str, allow_number: bool) -> bool {
    let prefix = token.starts_with('v');
    let value = token
        .strip_prefix('v')
        .unwrap_or(token)
        .trim_end_matches('.');
    let value = value
        .strip_suffix(|c: char| c.is_ascii_alphabetic())
        .unwrap_or(value);
    (prefix || allow_number || value.contains('.'))
        && value
            .split('.')
            .all(|p| !p.is_empty() && p.chars().all(|c| c.is_ascii_digit()))
}

fn loose(name: &str) -> String {
    let parts: Vec<_> = name
        .split(|c: char| !c.is_alphanumeric() && c != '.')
        .filter(|t| !t.is_empty())
        .collect();
    let mut result = Vec::new();
    let mut i = 0;
    while i < parts.len() {
        if parts[i] == "for" {
            let next = i + 1 + usize::from(parts.get(i + 1) == Some(&"game"));
            if parts.get(next).is_some_and(|tok| version_tag(tok, true)) {
                i = next + 1;
                continue;
            }
        }
        let token = parts[i];
        if !version_tag(token, false) && token != "v" && token != "for" {
            result.push(token);
        }
        i += 1;
    }
    result.join(" ")
}

// Compare arbitrarily long numeric components without converting to a machine integer.
fn numbers(version: &str) -> Option<Vec<(usize, &str)>> {
    let mut parts = version
        .split(|c: char| !c.is_ascii_digit())
        .filter(|p| !p.is_empty())
        .map(|p| {
            let v = p.trim_start_matches('0');
            (v.len(), v)
        })
        .collect::<Vec<_>>();
    if parts.is_empty() {
        return None;
    }
    while parts.last().is_some_and(|p| p.0 == 0) {
        parts.pop();
    }
    Some(parts)
}

fn compare(a: &str, av: &str, b: &str, bv: &str) -> u8 {
    let old = strict(a, av);
    let new = strict(b, bv);
    if old.is_empty() || new.is_empty() {
        return 0;
    }
    if old == new {
        return 1;
    }
    let (Some(va), Some(vb)) = (numbers(av), numbers(bv)) else {
        return 0;
    };
    let key = loose(&stem(a));
    if key.is_empty() || key != loose(&stem(b)) {
        return 0;
    }
    match vb.cmp(&va) {
        Ordering::Greater => 2,
        Ordering::Less => 3,
        Ordering::Equal => 0,
    }
}

/// Compare mod file names without transferring ownership of any memory.
///
/// # Safety
/// Each pointer must be null or a valid zero-terminated UTF-8 buffer, held
/// by the caller until this synchronous call returns. No pointer is retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nma2_match_update_v1(
    a: *const c_char,
    av: *const c_char,
    b: *const c_char,
    bv: *const c_char,
) -> u8 {
    std::panic::catch_unwind(|| {
        let [a, av, b, bv] = [a, av, b, bv].map(|p| {
            if p.is_null() {
                return "";
            }
            // SAFETY: the .NET interop stub owns the null-terminated strings.
            unsafe { CStr::from_ptr(p) }.to_str().unwrap_or_default()
        });
        if a.len() > 8192 || b.len() > 8192 || av.len() > 512 || bv.len() > 512 {
            return 0;
        }
        compare(a, av, b, bv)
    })
    .unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn formats() {
        assert_eq!(strict("SkyUI_5_2_SE", "5.2SE"), "skyui se");
        assert_eq!(
            strict("9.0 A Quality World Map - Paper", "9.0P"),
            "a quality world map - paper"
        );
        assert_eq!(strict("Cool_Mod_1_2alpha.7z", "1.2alpha"), "cool mod");
        assert_eq!(compare("モッド_1.0.7z", "1.0", "モッド 1.1.zip", "1.1"), 1);
    }
    #[test]
    fn renames_require_a_different_numeric_version() {
        assert_eq!(
            compare("Свет — Ночь.zip", "1.9", "Свет Ночь V2.7z", "1.10"),
            2
        );
        assert_eq!(
            compare("Night for game 2.30", "1.1", "Night for 2.50", "1.9"),
            2
        );
        assert_eq!(compare("Textures - 2.3", "2.3", "Textures", "2.3"), 0);
        assert_eq!(compare("Night V1", "2.0", "Night V2", "2"), 0);
        assert_eq!(compare("Night V2", "2.0", "Night", "1.0"), 3);
        assert_eq!(compare("Light v3", "alpha", "Light", "beta"), 0);
    }
    #[test]
    fn distinct_variants() {
        for (a, b) in [
            ("Sky Part 1", "Sky Part 2"),
            ("Sky 2K", "Sky 4K"),
            ("Sky RU", "Sky FR"),
            ("Sky x64", "Sky x86"),
            ("foo", "bar"),
            ("", ""),
            ("Sky Lite", "Sky Full"),
        ] {
            assert_eq!(compare(a, "1", b, "2"), 0);
        }
    }
    #[test]
    fn unicode_normalization_and_no_overflow() {
        assert_eq!(compare("Е\u{308}ж", "1.0", "ЁЖ", "2.1"), 1);
        assert_eq!(
            compare(
                "Night",
                "2",
                "Night v3",
                "10000000000000000000000000000000000000"
            ),
            2
        );
    }
}
