"""Hosted, explicit, offline loader check against an existing unmodified RID publish."""
import base64
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
REPO = "CC-Labs-it/Conditioning-Control-Panel"
HOST = {"CI": "true", "GITHUB_ACTIONS": "true", "GITHUB_REPOSITORY": REPO,
        "RUNNER_ENVIRONMENT": "github-hosted", "RUNNER_OS": "macOS", "RUNNER_ARCH": "ARM64"}
OFFLINE = ["/usr/bin/sandbox-exec", "-p", "(version 1) (allow default) (deny network*)"]
BASE = {"PATH": "/usr/bin:/bin", "GIT_LFS_SKIP_SMUDGE": "1", "GIT_NO_LAZY_FETCH": "1"}
STAGE = "guard"


def require(ok):
    if not ok:
        raise ValueError()


def trusted():
    env = os.environ
    require(all(env.get(k) == v for k, v in HOST.items()) and os.uname().sysname == "Darwin"
            and os.uname().machine == "arm64" and Path(env["RUNNER_TEMP"]).is_absolute())
    event = env["GITHUB_EVENT_NAME"]
    ref = env["GITHUB_REF"]
    if event in ("push", "workflow_dispatch"):
        require(ref.startswith("refs/heads/"))
    else:
        require(event == "pull_request" and ref == "refs/pull/6899/merge"
                and env["GITHUB_HEAD_REF"] == "mac/ci-preflight" and env["GITHUB_BASE_REF"] == "port/macos")
        path = Path(env["GITHUB_EVENT_PATH"])
        require(path.is_absolute() and path.is_file() and not path.is_symlink())
        data = json.loads(path.read_bytes())
        repo, pr = data["repository"], data["pull_request"]
        head, base = pr["head"], pr["base"]
        ident = repo["id"]
        require(type(ident) is int and ident > 0 and pr["state"] == "open" and pr["draft"] is True
                and data["number"] == pr["number"] == 6899 and head["ref"] == "mac/ci-preflight"
                and base["ref"] == "port/macos" and all(r["id"] == ident and r["full_name"] == REPO
                    and r["fork"] is False for r in (repo, head["repo"], base["repo"])))


def run(argv, folder, env, timeout=15):
    with subprocess.Popen(OFFLINE + argv, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, cwd=folder, env=env, start_new_session=True) as proc:
        try:
            out, _ = proc.communicate(timeout=timeout)
        except subprocess.TimeoutExpired:
            os.killpg(proc.pid, signal.SIGKILL)
            proc.wait()
            raise
        return proc.returncode, out


def checked(*argv):
    rc, out = run(list(argv), HERE, BASE)
    require(rc == 0)
    return out.strip()


def helpers():
    require(int(checked("/usr/bin/sw_vers", "-productVersion").split(b".")[0]) >= 15)
    checked("/usr/bin/xcode-select", "-p")
    sha = checked("/usr/bin/git", "rev-parse", "--verify", "HEAD")
    require(re.fullmatch(rb"[0-9a-f]{40}", sha))
    for name in ("measure.py", "VoiceRuntime.csproj", "Program.cs", "../native/probe.py"):
        file = (HERE / name).resolve()
        rel = file.relative_to(HERE.parents[2])
        rc, contents = run(["/usr/bin/git", "show", "HEAD:" + str(rel)], HERE, BASE)
        require(rc == 0 and contents == file.read_bytes())
    print("voice-runtime helper-sha=" + sha.decode(), flush=True)
    spec = importlib.util.spec_from_file_location("native", HERE.parent / "native/probe.py")
    probe = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(probe)
    return probe


def manifest(publish):
    def read(suffix):
        path = publish / ("CCP.Avalonia." + suffix + ".json")
        require(path.is_file() and not path.is_symlink())
        return json.loads(path.read_bytes())

    require(any(f["name"] == "Microsoft.NETCore.App" and f["version"].startswith("10.")
                for f in read("runtimeconfig")["runtimeOptions"]["includedFrameworks"]))
    deps = read("deps")
    rid = ".NETCoreApp,Version=v10.0/osx-arm64"
    require(deps["runtimeTarget"]["name"] == rid)
    targets = deps["targets"][rid]
    require(any(k.startswith("CCP.Avalonia/") for k in targets))
    return {k.lower(): (v, deps["libraries"][k]) for k, v in targets.items()}


