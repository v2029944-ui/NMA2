"""Regression tests for release evidence. Uses tiny isolated distributions, no network."""
import hashlib
import json
import sys
import tempfile
import traceback
import unittest
from unittest.mock import patch
import zipfile
from pathlib import Path

import distribution_inventory as inventory


class InventoryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.work = Path(folder.name)
        self.packages = self.work / "delivery"
        self.packages.mkdir()
        self.output = self.work / "output"
        self.revision = "a" * 40
        self.full = "NMA2-0.5.3-win-x64-selfcontained.zip"
        self.light = "NMA2-0.5.3-win-x64-framework-dependent.zip"
        data = (f"NMA2 0.5.3 win-x64\nSource {self.revision}\nSOURCE_DATE_EPOCH 1797800000\n"
                ".NET SDK 10.0.405\nrustc 1.100.1\n")
        (self.packages / "BUILD-DATA.txt").write_text(data, encoding="utf-8")
        for name in (self.full, self.light):
            packages = {"Example/1.2.3": {"type": "package"}}
            if name == self.full:
                packages["runtimepack.Runtime/10.0.0"] = {"type": "runtimepack"}
            with zipfile.ZipFile(self.packages / name, "x") as archive:
                archive.writestr("NMA2.deps.json", json.dumps({"libraries": packages}))
                archive.writestr("BUILD-DATA.txt", data)
                archive.writestr("NMA2.dll", b"app")
                archive.writestr("licenses/SMAPI.txt", "license")
                archive.writestr("LICENSE.md", "license")
                archive.writestr("THIRD-PARTY-NOTICES.txt",
                                 "SMAPI source https://github.com/Pathoschild/SMAPI/tree/" + "c" * 40 + "\n"
                                 "7-Zip 26.06 by Igor Pavlov\n"
                                 "https://www.nuget.org/packages/Example/1.2.3\n"
                                 "https://www.nuget.org/packages/Runtime/10.0.0\n"
                                 "https://crates.io/crates/lib-example/1.0.0\n"
                                 "private-test-marker\n")
        with zipfile.ZipFile(self.packages / "NMA2-0.5.3-symbols.zip", "x") as archive:
            archive.writestr("NMA2.pdb", b"symbols")
        self.sums = self.packages / "SHA256SUMS"
        self.write_manifest()

    def write_manifest(self):
        lines = [inventory.sha256(p) + "  " + p.name for p in self.packages.iterdir() if p != self.sums]
        self.sums.write_text("\n".join(lines) + "\n", encoding="utf-8")

    def generate(self):
        return inventory.inventory(self.packages, self.output, self.revision)

    def test_files_runtime_crates_revision_and_digest(self):
        self.generate()
        self.assertEqual(3, len(list(self.output.glob("*.cdx.json"))))
        for name in (self.full, self.light):
            text = (self.output / (name + ".cdx.json")).read_text(encoding="utf-8")
            self.assertNotIn("private-test-marker", text)
            self.assertNotIn(self.work.name, text)
            doc = json.loads(text)
            self.assertEqual("CycloneDX", doc["bomFormat"])
            self.assertEqual("1.6", doc["specVersion"])
            self.assertEqual(self.revision, doc["metadata"]["properties"][0]["value"])
            self.assertEqual(inventory.sha256(self.packages / name), doc["metadata"]["component"]["hashes"][0]["content"])
            refs = {item["bom-ref"]: item for item in doc["components"]}
            self.assertEqual(len(refs), len(doc["components"]))
            self.assertIn("cargo/lib-example/1.0.0", refs)
            self.assertIn("nuget/Example/1.2.3", refs)
            self.assertEqual(name == self.full, "nuget/Runtime/10.0.0" in refs)
            self.assertEqual(hashlib.sha256(b"app").hexdigest(), refs["file/NMA2.dll"]["hashes"][0]["content"])

    def test_repacked_archive_is_not_the_reviewed_one(self):
        with zipfile.ZipFile(self.packages / self.full, "a") as archive:
            archive.writestr("extra.dll", b"more")
        with self.assertRaisesRegex(ValueError, "checksum"):
            self.generate()
        self.assertFalse(self.output.exists())

    def test_duplicate_manifest_entry(self):
        with self.sums.open("a", encoding="utf-8") as output:
            output.write(self.sums.read_text(encoding="utf-8").splitlines()[0] + "\n")
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.generate()

    def test_wrong_revision(self):
        self.revision = "b" * 40
        with self.assertRaisesRegex(ValueError, "revision"):
            self.generate()

    def test_traversal_is_refused_even_with_new_manifest(self):
        with zipfile.ZipFile(self.packages / self.full, "a") as archive:
            archive.writestr("../other", b"unexpected")
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, "member name"):
            self.generate()

    def test_findings_stop_publication_and_leave_a_report(self):
        project = self.work / "NMA2.csproj"
        restore = {"projectPath": str(project), "restoreAuditProperties": {
            "enableAudit": "true", "auditMode": "all", "auditLevel": "low"}}
        assets = {"project": {"restore": restore}, "libraries": {"Synthetic/1.2.3": {"type": "package"}}}
        (self.work / "obj").mkdir()
        (self.work / "obj/project.assets.json").write_text(json.dumps(assets), encoding="utf-8")
        issue = {"id": "Synthetic", "resolvedVersion": "1.2.3", "vulnerabilities": [{"severity": "High"}]}
        reply = {"version": 1, "sources": [inventory.FEED], "parameters": "--vulnerable --include-transitive",
                 "projects": [{"path": str(project), "frameworks": [{"transitivePackages": [issue]}]}]}
        self.output.mkdir()
        with patch("distribution_inventory.subprocess.run") as run:
            run.return_value.stdout = json.dumps(reply)
            run.return_value.stderr = b""
            with self.assertRaisesRegex(ValueError, "vulnerable packages"):
                inventory.audit(project, self.output, self.revision, set())
        result = json.loads((self.output / "nuget-audit.json").read_text(encoding="utf-8"))
        self.assertEqual("findings", result["status"])
        self.assertEqual(["nuget/Synthetic/1.2.3"], result["affectedPackages"])
        self.assertNotIn(self.work.name, json.dumps(result))

    def test_missing_audit_data_and_transitive_findings(self):
        project = self.work / "NMA2.csproj"
        report = {"version": 1, "sources": [inventory.FEED], "parameters": "--vulnerable --include-transitive",
                  "projects": [{"path": str(project)}]}
        self.assertEqual([], inventory.check_audit(report, project))
        for changed in ({"sources": []}, {"problems": [{"level": "warning"}]}, {"projects": []},
                        {"parameters": "--vulnerable"}):
            with self.assertRaises(ValueError):
                inventory.check_audit(report | changed, project)
        report["projects"][0]["frameworks"] = [{"transitivePackages": [
            {"id": "Synthetic", "resolvedVersion": "1.2.3", "vulnerabilities": [{"severity": "High"}]}]}]
        self.assertEqual(["nuget/Synthetic/1.2.3"], inventory.check_audit(report, project))


if __name__ == "__main__":
    try:
        unittest.main()
    except Exception:
        traceback.print_exc(file=sys.stderr)
        sys.exit(1)
