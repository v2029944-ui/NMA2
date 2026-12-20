"""Exercise the loose Windows build receipt independently of the ZIP manifest."""
import json
import unittest

import distribution_inventory as inventory
import test_distribution_inventory as fixtures


class ReceiptTests(unittest.TestCase):
    def setUp(self):
        candidate = fixtures.InventoryTests()
        self.addCleanup(candidate.doCleanups)
        candidate.setUp()
        self.candidate = candidate
        self.receipt = candidate.packages / "BUILD-DATA.txt"

    def mismatch(self, original, replacement):
        data = self.receipt.read_bytes()
        self.assertEqual(1, data.count(original))
        self.receipt.write_bytes(data.replace(original, replacement))
        self.candidate.write_manifest()
        with self.assertRaisesRegex(ValueError, "receipt"):
            self.candidate.generate()
        self.assertFalse(self.candidate.output.exists())

    def test_other_revision_with_a_new_manifest(self):
        self.mismatch(self.candidate.revision.encode(), b"e" * 40)

    def test_other_sdk_with_a_new_manifest(self):
        self.mismatch(b"10.0.405", b"10.0.404")

    def test_receipt_is_bound_to_each_inventory(self):
        self.candidate.generate()
        for name in (self.candidate.full, self.candidate.light):
            path = self.candidate.output / (name + ".cdx.json")
            report = json.loads(path.read_text(encoding="utf-8"))
            self.assertIn(inventory.prop("build-receipt-sha256", inventory.sha256(self.receipt)),
                          report["metadata"]["properties"])


if __name__ == "__main__":
    unittest.main()
