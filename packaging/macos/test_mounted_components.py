"""Synthetic sealed-layout tests. Never call Apple tools or load a real library."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_mounted_components as check


class MountedParts(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.app = Path(tmp.name).resolve() / "App"
        self.res = self.app / check.RESOURCES
        self.native = self.app / check.EXE.parent
        self.res.mkdir(parents=True)
        self.native.mkdir()
        for name in check.FEATURES:
            (self.native / name).write_bytes(name.encode())
            (self.res / name).symlink_to("../MacOS/" + name)
        self.arch = b"arm64 x86_64\n"
        self.exports = {k: ["_" + s for s in v] for k, v in check.FEATURES.items()}
        self.link = b"\t@rpath/libonnxruntime.1.24.4.dylib (compatibility version 1.0.0)\n"
        fake = patch.object(check, "run", side_effect=self.invoke)
        self.addCleanup(fake.stop)
        fake.start()
        self.signed = []

    def invoke(self, *args):
        path = args[-1]
        if args[:2] == ("xcrun", "nm"):
            result = "\n".join(self.exports[path.name]).encode()
        elif args[:2] == ("xcrun", "otool"):
            result = self.link
        elif args[0] == "lipo":
            result = self.arch
        elif args[0] == "codesign":
            self.assertEqual(args[1:-1], ("--verify", "--strict", "--all-architectures"))
            self.signed.append(path.name)
            result = b""
        else:
            raise AssertionError("Unexpected tool")
        return subprocess.CompletedProcess(args, 0, stdout=result)

    def test_exact_native_exports_and_signatures(self):
        self.assertEqual(24, check.inspect(self.app))
        self.assertCountEqual(self.signed, check.FEATURES)

    def test_intel_only_does_not_count(self):
        self.arch = b"x86_64\n"
        with self.assertRaisesRegex(check.ProbeError, "missing-arm64"):
            check.inspect(self.app)

    def test_a_partial_camera_library_is_rejected(self):
        self.exports["libOpenCvSharpExtern.dylib"] = ["_core_Mat_new10"]
        with self.assertRaisesRegex(check.ProbeError, "native-export"):
            check.inspect(self.app)

    def test_missing_wallpaper_close_is_rejected(self):
        self.exports["libCCPWallpaper.dylib"].remove("_ccp_wallpaper_close")
        with self.assertRaisesRegex(check.ProbeError, "native-export"):
            check.inspect(self.app)

    def test_the_resource_alias_must_resolve_to_the_matching_signed_file(self):
        alias = self.res / "libvosk.dylib"
        alias.unlink()
        alias.symlink_to("../MacOS/libSkiaSharp.dylib")
        with self.assertRaisesRegex(check.ProbeError, "native-alias"):
            check.inspect(self.app)

    def test_identical_onnx_payloads_are_rejected(self):
        speech = self.native / "libonnxruntime.1.24.4.dylib"
        speech.write_bytes((self.native / "libonnxruntime.dylib").read_bytes())
        with self.assertRaisesRegex(check.ProbeError, "onnx-collision"):
            check.inspect(self.app)

    def test_reject_an_extra_missing_or_foreign_dependency(self):
        good = self.link
        for library in (b"", good + good, b"\t@rpath/libonnxruntime.dylib\n",
                        b"\t/tmp/libonnxruntime.1.24.4.dylib\n"):
            self.link = library
            with self.assertRaisesRegex(check.ProbeError, "sherpa-dependency"):
                check.inspect(self.app)


if __name__ == "__main__":
    unittest.main()
