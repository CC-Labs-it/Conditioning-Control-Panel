"""Build a self-contained Apple silicon app and verify its offline launch from a read-only DMG."""
import contextlib
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import unicodedata

sys.path.insert(0, str(Path(__file__).resolve().parent))
import probe_bundle as probe
from probe_bundle import EXE, IDENTIFIER, LICENSE, NAME, PLIST, RESOURCES, SOURCE, require, run

APP = NAME + ".app"
DMG = NAME + "-osx-arm64.dmg"
DATA = ("Resources", "assets", "LockedMod", "Spirals", "models")
# Content globs also publish these repository files. Keep every other dot path
# subject to the same rejection in destination(), even under Models and web.
SOURCE_METADATA = {Path("Resources") / name for name in (
    "Models/sherpa-kws/.gitignore", "Models/silero-vad/.gitignore", "Models/vosk/.gitignore",
    "web/fuzz/.gitignore", "web/fuzz/.gitattributes", "web/fuzz/assets/documentary/.gitattributes",
    "sounds/braindrain/.gitkeep")}
VLC = Path("libvlc/osx-arm64/lib")
JIT = {"com.apple.security.cs.allow-jit": True}


def options(env):
    # These are references to existing keychain entries. Never import or export a key.
    if any(key in env for key in ("CI", "GITHUB_ACTIONS", "RUNNER_ENVIRONMENT", "TF_BUILD")):
        return None, None
    if env.get("CCP_MAC_SIGN") != "1" or not env.get("CCP_MAC_SIGN_IDENTITY"):
        return None, None
    identity = env["CCP_MAC_SIGN_IDENTITY"]
    require(re.fullmatch(r"[a-fA-F0-9]{40}", identity), "signing-reference")
    profile = env.get("CCP_MAC_NOTARY_PROFILE") if env.get("CCP_MAC_NOTARIZE") == "1" else None
    if profile:
        require(re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._-]{0,99}", profile), "notary-reference")
    return identity, profile or None


def publish(work, env):
    # Restore the RID and self-contained runtime packs separately before going offline.
    project = (Path(NAME) / (NAME + ".csproj")).resolve(strict=True)
    build = work / "publish"
    dotnet = Path(env["DOTNET_ROOT"]) / "dotnet"
    run(*probe.OFFLINE, dotnet, "publish", project, "--no-restore", "--disable-build-servers",
        "-c", "Release", "-r", "osx-arm64", "--self-contained", "true", "-o", build,
        "-p:PublishSingleFile=false", "-p:PublishTrimmed=false", "-p:PublishReadyToRun=false",
        "-p:UseSharedCompilation=false", "-m:1", cwd=work, env=env, timeout=900)
    return build


def inventory(build):
    require(not build.is_symlink() and os.access(build / NAME, os.X_OK), "publish-host")
    paths = list(build.rglob("*"))
    require(not any(p.is_symlink() for p in paths), "publish-link")
    config = json.loads((build / (NAME + ".runtimeconfig.json")).read_bytes())["runtimeOptions"]
    require(any(f.get("name") == "Microsoft.NETCore.App" and f["version"].startswith("10.")
                for f in config.get("includedFrameworks", ())), "framework-dependent")
    files = probe.payload(build)
    required = ("libhostfxr.dylib", "libhostpolicy.dylib", "libcoreclr.dylib", "libclrjit.dylib",
                "System.Private.CoreLib.dll", "System.Runtime.dll", str(VLC / "libvlc.dylib"))
    require(all(Path(name) in files for name in required), "incomplete-runtime")
    if (build / "createdump").is_file():
        files.add(Path("createdump"))
    for source in paths:
        rel = source.relative_to(build)
        if source.is_dir() or rel in SOURCE_METADATA:
            continue
        if rel.name in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT") and len(rel.parts) == 1:
            files.add(rel)
        if rel.parts[0] in DATA or (len(rel.parts) == 2 and rel.name.endswith(".resources.dll")
                                    and re.fullmatch(r"[a-z]{2,3}(-[A-Za-z0-9]+)*", rel.parts[0])):
            files.add(rel)
    require(any(p.parts[0] == "Resources" for p in files) and Path("Spirals/spiral.gif") in files,
            "missing-assets")
    return files


def links(expected):
    aliases = probe.runtime_links(expected)
    for path in expected:
        if path.is_relative_to(RESOURCES) and path.parent != RESOURCES:
            name = path.relative_to(RESOURCES).parts[0]
            aliases[EXE.parent / name] = "../Resources/" + name
    return aliases


