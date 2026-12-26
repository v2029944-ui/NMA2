mod blocks;

use self::blocks::ZipInput;
use super::super::{Fallible, ZipDirectory, check_directory, hex, is_special};
use super::{AMBIGUOUS, CORRUPTED, ENCRYPTED, Entry, Inventory};
use ::zip::ZipArchive;
use ::zip::read::ZipFileEntry;
use ::zip::result::ZipError;
use ::zip::unstable::format::blocks::{ZipCentralEntryBlock, ZipLocalEntryBlock};
use ::zip::unstable::format::data_descriptor::ZipDataDescriptor;
use ::zip::unstable::format::flags::ZipFlags;
use ::zip::unstable::read::ZipIterable;
use std::fs::File;
use std::io::{Read, Seek, SeekFrom};

fn zip_error(error: ZipError) -> &'static str {
    match error {
        ZipError::UnsupportedArchive(_) => "unsupported",
        _ => "invalidZip",
    }
}

fn raw_name(reader: &mut impl Read, length: u16) -> Fallible<Vec<u8>> {
    let mut bytes = vec![0; usize::from(length)];
    reader.read_exact(&mut bytes).map_err(|_| "invalidZip")?;
    Ok(bytes)
}

// zip-rs may apply a Unicode Path extra field to *both* headers before
// consistency checks. Keep the original name, and reject any reinterpretation.
fn source_name(
    reader: &mut (impl Read + Seek),
    entry: &ZipFileEntry<'_>,
    next: &mut u64,
    end: u64,
) -> Fallible<(String, bool)> {
    if *next != entry.central_header_start() || entry.header_start() >= end {
        return Err("invalidZip");
    }
    reader.seek(SeekFrom::Start(*next)).map_err(|_| "read")?;
    let header = ZipCentralEntryBlock::parse(reader).map_err(zip_error)?;
    *next = next
        .checked_add(
            46 + u64::from(header.file_name_length)
                + u64::from(header.extra_field_length)
                + u64::from(header.file_comment_length),
        )
        .filter(|p| *p <= end)
        .ok_or("invalidZip")?;
    let raw = raw_name(reader, header.file_name_length)?;
    reader
        .seek(SeekFrom::Start(entry.header_start()))
        .map_err(|_| "read")?;
    let local = ZipLocalEntryBlock::parse(reader).map_err(zip_error)?;
    if local.flags != header.flags || raw_name(reader, local.file_name_length)? != raw {
        return Err("invalidZip");
    }
    // CP437 and the system code page can produce different Windows names.
    // Keep non-UTF8 byte strings reversible for diagnosis, never as targets.
    let ambiguous = raw != entry.name_raw()
        || (!raw.is_ascii() && header.flags & ZipFlags::LanguageEncoding as u16 == 0);
    Ok(match String::from_utf8(raw) {
        Ok(name) => (name, ambiguous),
        Err(e) => (format!("hex:{}", hex(e.as_bytes())), true),
    })
}

fn declare(file: &mut File, size: u64, dir: &ZipDirectory, scan: &mut Inventory) -> Fallible<()> {
    scan.begin(dir.count)?;
    let mut next = dir.end.checked_sub(dir.bytes).ok_or("invalidZip")?;
    let mut archive =
        ZipIterable::try_new(ZipInput::new(file, size), Default::default()).map_err(zip_error)?;
    if archive.len() != dir.count {
        return Err("invalidZip");
    }
    let files = archive.files().map_err(zip_error)?;
    for index in 0..dir.count {
        let entry = files.next().ok_or("invalidZip")?.map_err(zip_error)?;
        if entry.compressed_size() > dir.end {
            return Err("invalidZip");
        }
        let (name, ambiguous) = source_name(files.reader_mut(), &entry, &mut next, dir.end)?;
        let attrs = entry.external_attributes();
        let link = entry.is_symlink()
            || entry.unix_mode().is_some_and(is_special)
            || attrs & 0x400 != 0
            || (attrs >> 16) & 0o170000 == 0o120000;
        let mut item = Entry::new(index, name, entry.size(), entry.is_dir(), link);
        item.packed_size = Some(entry.compressed_size());
        if ambiguous {
            item.flags |= AMBIGUOUS;
        }
        if entry.encrypted() || entry.flags().matching(ZipFlags::StrongEncryption) {
            item.flags |= ENCRYPTED;
        }
        let mode = entry.unix_mode().unwrap_or(0) & 0o170000;
        if (!entry.is_dir() && (attrs & 0x10 != 0 || mode == 0o040000))
            || (entry.is_dir() && mode == 0o100000)
        {
            item.flags |= CORRUPTED;
        }
        scan.declare(item)?;
    }
    if next != dir.end {
        return Err("invalidZip");
    }
    scan.headers_complete()
}

// For a streamed ZIP the local sizes can be placeholders. Require the actual
// trailing descriptor to agree with the directory as well.
fn check_descriptor(archive: &mut ZipArchive<ZipInput<&mut File>>, index: usize) -> Fallible<()> {
    let entry = archive
        .by_index_with_data_descriptor(index)
        .map_err(zip_error)?;
    let actual = match entry.data_descriptor() {
        Some(ZipDataDescriptor::ZipDataDescriptorBlock(d)) => (
            d.crc32,
            u64::from(d.compressed_size),
            u64::from(d.uncompressed_size),
        ),
        Some(ZipDataDescriptor::Zip64DataDescriptorBlock(d)) => {
            (d.crc32, d.compressed_size, d.uncompressed_size)
        }
        None if !entry.flags().is_using_data_descriptor() => return Ok(()),
        None => return Err("invalidZip"),
    };
    if actual != (entry.crc32(), entry.compressed_size(), entry.size()) {
        return Err("invalidZip");
    }
    Ok(())
}

pub(super) fn inspect(file: &mut File, size: u64, scan: &mut Inventory) -> Fallible<()> {
    let dir = check_directory(file, size)?;
    if dir.end > size {
        return Err("invalidZip");
    }
    // The normal name index collapses duplicates. Visit all raw records first,
    // then require zip-rs to check overlaps, gaps and both headers before decoding.
    declare(file, size, &dir, scan)?;
    file.rewind().map_err(|_| "read")?;
    let mut archive = ZipArchive::new(ZipInput::new(file, size)).map_err(zip_error)?;
    if archive.len() != dir.count || archive.central_directory_start() != dir.end - dir.bytes {
        return Err("invalidZip");
    }
    archive.validate_header_consistency().map_err(zip_error)?;
    for index in 0..dir.count {
        check_descriptor(&mut archive, index)?;
        if scan.selected.is_some_and(|target| index != target) {
            continue;
        }
        let mut file = archive.by_index(index).map_err(zip_error)?;
        let row = &scan.entries[index];
        if file.name_raw() != row.name.as_bytes()
            || file.size() != row.size
            || Some(file.compressed_size()) != row.packed_size
        {
            return Err("invalidZip");
        }
        scan.visit(index, &mut file)?;
    }
    Ok(())
}
