"""S7. Read the actual NuGet graph. Never restore, launch the app or call a model."""
import base64
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import zipfile

APP = Path("CCP.Avalonia")
RID = "osx-arm64"
ARM = "runtimes/osx-arm64/native/"
ORT = "libonnxruntime.dylib"
SHERPA_ORT = "libonnxruntime.1.24.4.dylib"
SHERPA = "org.k2fsa.sherpa.onnx.runtime.osx-arm64"
RELATED = ("OpenCvSharp4", "org.k2fsa.sherpa.onnx", "Microsoft.ML.OnnxRuntime.Managed",
           "RapidOcrNet", "Clipper2", "SkiaSharp", "SkiaSharp.NativeAssets.Linux.NoDependencies")

# NuGet catalog packageHash (SHA512), package-relative paths and representative exports.
# An entry here does not add a package to the graph or authorize a download.
PACKAGES = {
    "OpenCvSharp4.runtime.osx.arm64": (
        "4.13.0.20260627",
        "mYFnDk8hkhmJ/89NkVMYJ7Ca1OohM34ZalMG8K1TggziHQC8pl3+4r0pcoSsTyrsNXVf6Rj7Dql3dMnqXeXOjA==",
        {ARM + "libOpenCvSharpExtern.dylib": "core_Mat_new1"}),
    "Microsoft.ML.OnnxRuntime": (
        "1.32.0",
        "fj2P9s5o2s5MvwwdDiCF4frwXUJed1gLh1wb0igCUnonbrvfoHMmAFtaj9atgYbBflcQtE3FQ6zGv/s75FQEsQ==",
        {ARM + ORT: "OrtGetApiBase"}),
    SHERPA: (
        "1.13.3",
        "2fgF5qLkA7pO9AKoPeIFu5Njajedv+cZEihXSwmhKm4rk/Ovhd+OfVHMmHzPSkvPbD6cKYjo+2emNFCBIL1seg==",
        {ARM + "libsherpa-onnx-c-api.dylib": "SherpaOnnxGetVersionStr",
         ARM + SHERPA_ORT: "OrtGetApiBase", ARM + ORT: "OrtGetApiBase"}),
    "Vosk": (
        "0.3.38",
        "cRAjO58eJi+/ghfrEKsssrYORWQ3xGLM+tbTATUbCRduP3Z/p9dK1sxYG8wbB8jyxjkiX5C+qZdydE1NrkmIfw==",
        {"build/lib/osx-universal/libvosk.dylib": "vosk_model_new"}),
    "SkiaSharp.NativeAssets.macOS": (
        "3.119.4",
        "UYhxM3U3o/ogRTDXAmW4/cyBvinejIhxtqIFJpgjcsxPVuIY5VLgxs83ePuOBfNBu7t/WehTF+w4EL5sdiBkDg==",
        {"runtimes/osx/native/libSkiaSharp.dylib": "sk_version_get_milestone"}),
}


class ProbeError(Exception):
    """A fixed diagnostic safe for public evidence."""


def require(condition, reason):
    if not condition:
        raise ProbeError(reason)


def graph(assets, cache):
    restore = assets["project"]["restore"]
    require(Path(restore["projectPath"]).resolve() == (APP / "CCP.Avalonia.csproj").resolve(),
            "wrong-project")
    require(cache in {Path(p).resolve() for p in assets["packageFolders"]}, "wrong-package-cache")
    require(not any(log.get("level") == "Error" for log in assets.get("logs", [])), "restore-errors")
    targets = assets["targets"]
    tfm = "net10.0/osx-arm64" if "net10.0/osx-arm64" in targets else "net10.0"
    require(tfm in targets, "missing-net10-target")
    tracked = {p.lower() for p in (*RELATED, *PACKAGES)}
    resolved = {}
    for key, node in targets[tfm].items():
        name, version = key.split("/", 1)
        if name.lower() not in tracked or node["type"] != "package":
            continue
        require(re.fullmatch(r"[0-9]+(\.[0-9]+){1,3}", version), "invalid-version")
        resolved[name.lower()] = version, node, assets["libraries"][key]
    require(all(p.lower() in resolved for p in ("OpenCvSharp4", "Vosk", "RapidOcrNet",
                                                 "Microsoft.ML.OnnxRuntime", "org.k2fsa.sherpa.onnx")),
            "incomplete-app-restore")
    return tfm, resolved


