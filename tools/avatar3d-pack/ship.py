#!/usr/bin/env python3
"""The bought 3D companion in a shipped build: check it, or add her encrypted pack to a Linux tarball.

  python3 tools/avatar3d-pack/ship.py check <publish-dir | tarball.tar.gz> [--require]
      Refuses (exit 1) a build that carries any raw file of hers: a Resources/avatar3d_emotes/ or
      Resources/avatar3d_tube/ folder, a dressing room build/ folder under Resources/web/, or anything in
      Resources/avatar3d/ that is not an encrypted .bin. Prints whether her pack is there and its size.
      --require also fails when the pack is missing (a cut that must ship her).

  python3 tools/avatar3d-pack/ship.py add-to-tarball <in.tar.gz> <pack-dir> <out.tar.gz>
      The Linux tarball is built on CI, which never holds her files. This copies the tarball, adding the pack's
      .bin files under ConditioningControlPanel/Resources/avatar3d/ with build-tarball.sh's normalisation
      (owner 0, mtime 0, mode 0644, sorted, no gzip timestamp). The input tarball must not carry a pack already.

Prints counts and sizes only.
"""
import gzip
import os
import sys
import tarfile

TOP = "ConditioningControlPanel"
RAW_DIRS = ("Resources/avatar3d_emotes/", "Resources/avatar3d_tube/", "Resources/web/dressing/build/")
PACK_DIR = "Resources/avatar3d/"


def entries(target):
    """(relative path under the app root, size) for every file of a publish folder or a tarball."""
    if os.path.isdir(target):
        for base, _dirs, files in os.walk(target):
            for name in files:
                full = os.path.join(base, name)
                yield os.path.relpath(full, target).replace(os.sep, "/"), os.path.getsize(full)
    else:
        with tarfile.open(target, "r:gz") as t:
            for m in t.getmembers():
                if m.isfile():
                    rel = m.name.split("/", 1)[1] if m.name.startswith(TOP + "/") else m.name
                    yield rel, m.size


def check(target, require):
    bad, pack, size = [], 0, 0
    for rel, n in entries(target):
        low = rel.lower()
        if any(low.startswith(d.lower()) for d in RAW_DIRS):
            bad.append(rel)
        elif low.startswith(PACK_DIR.lower()):
            if low.endswith(".bin") and "/" not in rel[len(PACK_DIR):]:
                pack += 1
                size += n
            else:
                bad.append(rel)
    if bad:
        print(f"avatar3d: {len(bad)} raw file(s) of hers in {target}:", file=sys.stderr)
        for rel in bad[:10]:
            print("   " + rel, file=sys.stderr)
        return 1
    if pack == 0:
        print(f"avatar3d: no pack in {target}: this build ships without the 3D companion")
        return 1 if require else 0
    print(f"avatar3d: encrypted pack present, {pack} files, {size / 1048576:.1f} MB, no raw file of hers")
    return 0


def add_to_tarball(src, pack_dir, out):
    bins = sorted(f for f in os.listdir(pack_dir) if f.endswith(".bin"))
    if "pack.bin" not in bins:
        print(f"avatar3d: {pack_dir} holds no pack.bin", file=sys.stderr)
        return 1
    if any(rel.lower().startswith(PACK_DIR.lower()) for rel, _ in entries(src)):
        print(f"avatar3d: {src} already carries a pack", file=sys.stderr)
        return 1

    def norm(ti):
        ti.uid = ti.gid = 0
        ti.uname = ti.gname = ""
        ti.mtime = 0
        return ti

    added = 0
    with tarfile.open(src, "r:gz") as old, open(out, "wb") as raw, \
            gzip.GzipFile(filename="", mode="wb", fileobj=raw, mtime=0) as gz, \
            tarfile.open(fileobj=gz, mode="w", format=tarfile.GNU_FORMAT) as new:
        members = old.getmembers()
        names = {m.name for m in members}
        for m in members:
            new.addfile(m, old.extractfile(m) if m.isfile() else None)
            if m.name == f"{TOP}/Resources" and f"{TOP}/{PACK_DIR.rstrip('/')}" not in names:
                d = tarfile.TarInfo(f"{TOP}/{PACK_DIR.rstrip('/')}")
                d.type, d.mode = tarfile.DIRTYPE, 0o755
                new.addfile(norm(d))
                for name in bins:
                    full = os.path.join(pack_dir, name)
                    ti = norm(new.gettarinfo(full, arcname=f"{TOP}/{PACK_DIR}{name}"))
                    ti.mode = 0o644
                    with open(full, "rb") as fh:
                        new.addfile(ti, fh)
                    added += 1
    if added == 0:
        os.remove(out)
        print(f"avatar3d: {src} has no {TOP}/Resources folder", file=sys.stderr)
        return 1
    print(f"avatar3d: {added} pack files added -> {out}")
    return check(out, True)


def main(argv):
    if len(argv) >= 2 and argv[0] == "check":
        return check(argv[1], "--require" in argv[2:])
    if len(argv) == 4 and argv[0] == "add-to-tarball":
        return add_to_tarball(argv[1], argv[2], argv[3])
    print(__doc__, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
