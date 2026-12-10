"""Check the delivery tools' diagnostics for missing or malformed manifests."""

from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


TOOLS = Path(__file__).resolve().parents[1] / "Simulator.Core.Tests" / "tools"


class MoneyEvidenceTests(unittest.TestCase):
    def test_replay_missing_manifest(self):
        self.assert_diagnostic("money_replay.py", "hashes.json", None, "NEEDS_DATA")

    def test_replay_malformed_manifest(self):
        self.assert_diagnostic("money_replay.py", "hashes.json", "{ broken", "UNVERIFIED")

    def test_benchmark_missing_manifest(self):
        self.assert_diagnostic("money_benchmark.py", "manifest.json", None, "NEEDS_DATA")

    def test_benchmark_invalid_manifest_schema(self):
        self.assert_diagnostic("money_benchmark.py", "manifest.json", "[]", "UNVERIFIED")

    def assert_diagnostic(self, tool, manifest, payload, expected):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            if payload is not None:
                (root / manifest).write_text(payload, encoding="utf-8")
            cmd = [sys.executable, "-B", str(TOOLS / tool), "--archive", temp,
                   "--out", str(root / "out")]
            if tool == "money_benchmark.py":
                cmd += ["--assembly", str(root / "unused.dll")]
            result = subprocess.run(cmd, text=True, capture_output=True, check=False)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(f"{expected}:", result.stderr)
            self.assertIn(manifest, result.stderr)
            self.assertNotIn("Traceback", result.stderr)
