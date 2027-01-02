"""Package the same checkout's CI Release output and stop at its existing splash."""
import ctypes as ct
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
import time
import zipfile

SOURCE = Path("packaging/macos")
NAME = "CCP.Avalonia"
BUILD = Path(NAME) / "bin/Release/net10.0/osx-arm64"
EXE = Path("Contents/MacOS") / NAME
PLIST = Path("Contents/Info.plist")
LICENSE = Path("LICENSE")
RESOURCES = Path("Contents/Resources")
LINK = EXE.parent / "Localization"
TARGET = "../Resources/Localization"
IDENTIFIER = "invalid.example.ccp.bundleprobe"
FLAGS = {"OfflineMode": True, "GentleVisuals": True}
OFFLINE = ["/usr/bin/sandbox-exec", "-p", "(version 1) (allow default) (deny network*)"]


class ProbeError(Exception):
    """Only fixed check names are safe to export."""


def require(condition, check):
    if not condition:
        raise ProbeError(check)


def run(*args, env=None, cwd=None, check=True, timeout=30):
    return subprocess.run(args, env=env, cwd=cwd, stdin=subprocess.DEVNULL, capture_output=True,
                          check=check, timeout=timeout)


def environment(work, report):
    dotnet = Path(shutil.which("dotnet") or "").resolve(strict=True)
    require(dotnet.is_file(), "missing-sdk")
    home = work / "home"
    (home / "ccp").mkdir(parents=True)
    (home / "tmp").mkdir()
    env = dict(PATH="/usr/bin:/bin:/usr/sbin:/sbin", HOME=str(home), CFFIXED_USER_HOME=str(home),
               TMPDIR=str(home / "tmp") + "/", DOTNET_ROOT=str(dotnet.parent),
               DOTNET_ROOT_ARM64=str(dotnet.parent), DOTNET_EnableDiagnostics="0",
               DOTNET_CLI_HOME=str(home), DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
               CCP_USERDATA_DIR=str(home / "ccp"))
    # The combined runner also has SDK 11. Scope selection to this scratch directory.
    (work / "global.json").write_text('{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}')
    result = run(*OFFLINE, dotnet, "--version", cwd=work, env=env)
    clean = re.sub(r"\x1b\[[0-?]*[ -/]*[@-~]", "", result.stdout.decode("utf-8-sig", "replace"))
    versions = {v.strip() for v in clean.splitlines() if re.fullmatch(r"[0-9]{1,2}\.[0-9]{1,2}\.[0-9]{3}", v.strip())}
    require(versions, "sdk-version-missing")
    require(len(versions) == 1, "sdk-version-ambiguous")
    report["sdk"] = versions.pop()
    require(report["sdk"].startswith("10.0."), "sdk-version-mismatch")
    return env


def payload(build):
    deps = NAME + ".deps.json"
    config = NAME + ".runtimeconfig.json"
    manifest = json.loads((build / deps).read_bytes())
    target = manifest["runtimeTarget"]["name"]
    require(target == ".NETCoreApp,Version=v10.0/osx-arm64", "release-rid")
    files = {Path(p) for p in (NAME, deps, config, "CCP.Avalonia.dll", "CCP.Core.dll")}
    for package in manifest["targets"][target].values():
        for path in package.get("runtime", {}):
            if path.endswith(".dll"):
                files.add(Path(Path(path).name))
    # RID builds flatten native libraries. Some transitive targets also copy Intel-only code.
    for lib in build.glob("*.dylib"):
        require(not lib.is_symlink(), "native-link")
        if b"arm64" in run("lipo", "-archs", lib).stdout.split():
            files.add(Path(lib.name))
    require(Path("libAvaloniaNative.dylib") in files, "missing-native-backend")
    require(Path("libSkiaSharp.dylib") in files, "missing-native-skia")
    vlc = build / "libvlc/osx-arm64/lib"
    if vlc.is_dir():
        for lib in vlc.rglob("*.dylib"):
            require(lib.is_file() and not lib.is_symlink(), "vlc-link")
            files.add(lib.relative_to(build))
        for name in ("libvlc.dylib", "libvlccore.dylib", "vlc/plugins/libvmem_plugin.dylib",
                     "vlc/plugins/libauhal_plugin.dylib"):
            require((vlc / name).relative_to(build) in files, "incomplete-vlc")
    for pattern in ("Localization/Languages/*.json", "ThirdPartyNotices/*.txt"):
        files.update(p.relative_to(build) for p in build.glob(pattern))
    require(Path("Localization/Languages/en.json") in files, "missing-localization")
    require(all(Path("ThirdPartyNotices", n) in files for n in ("FluentIcons.txt", "NLayer.txt")), "missing-notices")
    return files | {LICENSE}


