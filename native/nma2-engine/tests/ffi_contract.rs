use nma2_match::nma2_match_update_v1;
use std::ptr;

#[test]
fn missing_versions_are_optional_but_malformed_utf8_is_not_a_version() {
    let name = c"Sky".as_ptr();
    let invalid = c"\xff".as_ptr();
    // SAFETY: all non-null pointers refer to static, terminated C strings.
    unsafe {
        assert_eq!(
            nma2_match_update_v1(name, ptr::null(), name, ptr::null()),
            1
        );
        assert_eq!(nma2_match_update_v1(name, invalid, name, ptr::null()), 0);
        assert_eq!(nma2_match_update_v1(name, ptr::null(), name, invalid), 0);
        assert_eq!(
            nma2_match_update_v1(invalid, ptr::null(), name, ptr::null()),
            0
        );
    }
}
