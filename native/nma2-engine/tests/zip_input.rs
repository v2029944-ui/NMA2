use std::io::{self, Cursor, Read, Seek, SeekFrom};

#[path = "../src/archive/package/zip/blocks.rs"]
mod blocks;

use blocks::ZipInput;

struct Source {
    input: Cursor<Vec<u8>>,
    reads: usize,
}

impl Read for Source {
    fn read(&mut self, bytes: &mut [u8]) -> io::Result<usize> {
        self.reads += 1;
        self.input.read(bytes)
    }
}

impl Seek for Source {
    fn seek(&mut self, target: SeekFrom) -> io::Result<u64> {
        self.input.seek(target)
    }
}

fn sequence(length: usize) -> Vec<u8> {
    (0..length)
        .map(|i| ((i * 37 + i / 257) % 251) as u8)
        .collect()
}

#[test]
fn alternating_central_and_local_records_do_not_reread_each_block() {
    let expected = sequence(1024 * 1024);
    let mut source = Source {
        input: Cursor::new(expected.clone()),
        reads: 0,
    };
    let mut input = ZipInput::new(&mut source, expected.len() as u64);
    for index in 0..1024 {
        for base in [0, 512 * 1024] {
            let start = base + index * 8;
            input.seek(SeekFrom::Start(start as u64)).unwrap();
            let mut observed = [0; 8];
            input.read_exact(&mut observed).unwrap();
            assert_eq!(observed, expected[start..start + 8]);
        }
    }
    assert_eq!(source.reads, 2);
}

#[test]
fn boundaries_eviction_and_all_seek_origins_match_a_plain_cursor() {
    let bytes = sequence(5 * 8192 + 37);
    let len = bytes.len() as u64;
    let mut expected = Cursor::new(&bytes);
    let mut input = ZipInput::new(Cursor::new(&bytes), len);
    for target in [
        SeekFrom::Start(8191),
        SeekFrom::End(-17),
        SeekFrom::Start(0),
        SeekFrom::Current(-16),
        SeekFrom::Start(32764),
        SeekFrom::Start(8191),
        SeekFrom::End(8),
        SeekFrom::End(0),
        SeekFrom::Start(16384),
    ] {
        assert_eq!(input.seek(target).unwrap(), expected.seek(target).unwrap());
        let mut left = Vec::new();
        let mut right = Vec::new();
        (&mut input).take(9151).read_to_end(&mut left).unwrap();
        (&mut expected).take(9151).read_to_end(&mut right).unwrap();
        assert_eq!(left, right);
        assert_eq!(input.stream_position().unwrap(), expected.position());
    }
    input.rewind().unwrap();
    let mut output = Vec::new();
    input.read_to_end(&mut output).unwrap();
    assert_eq!(output, bytes);
}

#[test]
fn rejected_seeks_keep_the_last_valid_position_and_empty_reads_do_not_fetch() {
    let mut source = Source {
        input: Cursor::new(vec![1]),
        reads: 0,
    };
    let mut input = ZipInput::new(&mut source, 1);
    assert_eq!(input.read(&mut []).unwrap(), 0);
    assert_eq!(
        input.seek(SeekFrom::End(-2)).unwrap_err().kind(),
        io::ErrorKind::InvalidInput
    );
    assert_eq!(input.stream_position().unwrap(), 0);
    assert_eq!(input.seek(SeekFrom::Start(u64::MAX)).unwrap(), u64::MAX);
    assert_eq!(
        input.seek(SeekFrom::Current(1)).unwrap_err().kind(),
        io::ErrorKind::InvalidInput
    );
    assert_eq!(input.stream_position().unwrap(), u64::MAX);
    assert_eq!(input.read(&mut [0; 3]).unwrap(), 0);
    assert_eq!(source.reads, 0);
}

#[test]
fn truncated_refill_cannot_return_a_previous_block_or_partial_data() {
    let bytes = sequence(16387);
    let mut input = ZipInput::new(Cursor::new(&bytes), 24000);
    let mut first = [0; 8];
    input.read_exact(&mut first).unwrap();
    input.seek(SeekFrom::Start(8192)).unwrap();
    input.read_exact(&mut [0; 8]).unwrap();
    input.seek(SeekFrom::Start(16384)).unwrap();
    for _ in 0..2 {
        let mut untouched = [42; 8];
        assert_eq!(
            input.read(&mut untouched).unwrap_err().kind(),
            io::ErrorKind::UnexpectedEof
        );
        assert_eq!(input.stream_position().unwrap(), 16384);
        assert_eq!(untouched, [42; 8]);
    }
    input.rewind().unwrap();
    let mut replay = [0; 8];
    input.read_exact(&mut replay).unwrap();
    assert_eq!(first, replay);
}