def runtime_links(expected):
    # .NET resolves the managed entry point and configuration beside the apphost.
    # Apple seals non-Mach-O files as data under Resources (TN2206, Nested Code).
    links = {LINK: TARGET}
    for path in expected:
        if path.parent == RESOURCES and path.suffix in (".dll", ".json"):
            links[EXE.parent / path.name] = "../Resources/" + path.name
        elif path.parent == EXE.parent and path.suffix == ".dylib":
            # .NET may probe beside the resolved assembly in Resources. Keep one
            # signed native file in MacOS and preserve the private VLC plugin tree.
            links[RESOURCES / path.name] = "../MacOS/" + path.name
    return links


def stage(app, report):
    require(os.access(BUILD / NAME, os.X_OK), "release-apphost-missing")
    files = payload(BUILD)
    expected = {PLIST, Path("Contents/_CodeSignature/CodeResources")}
    for path in files:
        root = Path.cwd() if path == LICENSE else BUILD
        src = root / path
        require(src.is_file() and src.resolve() == root.resolve() / path, "build-file")
        folder = EXE.parent if path == Path(NAME) or (path.suffix == ".dylib" and len(path.parts) == 1) else RESOURCES
        expected.add(folder / path)
        dest = app / folder / path
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy(src, dest)
    for link, target in runtime_links(expected).items():
        (app / link).symlink_to(target, target_is_directory=link == LINK)
    check_links(app, expected)
    shutil.copyfile(SOURCE / PLIST.name, app / PLIST)
    require(run("lipo", "-archs", app / EXE).stdout.strip() == b"arm64", "host-architecture")
    require(b"CCP.Avalonia.dll\0" in (app / EXE).read_bytes(), "apphost-entry-point")
    report["assembly_sha256"] = hashlib.sha256((BUILD / "CCP.Avalonia.dll").read_bytes()).hexdigest()
    report["nested_signed"] = 0
    natives = (app / p for p in expected if p.suffix == ".dylib")
    for lib in sorted(natives, key=lambda p: (-len(p.parts), str(p))):
        require(lib.is_file() and not lib.is_symlink(), "native-link")
        if run("codesign", "-d", lib, check=False).returncode == 0:
            run("codesign", "--remove-signature", lib)
        run("codesign", "--sign", "-", "--timestamp=none", lib)
        run("codesign", "--verify", "--strict", "--all-architectures", lib)
        report["nested_signed"] += 1
    return expected


def sign(app, row, initial):
    host = app / EXE
    display = run("codesign", "--display", "--verbose=4", host, check=False)
    if display.returncode:
        require(b"not signed at all" in display.stderr, "apphost-inspection")
    else:
        require(b"Signature=adhoc" in display.stderr.splitlines() or b"(adhoc,linker-signed)" in display.stderr,
                "unexpected-apphost-signature")
        run("codesign", "--remove-signature", host)
    row["apphost_stripped"] = display.returncode == 0
    run("codesign", "--sign", "-", "--timestamp=none", app)
    run("codesign", "--verify", "--deep", "--strict", app)
    display = run("codesign", "-dv", "--verbose=4", app).stderr.decode()
    require("Signature=adhoc" in display.splitlines(), "signature-kind")
    digest = re.search(r"^CDHash=([0-9a-f]{40})$", display, re.M)
    require(digest and "Identifier=" + row["id"] in display.splitlines(), "signing-id")
    entitlements = run("codesign", "-d", "--entitlements", "-", app).stdout
    require(not entitlements or plistlib.loads(entitlements) == {}, "entitlements")
    row.update(signature="verified-adhoc", cdhash=digest[1], entitlements=[])

    # Control the requirement check against the very build that supplied it.
    if initial is None:
        result = run("codesign", "-d", "-r-", app)
        dr = re.search(rb"^(?:# )?designated => (.+)$", result.stdout + result.stderr, re.M)
        require(dr, "designated-requirement")
        initial = dr[1].decode()
    match = run("codesign", "--verify", "--strict", "-R=" + initial, app, check=False)
    require(match.returncode in (0, 3), "requirement-check")
    row["matches_initial_requirement"] = match.returncode == 0
    return initial


