"""Run from the checkout root. All build, Apple and app invocations are replaced."""
import contextlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import package_disk as disk


class DiskImageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.work = Path(tmp.name).resolve()
        self.app = self.work / "volume" / disk.APP
        self.build = self.work / "publish"
        self.build.mkdir()
        self.runtime = {Path(p) for p in (disk.NAME, "CCP.Avalonia.dll", "libhostfxr.dylib",
            "libhostpolicy.dylib", "libcoreclr.dylib", "libclrjit.dylib", "System.Private.CoreLib.dll",
            "System.Runtime.dll", "Localization/Languages/en.json", "libvlc/osx-arm64/lib/libvlc.dylib")}
        for source in self.runtime | {Path("Resources/banner/fixture.json"), Path("Spirals/spiral.gif"),
                                      Path("de/Sample.resources.dll"), Path("profile/private.txt")}:
            path = self.build / source
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"CCP.Avalonia.dll\0")
        (self.build / disk.NAME).chmod(0o700)
        self.config = self.build / (disk.NAME + ".runtimeconfig.json")
        self.config.write_text(json.dumps({"runtimeOptions": {"includedFrameworks": [
            {"name": "Microsoft.NETCore.App", "version": "10.0.16"}]}}))
        payload = patch.object(disk.probe, "payload", side_effect=lambda _: self.runtime.copy() | {disk.LICENSE})
        self.addCleanup(payload.stop)
        payload.start()
        self.commands = []

        def fake(*args, **kwargs):
            self.commands.append(args)
            return subprocess.CompletedProcess(args, 0, stdout=b"arm64\n",
                stderr=("Identifier=" + disk.IDENTIFIER + "\nSignature=adhoc\n").encode())
        proc = patch.object(disk, "run", side_effect=fake)
        self.addCleanup(proc.stop)
        self.run_tool = proc.start()

    def test_self_contained_offline_publish(self):
        work = self.work
        disk.publish(work, {"DOTNET_ROOT": "/fixture"})
        args, kwargs = self.run_tool.call_args
        self.assertEqual(list(args[:len(disk.probe.OFFLINE)]), disk.probe.OFFLINE)
        self.assertIn("--no-restore", args)
        self.assertIn("osx-arm64", args)
        self.assertEqual(args[args.index("--self-contained") + 1], "true")
        self.assertEqual(kwargs["cwd"], work)

    def test_layout_and_link_targets(self):
        expected = disk.stage(self.build, self.app, {})
        seal = self.app / "Contents/_CodeSignature/CodeResources"
        seal.parent.mkdir()
        seal.write_text("fake")
        disk.verify(self.app, expected, False)
        base = self.app / disk.EXE.parent
        for path in ("Resources/banner/fixture.json", "Spirals/spiral.gif", "de/Sample.resources.dll",
                     "Localization/Languages/en.json", "libvlc/osx-arm64/lib/libvlc.dylib"):
            self.assertTrue((base / path).samefile(self.app / disk.RESOURCES / path))
        self.assertFalse((self.app / disk.RESOURCES / "profile").exists())
        self.assertTrue((self.app / disk.RESOURCES / "libhostfxr.dylib").samefile(base / "libhostfxr.dylib"))
        (base / "Resources").unlink()
        (base / "Resources").symlink_to(self.work)
        with self.assertRaisesRegex(disk.probe.ProbeError, "bad-link"):
            disk.verify(self.app, expected, False)

    def test_framework_dependent_or_partial_runtime_rejected(self):
        self.runtime.remove(Path("libhostpolicy.dylib"))
        with self.assertRaisesRegex(disk.probe.ProbeError, "incomplete-runtime"):
            disk.inventory(self.build)
        self.config.write_text('{"runtimeOptions": {}}')
        with self.assertRaisesRegex(disk.probe.ProbeError, "framework-dependent"):
            disk.inventory(self.build)

    def test_git_metadata_from_resource_globs_omitted(self):
        for rel in disk.SOURCE_METADATA:
            source = self.build / rel
            source.parent.mkdir(parents=True, exist_ok=True)
            source.touch()
        resource = Path("Resources/web/fuzz/fixture.json")
        (self.build / resource).write_bytes(b"{}")
        disk.stage(self.build, self.app, {})
        self.assertEqual((self.app / disk.RESOURCES / resource).read_bytes(), b"{}")
        self.assertFalse(any((self.app / disk.RESOURCES / p).exists() for p in disk.SOURCE_METADATA))

    def test_unlisted_hidden_resource_paths_rejected(self):
        for name in ("Models/.gitignore", "web/fuzz/.hidden", "web/.internal/.gitkeep"):
            rel = Path("Resources") / name
            source = self.build / rel
            source.parent.mkdir(parents=True, exist_ok=True)
            source.touch()
            self.assertIn(rel, disk.inventory(self.build))
            with self.assertRaisesRegex(disk.probe.ProbeError, "payload-path"):
                disk.destination(rel)

    def test_metadata_symlink_refused_before_filtering(self):
        link = self.build / "Resources/web/fuzz/.gitignore"
        link.parent.mkdir(parents=True)
        link.symlink_to(self.work)
        with self.assertRaisesRegex(disk.probe.ProbeError, "publish-link"):
            disk.inventory(self.build)

    def test_extra_symlink_refused(self):
        (self.build / "Resources/link").symlink_to(self.work)
        with self.assertRaisesRegex(disk.probe.ProbeError, "publish-link"):
            disk.inventory(self.build)

    def test_private_files_and_path_escape_refused(self):
        for path in ("../outside", "/absolute", "Resources/.env", "Resources/settings.json",
                     "Resources/private.p12", "Resources/native.dylib"):
            with self.subTest(path=path), self.assertRaises(disk.probe.ProbeError):
                disk.destination(Path(path))

    def test_lfs_placeholders_counted(self):
        (self.build / "Spirals/spiral.gif").write_bytes(b"version https://git-lfs.github.com/spec/v1\n")
        report = {}
        disk.stage(self.build, self.app, report)
        self.assertEqual(report["lfs_pointers"], 1)

    def test_no_signing_references_without_explicit_opt_in(self):
        refs = {"CCP_MAC_SIGN_IDENTITY": "0" * 40, "CCP_MAC_NOTARY_PROFILE": "dummy"}
        self.assertEqual(disk.options(refs), (None, None))
        self.assertEqual(disk.options(dict(CCP_MAC_SIGN="1")), (None, None))
        self.assertEqual(disk.options(dict(refs, CCP_MAC_SIGN="1")), ("0" * 40, None))
        both = dict(refs, CCP_MAC_SIGN="1", CCP_MAC_NOTARIZE="1")
        self.assertEqual(disk.options(both), ("0" * 40, "dummy"))
        for key in ("CI", "GITHUB_ACTIONS", "RUNNER_ENVIRONMENT", "TF_BUILD"):
            self.assertEqual(disk.options({**both, key: "true"}), (None, None))
        with self.assertRaises(disk.probe.ProbeError):
            disk.options(dict(both, CCP_MAC_NOTARY_PROFILE="--option"))

    def test_adhoc_nested_signatures_precede_outer_bundle(self):
        report = {}
        expected = disk.stage(self.build, self.app, report)
        def outer(app, row, initial):
            self.assertEqual(app, self.app)
            self.assertEqual(report["nested_signed"], 5)
            row["matches_initial_requirement"] = True
        with patch.object(disk.probe, "sign", side_effect=outer) as signing:
            disk.sign(self.app, expected, self.work, None, report)
            signing.assert_called_once()
        signed = [a for a in self.commands if "--sign" in a]
        self.assertEqual(len(signed), 5)
        self.assertTrue(str(signed[0][-1]).endswith("libvlc.dylib"))
        self.assertTrue(all(a[2:4] == ("-", "--timestamp=none") for a in signed))

    def test_rejected_submission_does_not_staple(self):
        self.run_tool.side_effect = None
        self.run_tool.return_value.stdout = b'{"status":"Invalid"}'
        with self.assertRaisesRegex(disk.probe.ProbeError, "notary-refused"):
            disk.notarize("fixture", "fixture", "dummy")
        self.assertEqual(self.run_tool.call_count, 1)

    def test_readonly_mount_detaches_on_launch_exception(self):
        folder = self.work / "scratch"
        folder.mkdir()
        with patch.object(os.path, "ismount", return_value=True), patch.object(os, "statvfs") as stats:
            stats.return_value.f_flag = os.ST_RDONLY
            with self.assertRaisesRegex(RuntimeError, "launch"):
                with disk.mounted(folder / disk.DMG) as app:
                    self.assertEqual(app.name, disk.APP)
                    raise RuntimeError("launch")
        self.assertIn("-readonly", self.commands[0])
        self.assertEqual(self.commands[-1][:2], ("hdiutil", "detach"))
        self.assertEqual(self.commands[-1][-1], app.parent)

    def test_writable_mount_rejected_and_detached(self):
        folder = self.work / "scratch"
        folder.mkdir()
        with patch.object(os.path, "ismount", return_value=True), patch.object(os, "statvfs") as stats:
            stats.return_value.f_flag = 0
            with self.assertRaisesRegex(disk.probe.ProbeError, "writable-mount"):
                with disk.mounted(folder / disk.DMG):
                    self.fail("writable volume was used")
        self.assertEqual(self.commands[-1][:2], ("hdiutil", "detach"))

    def test_offline_controller_launch_uses_the_mounted_app_without_a_runtime_override(self):
        output = self.work / "output"
        report = {}
        image = self.work / disk.DMG
        mounted_app = self.work / "readonly" / disk.APP
        def fake(*args, **kwargs):
            self.commands.append(args)
            if args[:2] == ("hdiutil", "create"):
                image.write_bytes(b"disk fixture")
            data = b"1" * 40 if args[:2] == ("git", "rev-parse") else b""
            return subprocess.CompletedProcess(args, 0, stdout=data)
        self.run_tool.side_effect = fake
        env = dict(DOTNET_ROOT="mock", DOTNET_ROOT_ARM64="mock", CCP_USERDATA_DIR="scratch")
        def stage(build, app, row):
            app.mkdir(parents=True)
            row["lfs_pointers"] = 1
            return {}
        with contextlib.ExitStack() as stack:
            replace = stack.enter_context
            replace(patch.dict(os.environ, {"CI": "true"}))
            replace(patch.object(disk.platform, "mac_ver", return_value=("15.8.3",)))
            replace(patch.object(disk.platform, "machine", return_value="arm64"))
            replace(patch.object(disk.probe, "environment", return_value=env))
            replace(patch.object(disk, "publish", return_value=self.build))
            replace(patch.object(disk, "stage", side_effect=stage))
            replace(patch.object(disk, "sign"))
            verify = replace(patch.object(disk, "verify"))
            inspect = replace(patch.object(disk.probe, "verify_deployment"))
            digest = replace(patch.object(disk, "fingerprint", return_value={"assembly_sha256": "fixture"}))
            replace(patch.object(disk, "mounted", return_value=contextlib.nullcontext(mounted_app)))
            launch = replace(patch.object(disk.probe, "launch"))
            disk.package(self.work, output, report)
        inspect.assert_called_once_with(self.app, {}, report)
        self.assertEqual([c.args[0] for c in digest.call_args_list], [self.app, mounted_app])
        self.assertEqual(launch.call_args.args[0], mounted_app)
        self.assertEqual(launch.call_args.args[1], {"CCP_USERDATA_DIR": "scratch"})
        self.assertEqual([c.args[0] for c in verify.call_args_list], [self.app, mounted_app, mounted_app])
        self.assertFalse(any(c[0] in ("codesign", "xcrun") for c in self.commands))
        self.assertEqual(report["result"], "pass")
        self.assertTrue((output / disk.APP).is_dir())
        self.assertTrue((output / disk.DMG).is_file())

    def test_diagnostics_do_not_serialize_commands_or_stderr(self):
        output = self.work / "output"
        failure = subprocess.CalledProcessError(13, ["example", "private-argument"], stderr=b"private-diagnostic")
        previous = os.umask(0o077)
        self.addCleanup(os.umask, previous)
        with patch.object(disk, "package", side_effect=failure), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(disk.main(output), 1)
        self.assertEqual([p.name for p in output.iterdir()], ["evidence.json"])
        report = (output / "evidence.json").read_text()
        self.assertNotIn("private", report)
        self.assertEqual(json.loads(report)["exit"], 13)


if __name__ == "__main__":
    unittest.main()
