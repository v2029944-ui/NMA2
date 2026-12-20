"""A comparison must fail before processing results with incompatible inputs."""

import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import compare
import test_preflight


class MeasurementInputs(unittest.TestCase):
    def test_mismatched_components_never_execute_the_probe(self):
        for component in (compare.PROBE, "NexusMods.Sdk.dll", "Nma2.UpdateReview.deps.json",
                          "NexusMods.MnemonicDB.Abstractions.dll"):
            with self.subTest(component=component):
                fixture = test_preflight.PreflightTests()
                self.addCleanup(fixture.doCleanups)
                fixture.setUp()
                (fixture.folders["after"] / component).write_bytes(b"different")
                with self.assertRaisesRegex(ValueError, "Different (probe_sha256|dependencies)"):
                    fixture.verify()
                self.assertEqual([], fixture.stage)

    def test_reordered_columns_stop_the_comparison(self):
        replies = ["visit,result_sha256\n1,stable\n", "result_sha256,visit\nstable,1\n"]
        with tempfile.TemporaryDirectory() as temp, patch.object(compare, "VISITS", 1), \
                patch.object(compare, "preflight", return_value={}), \
                patch.object(compare, "execute", side_effect=replies):
            destination = Path(temp) / "report"
            with self.assertRaisesRegex(ValueError, "Different CSV columns for process 2"):
                compare.collect({"before": Path(temp), "after": Path(temp)}, destination)
            self.assertEqual(2, len((destination / "visits.csv").read_text().splitlines()))
