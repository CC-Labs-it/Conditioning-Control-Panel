"""Build and inspect a windowless diagnostic on a disposable Apple silicon runner."""
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import select
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

SOURCE = Path("packaging/macos")
NAME = "BundleProbe"
EXE = Path("Contents/MacOS") / NAME
PLIST = Path("Contents/Info.plist")
PAYLOAD = [EXE, EXE.with_suffix(".dll"), EXE.with_suffix(".deps.json"),
           EXE.with_suffix(".runtimeconfig.json")]
OFFLINE = ["/usr/bin/sandbox-exec", "-p", "(version 1) (allow default) (deny network*)"]


class ProbeError(Exception):
    """Only fixed check names are safe to export."""


def require(condition, check):
    if not condition:
        raise ProbeError(check)


def run(*args, env=None, check=True, timeout=30):
    return subprocess.run(args, env=env, stdin=subprocess.DEVNULL, capture_output=True,
                          check=check, timeout=timeout)


def build(work, app, report):
    dotnet = Path(shutil.which("dotnet") or "").resolve(strict=True)
    require(dotnet.is_file(), "missing-sdk")
    home = work / "home"
    (home / "ccp").mkdir(parents=True)
    packages = work / "empty-source"
    packages.mkdir()
    env = dict(PATH="/usr/bin:/bin:/usr/sbin:/sbin", HOME=str(home), TMPDIR=str(work) + "/",
               DOTNET_ROOT=str(dotnet.parent), DOTNET_CLI_HOME=str(home),
               GIT_LFS_SKIP_SMUDGE="1", DOTNET_EnableDiagnostics="0",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", DOTNET_NOLOGO="1",
               NUGET_PACKAGES=str(work / "packages"), CCP_USERDATA_DIR=str(home / "ccp"))
    sdk = run(*OFFLINE, dotnet, "--version", env=env).stdout.decode().strip()
    require(re.fullmatch(r"10\.0\.\d+", sdk), "sdk-version")
    report["sdk"] = sdk

    publish = work / "publish"
    run(*OFFLINE, dotnet, "publish", SOURCE / "BundleProbe.csproj", "-c", "Release",
        "--source", packages, "--artifacts-path", work / "artifacts", "--output", publish,
        "--disable-build-servers", "-m:1", env=env, timeout=120)
    (app / EXE).parent.mkdir(parents=True)
    for path in PAYLOAD:
        src = publish / path.name
        require(src.is_file() and not src.is_symlink(), "publish-file")
        shutil.copy(src, app / path)
    shutil.copyfile(SOURCE / PLIST.name, app / PLIST)
    require(run("lipo", "-archs", app / EXE).stdout.strip() == b"arm64", "host-architecture")
    return env


def sign(app, row, initial):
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