def selection(node, relative):
    if relative in node.get("native", {}):
        return "native"
    runtime = node.get("runtimeTargets", {}).get(relative, {})
    if runtime.get("assetType") == "native" and runtime.get("rid") in (RID, "osx"):
        return "portable-candidate"
    if relative.startswith("build/") and "build/Vosk.targets" in node.get("build", {}):
        return "build-target"
    return "package-only"


def digest(stream, algorithm="sha256"):
    value = hashlib.new(algorithm)
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        value.update(block)
    return value.digest()


def stage(folder, paths, expected, dest):
    # Only load copies from an authenticated archive that match the actual extracted files.
    # Keep each package's siblings together and unrelated libraries out of its search path.
    package = folder / (folder.parent.name + "." + folder.name + ".nupkg")
    require(package.resolve().parent == folder, "unexpected-archive-path")
    hashes = {}
    with package.open("rb") as stream:
        require(digest(stream, "sha512") == base64.b64decode(expected), "archive-integrity")
        with zipfile.ZipFile(stream) as archive:
            for relative in paths:
                source = folder / relative
                require(source.resolve().is_relative_to(folder), "unexpected-asset-path")
                output = dest / source.name
                with source.open("rb") as restored, archive.open(relative) as original:
                    checksum = digest(restored)
                    with output.open("xb") as copy:
                        shutil.copyfileobj(original, copy)
                with output.open("rb") as copy:
                    require(digest(copy) == checksum, "restored-file-integrity")
                hashes[source.name] = checksum.hex()
    return hashes


# A fresh process per file prevents a previous ONNX load from satisfying a later check.
# Return codes distinguish dlopen from dlsym failure. Never invoke the export.
LOAD = """
import ctypes, sys
try:
    lib = ctypes.CDLL(sys.argv[1])
except OSError:
    sys.exit(10)
try:
    getattr(lib, sys.argv[2])
except AttributeError:
    sys.exit(11)
"""


def inspect(path, export, sandbox):
    env = {"PATH": "/usr/bin:/bin", "HOME": str(sandbox), "TMPDIR": str(sandbox),
           "CCP_USERDATA_DIR": str(sandbox)}

    def tool(*args):
        return subprocess.check_output(args, timeout=6, env=env, stderr=subprocess.DEVNULL,
                                       text=True, cwd=sandbox)

    arches = tool("/usr/bin/lipo", "-archs", str(path)).split()
    require(arches and all(re.fullmatch(r"[A-Za-z0-9_]+", a) for a in arches), "bad-lipo-output")
    result = {"architectures": arches, "export": export}
    if "arm64" not in arches:
        return dict(result, loader="no-arm64")
    links = tool("/usr/bin/otool", "-arch", "arm64", "-L", str(path))
    # Report ONNX install names and references only, never absolute build paths.
    result["onnx_names"] = re.findall(
        r"(?m)^[ \t]+((?:@(?:rpath|loader_path|executable_path)/)?libonnxruntime[.0-9]*\.dylib)\s",
        links)
    child = subprocess.run([sys.executable, "-IBS", "-c", LOAD, str(path), export],
                           env=env, cwd=sandbox, stdin=subprocess.DEVNULL,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=8)
    states = {0: "loaded-export-found", 10: "dlopen-failed", 11: "loaded-missing-export"}
    require(child.returncode in states, "loader-child-failed")
    return dict(result, loader=states[child.returncode])


