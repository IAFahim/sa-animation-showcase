#!/usr/bin/env python3
"""Turn a UPM package checkout into a pack folder (package.unitypackage + metadata.json) the pipeline reads.

A git UPM package carries the same assets and .meta GUIDs a .unitypackage does, so packing it once puts it
on the pack host beside the Asset Store packs and run_pack.py records and publishes it unchanged.

    upm_pack.py <checkout> <out_dir> --pkg-id vex-lutha --slug unity-package --name "Lutha"
"""
import argparse
import io
import json
import pathlib
import re
import subprocess
import tarfile

GUID = re.compile(r"^guid:\s*([0-9a-fA-F]{32})\s*$", re.M)


def add_bytes(tf: tarfile.TarFile, name: str, data: bytes) -> None:
    info = tarfile.TarInfo(name)
    info.size = len(data)
    tf.addfile(info, io.BytesIO(data))


def pack(checkout: pathlib.Path, out: pathlib.Path, root: str) -> int:
    count = 0
    with tarfile.open(out, "w:gz") as tf:
        for meta in sorted(checkout.rglob("*.meta")):
            rel = meta.relative_to(checkout)
            if rel.parts[0].startswith("."):
                continue
            asset = meta.with_suffix("")
            m = GUID.search(meta.read_text(encoding="utf-8", errors="replace"))
            if not m or not asset.exists():
                continue
            guid = m.group(1).lower()
            add_bytes(tf, f"{guid}/pathname", f"Assets/{root}/{rel.with_suffix('').as_posix()}".encode())
            tf.add(meta, f"{guid}/asset.meta")
            if asset.is_file():
                tf.add(asset, f"{guid}/asset")
            count += 1
    return count


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("checkout", type=pathlib.Path)
    ap.add_argument("out_dir", type=pathlib.Path)
    ap.add_argument("--pkg-id", required=True)
    ap.add_argument("--slug", required=True)
    ap.add_argument("--name", required=True)
    args = ap.parse_args()

    args.out_dir.mkdir(parents=True, exist_ok=True)
    root = re.sub(r"[^A-Za-z0-9_-]", "", args.name) or args.pkg_id
    assets = pack(args.checkout, args.out_dir / "package.unitypackage", root)
    git = lambda *a: subprocess.run(["git", "-C", str(args.checkout), *a], capture_output=True, text=True).stdout.strip()
    meta = {
        "pkg_id": args.pkg_id,
        "name": args.name,
        "slug": args.slug,
        "source": git("remote", "get-url", "origin"),
        "commit": git("rev-parse", "HEAD"),
        "assets": assets,
    }
    (args.out_dir / "metadata.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(meta))


if __name__ == "__main__":
    main()