def destination(rel):
    require(not rel.is_absolute() and rel.parts and not any(p.startswith(".") for p in rel.parts),
            "payload-path")
    require(rel.suffix.lower() not in (".key", ".pfx", ".p12", ".pem", ".mobileprovision", ".env") and
            rel.name.lower() not in ("auth_token.dat", "settings.json"), "private-file")
    if len(rel.parts) == 1 and (rel.name in (NAME, "createdump") or rel.suffix == ".dylib"):
        return EXE.parent / rel
    if rel.suffix == ".dylib":
        require(rel.is_relative_to(VLC), "unexpected-native")
    return RESOURCES / rel


def stage(build, app, report):
    files = inventory(build)
    report["omitted_non_arm64"] = sum(Path(p.name) not in files for p in build.glob("*.dylib"))
    report["lfs_pointers"] = 0
    expected = {PLIST, Path("Contents/_CodeSignature/CodeResources")}
    for rel in sorted(files):
        target = destination(rel)
        source = LICENSE if rel == LICENSE else build / rel
        require(source.is_file() and source.resolve() == source.absolute(), "payload-source")
        if source.stat().st_size <= 1024:
            report["lfs_pointers"] += int(source.read_bytes().startswith(b"version https://git-lfs.github.com/spec/v1"))
        expected.add(target)
        dest = app / target
        dest.parent.mkdir(parents=True, exist_ok=True)
        require(not dest.exists(), "payload-collision")
        shutil.copy(source, dest)
    for link, value in links(expected).items():
        (app / link).symlink_to(value)
    shutil.copyfile(SOURCE / PLIST.name, app / PLIST)
    meta = plistlib.loads((app / PLIST).read_bytes())
    require(meta["CFBundleIdentifier"] == IDENTIFIER and meta["CFBundleExecutable"] == NAME and
            meta["LSMinimumSystemVersion"] == "15.0", "bundle-metadata")
    require(run("lipo", "-archs", app / EXE).stdout.strip() == b"arm64", "host-architecture")
    require(b"CCP.Avalonia.dll\0" in (app / EXE).read_bytes(), "apphost-entry-point")
    return expected


def sign(app, expected, work, identity, report):
    nested = [p for p in expected if p.suffix == ".dylib" or p == EXE.parent / "createdump"]
    args = ("--sign", identity, "--timestamp", "--options", "runtime") if identity else (
        "--sign", "-", "--timestamp=none")
    report["nested_signed"] = 0
    for rel in sorted(nested, key=lambda p: (-len(p.parts), str(p))):
        lib = app / rel
        require(b"arm64" in run("lipo", "-archs", lib).stdout.split(), "nested-architecture")
        if run("codesign", "-d", lib, check=False).returncode == 0:
            run("codesign", "--remove-signature", lib)
        run("codesign", *args, lib, timeout=90)
        run("codesign", "--verify", "--strict", "--all-architectures", lib)
        report["nested_signed"] += 1
    if identity:
        entitlements = work / "entitlements.plist"
        entitlements.write_bytes(plistlib.dumps(JIT))
        run("codesign", "--force", *args, "--entitlements", entitlements, app, timeout=180)
        require(plistlib.loads(run("codesign", "-d", "--entitlements", "-", app).stdout) == JIT,
                "unexpected-entitlements")
    else:
        row = {"id": IDENTIFIER}
        probe.sign(app, row, None)
        require(row["matches_initial_requirement"], "adhoc-requirement")


def fingerprint(app):
    # The signed apphost seals the resources. Also name the managed assembly explicitly in evidence.
    return {key: hashlib.sha256((app / path).read_bytes()).hexdigest() for key, path in (
        ("apphost_sha256", EXE), ("assembly_sha256", RESOURCES / (NAME + ".dll")))}


def verify(app, expected, signed):
    paths = list(app.rglob("*"))
    aliases = links(expected)
    require({p.relative_to(app) for p in paths if p.is_symlink()} == aliases.keys(), "unexpected-link")
    for link, value in aliases.items():
        path = app / link
        require(os.readlink(path) == value and path.resolve(strict=True).is_relative_to(app.resolve()), "bad-link")
    probe.check_links(app, expected)
    # HFS+ stores decomposed Unicode names. Compare the same normalization on both sides.
    names = [unicodedata.normalize("NFC", str(p.relative_to(app))) for p in paths
             if not p.is_symlink() and not p.is_dir()]
    require(len(names) == len(expected) and set(names) == {unicodedata.normalize("NFC", str(p)) for p in expected},
            "bundle-inventory")
    require((app / RESOURCES / LICENSE).read_bytes() == LICENSE.read_bytes(), "license-bytes")
    run("codesign", "--verify", "--deep", "--strict", app, timeout=180)
    details = run("codesign", "-dv", "--verbose=4", app).stderr.decode().splitlines()
    require("Identifier=" + IDENTIFIER in details and
            any(line.startswith("Authority=Developer ID Application:") if signed else line == "Signature=adhoc"
                for line in details), "signature-kind")


