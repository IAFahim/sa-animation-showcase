#!/usr/bin/env python3
import argparse
import gzip
import json
import os
import pathlib
import re
import shutil
import tarfile

PROJECT = pathlib.Path(os.environ["SA_SHOWCASE_PROJECT"])
STAGE_DIR = pathlib.Path(os.environ.get("SA_STAGE_DIR", pathlib.Path.home() / ".cache" / "sa-pack-stage"))  # a staged .unitypackage can be several GB
ACTIVE_PACK = PROJECT / "Assets" / "ActivePack"
SA_MATERIALS = PROJECT / "Assets" / "SA" / "Materials"
GENERATED = PROJECT / "Assets" / "ShowcaseHarness" / "Generated"
MANIFEST = PROJECT / "Packages" / "manifest.json"
MANIFEST_BASE = PROJECT / "UserSettings" / "sa-manifest.base.json"  # the project's own manifest, saved before the first pack touches it
GUID = re.compile(r"[0-9a-fA-F]{32}")


def package_stream(raw):
    """A .unitypackage as a forward-only stream. tarfile's own "r|gz" reader breaks on the FEXTRA header Unity writes, so gzip reads it."""
    gzipped = raw.read(2) == b"\x1f\x8b"
    raw.seek(0)
    return gzip.GzipFile(fileobj=raw) if gzipped else raw


def safe_remove(path: pathlib.Path) -> None:
    if path.is_symlink() or path.is_file():
        path.unlink()
    elif path.is_dir():
        shutil.rmtree(path)


def clean_workspace() -> None:
    if MANIFEST_BASE.exists():
        shutil.copy2(MANIFEST_BASE, MANIFEST)
    else:
        MANIFEST_BASE.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(MANIFEST, MANIFEST_BASE)
    for p in [
        ACTIVE_PACK,
        PROJECT / "Assets" / "ActivePack.meta",
        SA_MATERIALS,
        PROJECT / "Assets" / "SA" / "Materials.meta",
        PROJECT / "Assets" / "SA" / "Shaders",
        PROJECT / "Assets" / "SA" / "Shaders.meta",
        GENERATED,
        PROJECT / "Assets" / "ShowcaseHarness" / "Generated.meta",
    ]:
        safe_remove(p)
    ACTIVE_PACK.mkdir(parents=True, exist_ok=True)
    SA_MATERIALS.mkdir(parents=True, exist_ok=True)
    GENERATED.mkdir(parents=True, exist_ok=True)


def unpack_unitypackage(pkg_dir: pathlib.Path) -> dict:
    pkg_file = pkg_dir / "package.unitypackage"
    if not pkg_file.exists():
        raise FileNotFoundError(f"Missing {pkg_file}")

    clean_workspace()

    meta_info = {}
    meta_file = pkg_dir / "metadata.json"
    if meta_file.exists():
        meta_info = json.loads(meta_file.read_text(encoding="utf-8"))

    staging = PROJECT / "Temp" / "sa-unpack"  # one asset at a time to disk: a pack can be larger than free memory
    safe_remove(staging)
    staging.mkdir(parents=True)
    paths = {}
    with open(pkg_file, "rb") as raw, package_stream(raw) as stream, tarfile.open(fileobj=stream, mode="r|") as tf:
        for member in tf:
            if not member.isfile():
                continue
            parts = pathlib.PurePosixPath(member.name.lstrip("./")).parts
            if len(parts) < 2 or not GUID.fullmatch(parts[0]):
                continue
            guid, kind = parts[0], parts[1]
            if kind not in ("pathname", "asset", "asset.meta"):
                continue
            f = tf.extractfile(member)
            if f is None:
                continue
            if kind == "pathname":
                paths[guid] = f.read().decode("utf-8", errors="replace")
            else:
                with open(staging / f"{guid}.{kind}", "wb") as out:
                    shutil.copyfileobj(f, out, 1 << 20)

    written = 0
    dirs_created = 0
    skipped = 0
    for guid, raw_path in paths.items():
        rel = raw_path.splitlines()[0].strip().replace("\\", "/") if raw_path.strip() else ""
        rel = rel.lstrip("/")
        if rel.startswith("Assets/"):
            rel = rel[len("Assets/"):]
        if not rel or rel == "Assets":
            continue
        parts = [p for p in rel.split("/") if p not in ("", ".")]
        if any(p == ".." for p in parts):
            skipped += 1
            continue
        lower_rel = rel.lower()
        if lower_rel.endswith((".cs", ".asmdef", ".asmref", ".dll")):
            skipped += 1
            continue
        dest = ACTIVE_PACK.joinpath(*parts)

        asset_file = staging / f"{guid}.asset"
        meta_file = staging / f"{guid}.asset.meta"
        if asset_file.exists():
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.move(asset_file, dest)
            written += 1
        else:
            dest.mkdir(parents=True, exist_ok=True)
            dirs_created += 1

        if meta_file.exists():
            meta_dest = pathlib.Path(str(dest) + ".meta")
            meta_dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.move(meta_file, meta_dest)
    skipped += sum(1 for f in staging.glob("*.asset") if f.stem not in paths)
    safe_remove(staging)

    return {
        "pkg_id": str(meta_info.get("id", pkg_dir.name.split("_")[0])),
        "slug": meta_info.get("slug", pkg_dir.name.split("_", 1)[1] if "_" in pkg_dir.name else pkg_dir.name),
        "name": meta_info.get("name", pkg_dir.name),
        "version": meta_info.get("version", ""),
        "files_written": written,
        "dirs_created": dirs_created,
        "skipped": skipped,
    }


def main() -> None:
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    u = sub.add_parser("unpack")
    u.add_argument("pkg_dir", type=pathlib.Path)
    sub.add_parser("clean")
    args = ap.parse_args()
    if args.cmd == "clean":
        clean_workspace()
        safe_remove(STAGE_DIR)
        print(json.dumps({"status": "cleaned"}))
    else:
        summary = unpack_unitypackage(args.pkg_dir)
        print(json.dumps(summary, indent=2))


if __name__ == "__main__":
    main()
