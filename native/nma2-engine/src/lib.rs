//! File lineage matching for NMA2. Called only for uploads on the same mod page.
//! 0 = different, 1 = same name, 2 = newer rename, 3 = older rename.
mod matching;
mod requirement;
mod version;

use matching::compare;
#[cfg(test)]
use matching::strict;
pub use requirement::nma2_requirement_v1;
use std::ffi::c_char;
pub use version::meets_version;

/// # Safety
/// `p` must point to a single immutable, live NUL-terminated allocation for
/// the entire borrow. Read one byte at a time so short strings need no padding.
unsafe fn input<'a>(p: *const c_char, max: usize) -> Option<&'a str> {
    if p.is_null() {
        return None;
    }
    for n in 0..=max {
        // SAFETY: no terminator was found in the preceding bytes. The caller
        // guarantees readable bytes up to and including the first NUL.
        if unsafe { *p.add(n) } == 0 {
            // SAFETY: exactly these bytes were read above. The caller keeps
            // the buffer alive and immutable for the duration of this call.
            let bytes = unsafe { std::slice::from_raw_parts(p.cast::<u8>(), n) };
            return std::str::from_utf8(bytes).ok();
        }
    }
    None
}

/// Compare mod file names without transferring ownership of any memory.
///
/// # Safety
/// Each pointer must be null or a valid zero-terminated UTF-8 buffer, held
/// by the caller until this synchronous call returns. No pointer is retained.
/// Null version pointers mean "unspecified". Malformed UTF-8 and oversized
/// inputs are rejected as no match.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nma2_match_update_v1(
    a: *const c_char,
    av: *const c_char,
    b: *const c_char,
    bv: *const c_char,
) -> u8 {
    std::panic::catch_unwind(|| {
        let [Some(a), Some(av), Some(b), Some(bv)] = [(a, 8192), (av, 512), (b, 8192), (bv, 512)]
            .map(|(p, max)| {
                if p.is_null() {
                    return Some("");
                }
                // SAFETY: the .NET interop stub owns the strings until return.
                unsafe { input(p, max) }
            })
        else {
            return 0;
        };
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
