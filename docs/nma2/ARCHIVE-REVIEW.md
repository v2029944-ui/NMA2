# Archive handling in NMA2

## Which component sees the input?

| Component | Reads | Writes | Decision point |
| --- | --- | --- | --- |
| SignatureChecker and FileType definitions | Magic bytes | None | Identifies candidate formats. Recognition gives no permission to extract. |
| ArchiveReview → ReviewWorker → nma2-engine | ZIP (zip crate, stored and deflate) and 7z (sevenz-rust2) | JSON on stdout and numeric progress on stderr | Rust checks portable names, conflicting types, duplicates, links, resource ceilings and stream integrity. Directory records must be empty. ZIP records may not overlap. |
| ManagedZipExtractor | ZIP with SharpZipLib, including Unicode extra paths | Files in the extraction destination | ArchiveEntryPolicy checks all decoded names and declared sizes before extraction. The writer creates new files and checks expanded length and CRC. |
| SevenZipExtractor | ZIP, 7z and RAR through the shipped 7-Zip or system binary | Extracts under a destination and fixes trailing characters | The wrapper checks the technical listing and uses the same destination policy before 7-Zip extracts. RAR is outside the Rust preview. |
| Library, collection and FOMOD installers | Extracted content, profile rules and choices | Installation plan | Installation rules choose game destinations. The synchronization layer stages and backs up files before publication. |
| NX store and library backup | NMA2 data and referenced archives | Restoration to a fresh destination | Separate backup manifest and file checks. A mod preview cannot certify a database or application update. |

Use a new or empty folder for extraction. An explicit policy rejection or cancellation stops the reader chain. An unsupported compression method can still use a compatible reader. The two readers check the decoded paths they actually see. A file cannot double as a directory, even if a name uses different case, normalization or trailing spaces. The library keeps its temporary destination separate from the game. Listing checks cannot constrain all writes of an independent binary. They do not implement an operating-system sandbox.

Do not treat a timeout, protocol mismatch, partial read, unsupported method or crashed worker as clearance. A new selection must be scanned again. The review path acquires handles and compares SHA-256 again before import. It does not apply to unrelated third-party extraction tools.

## Synthetic corpus

Use Python 3.10+ with a release worker. Both CI platforms run the short mode on the packaged executable. The manual workflow input `archive_stress` adds a longer run. Each generated ZIP uses fixed dates and a deterministic seed. The script checks result codes, finding class, counts, source index, progress, preservation of the only input file and a separate SHA-256 for accepted cases. No game, credentials or user archives are needed.

```powershell
python -B -X utf8 scripts/test_archive_corpus.py artifacts/ci/nma2-engine.exe --results artifacts/quality/corpus
python -B -X utf8 scripts/test_archive_corpus.py artifacts/ci/nma2-engine.exe --results artifacts/quality/corpus-extended --extended
```

On Linux use python3 and artifacts/linux/publish/nma2-engine. Short mode runs 34 cases in up to 120 seconds. Extended mode runs 4,106 in up to 900 seconds. A single process gets 10 seconds and 512 MiB (Windows job memory or Linux address space). Both platforms also limit worker CPU time to five seconds. Failed cases retain only the individual synthetic archive named by SHA-256 and identify its seed and case on stderr. Reduce a new failure before committing it as a regression. A deterministic generator exercises a bounded set of classes. It does not estimate coverage of every possible parser input.

| Input | Required result |
| --- | --- |
| Ordinary multilingual files | One file, SHA-256 matches, no findings |
| Empty or incomplete ZIP | empty or invalidZip respectively |
| File sharing a name with a directory in either order, or a parent file | fileAsDirectory error |
| Directory carrying payload | badData error |
| Repeated normalized Unicode name | repeatedName error |
| Unreadable mod manifest | uncheckedManifest dependency warning |
| Oversized directory metadata | limit error |
| Generated unsafe components | unsafePath error |
| Valid solid 7z, incomplete 7z and damage to data | Existing Rust tests verify decoding, incomplete-index rejection and checksum errors |

Production limits apply across a single request (1 MiB input JSON, 1–128 packages, 100,000 entries, 16 GiB input and 16 GiB expanded, 4 GiB per entry). ZIP directory data is capped at 32 MiB per archive. A 7z decoder gets 256 MiB. Manifest reading uses 512 KiB per entry and 8 MiB in aggregate. The UI allows a 32 MiB response and ten minutes. On Windows the application assigns the worker to a 1 GiB job before sending the request.

## Native calls and isolation

The caller owns each valid NUL-terminated UTF-8 buffer until the synchronous return. The ABI neither takes ownership nor retains pointers. The matching API accepts optional null versions, 8,192-byte names and 512-byte versions. A result of zero means no match. The requirement API accepts versions up to 512 bytes and returns zero for unknown, missing or malformed input. Both measure bytes before trimming. Never pass arbitrary pointers or unterminated strings. The read-only worker has no unsafe Rust. Pointer operations stay in the two C entry points.

A job object or rlimit bounds resource use only. Neither revokes directory permissions or network access. A restricted Windows token alone can retain read access to user files. An AppContainer with only explicit input and scratch access needs handle-based input and deployment tests. A Linux namespace and seccomp profile would require verified mount, runtime library and IPC access on each target. Test both choices as a standard user, with a deny-by-default network policy, an inaccessible synthetic database and a narrowly granted input. No production application sandbox is claimed here.

## Кратко по-русски

Проверка ZIP и 7z не распаковывает моды. Повреждение архива, превышение лимита, сбой или тайм-аут не дают разрешения на импорт. Если файл изменился, требуется повторная проверка. Для извлечения нужна новая или пустая папка. Явный отказ в проверке пути останавливает распаковку. Обе библиотеки проверяют имена и объявленные размеры до записи. Совпадение после нормализации не даёт разрешения заменить файл. RAR может распаковываться через 7-Zip, но не поддерживается экраном проверки. Тесты формируют архивы во временной папке и не требуют игры. Ограничения ресурсов не изолируют процесс от личных каталогов и сети.
