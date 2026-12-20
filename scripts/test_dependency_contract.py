"""Synthetic NuGet restore fixtures only. No network or machine package cache."""
import base64
import hashlib
import json
import sys
import tempfile
import traceback
import unittest
import zipfile
from pathlib import Path

import dependency_contract as contract


class DependencyContractTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.cache = Path(work.name)
        self.folder = self.cache / "example/1.0.0"
        self.archive = self.folder / "example.1.0.0.nupkg"
        self.dll = self.folder / "lib/Example.dll"
        self.dll.parent.mkdir(parents=True)
        self.metadata = self.folder / ".nupkg.metadata"
        content_hash = base64.b64encode(hashlib.sha512(b"package content").digest()).decode()
        self.metadata.write_text(json.dumps({"contentHash": content_hash, "source": contract.FEED}), encoding="utf-8")
        self.pin = dict(package="Example/1.0.0", archiveHash=self.install(b"first"), contentHash=content_hash,
                        repository=None, license="MIT", revision=None)
        self.entry = dict(path="example/1.0.0", sha512=content_hash,
                          files=["example.nuspec", "lib/Example.dll", ".nupkg.metadata", self.archive.name + ".sha512"])

    def install(self, data):
        spec = b"<package><metadata><id>Example</id><version>1.0.0</version><license>MIT</license></metadata></package>"
        with zipfile.ZipFile(self.archive, "w") as archive:
            archive.writestr("Example.nuspec", spec)
            archive.writestr("lib/Example.dll", data)
        (self.folder / "example.nuspec").write_bytes(spec)
        self.dll.write_bytes(data)
        raw = base64.b64encode(hashlib.sha512(self.archive.read_bytes()).digest()).decode()
        (self.folder / (self.archive.name + ".sha512")).write_text(raw, encoding="utf-8")
        return raw

    def test_separate_content_and_archive_hashes(self):
        self.assertNotEqual(self.pin["archiveHash"], self.pin["contentHash"])
        self.assertEqual(2, contract.check_package(self.cache, self.entry, self.pin))

    def test_same_version_replacement_even_with_matching_sidecar_and_files(self):
        self.assertNotEqual(self.pin["archiveHash"], self.install(b"other"))
        with self.assertRaisesRegex(ValueError, "Archive SHA-512 mismatch"):
            contract.check_package(self.cache, self.entry, self.pin)

    def test_changed_dll_even_if_archive_unchanged(self):
        self.dll.write_bytes(b"other")
        with self.assertRaisesRegex(ValueError, "Changed cached file"):
            contract.check_package(self.cache, self.entry, self.pin)

    def test_added_file_even_if_listed_in_restore(self):
        (self.dll.parent / "Extra.dll").write_bytes(b"extra")
        self.entry["files"].append("lib/Extra.dll")
        with self.assertRaisesRegex(ValueError, "Unexpected restore inventory"):
            contract.check_package(self.cache, self.entry, self.pin)

    def test_wrong_source_and_metadata(self):
        for change in ({"source": "unreviewed"}, {"contentHash": self.pin["archiveHash"]}):
            with self.subTest(change=change):
                metadata = {"source": contract.FEED, "contentHash": self.pin["contentHash"]} | change
                self.metadata.write_text(json.dumps(metadata), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "Wrong cache metadata"):
                    contract.check_package(self.cache, self.entry, self.pin)

    def test_wrong_path_or_content_hash_in_restore(self):
        for change in ({"path": "example/1.0.1"}, {"sha512": self.pin["archiveHash"]}):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "Wrong restore path or content hash"):
                contract.check_package(self.cache, self.entry | change, self.pin)


if __name__ == "__main__":
    try:
        unittest.main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