def stage(probe, packages, cache, publish, work):
    global STAGE
    managed = work / "managed"
    managed.mkdir()
    native = work / "native"
    native.mkdir()
    # The published unversioned ONNX name must be Microsoft's, never Sherpa's alias.
    origins = {"libvosk.dylib": "Vosk", "libsherpa-onnx-c-api.dylib": probe.SHERPA,
               probe.SHERPA_ORT: probe.SHERPA, probe.ORT: "Microsoft.ML.OnnxRuntime"}
    bindings = {"Vosk": "0.3.38", "org.k2fsa.sherpa.onnx": "1.13.3", "Microsoft.ML.OnnxRuntime.Managed": "1.32.0"}
    # The .deps.json content hash is not the digest of the signed .nupkg.
    # Both archives verified with dotnet nuget verify --all on Mac and Linux
    # in run 53251046292. Pin the full archive bytes as in the native probe.
    managed_archives = {
        ("org.k2fsa.sherpa.onnx", "1.13.3"): "R6jMnZ95sA6WnQgJmfO2g3oyeAlOyTb7kxCEz8pQM6No6P0hxSCwnB92nrvh+BSP/n+i7olvRDa8uVDF2O24/A==",
        ("Microsoft.ML.OnnxRuntime.Managed", "1.32.0"): "GdoOd9TOONvV5biTd3KLf5PLJHyjB3gh15rrDpxhGQjT+qJl8Yd5C1tN2lqrYW3f+ZNlbZbGMauPfZPid+mNKQ==",
    }
    missing = set()
    for package in dict.fromkeys([*bindings, *origins.values()]):
        STAGE = "package-" + package
        version = bindings[package] if package in bindings else probe.PACKAGES[package][0]
        key = package.lower() + "/" + version
        node, lib = packages[key]
        require(lib["type"] == "package")
        archive = cache / key / (package.lower() + "." + version + ".nupkg")
        require(archive.resolve() == archive and archive.is_file())
        if package in probe.PACKAGES:
            pin, expected, paths = probe.PACKAGES[package]
            require(pin == version)
        else:
            expected, paths = managed_archives[(package, version)], {}
            recorded = Path(str(archive) + ".sha512")
            require(recorded.is_file() and not recorded.is_symlink() and recorded.read_text().strip() == expected)
        with archive.open("rb") as stream:
            require(probe.digest(stream, "sha512") == base64.b64decode(expected, validate=True))
            with zipfile.ZipFile(stream) as z:
                def verified(path, destination):
                    file = publish / Path(path).name
                    require(file.is_file() and not file.is_symlink())
                    target = destination / file.name
                    with file.open("rb") as source, target.open("xb") as copy:
                        shutil.copyfileobj(source, copy)
                    with z.open(path) as original, target.open("rb") as copy:
                        require(probe.digest(original) == probe.digest(copy))
                    return target

                if package in bindings:
                    refs = [p for p in node["runtime"] if p.lower().endswith(".dll")]
                    require(len(refs) == 1 and re.fullmatch(r"[a-zA-Z0-9._-]+\.dll", Path(refs[0]).name))
                    verified(refs[0], managed)
                for path in paths:
                    name = Path(path).name
                    if origins.get(name) != package:
                        continue
                    reason = "unverified"
                    try:
                        if not (publish / name).is_file():
                            reason = "absent"
                            raise ValueError()
                        target = verified(path, native)
                        reason = "architecture-unreadable"
                        arches = checked("/usr/bin/lipo", "-archs", str(target)).split()
                        reason = "no-arm64"
                        require(b"arm64" in arches)
                    except Exception:
                        print(f"voice-runtime library={name} result={reason}", flush=True)
                        missing.add(name)
    return origins.keys() - missing