def is_splash(pid, owner, width, height, alpha):
    # SplashScreen.axaml is 400 x 215 points, frameless, non-resizable and topmost.
    return owner == pid and abs(width - 400) <= 1 and abs(height - 215) <= 1 and alpha > 0


def wait_for_splash(child, row, deadline):
    # Use public AppKit and Core Graphics APIs without Apple Events, AX or pixel capture.
    ct.CDLL("/System/Library/Frameworks/AppKit.framework/AppKit")
    cg = ct.CDLL("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")
    objc = ct.CDLL("/usr/lib/libobjc.A.dylib")
    ptr, integer, real = ct.c_void_p, ct.c_int, ct.c_double
    objc.objc_getClass.restype = objc.sel_registerName.restype = ptr
    cg.CGWindowListCopyWindowInfo.restype = ptr
    cg.CGRectMakeWithDictionaryRepresentation.argtypes = [ptr, ptr]
    cg.CGRectMakeWithDictionaryRepresentation.restype = ct.c_bool
    cf = ct.CDLL("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")
    cf.CFRelease.argtypes = [ptr]
    cf.CFRelease.restype = None

    def send(obj, selector, result=ptr, *args):
        method = ct.CFUNCTYPE(result, ptr, ptr, *(type(a) for a in args))
        return method(("objc_msgSend", objc))(obj, objc.sel_registerName(selector), *args)

    def value_for(window, key):
        return send(window, b"objectForKey:", ptr, ptr.in_dll(cg, "kCGWindow" + key))

    def splash():
        windows = cg.CGWindowListCopyWindowInfo(1 | 16, 0)  # on screen, excluding desktop
        require(windows, "window-server")
        try:
            for i in range(send(windows, b"count", ct.c_ulong)):
                window = send(windows, b"objectAtIndex:", ptr, ct.c_ulong(i))
                owner = send(value_for(window, "OwnerPID"), b"intValue", integer)
                if owner != child.pid:
                    continue
                bounds = (real * 4)()
                if not cg.CGRectMakeWithDictionaryRepresentation(value_for(window, "Bounds"), bounds):
                    continue
                alpha = send(value_for(window, "Alpha"), b"doubleValue", real)
                if is_splash(child.pid, owner, bounds[2], bounds[3], alpha):
                    row.update(window_owner=owner, width=bounds[2], height=bounds[3])
                    return True
        finally:
            cf.CFRelease(windows)
        return False

    running = objc.objc_getClass(b"NSRunningApplication")
    requested = False
    while time.monotonic() < deadline:
        require(child.poll() is None, "early-exit")
        pool = send(objc.objc_getClass(b"NSAutoreleasePool"), b"new")
        try:
            app = send(running, b"runningApplicationWithProcessIdentifier:", ptr, integer(child.pid))
            identifier = send(send(app, b"bundleIdentifier"), b"UTF8String", ct.c_char_p)
            if identifier == IDENTIFIER.encode():
                if send(app, b"isActive", ct.c_bool) and splash():
                    return
                if not requested:
                    send(app, b"activateWithOptions:", ct.c_bool, ct.c_ulong(0))
                    requested = True
            # NSRunningApplication refreshes foreground state across run loop turns.
            until = send(objc.objc_getClass(b"NSDate"), b"dateWithTimeIntervalSinceNow:", ptr, real(0.05))
            loop = send(objc.objc_getClass(b"NSRunLoop"), b"currentRunLoop")
            send(loop, b"runUntilDate:", None, ptr(until))
        finally:
            send(pool, b"drain", None)
    raise ProbeError("foreground-splash-timeout")


