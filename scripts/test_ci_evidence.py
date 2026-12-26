"""Isolated checks for the GitHub Actions evidence and distribution boundaries."""
import json
import os
from pathlib import Path
import sys
import tempfile
import traceback
import unittest
from unittest.mock import patch
import zipfile

import ci_coverage as coverage
import ci_evidence as evidence
import ci_packages as packages
import distribution_inventory as inventory
import test_distribution_inventory as fixtures


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_committed_baselines(self):
        for platform, counts in evidence.COUNTS.items():
            baseline = coverage.read(evidence.ROOT / "scripts/test-cases" / (platform + ".json"))
            names = sum(baseline.values(), [])
            self.assertEqual((len(baseline), len(names)), counts)
            self.assertEqual(len(names), len(set(names)))

    def test_failure_report_has_no_environment_or_raw_diagnostics(self):
        with patch.dict(os.environ, RUNNER_TEMP=str(self.root), GITHUB_SHA="a" * 40,
                        GITHUB_RUN_ID="123", GITHUB_RUN_ATTEMPT="2", EXAMPLE="private"):
            evidence.report("windows-dd2", "failure")
        self.assertEqual(coverage.read(self.root / "nma2-summary/checks.json"),
                         dict(job="windows-dd2", status="failure", revision="a" * 40, run=123, attempt=2))

    def test_summary_rejects_free_text(self):
        for args in (("other", "success", "a" * 40), ("linux", "diagnostic", "a" * 40),
                     ("linux", "success", "short")):
            with self.assertRaises(ValueError):
                evidence.summary(*args, "1", "1")

    def test_named_cases_must_match_by_group(self):
        registry = self.root / "linux.json"
        expected = {}
        for i in range(9):
            names = [f"case{j}" for j in range(i, 871, 9)]
            name = f"group{i}.trx"
            expected[name] = names
            cases = "".join(f'<UnitTestResult outcome="Passed" testName="{n}"/>' for n in names)
            n = len(names)
            (self.root / name).write_text(
                f'<TestRun xmlns="{coverage.NS[1:-1]}"><Results>{cases}</Results>'
                f'<ResultSummary outcome="Completed"><Counters total="{n}" passed="{n}" executed="{n}"/>'
                '</ResultSummary></TestRun>', encoding="utf-8")
            (self.root / (name + ".inventory.json")).write_text(
                json.dumps(dict(filter="FullyQualifiedName~case", tests=names, executed=n)), encoding="utf-8")
        registry.write_text(json.dumps(expected), encoding="utf-8")
        self.assertEqual(evidence.exact(self.root, "linux", registry)[1], expected)
        left, right = list(expected)[:2]
        expected[left], expected[right] = expected[right], expected[left]
        registry.write_text(json.dumps(expected), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "test set changed"):
            evidence.exact(self.root, "linux", registry)

    def test_selection_is_bound_to_the_absolute_current_run(self):
        tests = self.root / "artifacts/tests"
        tests.mkdir(parents=True)
        marker = tests / "latest-coverage.txt"
        marker.write_text("012345abcdef\n", encoding="utf-8")
        with patch.object(evidence, "ROOT", self.root):
            self.assertEqual(evidence.current_run(), tests / "012345abcdef")
            for wrong in (Path("artifacts/tests/012345abcdef"), tests / "ffffffffffff"):
                with self.assertRaisesRegex(ValueError, "current run"):
                    evidence.select(wrong, self.root / "log")
            marker.write_text("../012345abcdef", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "invalid marker"):
                evidence.current_run()

    def test_unbound_artifacts_are_rejected(self):
        for name, text in (("cache/file", "data"), ("logs/run.log", "details"), ("private.key", "test"),
                           ("bad.txt", "/home/example/private"), ("../escape", "entry")):
            archive = self.root / "sample.zip"
            with zipfile.ZipFile(archive, "w") as target:
                target.writestr(name, text)
            with self.assertRaises(ValueError):
                packages.inspect_zip(archive)

    def test_verified_package_set_is_bound_to_revision_and_job(self):
        fixture = fixtures.InventoryTests()
        self.addCleanup(fixture.doCleanups)
        fixture.setUp()
        inventory.inventory(fixture.packages, fixture.output, fixture.revision)
        audit = dict(revision=fixture.revision, status="completed", affectedPackages=[], mode="all", level="low")
        record = fixture.output / "nuget-audit.json"
        record.write_text(json.dumps(audit), encoding="utf-8")
        dest = self.root / "export"
        packages.stage("windows", fixture.revision, fixture.packages, fixture.output, dest)
        self.assertEqual(inventory.manifest(dest), inventory.manifest(fixture.packages))
        with self.assertRaisesRegex(ValueError, "wrong job"):
            packages.stage("windows-dd2", fixture.revision, fixture.packages, fixture.output, self.root / "wrong")
        with self.assertRaisesRegex(ValueError, "audit"):
            packages.stage("windows", "b" * 40, fixture.packages, fixture.output, self.root / "stale")
        with self.assertRaisesRegex(ValueError, "Wrong distribution"):
            inventory.inventory(fixture.packages, self.root / "preview", fixture.revision, dd2_preview=True)
        with zipfile.ZipFile(fixture.packages / fixture.full, "a") as archive:
            archive.writestr("unexpected.txt", "changed")
        fixture.write_manifest()
        with self.assertRaisesRegex(ValueError, "differs from inventory"):
            packages.stage("windows", fixture.revision, fixture.packages, fixture.output, self.root / "changed")


if __name__ == "__main__":
    try:
        unittest.main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
