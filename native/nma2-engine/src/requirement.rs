use crate::meets_version;
use std::ffi::c_char;

/// 0 = unknown, 1 = older than required, 2 = satisfies the minimum.
///
/// # Safety
/// Both arguments must be null or valid NUL-terminated strings for the
/// duration of the call. The caller retains ownership. Nothing is retained.
/// Invalid UTF-8 or inputs over 512 bytes yield "unknown" before normalization.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nma2_requirement_v1(
    installed: *const c_char,
    minimum: *const c_char,
) -> u8 {
    if installed.is_null() || minimum.is_null() {
        return 0;
    }
    std::panic::catch_unwind(|| {
        // SAFETY: the interop marshaler keeps both C strings alive until return.
        let (Some(installed), Some(minimum)) =
            (unsafe { (crate::input(installed, 512), crate::input(minimum, 512)) })
        else {
            return 0;
        };
        match meets_version(installed, minimum) {
            None => 0,
            Some(false) => 1,
            Some(true) => 2,
        }
    })
    .unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn release_order_and_abbreviated_versions() {
        assert_eq!(meets_version("v2.10", "2.9"), Some(true));
        assert_eq!(meets_version("2.1-beta", "2.1"), Some(false));
        assert_eq!(meets_version("1.2.0+local", "1.2+server"), Some(true));
        assert_eq!(meets_version("2.0.0", "  V2 "), Some(true));
    }

    #[test]
    fn unknown_versions_are_not_reported_as_old_or_satisfied() {
        for version in ["nightly", "", "2..4", "2.3.4.5", "1.x", &"9".repeat(513)] {
            assert_eq!(meets_version(version, "1"), None);
            assert_eq!(meets_version("2", version), None);
        }
    }

    #[test]
    fn native_status_codes() {
        // SAFETY: each pointer is null or backed by a static C string.
        unsafe {
            assert_eq!(nma2_requirement_v1(std::ptr::null(), c"2".as_ptr()), 0);
            assert_eq!(nma2_requirement_v1(c"2".as_ptr(), c"\xff".as_ptr()), 0);
            assert_eq!(nma2_requirement_v1(c"1.9".as_ptr(), c"2".as_ptr()), 1);
            assert_eq!(nma2_requirement_v1(c"2".as_ptr(), c"2".as_ptr()), 2);
        }
    }
}