def classify_denials(trace, shutdown):
    """Classify a bounded number of bytes locally. Only phase and category counts leave the sandbox."""
    counts = {}
    ready = False
    with trace.open("rb") as stream:
        limit = 2 * 1024 * 1024
        data = stream.read(limit + 1)
    if len(data) > limit:
        counts["truncated"] = 1
        data = data[:limit]
    start = re.compile(rb"(?m)^(?=\d\d:\d\d:\d\d\.\d{3} \[)")
    for lo, hi, stopping in ((0, shutdown, False), (shutdown, len(data), True)):
        for event in start.split(data[lo:hi].lower()):
            if b"[information] app ready in " in event:
                ready = True
            if not any(x in event for x in (b"permission denied", b"operation not permitted", b"eacces")):
                continue
            if b"single-instance listener" in event and (b"socketexception" in event or b"eacces" in event):
                cause = "ipc"
            elif b"dllnotfoundexception" in event or b"dyld" in event:
                cause = "loader"
            elif b"socketexception" in event or b"system.net." in event:
                cause = "network"
            elif b"unauthorizedaccessexception" in event or b"system.io." in event:
                cause = "file"
            else:
                cause = "unknown"
            phase = "shutdown" if stopping else ("ready" if ready else "startup")
            tag = phase + "-" + cause
            counts[tag] = counts.get(tag, 0) + 1
    return counts


def wait_ready(child, trace, deadline):
    with trace.open("rb") as stream:
        marker = b"[Information] App ready in "
        tail = b""
        while time.monotonic() < deadline:
            require(child.poll() is None, "panel-exit")
            block = stream.read(16384)
            if marker in tail + block:
                return
            if block:
                tail = (tail + block)[-len(marker):]
            else:
                time.sleep(0.1)
    raise ProbeError("panel-timeout")