def release_copy(filename, checksum):
    # The RID build flattens native assets. Compare only known names and never load this copy.
    root = APP.resolve() / "bin/Release/net10.0/osx-arm64"
    if not root.is_dir():
        return "no-build-directory"
    file = root / filename
    require(file.resolve() == file, "unexpected-output-path")
    if not file.is_file():
        return "absent"
    with file.open("rb") as stream:
        return "identical" if digest(stream).hex() == checksum else "different"


def probe(report, scratch):
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages")).resolve()
    report["checking"] = "app-restore"
    assets = json.loads((APP / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
    report["target"], resolved = graph(assets, cache)
    report["versions"] = {p: resolved.get(p.lower(), (None,))[0] for p in (*RELATED, *PACKAGES)}
    rows = report["assets"] = []
    for name, (pin, expected, paths) in PACKAGES.items():
        report["checking"] = name
        if name.lower() not in resolved:
            rows.append({"package": name, "status": "absent-from-target", "expected": list(paths)})
            continue
        version, node, library = resolved[name.lower()]
        require(version == pin, "unverified-version")
        folder = cache / name.lower() / pin
        require(library["path"] == f"{name.lower()}/{pin}" and folder.resolve() == folder,
                "unexpected-package-path")
        require(set(paths).issubset(library["files"]), "incomplete-package-manifest")
        dest = scratch / name
        dest.mkdir()
        hashes = stage(folder, paths, expected, dest)
        for relative, export in paths.items():
            path = dest / Path(relative).name
            row = {"package": name, "path": relative, "selection": selection(node, relative),
                   "sha256": hashes[path.name]}
            rows.append(row)
            row["release_root_copy"] = release_copy(path.name, row["sha256"])
            row.update(inspect(path, export, scratch))
        if name == SHERPA:
            report["sherpa_ort_alias_identical"] = hashes[ORT] == hashes[SHERPA_ORT]
    report["unversioned_ort_providers"] = [r["package"] for r in rows if r.get("path") == ARM + ORT]
    del report["checking"]


def main(out):
    report = {"os": platform.system(), "arch": platform.machine(), "status": "harness-error"}
    out.mkdir(parents=True, exist_ok=True)
    require(not out.is_symlink(), "invalid-evidence-dir")
    try:
        sha = subprocess.check_output(["git", "rev-parse", "--verify", "HEAD"], timeout=5,
                                      text=True, stderr=subprocess.DEVNULL).strip()
        require(re.fullmatch("[0-9a-f]{40}", sha), "invalid-sha")
        report["sha"] = sha
        if sys.platform == "darwin":
            report["macOS"] = platform.mac_ver()[0]
        if (sys.platform != "darwin" or report["arch"] != "arm64"
                or int(report["macOS"].split(".")[0]) < 15):
            report["status"] = "unsupported-host"
        else:
            with tempfile.TemporaryDirectory(prefix="s7-") as work:
                probe(report, Path(work).resolve())
            report["status"] = "measured"
    except ProbeError as error:
        report["error"] = str(error)
    except Exception as error:
        # Never disclose NuGet roots, tool output or exception messages.
        report["error"] = type(error).__name__
    with tempfile.NamedTemporaryFile(mode="w", dir=out, delete=False, encoding="utf-8") as evidence:
        json.dump(report, evidence, indent=2)
        evidence.write("\n")
    os.replace(evidence.name, out / "probe.json")
    print("S7 native", report["status"], report.get("checking", ""), report.get("error", ""))
    return 2 if report["status"] == "harness-error" else 0


def time_limit(signum, frame):
    raise ProbeError("probe-timeout")


if __name__ == "__main__":
    signal.signal(signal.SIGALRM, time_limit)
    signal.alarm(90)
    try:
        sys.exit(main(Path(sys.argv[1]) / "native"))
    except (OSError, ProbeError) as error:
        sys.exit("S7 evidence write failed (" + type(error).__name__ + ")")
