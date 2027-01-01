"""Build and run the headless S4 bundle. Only fixed fields leave the scratch directory."""

import os
import platform
import plistlib
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time
from pathlib import Path


def pattern(path):
    # Three seconds of I420, no audio stream. Y4M needs no external encoder.
    with path.open("xb") as clip:
        clip.write(b"YUV4MPEG2 W160 H96 F12:1 Ip A1:1 C420jpeg\n")
        for frame in range(36):
            bars = bytes([64]) * 80 + bytes([176]) * 80
            clip.write(b"FRAME\n")
            clip.write((bars if frame < 18 else bars[::-1]) * 96)
            clip.write(bytes([128]) * (160 * 96 // 2))


def sdk_version(output):
    # The CLI can emit terminal progress (OSC), colors (CSI) and first-run messages.
    text = output.decode("utf-8-sig", errors="replace")
    text = re.sub(r"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[0-?]*[ -/]*[@-~]", "", text)
    versions = re.findall(r"(?m)^[ \t]*([0-9]+\.[0-9]+\.[0-9]+)[ \t]*$", text.replace("\r", "\n"))
    return versions[0] if len(set(versions)) == 1 else None


def run(work, report):
    deadline = time.monotonic() + 210
    env = dict(PATH=os.environ["PATH"], HOME=str(work), TMPDIR=str(work),
               CCP_USERDATA_DIR=str(work), GIT_LFS_SKIP_SMUDGE="1",
               NUGET_PACKAGES=str(work / "packages"),
               DOTNET_CLI_HOME=str(work), DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")

    def command(stage, *args, limit=10, allow_unsigned=False):
        print(f"stage={stage}", file=report, flush=True)
        with subprocess.Popen(args, env=env, cwd=work, start_new_session=True,
                              stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE) as proc:
            if stage == "playback":
                print(f"pid={proc.pid}", file=report, flush=True)
            try:
                output, errors = proc.communicate(timeout=min(limit, deadline - time.monotonic()))
            except subprocess.TimeoutExpired:
                try:
                    os.killpg(proc.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                raise
            if stage in ("sdk", "sdk_property"):
                print(f"{stage}_stdout_bytes={len(output)} stderr_bytes={len(errors)}", file=report)
            if proc.returncode:
                output += errors
                if allow_unsigned and b"not signed at all" in output:
                    return False
                codes = sorted(set(re.findall(rb"\b(?:NU|CS|NETSDK|MSB|AVLN)\d+\b", output)))
                print(f"exit={proc.returncode} codes={b','.join(codes).decode()}", file=report)
                raise RuntimeError(stage)
            # codesign --display writes details to stderr even when it succeeds.
            return True if allow_unsigned else output

    mac = platform.mac_ver()[0]
    if platform.machine() != "arm64" or not re.fullmatch(r"\d+(\.\d+)*", mac) or int(mac.split(".")[0]) < 15:
        raise RuntimeError("requires macOS 15+ arm64")
    root = Path.cwd()
    sha = command("revision", "git", "-C", root, "rev-parse", "--verify", "HEAD").decode("ascii").strip()
    if not re.fullmatch(r"[a-f0-9]{40}", sha):
        raise RuntimeError("invalid revision")
    print(f"os=macOS-{mac} arch=arm64 sha={sha}", file=report)
    print("stage=sdk_lookup", file=report)
    host = shutil.which("dotnet", path=env["PATH"])
    if not host:
        raise RuntimeError("dotnet missing from PATH")
    dotnet = Path(host).resolve()
    env.update(DOTNET_ROOT=str(dotnet.parent), DOTNET_ROOT_ARM64=str(dotnet.parent))
    # Pin selection in the isolated working directory, including on multi-SDK runners.
    (work / "global.json").write_text(
        '{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}')
    project = root / "tools/macos/video/VideoProbe.csproj"
    sdk = sdk_version(command("sdk", dotnet, "--version", limit=20))
    if sdk is None:
        # Ask for the selected SDK only. Runtime versions and installed SDK lists are ambiguous.
        sdk = sdk_version(command("sdk_property", dotnet, "msbuild", project,
                                  "-nologo", "-getProperty:NETCoreSdkVersion", limit=20))
    if sdk is None:
        raise RuntimeError("unrecognized SDK output")
    print(f"sdk={sdk}", file=report)
    if not sdk.startswith("10.0."):
        raise RuntimeError("requires .NET 10.0.x SDK")
    print("VideoLAN.LibVLC.Mac=3.1.3.2 LibVLCSharp=3.10.1 Avalonia=12.2.1", file=report)
    app = work / "VideoProbe.app"
    contents = app / "Contents"
    binaries = contents / "MacOS"
    resources = contents / "Resources"
    resources.mkdir(parents=True)
    config = work / "NuGet.Config"
    config.write_text('<configuration><packageSources><clear/>'
                      '<add key="nuget.org" value="https://api.nuget.org/v3/index.json"/>'
                      '</packageSources></configuration>')
    command("publish", dotnet, "publish", project, "-c", "Release", "-r", "osx-arm64",
            "--artifacts-path", work / "build", f"-p:RestoreConfigFile={config}", "--disable-build-servers",
            "-o", binaries, limit=150)

    # Preserve the RID tree and keep plugin resources outside the app's executable directory.
    print("stage=package_layout", file=report)
    if not (binaries / "libvlc/osx-arm64/lib/vlc/plugins").is_dir():
        raise RuntimeError("missing osx-arm64 plugin tree")
    (binaries / "libvlc").rename(resources / "libvlc")
    lib = resources / "libvlc/osx-arm64/lib"
    plugins = lib / "vlc/plugins"
    for name in ("libvlc.dylib", "libvlccore.dylib", "vlc/plugins/libvmem_plugin.dylib",
                 "vlc/plugins/libauhal_plugin.dylib", "vlc/plugins/librawvid_plugin.dylib"):
        command(f"arm64_{Path(name).name}", "/usr/bin/lipo", lib / name, "-verify_arch", "arm64")
    print(f"plugin_dylibs={len(list(plugins.glob('*.dylib')))}", file=report)

    executable = binaries / "VideoProbe"
    command("arm64_apphost", "/usr/bin/lipo", executable, "-verify_arch", "arm64")
    with (contents / "Info.plist").open("xb") as info:
        plistlib.dump(dict(CFBundleExecutable="VideoProbe", CFBundleIdentifier="org.ccp.probe.video",
                           CFBundlePackageType="APPL", CFBundleVersion="1",
                           LSMinimumSystemVersion="15.0", LSBackgroundOnly=True), info)
    # The SDK may have already signed the generated apphost before it became a bundle.
    sign = "/usr/bin/codesign"
    if command("apphost", sign, "--display", executable, allow_unsigned=True):
        command("prepare_apphost", sign, "--remove-signature", executable)
    command("sign", sign, "--sign", "-", "--timestamp=none", app)
    command("verify", sign, "--verify", "--strict", app)
    print("signature=ad_hoc_verified", file=report)

    print("stage=fixture", file=report)
    pattern(work / "pattern.y4m")
    env["VLC_PLUGIN_PATH"] = str(plugins)
    command("playback", executable, limit=25)
    path = work / "metrics.txt"
    metrics = path.read_text() if path.is_file() else ""
    if not re.search(r"^result=(played|played_no_devices|playback_unsupported|native_unsupported)$",
                     metrics, re.MULTILINE):
        raise RuntimeError("missing result")
    print(metrics, file=report, end="")


def main():
    directory = Path(sys.argv[1]) / "video"
    directory.mkdir(parents=True, exist_ok=True)
    with (directory / "probe.txt").open("w") as report:
        try:
            with tempfile.TemporaryDirectory(prefix="ccp-video-") as scratch:
                work = Path(scratch).resolve()
                try:
                    run(work, report)
                except Exception:
                    metrics = work / "metrics.txt"
                    if metrics.exists():
                        print(metrics.read_text(), file=report, end="")
                    raise
        except Exception as error:
            reason = str(error) if isinstance(error, RuntimeError) else type(error).__name__
            print(f"harness_error={reason}", file=report)
            print(f"Video probe failed ({reason}). See video/probe.txt.", file=sys.stderr)
            return 1
        print("harness=complete", file=report)
    return 0


if __name__ == "__main__":
    sys.exit(main())
