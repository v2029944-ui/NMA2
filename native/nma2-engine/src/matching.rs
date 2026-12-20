#![forbid(unsafe_code)]

use std::cmp::Ordering;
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
pub(super) fn strict(raw: &str, version: &str) -> String {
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

pub(super) fn compare(a: &str, av: &str, b: &str, bv: &str) -> u8 {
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
