use unicode_normalization::UnicodeNormalization;

const DEVICES: [&str; 7] = ["con", "prn", "aux", "nul", "conin$", "conout$", "clock$"];

fn windows_device(part: &str) -> bool {
    let base = part
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end()
        .to_lowercase();
    if DEVICES.contains(&base.as_str()) {
        return true;
    }
    base.strip_prefix("com")
        .or_else(|| base.strip_prefix("lpt"))
        .is_some_and(|end| {
            matches!(
                end,
                "0" | "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
            )
        })
}

/// A portable comparison key. Always reject a traversal, even if it looks
/// like it resolves inside the archive. Never make a destination filesystem path.
pub fn normalize(name: &str, directory: bool) -> Option<(String, String)> {
    let path = name.replace('\\', "/");
    let path = if directory {
        path.strip_suffix('/').unwrap_or(&path)
    } else {
        &path
    };
    if path.is_empty() || path.len() > 1024 || path.starts_with('/') {
        return None;
    }
    let mut parts = Vec::new();
    for segment in path.split('/') {
        match segment {
            "." => continue,
            "" | ".." => return None,
            _ => (),
        }
        if segment.ends_with([' ', '.'])
            || segment.encode_utf16().count() > 255
            || segment.chars().any(|c| {
                c.is_control()
                    || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
                    || r#"<>:"|?*"#.contains(c)
            })
            || windows_device(segment)
        {
            return None;
        }
        parts.push(segment);
    }
    if parts.is_empty() {
        return None;
    }
    let display: String = parts.join("/").nfc().collect();
    let key = display.to_lowercase().nfc().collect();
    Some((key, display))
}

pub fn clean(value: &str) -> String {
    value
        .chars()
        .filter(|c| !c.is_control() && !matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
        .take(260)
        .collect()
}
