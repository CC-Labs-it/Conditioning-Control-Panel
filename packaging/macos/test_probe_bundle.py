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


class DeploymentTests(unittest.TestCase):
    MODERN = (b"Load command 8\n      cmd LC_BUILD_VERSION\n  cmdsize 32\n platform 1\n"
              b"    minos 15.0\n      sdk 26.1\n   ntools 1\n     tool 3\n  version 1115.7.3\n")
    LEGACY = b"Load command 1\n cmd LC_VERSION_MIN_MACOSX\n cmdsize 16\n version 11.6.1\n sdk 15.2\n"

    def test_selects_apple_silicon_deployment_version_not_sdk_or_linker(self):
        self.assertEqual(probe.deployment_version(self.MODERN), (15, 0, 0))
        self.assertEqual(probe.deployment_version(self.LEGACY), (11, 6, 1))
        named = self.MODERN.replace(b"platform 1", b"platform MACOS").replace(b"15.0", b"14")
        self.assertEqual(probe.deployment_version(named), (14, 0, 0))

    def test_unknown_ambiguous_and_non_macos_records_fail(self):
        for commands in (b"", self.LEGACY + self.MODERN, self.MODERN.split(b"\n", 1)[1],
                         self.MODERN.replace(b"platform 1", b"platform 6"),
                         self.LEGACY.replace(b"MACOSX", b"IPHONEOS"),
                         self.MODERN.replace(b"minos", b"other"),
                         self.MODERN.replace(b"15.0", b"15.a"),
                         self.MODERN + b" minos 11.1\n", self.LEGACY.replace(b"11.6.1", b"0")):
            with self.subTest(commands=commands), self.assertRaises(probe.ProbeError):
                probe.deployment_version(commands)

    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.app = Path(work.name) / "bundle with spaces.app"
        self.plugin = probe.RESOURCES / "libvlc/osx-arm64/lib/vlc/plugins/video.dylib"
        self.targets = {probe.EXE, probe.EXE.parent / "createdump",
                        probe.EXE.parent / "libcoreclr.dylib", self.plugin}
        self.expected = self.targets | {probe.PLIST, probe.RESOURCES / "example.dll"}
        for path in self.expected:
            (self.app / path).parent.mkdir(parents=True, exist_ok=True)
            (self.app / path).write_bytes(b"fixture")
        (self.app / probe.PLIST).write_bytes(probe.plistlib.dumps({"LSMinimumSystemVersion": "15.0"}))

    def tools(self, *args):
        self.assertEqual(list(args[:len(probe.OFFLINE)]), probe.OFFLINE)
        if args[-2] == "-archs":
            return subprocess.CompletedProcess(args, 0, stdout=b"x86_64 arm64\n")
        self.assertEqual(args[-5:-1], ("/usr/bin/otool", "-arch", "arm64", "-l"))
        result = self.MODERN if args[-1] == self.app / self.plugin else self.LEGACY
        return subprocess.CompletedProcess(args, 0, stdout=result)

    def test_real_targets_once_each_and_aggregate_output_only(self):
        report = {}
        with patch.object(probe, "run", side_effect=self.tools) as run, contextlib.redirect_stdout(io.StringIO()):
            probe.verify_deployment(self.app, self.expected, report)
        calls = [c.args[-1] for c in run.call_args_list if c.args[-2] == "-l"]
        self.assertCountEqual(calls, [self.app / path for path in self.targets])
        self.assertEqual(report, {"deployment_files": 4, "deployment_max": "15.0.0"})

    def test_native_fingerprints_include_nested_plugin_changes(self):
        before = probe.native_fingerprints(self.app, self.expected)
        self.assertEqual(set(before), self.targets)
        (self.app / self.plugin).write_bytes(b"different")
        after = probe.native_fingerprints(self.app, self.expected)
        self.assertEqual([p for p in before if before[p] != after[p]], [self.plugin])

    def test_rejects_later_patch_even_if_app_itself_runs(self):
        self.MODERN = self.MODERN.replace(b"15.0", b"15.0.1")
        with patch.object(probe, "run", side_effect=self.tools), contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaisesRegex(probe.ProbeError, "deployment-too-new"):
                probe.verify_deployment(self.app, self.expected, {})

    def test_missing_arm_slice_and_architecture_override_fail(self):
        with patch.object(probe, "run", return_value=subprocess.CompletedProcess([], 0, stdout=b"x86_64\n")):
            with self.assertRaisesRegex(probe.ProbeError, "deployment-slice"):
                probe.verify_deployment(self.app, self.expected, {})
        meta = {"LSMinimumSystemVersion": "15.0", "LSMinimumSystemVersionByArchitecture": {"arm64": "16.0"}}
        (self.app / probe.PLIST).write_bytes(probe.plistlib.dumps(meta))
        with self.assertRaisesRegex(probe.ProbeError, "deployment-metadata"):
            probe.verify_deployment(self.app, self.expected, {})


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
        self.row["window_owner"] = owner
        with patch.object(probe, "wait_for_splash", side_effect=error):
            probe.launch(self.work, self.env, self.row)

    @patch.object(probe.shutil, "which", return_value=__file__)
    @patch.object(probe, "run")
    def test_sdk_selection(self, run, which):
        run.return_value.stdout = b"warning: runtime 10.0.16\r\n\x1b[32m10.0.405\x1b[0m\nworkload message"
        report = {}
        probe.environment(self.work / "sdk", report)
        self.assertEqual(report, {"sdk": "10.0.405"})
        policy = json.loads((run.call_args.kwargs["cwd"] / "global.json").read_text())["sdk"]
        self.assertEqual((policy["version"], policy["rollForward"]), ("10.0.100", "latestFeature"))
        for reason, output in (("missing", b"10.0.16"), ("mismatch", b"11.0.101"), ("ambiguous", b"10.0.405\n11.0.101")):
            run.return_value.stdout = output
            with self.assertRaisesRegex(probe.ProbeError, "sdk-version-" + reason):
                probe.environment(self.work / reason, {})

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
        for window in ((900, 400, 215, 1), (781, 400, 215, 0), (781, 500, 300, 1)):
            self.assertFalse(probe.is_splash(781, *window))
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

    def release_fixture(self):
        target = ".NETCoreApp,Version=v10.0/osx-arm64"
        package = {"runtime": {"lib/net10.0/Avalonia.dll": {}}}
        deps = {"runtimeTarget": {"name": target}, "targets": {target: {"Avalonia": package}}}
        manifest = self.work / "CCP.Avalonia.deps.json"
        manifest.write_text(json.dumps(deps))
        for name in ("settings.json", "libAvaloniaNative.dylib", "libSkiaSharp.dylib", "Localization/Languages/en.json",
                     "ThirdPartyNotices/FluentIcons.txt", "ThirdPartyNotices/NLayer.txt"):
            (self.work / name).parent.mkdir(parents=True, exist_ok=True)
            (self.work / name).touch()
        return target, deps, manifest

    def test_release_manifest_excludes_private_files(self):
        target, deps, manifest = self.release_fixture()
        with patch.object(probe, "run", return_value=subprocess.CompletedProcess([], 0, stdout=b"arm64")):
            files = probe.payload(self.work)
        self.assertTrue({Path("Avalonia.dll"), Path("LICENSE")} <= files)
        self.assertNotIn(Path("settings.json"), files)
        deps["runtimeTarget"]["name"] = target.replace("arm64", "x64")
        manifest.write_text(json.dumps(deps))
        with self.assertRaisesRegex(probe.ProbeError, "release-rid"):
            probe.payload(self.work)

    def test_skia_requires_an_arm64_slice(self):
        self.release_fixture()
        def lipo(*args):
            arch = b"x86_64" if args[-1].name == "libSkiaSharp.dylib" else b"arm64"
            return subprocess.CompletedProcess(args, 0, stdout=arch)
        with patch.object(probe, "run", side_effect=lipo), self.assertRaisesRegex(probe.ProbeError, "missing-native-skia"):
            probe.payload(self.work)

    def test_native_aliases_stay_inside_the_app_and_exclude_vlc_plugins(self):
        app = self.work / "sample.app"
        name = "libSkiaSharp.dylib"
        native = probe.EXE.parent / name
        plugin = probe.RESOURCES / "libvlc/osx-arm64/lib/vlc/plugins/libvmem_plugin.dylib"
        expected = {native, plugin}
        (app / probe.EXE.parent).mkdir(parents=True)
        (app / probe.RESOURCES / "Localization").mkdir(parents=True)
        (app / native).touch()
        links = probe.runtime_links(expected)
        self.assertEqual(links, {probe.LINK: probe.TARGET, probe.RESOURCES / name: "../MacOS/" + name})
        for path, target in links.items():
            (app / path).symlink_to(target)
        probe.check_links(app, expected)
        (app / native).unlink()
        external = self.work / name
        external.touch()
        (app / native).symlink_to(external)
        with self.assertRaisesRegex(probe.ProbeError, "runtime-link"):
            probe.check_links(app, expected)

    def test_requirement_rejection_is_distinct_from_tool_failure(self):
        def command(*args, **_):
            detail = b"Signature=adhoc\nIdentifier=test\nCDHash=" + b"a" * 40
            return subprocess.CompletedProcess(args, status if "-R=fixture" in args else 0, stdout=b"", stderr=detail)

        with patch.object(probe, "run", side_effect=command) as calls:
            for status, matches in ((0, True), (3, False)):
                probe.sign(self.work, self.row, "fixture")
                self.assertIs(self.row["matches_initial_requirement"], matches)
                calls.assert_any_call("codesign", "--remove-signature", self.work / probe.EXE)
                calls.assert_any_call("codesign", "--verify", "--deep", "--strict", self.work)
            status = 1
            with self.assertRaisesRegex(probe.ProbeError, "requirement-check"):
                probe.sign(self.work, self.row, "fixture")

    def test_notice_bytes_in_app_and_zip(self):
        app = self.work / "CCP.Avalonia.app"
        notices = Path("ThirdPartyNotices")
        sources = {notices / p.name: p for p in Path("CCP.Avalonia/ThirdPartyNotices").glob("*.txt")}
        for folder in ("Assets/fonts", "Assets/emi/fonts", "ConditioningControlPanel/Fonts"):
            sources.update({notices / p.name: p for p in Path(folder).rglob("OFL*.txt")})
        self.release_fixture()
        for dest, source in sources.items():
            (self.work / dest).write_bytes(source.read_bytes())
        (self.work / "CCP.Avalonia").write_bytes(b"CCP.Avalonia.dll\0")
        (self.work / "CCP.Avalonia").chmod(0o700)
        for name in ("CCP.Avalonia.dll", "CCP.Core.dll", "Avalonia.dll", "CCP.Avalonia.runtimeconfig.json"):
            (self.work / name).touch()
        with patch.object(probe, "BUILD", self.work), patch.object(probe, "run", side_effect=self.mac_tools):
            report = {}
            expected = probe.stage(app, report)
            self.assertEqual(report["nested_signed"], 2)
            (app / "Contents/_CodeSignature").mkdir()
            (app / "Contents/_CodeSignature/CodeResources").touch()
            restored = probe.archive(self.work, app, expected)
            self.assertTrue((restored / probe.LINK / "Languages/en.json").is_file())
            for name in ("CCP.Avalonia.dll", "Avalonia.dll", "CCP.Avalonia.deps.json", "CCP.Avalonia.runtimeconfig.json"):
                link = restored / probe.EXE.parent / name
                self.assertTrue(link.is_symlink())
                self.assertEqual(link.resolve(strict=True), restored.resolve() / probe.RESOURCES / name)
            self.assertFalse((restored / probe.EXE.parent / "libAvaloniaNative.dylib").is_symlink())
            for name in ("libSkiaSharp.dylib", "libAvaloniaNative.dylib"):
                alias = restored / probe.RESOURCES / name
                self.assertTrue(alias.is_symlink())
                self.assertEqual(alias.resolve(strict=True), restored.resolve() / probe.EXE.parent / name)
            link.unlink()
            link.symlink_to(self.work / "CCP.Avalonia.runtimeconfig.json")
            with self.assertRaisesRegex(probe.ProbeError, "runtime-link"):
                probe.check_links(restored, expected)
        with zipfile.ZipFile(self.work / "bundle.zip") as z:
            self.assertEqual(z.read("LICENSE"), Path("LICENSE").read_bytes())
            for path, source in {**sources, Path("LICENSE"): Path("LICENSE")}.items():
                entry = app / "Contents/Resources" / path
                self.assertEqual(entry.read_bytes(), source.read_bytes())
                self.assertEqual(z.read(str(entry.relative_to(self.work))), source.read_bytes())

    def mac_tools(self, *args, **kwargs):
        if args[0] == "ditto":
            with zipfile.ZipFile(args[-2]) as z:
                for item in z.infolist():
                    if item.external_attr >> 16 == 0o120777:
                        link = Path(args[-1]) / item.filename
                        if link.parent.name == "Resources":
                            self.assertEqual(z.read(item), ("../MacOS/" + link.name).encode())
                        else:
                            self.assertEqual(z.read(item), ("../Resources/" + link.name).encode())
                        link.symlink_to(z.read(item).decode())
                    else:
                        z.extract(item, args[-1])
        return subprocess.CompletedProcess(args, 0, stdout=b"arm64")

    def test_archive_rejects_profile_and_link(self):
        app = self.work / "Test.app"
        app.mkdir()
        (app / "settings.json").touch()
        with self.assertRaisesRegex(probe.ProbeError, "archive-files"):
            probe.archive(self.work, app, set())
        (app / "link").symlink_to(self.work)
        with self.assertRaisesRegex(probe.ProbeError, "archive-symlink"):
            probe.archive(self.work, app, set())
        self.assertFalse((self.work / "bundle.zip").exists())

    def test_failure_zip_omits_raw_output_and_paths(self):
        root = self.work / "evidence"
        error = subprocess.CalledProcessError(1, ["codesign", "--sign", str(root)], stderr=b"private: already signed\nIn subcomponent: /private/Localization")
        with patch.object(probe, "probe", side_effect=error), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(probe.main(root), 1)
        with zipfile.ZipFile(root / "bundle/bundle.zip") as z:
            self.assertEqual(z.namelist(), ["evidence.json"])
            data = z.read("evidence.json").decode()
        self.assertEqual([json.loads(data)[k] for k in ("result", "operation", "reason")], ["fail", "--sign", "already signed"])
        self.assertEqual(json.loads(data)["component"], "Localization")
        self.assertNotIn(str(root), data)
        self.assertNotIn("private", data)


if __name__ == "__main__":
    unittest.main()
