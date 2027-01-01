"""Portable checks of the controller only. Run with python3 -B packaging/macos/test_probe_bundle.py."""
import contextlib
import io
import json
from pathlib import Path
import subprocess
import signal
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
        self.env = {"HOME": str(self.work), "CCP_USERDATA_DIR": str(self.work / "ccp")}
        (self.work / "ccp").mkdir()
        popen = patch.object(probe.subprocess, "Popen")
        self.addCleanup(popen.stop)
        self.start = popen.start()
        self.child = self.start.return_value
        self.child.pid = 781
        self.child.poll.return_value = None
        self.child.wait.return_value = 0

    def launch(self, owner=781, error=None):
        def observe(child, row, deadline):
            if error:
                raise error
            row["window_owner"] = owner

        with patch.object(probe, "wait_for_splash", side_effect=observe):
            probe.launch(self.work, self.env, self.row)

    def test_release_panel_only(self):
        self.launch()
        args, kwargs = self.start.call_args
        self.assertEqual(args[0], probe.OFFLINE + [self.work / "Contents/MacOS/CCP.Avalonia", "--panel"])
        settings = Path(kwargs["env"]["CCP_USERDATA_DIR"]) / "settings.json"
        self.assertEqual(json.loads(settings.read_text()), {"OfflineMode": True, "GentleVisuals": True})
        self.child.send_signal.assert_called_once_with(signal.SIGTERM)
        self.assertEqual(self.row["startup"], "foreground-splash")

    def test_zero_exit_before_proof_fails(self):
        self.child.poll.return_value = 0
        with self.assertRaisesRegex(probe.ProbeError, "missing-window"):
            self.launch()
        self.child.send_signal.assert_not_called()

    def test_window_filter(self):
        self.assertTrue(probe.is_splash(781, 781, 400, 215, 1))
        self.assertFalse(probe.is_splash(781, 900, 400, 215, 1))
        self.assertFalse(probe.is_splash(781, 781, 400, 215, 0))
        self.assertFalse(probe.is_splash(781, 781, 500, 300, 1))
        with self.assertRaisesRegex(probe.ProbeError, "missing-window"):
            self.launch(owner=900)

    def test_startup_timeout_stops_only_child(self):
        with self.assertRaises(TimeoutError):
            self.launch(error=TimeoutError())
        self.child.send_signal.assert_called_once_with(signal.SIGTERM)
        self.child.kill.assert_not_called()
        self.assertEqual(self.row["startup"], "failed")

    def test_forced_cleanup_fails(self):
        self.child.wait.side_effect = [subprocess.TimeoutExpired("app", 10), -9]
        with self.assertRaisesRegex(probe.ProbeError, "shutdown"):
            self.launch()
        self.child.kill.assert_called_once_with()
        self.assertEqual(self.row["exit"], -9)

    def test_release_manifest_excludes_private_files(self):
        target = ".NETCoreApp,Version=v10.0/osx-arm64"
        package = {"runtime": {"lib/net10.0/Avalonia.dll": {}}}
        deps = {"runtimeTarget": {"name": target}, "targets": {target: {"Avalonia": package}}}
        manifest = self.work / "CCP.Avalonia.deps.json"
        manifest.write_text(json.dumps(deps))
        (self.work / "settings.json").touch()
        (self.work / "libAvaloniaNative.dylib").touch()
        en = self.work / "Localization/Languages/en.json"
        en.parent.mkdir(parents=True)
        en.touch()
        with patch.object(probe, "run", return_value=subprocess.CompletedProcess([], 0, stdout=b"arm64")):
            files = probe.payload(self.work)
        self.assertIn(Path("Avalonia.dll"), files)
        self.assertNotIn(Path("settings.json"), files)
        deps["runtimeTarget"]["name"] = target.replace("arm64", "x64")
        manifest.write_text(json.dumps(deps))
        with self.assertRaisesRegex(probe.ProbeError, "release-rid"):
            probe.payload(self.work)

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
        expected = {probe.EXE, probe.PLIST, Path("Contents/_CodeSignature/CodeResources")}
        for path in expected:
            (app / path).parent.mkdir(parents=True, exist_ok=True)
            (app / path).touch()
        (app / "settings.json").touch()
        with self.assertRaisesRegex(probe.ProbeError, "archive-files"):
            probe.archive(self.work, app, expected)
        (app / "link").symlink_to(self.work)
        with self.assertRaisesRegex(probe.ProbeError, "archive-symlink"):
            probe.archive(self.work, app, expected)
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