def launch(app, env, row, first):
    # Direct exec gives us one child to stop. No Launch Services, process scans or Apple Events.
    cmd = OFFLINE + [app / EXE, "--init" if first else "--resume"]
    row.update(startup="failed", quit="unattempted")
    started = time.monotonic()
    child = subprocess.Popen(cmd, cwd=env["HOME"], env=env, stdin=subprocess.PIPE,
                             stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    row["pid"] = child.pid
    try:
        deadline = started + 15
        ready = b""
        while b"\n" not in ready:
            remaining = deadline - time.monotonic()
            if remaining <= 0 or not select.select([child.stdout], [], [], remaining)[0]:
                raise TimeoutError
            chunk = os.read(child.stdout.fileno(), 128)
            require(chunk and len(ready) + len(chunk) <= 128, "readiness-pipe")
            ready += chunk
        require(ready == f"ready {child.pid} {row['id']}\n".encode(), "readiness-marker")
        row.update(startup="ready", ready_ms=round((time.monotonic() - started) * 1000),
                   offline_fixture="created" if first else "retained", quit="failed")
        reply, _ = child.communicate(b"quit\n", timeout=5)
        require(child.returncode == 0 and reply == b"bye\n", "shutdown")
        row["quit"] = "clean"
    finally:
        if child.poll() is None:
            child.kill()
        row["exit"] = child.wait(timeout=5)
        child.stdin.close()
        child.stdout.close()


def archive(work, app):
    # Only the four SDK outputs, the plist and Apple's seal may cross into evidence.
    expected = set(PAYLOAD + [PLIST, Path("Contents/_CodeSignature/CodeResources")])
    paths = list(app.rglob("*"))
    require(not any(p.is_symlink() for p in paths), "archive-symlink")
    require({p.relative_to(app) for p in paths if not p.is_dir()} == expected, "archive-files")
    with zipfile.ZipFile(work / "bundle.zip", "w", zipfile.ZIP_DEFLATED) as z:
        for path in sorted(expected):
            z.write(app / path, Path(app.name) / path)
    run("ditto", "-x", "-k", work / "bundle.zip", work / "unpacked")
    restored = work / "unpacked" / app.name
    run("codesign", "--verify", "--deep", "--strict", restored)
    return restored


def probe(work, out, report):
    version = platform.mac_ver()[0]
    require(platform.machine() == "arm64" and re.fullmatch(r"\d+(\.\d+){1,2}", version)
            and int(version.split(".")[0]) >= 15, "platform")
    commit = run("git", "rev-parse", "--verify", "HEAD").stdout.decode().strip()
    require(re.fullmatch("[0-9a-f]{40}", commit), "revision")
    inputs = [SOURCE / filename for filename in ("Program.cs", "BundleProbe.csproj", "Info.plist",
                                                "probe-bundle.sh", "probe_bundle.py")]
    inputs.append("CCP.Core/Services/SandboxNet.cs")
    run("git", "ls-files", "--error-unmatch", "--", *inputs)
    run("git", "diff", "--quiet", "HEAD", "--", *inputs)
    report.update(commit=commit, macos=version, arch="arm64", stage="publish")
    app = work / (NAME + ".app")
    env = build(work, app, report)
    info = app / PLIST
    initial = None
    for step in ("original", "same-build", "version-change"):
        report["stage"] = "sign"
        # Remove the SDK linker signature or our prior seal before editing the staged copy.
        if initial is not None:
            run("codesign", "--remove-signature", app)
        elif run("codesign", "-d", app / EXE, check=False).returncode == 0:
            run("codesign", "--remove-signature", app / EXE)
        if step == "version-change":
            run("plutil", "-replace", "CFBundleVersion", "-string", "2", info)
        run("plutil", "-lint", info)
        meta = plistlib.loads(info.read_bytes())
        require(meta["CFBundleIdentifier"] == "invalid.example.ccp.bundleprobe", "probe-only-id")
        require(meta["CFBundleVersion"] == ("2" if step == "version-change" else "1"), "version")
        row = dict(step=step, id=meta["CFBundleIdentifier"], version=meta["CFBundleVersion"])
        report["runs"].append(row)
        initial = sign(app, row, initial)
        if step == "original":
            require(row["matches_initial_requirement"], "requirement-control")
        if step == "version-change":
            require(row["cdhash"] != report["runs"][0]["cdhash"], "unchanged-cdhash")
            report["stage"] = "archive"
            app = archive(work, app)
            report["archive_verified"] = True
        report["stage"] = "launch"
        launch(app, env, row, step == "original")
        report["stage"] = "verify-after-exit"
        run("codesign", "--verify", "--deep", "--strict", app)
    report["stage"] = "collect"
    app.rename(out / app.name)
    (work / "bundle.zip").rename(out / "bundle.zip")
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
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        report["error"] = type(error).__name__
        if isinstance(error, subprocess.CalledProcessError):
            report["tool"] = Path(error.cmd[0]).name
            report["exit"] = error.returncode
            if report["stage"] == "publish":
                codes = re.findall(rb"\b(?:NU|CS|NETSDK|MSB)\d{4}\b", error.stdout or b"")
                report["build_codes"] = sorted({code.decode() for code in codes})
    finally:
        # Never upload command output, the environment, paths, a crash log or a profile.
        data = json.dumps(report, indent=2) + "\n"
        (out / "evidence.json").write_text(data)
        with zipfile.ZipFile(out / "bundle.zip", "a") as z:
            z.writestr("evidence.json", data)
    print(f"Bundle probe {report['result']} at {report['stage']}")
    return int(report["result"] != "pass")


if __name__ == "__main__":
    root = Path(sys.argv[1]).resolve()
    if not os.environ.get("RUNNER_TEMP") or root.parent != Path(os.environ["RUNNER_TEMP"]).resolve():
        sys.exit("Evidence must go directly under RUNNER_TEMP.")
    sys.exit(main(root))
