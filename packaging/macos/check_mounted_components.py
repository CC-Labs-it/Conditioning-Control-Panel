"""Verify the sealed arm64 client libraries on the exact image built by this job."""
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import package_disk as disk
from probe_bundle import EXE, IDENTIFIER, NAME, RESOURCES, ProbeError, require, run

# Symbols from the pinned SDK packages and the three in-tree desktop helpers.
# Inspect their Mach-O exports without loading a model or opening a device.
FEATURES = {
    "libvosk.dylib": ("vosk_model_new", "vosk_recognizer_new_grm",
                      "vosk_recognizer_accept_waveform", "vosk_recognizer_final_result"),
    "libsherpa-onnx-c-api.dylib": ("SherpaOnnxGetVersionStr", "SherpaOnnxCreateKeywordSpotter",
                                  "SherpaOnnxCreateVoiceActivityDetector"),
    "libonnxruntime.dylib": ("OrtGetApiBase",),
    "libonnxruntime.1.24.4.dylib": ("OrtGetApiBase",),
    "libOpenCvSharpExtern.dylib": ("core_Mat_new1",),
    "libSkiaSharp.dylib": ("sk_version_get_milestone",),
    "libCCPDesktopCapture.dylib": tuple("ccp_desktop_" + s for s in ("allowed", "start", "status", "copy", "stop")),
    "libCCPWallpaper.dylib": tuple("ccp_wallpaper_" + s for s in ("open", "present", "visible", "close", "external_power", "space_version")),
    "libCCPWebFilter.dylib": ("ccp_web_attach", "ccp_web_document"),
}


def physical(path, root):
    require(path.is_file() and not path.is_symlink() and
            path.resolve(strict=True) == path and path.is_relative_to(root), "physical-file")
    return path


def digest(path):
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            value.update(chunk)
    return value.hexdigest()


def inspect(app):
    require(app.resolve(strict=True) == app, "app-link")
    count = 0
    for name, symbols in FEATURES.items():
        lib = physical(app / EXE.parent / name, app)
        link = app / RESOURCES / name
        require(link.is_symlink() and os.readlink(link) == "../MacOS/" + name and link.samefile(lib),
                "native-alias")
        require(b"arm64" in run("lipo", "-archs", lib).stdout.split(), "missing-arm64")
        run("codesign", "--verify", "--strict", "--all-architectures", lib)
        published = set(run("xcrun", "nm", "-arch", "arm64", "-g", "-U", "-j", lib).stdout.splitlines())
        require(all(("_" + symbol).encode() in published for symbol in symbols), "native-export-" + name)
        count += len(symbols)

    native = app / EXE.parent
    speech = native / "libonnxruntime.1.24.4.dylib"
    vision = native / "libonnxruntime.dylib"
    require(not speech.samefile(vision) and digest(speech) != digest(vision), "onnx-collision")
    deps = run("xcrun", "otool", "-arch", "arm64", "-L", native / "libsherpa-onnx-c-api.dylib").stdout
    linked = [line.strip().split()[0] for line in deps.splitlines() if line.startswith((b" ", b"\t"))
              and b"libonnxruntime" in line]
    require(len(linked) == 1 and linked[0] in
            {prefix + speech.name.encode() for prefix in (b"@rpath/", b"@loader_path/", b"@executable_path/")},
            "sherpa-dependency")
    return count


def check(output):
    require(output.is_absolute() and output.resolve(strict=True) == output, "output-link")
    report = json.loads(physical(output / "evidence.json", output).read_bytes())
    sha = run("git", "rev-parse", "--verify", "HEAD").stdout.decode().strip()
    require(re.fullmatch("[0-9a-f]{40}", sha) and report.get("commit") == sha and
            report.get("result") == "pass" and report.get("stage") == "complete" and
            report.get("identifier") == IDENTIFIER and report.get("arch") == "arm64" and
            report.get("signing") == "ad-hoc" and report.get("notarization") == "skipped", "package-evidence")
    image = physical(output / disk.DMG, output)
    require(digest(image) == report.get("dmg_sha256"), "disk-digest")
    run("hdiutil", "verify", image, timeout=600)
    with disk.mounted(image) as app:
        require(app == app.resolve(strict=True), "unexpected-mount")
        physical(app / EXE, app)
        physical(app / RESOURCES / (NAME + ".dll"), app)
        require(all(report.get(k) == v for k, v in disk.fingerprint(app).items()), "entry-digest")
        run("codesign", "--verify", "--deep", "--strict", app, timeout=180)
        count = inspect(app)
    print(f"COMPONENTS sha={sha} dylibs={len(FEATURES)} exports={count} onnx=distinct mounted=readonly")


if __name__ == "__main__":
    try:
        require(os.getenv("RUNNER_ENVIRONMENT") == "github-hosted" and os.getenv("GITHUB_ACTIONS") == "true"
                and os.getenv("GITHUB_REPOSITORY") == "CC-Labs-it/Conditioning-Control-Panel"
                and sys.platform == "darwin" and platform.machine() == "arm64", "host")
        check(Path(os.environ["RUNNER_TEMP"]).resolve(strict=True) / "ccp-disk")
    except ProbeError as error:
        sys.exit("COMPONENTS failed " + str(error))
    except Exception as error:
        sys.exit("COMPONENTS failed " + type(error).__name__)