def capture_panel(child, helper, image, env, row):
    require(child.poll() is None and not image.exists() and not image.is_symlink(), "panel-preflight")
    result = run(*OFFLINE, helper, str(child.pid), image, env=env, cwd=env["HOME"], check=False)
    row["capture_exit"] = result.returncode
    require(result.returncode != 10, "capture-unavailable")
    require(result.returncode == 0 and child.poll() is None, "capture-window")
    fields = re.fullmatch(rb"([0-9]{1,10}) ([0-9]{1,10}) ([0-9]{1,6}) ([0-9]{1,6})\n?", result.stdout)
    require(fields, "capture-format")
    owner, window, width, height = map(int, fields.groups())
    require(owner == child.pid and 0 < window <= 0xffffffff and width >= 640 and height >= 360, "capture-owner")
    require(image.is_file() and not image.is_symlink() and 24 <= image.stat().st_size <= 16 * 1024 * 1024,
            "capture-file")
    png = image.read_bytes()
    require(png.startswith(b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR") and
            int.from_bytes(png[16:20], "big") == width and int.from_bytes(png[20:24], "big") == height,
            "capture-size")
    require(child.poll() is None, "capture-exit")
    row.update(panel_pid=owner, window_id=window, width=width, height=height,
               png_sha256=hashlib.sha256(png).hexdigest())


def launch(app, env, row, panel=None):
    settings = Path(env["CCP_USERDATA_DIR"]) / "settings.json"
    with settings.open("x") as stream:
        json.dump(dict(FLAGS, MotionLevel="Off") if panel else FLAGS, stream)
    row.update(startup="failed", quit="unattempted")
    started = time.monotonic()
    # sandbox-exec replaces itself with the apphost. Keep that PID through shutdown.
    # Only export a fixed category. Never copy app output or the temporary profile into evidence.
    trace = Path(env["HOME"]) / "launch.stderr"
    with trace.open("xb") as err:
        child = subprocess.Popen(OFFLINE + [app / EXE, "--panel"], cwd=env["HOME"], env=env,
                                 stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=err)
    row["pid"] = child.pid
    try:
        wait_for_splash(child, row, started + 30)
        require(child.poll() is None and row.get("window_owner") == child.pid, "missing-window")
        row.update(startup="foreground-splash", window_ms=round((time.monotonic() - started) * 1000))
        if panel:
            require(os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted",
                    "panel-runner")
            wait_ready(child, trace, started + 90)
            capture_panel(child, *panel, env, row)
            row.update(startup="main-window", ready_ms=round((time.monotonic() - started) * 1000))
    finally:
        try:
            shutdown = trace.stat().st_size
        except OSError:
            shutdown = 0
        if child.poll() is None:
            row["quit"] = "SIGTERM"
            child.send_signal(signal.SIGTERM)  # Program.OnSigterm requests Avalonia shutdown.
            try:
                child.wait(timeout=10)
            except subprocess.TimeoutExpired:
                row["quit"] = "SIGKILL"
                child.kill()
        row["exit"] = child.wait(timeout=5)
        row["denials"] = classify_denials(trace, shutdown)
        with trace.open("rb") as stream:
            message = stream.read(65536).lower()
        for tag in ("libavalonianative", "libskiasharp", "libhostfxr", "hostpolicy", "hostfxr", "libvlc",
                    "dllnotfoundexception", "filenotfoundexception", "directorynotfoundexception",
                    "runtimeconfig", "exception", "dyld"):
            if tag.encode() in message:
                row["diagnosis"] = tag.replace(" ", "-")
                break
    require(row["quit"] == "SIGTERM" and row["exit"] == 0, "shutdown")
    saved = json.loads(settings.read_text(encoding="utf-8-sig"))
    require(all(saved.get(k) is True for k in FLAGS), "settings-changed")
    row["sandbox_flags_after_exit"] = True


def check_links(app, expected):
    for path, target in runtime_links(expected).items():
        link = app / path
        folder = EXE.parent if path.parent == RESOURCES else RESOURCES
        require(link.is_symlink() and os.readlink(link) == target
                and (link.is_dir() if path == LINK else link.is_file())
                and link.resolve(strict=True) == app.resolve() / folder / path.name, "runtime-link")


def archive(work, app, expected):
    paths = list(app.rglob("*"))
    links = runtime_links(expected)
    require(not any(p.is_symlink() and p.relative_to(app) not in links for p in paths), "archive-symlink")
    require({p.relative_to(app) for p in paths if not p.is_symlink() and not p.is_dir()} == expected, "archive-files")
    check_links(app, expected)
    with zipfile.ZipFile(work / "bundle.zip", "w", zipfile.ZIP_DEFLATED) as z:
        z.write(app / RESOURCES / LICENSE, LICENSE)
        for path in sorted(expected):
            z.write(app / path, Path(app.name) / path)
        for link, target in sorted(links.items()):
            info = zipfile.ZipInfo(str(Path(app.name) / link))
            info.external_attr = 0o120777 << 16
            z.writestr(info, target)
    run("ditto", "-x", "-k", work / "bundle.zip", work / "unpacked")
    restored = work / "unpacked" / app.name
    check_links(restored, expected)
    require((restored / RESOURCES / LICENSE).read_bytes() == LICENSE.read_bytes(), "license-bytes")
    run("codesign", "--verify", "--deep", "--strict", restored)
    return restored


def probe(work, out, report):
    version = platform.mac_ver()[0]
    require(platform.machine() == "arm64" and re.fullmatch(r"\d+(\.\d+){1,2}", version)
            and int(version.split(".")[0]) >= 15, "platform")
    commit = run("git", "rev-parse", "--verify", "HEAD").stdout.decode().strip()
    require(re.fullmatch("[0-9a-f]{40}", commit), "revision")
    run("git", "diff", "--quiet", "HEAD", "--", SOURCE, NAME, "CCP.Core", LICENSE)
    report.update(commit=commit, macos=version, arch="arm64", stage="sdk")
    app = work / (NAME + ".app")
    env = environment(work, report)
    report["stage"] = "release-build"
    expected = stage(app, report)
    info = app / PLIST
    initial = None
    for step in ("original", "same-build", "version-change"):
        report["stage"] = "sign"
        if initial is not None:
            run("codesign", "--remove-signature", app)
        if step == "version-change":
            run("plutil", "-replace", "CFBundleVersion", "-string", "2", info)
        run("plutil", "-lint", info)
        meta = plistlib.loads(info.read_bytes())
        require(meta["CFBundleIdentifier"] == IDENTIFIER and meta["CFBundleExecutable"] == NAME,
                "bundle-metadata")
        require(meta["CFBundleVersion"] == ("2" if step == "version-change" else "1"), "version")
        row = dict(step=step, id=IDENTIFIER, version=meta["CFBundleVersion"])
        report["runs"].append(row)
        initial = sign(app, row, initial)
        if step == "original":
            require(row["matches_initial_requirement"], "requirement-control")
    require(row["cdhash"] != report["runs"][0]["cdhash"], "unchanged-cdhash")
    report["stage"] = "archive"
    restored = archive(work, app, expected)
    assembly = restored / EXE.parent / "CCP.Avalonia.dll"
    require(hashlib.sha256(assembly.read_bytes()).hexdigest() == report["assembly_sha256"],
            "restored-assembly")
    report["archive_verified"] = True
    # Only export the pre-launch ZIP. Both unpacked trees stay in private scratch.
    (work / "bundle.zip").rename(out / "bundle.zip")
    report["stage"] = "launch"
    report["launch"] = dict(executable=NAME, argument="--panel", cdhash=row["cdhash"])
    launch(restored, env, report["launch"])
    report["stage"] = "verify-after-exit"
    run("codesign", "--verify", "--deep", "--strict", restored)
    report.update(stage="complete", result="pass")


def main(root):
    out = root / "bundle"
    out.mkdir(parents=True, exist_ok=False)
    report = dict(result="fail", stage="preflight", runs=[], tcc_persistence="untested")
    try:
        # Private scratch is a sibling of the evidence root, even if a run is interrupted.
        with tempfile.TemporaryDirectory(prefix="ccp-bundle-", dir=root.parent) as tmp:
            probe(Path(tmp), out, report)
    except ProbeError as error:
        report["error"] = str(error)
    except (TimeoutError, subprocess.TimeoutExpired):
        report["error"] = "timeout"
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        report["error"] = type(error).__name__
        if isinstance(error, subprocess.CalledProcessError):
            report["tool"] = Path(error.cmd[0]).name
            report["exit"] = error.returncode
            if report["tool"] == "codesign":
                tags = ("already signed", "bundle format", "subcomponent", "resource", "not signed", "invalid")
                report["operation"] = next((v for v in error.cmd if v in ("--entitlements", "-r-", "--sign",
                    "--verify", "--remove-signature", "--display", "-dv")), "other")
                report["reason"] = next((v for v in tags if v.encode() in (error.stderr or b"").lower()), "other")
                component = re.search(rb"(?im)^ *in subcomponent: *(?:[^\r\n]*/)?([a-z0-9_+-][a-z0-9._+-]{0,99})\r?$", error.stderr or b"")
                if component:
                    report["component"] = component[1].decode("ascii")
    finally:
        # Never upload command output, the environment, paths, a crash log or a profile.
        data = json.dumps(report, indent=2) + "\n"
        (out / "evidence.json").write_text(data)
        with zipfile.ZipFile(out / "bundle.zip", "a") as z:
            z.writestr("evidence.json", data)
    print(f"Bundle probe {report['result']} at {report['stage']}")
    return int(report["result"] != "pass")


def cancelled(*_):
    raise InterruptedError


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, cancelled)
    root = Path(sys.argv[1]).resolve()
    if not os.environ.get("RUNNER_TEMP") or root.parent != Path(os.environ["RUNNER_TEMP"]).resolve():
        sys.exit("Evidence must go directly under RUNNER_TEMP.")
    sys.exit(main(root))
