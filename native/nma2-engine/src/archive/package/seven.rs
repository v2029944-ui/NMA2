use super::super::{
    Fallible, integer, open_seven, seven_error, seven_index, seven_link, visit_seven,
};
use super::{ENCRYPTED, Entry, Inventory, MAX_ENCODED_NAME, MAX_RESPONSE, UNKNOWN};
use sevenz_rust2::{ArchiveEntry, EncoderMethod, EntryDecision, Error, SIGNATURE_HEADER_SIZE};
use std::collections::HashMap;
use std::fs::File;
use std::io::{self, BufReader, Read, Seek, SeekFrom};
use std::ptr;

// The library decodes an optional compressed index before returning the file
// table. Track its actual first byte instead of parsing its variable-length
// encoding ourselves. File data may not extend into either form of the index.
struct IndexInput<'a> {
    source: BufReader<&'a mut File>,
    position: u64,
    next: u64,
    first: u64,
}

impl Read for IndexInput<'_> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let n = self.source.read(buf)?;
        let end = self.position + n as u64;
        if n != 0 && (SIGNATURE_HEADER_SIZE..self.next).contains(&self.position) {
            self.first = self.first.min(self.position);
            if end > self.next {
                return Err(io::Error::other("overlapping 7z index"));
            }
        }
        self.position = end;
        Ok(n)
    }
}

impl Seek for IndexInput<'_> {
    fn seek(&mut self, from: SeekFrom) -> io::Result<u64> {
        self.position = self.source.seek(from)?;
        Ok(self.position)
    }
}

pub(super) fn inspect(file: &mut File, length: u64, scan: &mut Inventory) -> Fallible<()> {
    // The recovery mode in sevenz-rust2 can locate a header without a valid
    // start record. Recovered data is not a verified, complete inventory.
    let mut start = [0; SIGNATURE_HEADER_SIZE as usize];
    file.read_exact(&mut start).map_err(|_| "invalid7z")?;
    let offset = u64::from_le_bytes(integer(&start, 12)?);
    let size = u64::from_le_bytes(integer(&start, 20)?);
    let next = SIGNATURE_HEADER_SIZE
        .checked_add(offset)
        .ok_or("invalid7z")?;
    if next.checked_add(size) != Some(length) || start[8..].iter().all(|&v| v == 0) {
        return Err("invalid7z");
    }
    let mut input = IndexInput {
        source: BufReader::new(file),
        position: SIGNATURE_HEADER_SIZE,
        next,
        first: next,
    };
    let metadata = seven_index(&mut input).map_err(|error| match error {
        Error::PasswordRequired | Error::MaybeBadPassword(_) => "encrypted",
        Error::UnsupportedCompressionMethod(method)
            if method == EncoderMethod::AES256_SHA256.name() =>
        {
            "encrypted"
        }
        other => seven_error(other),
    })?;
    let packed_end = metadata
        .pack_sizes()
        .iter()
        .try_fold(SIGNATURE_HEADER_SIZE, |pos, &n| pos.checked_add(n));
    if metadata.pack_pos() != 0 || packed_end != Some(input.first) {
        return Err("invalid7z");
    }
    let mut reader = open_seven(input.source, metadata);
    let archive = reader.archive();
    scan.begin(archive.files.len())?;
    // The decoder enumerates solid blocks first, then unstreamed entries.
    // Match references to the exact source records, never by name or callback order.
    let mut indices = HashMap::with_capacity(archive.files.len());
    for (index, source) in archive.files.iter().enumerate() {
        if source.name.len() > (MAX_RESPONSE - scan.name_bytes).min(MAX_ENCODED_NAME) {
            return Err("limit");
        }
        let mut item = Entry::new(
            index,
            source.name.clone(),
            source.size,
            source.is_directory,
            seven_link(source),
        );
        if source.is_anti_item {
            item.kind = UNKNOWN;
        }
        if archive.is_file_encrypted(index) {
            item.flags |= ENCRYPTED;
        }
        scan.declare(item)?;
        if source.is_anti_item {
            return Err("unsupported");
        }
        let block = *archive
            .stream_map
            .file_block_index
            .get(index)
            .ok_or("badData")?;
        indices.insert(ptr::from_ref(source), (index, block));
    }
    scan.headers_complete()?;
    let target_block = match scan.selected {
        Some(index) => Some(archive.stream_map.file_block_index[index].ok_or("badData")?),
        None => None,
    };
    visit_seven(&mut reader, |source: &ArchiveEntry, stream| {
        let (index, block) = indices.remove(&ptr::from_ref(source)).ok_or("badData")?;
        if target_block.is_some() && target_block != block {
            return Ok(EntryDecision::SkipBlock);
        }
        // The library drains and verifies the remaining members of the same
        // solid block. Only the selected cover is retained in memory.
        if scan.selected.is_none_or(|target| target == index) {
            scan.visit(index, stream)?;
        }
        Ok(EntryDecision::Continue)
    })
}
