use nma2_match::nma2_requirement_v1;
use std::ffi::CString;

#[test]
fn a_minimum_of_exactly_512_bytes_is_accepted() {
    let minimum = CString::new(format!("2{}", " ".repeat(511))).unwrap();
    // SAFETY: both NUL-terminated arguments outlive the call.
    unsafe {
        assert_eq!(nma2_requirement_v1(c"2".as_ptr(), minimum.as_ptr()), 2);
        assert_eq!(nma2_requirement_v1(c"1".as_ptr(), minimum.as_ptr()), 1);
    }
}

#[test]
fn abi_checks_byte_length_before_trimming_even_valid_versions() {
    let allowed = CString::new(format!("{}2", " ".repeat(511))).unwrap();
    let long = CString::new(format!("{}2", " ".repeat(512))).unwrap();
    // SAFETY: all arguments are live, NUL-terminated buffers for the whole call.
    unsafe {
        let one = c"1".as_ptr();
        assert_eq!(nma2_requirement_v1(allowed.as_ptr(), one), 2);
        assert_eq!(nma2_requirement_v1(long.as_ptr(), one), 0);
        assert_eq!(nma2_requirement_v1(one, long.as_ptr()), 0);
    }
}
