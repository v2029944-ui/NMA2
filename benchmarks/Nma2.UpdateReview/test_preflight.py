"""Offline controls. Run from this directory with python -m unittest."""

import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import compare


class PreflightTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folders = {name: Path(temp.name) / name for name in ("before", "after")}
        self.stage = []
        self.options = {"tfm": "net10.0", "configProperties": {"System.GC.Server": False}}
        self.processes = {name: {"Runtime": ".NET 10", "ProcessorCount": 2, "IsServerGC": False}
                          for name in self.folders}
        for folder in self.folders.values():
            folder.mkdir()
            for component in (compare.PROBE, compare.MODULE, "NexusMods.Sdk.dll", "Nma2.UpdateReview.deps.json",
                              "NexusMods.MnemonicDB.Abstractions.dll"):
                (folder / component).write_bytes(b"fixture")
            self.write_config(folder, self.options)

    @staticmethod
    def write_config(folder, options):
        (folder / "Nma2.UpdateReview.runtimeconfig.json").write_text(
            json.dumps({"runtimeOptions": options}), encoding="utf-8")

    def respond(self, folder, operation):
        self.stage.append(operation)
        if operation == "--environment":
            return json.dumps(self.processes[folder.name])
        self.assertEqual("--graphs", operation)
        return "\n".join(f"{i},fixture" for i in range(1024))

    def verify(self):
        with patch.object(compare, "execute", side_effect=self.respond):
            return compare.preflight(self.folders)

    def test_runtime_options_reject_before_graphs(self):
        self.write_config(self.folders["after"], {"tfm": "net10.0", "configProperties": {"System.GC.Server": True}})
        with self.assertRaisesRegex(ValueError, "runtimeOptions"):
            self.verify()
        self.assertNotIn("--graphs", self.stage)

    def test_observed_process_settings_reject_before_graphs(self):
        self.processes["after"]["ProcessorCount"] = 1
        with self.assertRaisesRegex(ValueError, "configurations"):
            self.verify()
        self.assertNotIn("--graphs", self.stage)

    def test_identical_environments_keep_both_graph_checks(self):
        self.write_config(self.folders["after"], dict(reversed(self.options.items())))
        result = self.verify()
        self.assertEqual(self.options, result["before"]["runtimeOptions"])
        self.assertEqual(self.processes["after"], result["after"]["process"])
        self.assertEqual(["--environment", "--environment", "--graphs", "--graphs"], self.stage)