def verify_features(build, app, report):
    # Inspect the mounted binaries without loading them or requesting screen access.
    models = Path("models/v5")
    ocr = (build / models).is_dir()
    capture = ("allowed", "start", "status", "copy", "stop")
    for name, key, required in (
            ("libCCPDesktopCapture.dylib", "mounted_capture_exports", {"_ccp_desktop_" + s for s in capture}),
            ("libonnxruntime.dylib", "mounted_onnx_exports", {"_OrtGetApiBase"})):
        report[key] = 0
        if not (build / name).is_file():
            continue
        lib = app / EXE.parent / name
        alias = app / RESOURCES / name
        require(lib.is_file() and alias.is_symlink() and alias.samefile(lib), "mounted-native")
        require(b"arm64" in run("lipo", "-archs", lib).stdout.split(), "mounted-architecture")
        exports = run("xcrun", "nm", "-arch", "arm64", "-g", "-U", "-j", lib).stdout.splitlines()
        require(all(symbol.encode() in exports for symbol in required), "mounted-exports")
        report[key] = len(required)

    report["mounted_ocr_files"] = 0
    if not ocr:
        return
    require(report["mounted_onnx_exports"] == 1, "missing-ocr-runtime")
    # Match the exact NuGet content glob and the three extra language pairs.
    manifest = json.loads((Path(NAME) / "obj/project.assets.json").read_bytes())
    rapid = {Path(p).name for package, data in manifest["libraries"].items()
             if package.lower().startswith("rapidocrnet/") for p in data["files"] if Path(p).parent == models}
    require(sum(p.endswith(".onnx") for p in rapid) >= 3 and any(p.endswith(".txt") for p in rapid),
            "ocr-package-models")
    required = rapid | {"ch_PP-OCRv5_rec_mobile.onnx", "ppocrv5_dict.txt", "korean_PP-OCRv5_rec_mobile.onnx",
                        "ppocrv5_korean_dict.txt", "eslav_PP-OCRv5_rec_mobile.onnx", "ppocrv5_eslav_dict.txt"}
    for name in sorted(required):
        rel = models / name
        source, mounted_file = build / rel, app / RESOURCES / rel
        require(source.is_file() and mounted_file.is_file(), "missing-ocr-file")
        data = mounted_file.read_bytes()
        header = data[:64].removeprefix(b"\xef\xbb\xbf")
        require(header and not header.startswith((b"version https://git-lfs.", b"version https://hawser."))
                and (rel.suffix != ".onnx" or len(data) > 1024), "ocr-placeholder")
        require(data == source.read_bytes(), "mounted-ocr-content")
        report["mounted_ocr_files"] += 1


def notarize(upload, target, profile):
    result = run("xcrun", "notarytool", "submit", upload, "--keychain-profile", profile,
                 "--output-format", "json", "--wait", "--timeout", "20m", timeout=1260)
    require(json.loads(result.stdout).get("status") == "Accepted", "notary-refused")
    run("xcrun", "stapler", "staple", target, timeout=120)
    run("xcrun", "stapler", "validate", target, timeout=120)


@contextlib.contextmanager
def mounted(image):
    # Outside the recursive scratch cleanup. An interrupted detach must never
    # cause a recursive deletion on an attached volume.
    mount = Path(tempfile.mkdtemp(prefix="ccp-disk-", dir=image.parent.parent)).resolve()
    try:
        run("hdiutil", "attach", "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", mount, image, timeout=120)
        require(os.path.ismount(mount) and os.statvfs(mount).f_flag & os.ST_RDONLY, "writable-mount")
        yield mount / APP
    finally:
        if os.path.ismount(mount):
            run("hdiutil", "detach", mount, timeout=120)
        if mount.exists():
            mount.rmdir()


