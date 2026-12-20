"""Run the real report command with valid and contradictory evidence."""
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from acceptance import labels


class ProtocolTest(unittest.TestCase):
    def check_report(self, counts, flags, valid):
        jobs = {}
        for name in ("verify", "postgres"):
            data = {"steps": dict.fromkeys(labels, "success"), "seconds": 1,
                    "counts": counts, "reports": [[3, 88, flags[0]], [4, 90.5, flags[1]]]}
            jobs[name] = {"result": "success", "outputs": {"evidence": json.dumps(data)}}
        with tempfile.TemporaryDirectory() as work:
            env = dict(os.environ, CHECKS=json.dumps(jobs), GITHUB_STEP_SUMMARY="summary.md",
                       GITHUB_SERVER_URL="https://example.org", GITHUB_REPOSITORY="test/test",
                       GITHUB_RUN_ID="1", GITHUB_RUN_ATTEMPT="1", GITHUB_SHA="test")
            result = subprocess.run([sys.executable, Path(__file__).resolve().with_name("acceptance.py"),
                                     "report"], cwd=work, env=env)
            body = (Path(work) / "acceptance.md").read_text(encoding="utf-8")
            self.assertEqual(result.returncode, 0 if valid else 1)
            self.assertEqual("Проверки пройдены" in body, valid)

    def test_evidence(self):
        good = [40, 40, 0, 0]
        self.check_report(good, [False, False], True)
        for counts in ([40, 40, 1, 1], [40, 40, 0, 1], [40, 40, 1, 0], [0, 0, 0, 0]):
            with self.subTest(counts=counts):
                self.check_report(counts, [False, False], False)
        for flags in ([0, False], [False, 0], [True, False], [False, None]):
            with self.subTest(flags=flags):
                self.check_report(good, flags, False)


if __name__ == "__main__":
    unittest.main()
