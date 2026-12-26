use std::io::{self, Read, Seek, SeekFrom};

const BLOCK: usize = 8 * 1024;

struct Page {
    start: u64,
    bytes: Box<[u8]>,
}

impl Page {
    fn empty() -> Self {
        Self {
            start: u64::MAX,
            bytes: vec![0; BLOCK].into_boxed_slice(),
        }
    }
}

// ZIP checks alternate between the central directory and each local header.
// A single BufReader discards its buffer on every absolute seek. Keep the
// last two aligned blocks for one parser pass, never for the identity checks.
pub(super) struct ZipInput<R> {
    source: R,
    length: u64,
    position: u64,
    pages: [Page; 2],
    recent: usize,
}

impl<R> ZipInput<R> {
    pub(super) fn new(source: R, length: u64) -> Self {
        Self {
            source,
            length,
            position: 0,
            pages: [Page::empty(), Page::empty()],
            recent: 0,
        }
    }
}

impl<R> Seek for ZipInput<R> {
    fn seek(&mut self, offset: SeekFrom) -> io::Result<u64> {
        let next = match offset {
            SeekFrom::Start(value) => Some(value),
            SeekFrom::Current(delta) => self.position.checked_add_signed(delta),
            SeekFrom::End(delta) => self.length.checked_add_signed(delta),
        };
        self.position = next.ok_or(io::ErrorKind::InvalidInput)?;
        Ok(self.position)
    }
}

impl<R: Read + Seek> Read for ZipInput<R> {
    fn read(&mut self, out: &mut [u8]) -> io::Result<usize> {
        if out.is_empty() || self.position >= self.length {
            return Ok(0);
        }

        let offset = (self.position % BLOCK as u64) as usize;
        let start = self.position - offset as u64;
        let slot = match self.pages.iter().position(|page| page.start == start) {
            Some(slot) => slot,
            None => {
                let slot = 1 - self.recent;
                let page = &mut self.pages[slot];
                let size = (self.length - start).min(BLOCK as u64) as usize;
                page.start = u64::MAX;
                self.source.seek(SeekFrom::Start(start))?;
                self.source.read_exact(&mut page.bytes[..size])?;
                page.start = start;
                slot
            }
        };

        self.recent = slot;
        let remaining = (self.length - self.position).min((BLOCK - offset) as u64) as usize;
        let count = remaining.min(out.len());
        out[..count].copy_from_slice(&self.pages[slot].bytes[offset..offset + count]);
        self.position += count as u64;
        Ok(count)
    }
}
