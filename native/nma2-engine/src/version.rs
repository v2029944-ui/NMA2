#![forbid(unsafe_code)]

use semver::Version;

fn version(raw: &str) -> Option<Version> {
    let text = raw.trim().trim_start_matches(['v', 'V']);
    if text.is_empty() || text.len() > 512 {
        return None;
    }
    let numeric = text.split(['-', '+']).next()?;
    let suffix = &text[numeric.len()..];
    match numeric.bytes().filter(|b| *b == b'.').count() {
        0 => Version::parse(&format!("{numeric}.0.0{suffix}")).ok(),
        1 => Version::parse(&format!("{numeric}.0{suffix}")).ok(),
        _ => Version::parse(text).ok(),
    }
}

/// Compare a declared dependency, ignoring build metadata. An unknown version
/// never silently satisfies a minimum. Archive checks and the desktop UI share this rule.
pub fn meets_version(installed: &str, minimum: &str) -> Option<bool> {
    let required = version(minimum)?;
    Some(version(installed)?.cmp_precedence(&required).is_ge())
}