def package(work, output, report):
    version = platform.mac_ver()[0]
    require(platform.machine() == "arm64" and version and int(version.split(".")[0]) >= 15, "platform")
    identity, profile = options(os.environ)
    sha = run("git", "rev-parse", "--verify", "HEAD").stdout.decode().strip()
    require(re.fullmatch("[0-9a-f]{40}", sha), "revision")
    run("git", "diff", "--quiet", "HEAD", "--")
    require(not run("git", "ls-files", "--others", "--exclude-standard", "--",
                    "Assets", "ConditioningControlPanel", NAME, "CCP.Core", SOURCE).stdout, "untracked-files")
    require(not run("git", "ls-files", "--others", "--ignored", "--exclude-standard", "--",
                    "Assets", "ConditioningControlPanel/assets", "ConditioningControlPanel/LockedMod/overrides",
                    "CCP.Core/Localization", NAME + "/ThirdPartyNotices").stdout, "ignored-content")
    report.update(commit=sha, macos=version, arch="arm64", identifier=IDENTIFIER, stage="publish",
                  signing="developer-id" if identity else "ad-hoc", notarization="pending" if profile else "skipped")
    env = probe.environment(work, report)
    panel = None
    if os.getenv("CCP_MAC_MOUNTED_PANEL") == "1":
        require(not identity and not profile and os.getenv("GITHUB_ACTIONS") == "true"
                and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted", "mounted-panel-host")
        helper = work / "CaptureWindow"
        run("/usr/bin/xcrun", "--sdk", "macosx", "clang", "-arch", "arm64", "-mmacosx-version-min=15.0",
            "-fobjc-arc", "-Wall", "-framework", "Foundation", "-framework", "CoreGraphics",
            "-framework", "ImageIO", "CCP.MacSmoke/CaptureWindow.m", "-o", helper)
        panel = helper, work / "main-window.png"
    build = publish(work, env)
    folder = work / "volume"
    app, image = folder / APP, work / DMG
    report["stage"] = "layout"
    expected = stage(build, app, report)
    require(not identity or report["lfs_pointers"] == 0, "incomplete-signing-input")
    report["stage"] = "sign"
    sign(app, expected, work, identity, report)
    verify(app, expected, bool(identity))
    if profile:
        report["stage"] = "notarize-app"
        archive = work / "submission.zip"
        run("ditto", "-c", "-k", "--keepParent", app, archive, timeout=600)
        notarize(archive, app, profile)
        verify(app, expected, True)

    hashes = fingerprint(app)
    report.update(hashes)
    report["stage"] = "disk-image"
    run("hdiutil", "create", "-format", "UDZO", "-fs", "HFS+", "-volname", NAME,
        "-srcfolder", folder, image, timeout=1200)
    if identity:
        run("codesign", "--sign", identity, "--timestamp", image, timeout=180)
    if profile:
        report["stage"] = "notarize-dmg"
        notarize(image, image, profile)
        report["notarization"] = "stapled"
    if identity:
        run("codesign", "--verify", "--strict", image, timeout=180)
    report["stage"] = "verify-disk-image"
    run("hdiutil", "verify", image, timeout=600)
    with mounted(image) as copy:
        verify(copy, expected, bool(identity))
        require(fingerprint(copy) == hashes, "mounted-payload")
        verify_features(build, copy, report)
        report.update(stage="mounted-launch", launch={})
        for name in ("DOTNET_ROOT", "DOTNET_ROOT_ARM64"):
            env.pop(name, None)
        probe.launch(copy, env, report["launch"], panel)
        report["stage"] = "verify-after-exit"
        verify(copy, expected, bool(identity))
    digest = hashlib.sha256()
    with image.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    report.update(dmg_sha256=digest.hexdigest(), stage="export")
    export = work / "export"
    export.mkdir()
    if panel:
        image_file = panel[1]
        require(not image_file.is_symlink() and hashlib.sha256(image_file.read_bytes()).hexdigest()
                == report["launch"]["png_sha256"], "mounted-panel-integrity")
        image_file.rename(export / "main-window.png")
    app.rename(export / APP)
    image.rename(export / DMG)
    export.rename(output)
    report.update(stage="complete", result="pass")


def main(output):
    os.umask(0o077)
    report = dict(result="fail", stage="preflight")
    if (not output.is_absolute() or output.is_symlink() or output.exists() or
            not output.parent.is_dir() or output.resolve().is_relative_to(Path.cwd())):
        return 2
    try:
        with tempfile.TemporaryDirectory(prefix="ccp-package-", dir=output.parent.resolve()) as tmp:
            package(Path(tmp), output, report)
    except probe.ProbeError as error:
        report["error"] = str(error)
    except Exception as error:
        report["result"] = "fail"
        report["error"] = type(error).__name__
        if isinstance(error, subprocess.CalledProcessError):
            report["exit"] = error.returncode
            if report["stage"] == "publish":
                codes = re.findall(rb"\berror ((?:MSB|NETSDK|CS|NU)\d{4,5})\b", error.stdout or b"")
                report["build_errors"] = sorted({item.decode() for item in codes})[:8]
    if report["result"] != "pass" and report["stage"] != "complete":
        output.mkdir()
    with (output / "evidence.json").open("x") as stream:
        json.dump(report, stream, indent=2)
        stream.write("\n")
    print(f"Mac package {report['result']} at {report['stage']}")
    return int(report["result"] != "pass")


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, probe.cancelled)
    os.environ.update(GIT_LFS_SKIP_SMUDGE="1", GIT_NO_LAZY_FETCH="1")
    sys.exit(main(Path(sys.argv[1])) if len(sys.argv) == 2 else 2)
