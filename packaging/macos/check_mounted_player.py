"""Run the product's player check on this job's own read-only, ad hoc disk."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import package_disk as disk
from check_mounted_components import digest, physical, trusted
from probe_bundle import OFFLINE, EXE, FLAGS, ProbeError, environment, require, run


def check(root):
    folder = root / "ccp-disk"
    image = folder / disk.DMG
    receipt = json.loads(physical(root / "disk-result.json", root).read_text())
    target = root / "mini-player.png"
    require(not os.path.lexists(target), "existing-output")
    require(receipt.get("result") == "pass" and receipt.get("signing") == "ad-hoc" and
            receipt.get("notarization") == "skipped" and receipt.get("launch_exit") == "0", "package")
    require(image.is_file() and not image.is_symlink() and image.resolve() == image, "local-image")
    require(digest(image) == receipt["dmg_sha256"], "disk-digest")
    sha = run("git", "rev-parse", "HEAD").stdout.decode().strip()
    require(re.fullmatch(r"[a-f0-9]{40}", sha) and sha == receipt["commit"], "revision")
    with tempfile.TemporaryDirectory(dir=root) as temp:
        work = Path(temp)
        env = environment(work, {})
        for key in ("DOTNET_ROOT", "DOTNET_ROOT_ARM64"):
            env.pop(key, None)
        home = Path(env["HOME"])
        settings = Path(env["CCP_USERDATA_DIR"]) / "settings.json"
        settings.write_text(json.dumps(dict(FLAGS, MotionLevel="Off", MasterVolume=0)))
        sample = work / "bars.mp4"
        generator = work / "generator"
        run("xcrun", "swiftc", "-target", "arm64-apple-macosx15.0", "tools/macos/video/Movement.swift",
            "-o", generator, timeout=100)
        run(*OFFLINE, generator, sample, cwd=home, env=env, timeout=40)
        require(sample.stat().st_size > 1024, "clip")
        shot = work / "player.png"
        with disk.mounted(image) as app:
            run("codesign", "--verify", "--deep", "--strict", app, timeout=180)
            require(all(receipt.get(k) == v for k, v in disk.fingerprint(app).items()), "entry-digest")
            with subprocess.Popen([*OFFLINE, app / EXE, "--video-check", sample, shot], cwd=home, env=env,
                                  stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as proc:
                try:
                    output, err = proc.communicate(timeout=90)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.communicate()
                    raise ProbeError("deadline")
                results = re.findall(r"^  \[(ok|FAIL)\] ", output.decode(errors="ignore"), re.MULTILINE)
                print("PLAYER", sha, "pid", proc.pid, "exit", proc.returncode, "checks", ",".join(results))
                for line in output.decode(errors="ignore").splitlines():
                    if re.fullmatch(r"  \[(?:ok|FAIL)\] close ends LibVLC's threads \(threads [0-9]+ before, [0-9]+ open, [0-9]+ after\)", line):
                        print("PLAYER", line)
                require(proc.returncode == 0 and results == ["ok"] * 7 and b"PASS" in output.splitlines(), "playback")
                require(physical(shot, work).stat().st_size < 2000000, "capture-size")
                content = shot.read_bytes()
                require(content.startswith(b"\x89PNG\r\n\x1a\n") and content[12:16] == b"IHDR"
                        and content.endswith(b"IEND\xaeB\x60\x82"), "capture")
                with target.open("xb") as output_file:
                    output_file.write(content)


if __name__ == "__main__":
    try:
        check(trusted())
    except ProbeError as error:
        sys.exit("PLAYER failed " + str(error))
    except Exception as error:
        sys.exit("PLAYER failed " + type(error).__name__)
