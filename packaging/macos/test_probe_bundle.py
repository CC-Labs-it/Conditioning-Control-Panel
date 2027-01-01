"""Portable checks of the controller only. Run with python3 -B packaging/macos/test_probe_bundle.py."""
import contextlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import probe_bundle as probe


class ControllerTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.work = Path(tmp.name)
        self.row = {"id": "test"}

    def child(self, code):
        # Exercise the actual pipes and PID checks with a disposable Python child.
        with patch.object(probe, "OFFLINE", [sys.executable, "-I", "-c", code]):
            probe.launch(self.work, {"HOME": str(self.work)}, self.row, True)

    ready = 'import os\nprint("ready", os.getpid(), "test", flush=True)\n'

    def test_quit_handshake(self):
        self.child(self.ready + 'if input() == "quit": print("bye")')
        self.assertEqual(self.row["startup"], "ready")
        self.assertEqual(self.row["quit"], "clean")
        self.assertEqual(self.row["exit"], 0)

    def test_early_zero_exit_is_no_proof(self):
        with self.assertRaisesRegex(probe.ProbeError, "readiness-pipe"):
            self.child("pass")
        self.assertEqual(self.row["startup"], "failed")

    def test_wrong_pid(self):
        with self.assertRaisesRegex(probe.ProbeError, "readiness-marker"):
            self.child('print("ready 0 test")')

    def test_failed_quit_after_readiness(self):
        with self.assertRaisesRegex(probe.ProbeError, "shutdown"):
            self.child(self.ready + "input()\nraise SystemExit(7)")
        self.assertEqual(self.row["startup"], "ready")
        self.assertEqual(self.row["exit"], 7)
        self.assertEqual(self.row["quit"], "failed")

    def test_startup_timeout_reaps_child(self):
        with patch.object(probe.select, "select", return_value=([], [], [])):
            with self.assertRaises(TimeoutError):
                self.child("import time\ntime.sleep(30)")
        self.assertLess(self.row["exit"], 0)

    def test_requirement_rejection_is_distinct_from_tool_failure(self):
        def command(*args, **_):
            if "-dv" in args:
                detail = b"Signature=adhoc\nIdentifier=test\nCDHash=" + b"a" * 40
                return subprocess.CompletedProcess(args, 0, stderr=detail)
            if "-R=fixture" in args:
                return subprocess.CompletedProcess(args, status)
            return subprocess.CompletedProcess(args, 0, stdout=b"")

        with patch.object(probe, "run", side_effect=command):
            for status, matches in ((0, True), (3, False)):
                probe.sign(self.work, self.row, "fixture")
                self.assertIs(self.row["matches_initial_requirement"], matches)
            status = 1
            with self.assertRaisesRegex(probe.ProbeError, "requirement-check"):
                probe.sign(self.work, self.row, "fixture")

    def test_archive_rejects_profile_and_link(self):
        app = self.work / "Test.app"
        for path in probe.PAYLOAD + [probe.PLIST, Path("Contents/_CodeSignature/CodeResources")]:
            (app / path).parent.mkdir(parents=True, exist_ok=True)
            (app / path).touch()
        (app / "settings.json").touch()
        with self.assertRaisesRegex(probe.ProbeError, "archive-files"):
            probe.archive(self.work, app)
        (app / "link").symlink_to(self.work)
        with self.assertRaisesRegex(probe.ProbeError, "archive-symlink"):
            probe.archive(self.work, app)
        self.assertFalse((self.work / "bundle.zip").exists())

    def test_failure_zip_omits_raw_output_and_paths(self):
        root = self.work / "evidence"
        error = subprocess.CalledProcessError(1, ["codesign", str(root)], stderr=b"private")
        with patch.object(probe, "probe", side_effect=error), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(probe.main(root), 1)
        with zipfile.ZipFile(root / "bundle/bundle.zip") as z:
            self.assertEqual(z.namelist(), ["evidence.json"])
            data = z.read("evidence.json").decode()
        self.assertEqual(json.loads(data)["result"], "fail")
        self.assertNotIn(str(root), data)
        self.assertNotIn("private", data)


if __name__ == "__main__":
    unittest.main()