def measure(work, publish, probe):
    global STAGE
    STAGE = "self-contained-publish"
    require(publish.is_absolute() and publish.is_dir() and not publish.is_symlink())
    cache = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages").resolve()
    verified = stage(probe, manifest(publish), cache, publish, work)
    STAGE = "build"
    out = work / "out"
    for file in ("Program.cs", "VoiceRuntime.csproj"):
        shutil.copyfile(HERE / file, work / file)
    for folder in ("home", "tmp"):
        (work / folder).mkdir()
    (work / "NuGet.Config").write_text("<configuration><packageSources><clear /></packageSources></configuration>")
    dotnet = Path(shutil.which("dotnet")).resolve(strict=True)
    env = dict(BASE, HOME=str(work / "home"), TMPDIR=str(work / "tmp"), DOTNET_ROOT=str(dotnet.parent),
               DOTNET_CLI_HOME=str(work / "home"), DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_EnableDiagnostics="0",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
               DOTNET_CLI_UI_LANGUAGE="en", DOTNET_ADD_GLOBAL_TOOLS_TO_PATH="false")
    rc, log = run([str(dotnet), "build", "VoiceRuntime.csproj", "-c", "Release", "-o", str(out),
                   "--disable-build-servers", "-m:1", "-p:UseSharedCompilation=false", "-p:NuGetAudit=false",
                   "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
                   "-p:RestoreConfigFile=" + str(work / "NuGet.Config")], work, env, 100)
    if rc:
        codes = re.findall(rb"\berror ((?:CS|NETSDK|MSB|NU)[0-9]{3,5})\b", log)
        print("voice-runtime build-errors=" + ",".join(sorted(set(c.decode() for c in codes))[:10]))
        raise ValueError()
    for file in (work / "managed").iterdir():
        require(file.read_bytes() == (out / file.name).read_bytes())
    require(not any(out.glob("*.dylib")))
    for name in sorted(verified):
        (work / "native" / name).rename(out / name)
        print(f"voice-runtime library={name} result=verified-arm64", flush=True)
    env.update(HOST, CCP_VOICE_LIBRARY_CHECK="exports-only")
    for k in ("GITHUB_EVENT_NAME", "GITHUB_REF", "GITHUB_HEAD_REF", "GITHUB_BASE_REF", "GITHUB_EVENT_PATH"):
        if k in os.environ:
            env[k] = os.environ[k]
    errors = {2: "guard", 10: "vosk", 11: "sherpa", 12: "onnx", 13: "mapped-images", 14: "exports", 15: "versions"}
    passed = True
    for mode in ("vosk", "sherpa-first", "ort-first"):
        STAGE = mode
        need = {"libvosk.dylib"} if mode == "vosk" else {probe.ORT, probe.SHERPA_ORT, "libsherpa-onnx-c-api.dylib"}
        result = "missing-or-unverified"
        if need <= verified:
            profile = work / mode
            profile.mkdir()
            rc, log = run([str(out / "VoiceRuntime"), mode], out, dict(env, CCP_USERDATA_DIR=str(profile)), 30)
            result = "pass" if rc == 0 and log.strip() == b"validated" else errors.get(rc, "process")
        passed &= result == "pass"
        print(f"voice-runtime mode={mode} result={result}", flush=True)
    return 0 if passed else 1


if __name__ == "__main__":
    try:
        require(len(sys.argv) == 2 and sys.flags.isolated and sys.flags.no_site and sys.flags.dont_write_bytecode)
        trusted()
        os.umask(0o077)
        module = helpers()
        with tempfile.TemporaryDirectory(prefix="voice-check-", dir=os.environ["RUNNER_TEMP"]) as folder:
            sys.exit(measure(Path(folder).resolve(), Path(sys.argv[1]), module))
    except Exception:
        sys.exit("voice-runtime failed_stage=" + STAGE)
