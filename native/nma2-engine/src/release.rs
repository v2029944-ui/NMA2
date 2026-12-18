use minisign_verify::{PublicKey, Signature};
use serde::Deserialize;
use std::io::{Read, Write};

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct SignedChecksums {
    version: u8,
    public_key: String,
    checksums: String,
    signature: String,
}

// The host supplies its pinned publisher key, never a key from the downloaded release.
// Verify the exact UTF-8 bytes, including the newline format of SHA256SUMS.
pub(super) fn verify(input: impl Read) -> Result<(), &'static str> {
    let data: SignedChecksums = super::read_request(input)?;
    if data.version != super::PROTOCOL || data.checksums.is_empty() {
        return Err("request");
    }
    let key = PublicKey::from_base64(&data.public_key).map_err(|_| "publisher")?;
    let signature = Signature::decode(&data.signature).map_err(|_| "signature")?;
    key.verify(data.checksums.as_bytes(), &signature, false)
        .map_err(|_| "invalidSignature")?;
    std::io::stdout()
        .write_all(b"verified\n")
        .map_err(|_| "output")
}
