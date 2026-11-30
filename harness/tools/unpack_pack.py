#!/usr/bin/env python3
import argparse
import json
import os
import pathlib
import shutil
import tarfile

PROJECT = pathlib.Path(os.environ["SA_SHOWCASE_PROJECT"])
REC_DIR = pathlib.Path(os.environ.get("SA_REC_DIR", pathlib.Path.home() / ".cache" / "sa-rec"))  # on disk: /tmp is RAM on this machine
STAGE_DIR = pathlib.Path(os.environ.get("SA_STAGE_DIR", pathlib.Path.home() / ".cache" / "sa-pack-stage"))  # a staged .unitypackage can be several GB
ACTIVE_PACK = PROJECT / "Assets" / "ActivePack"
SA_MATERIALS = PROJECT / "Assets" / "SA" / "Materials"
GENERATED = PROJECT / "Assets" / "ShowcaseHarness" / "Generated"
MANIFEST = PROJECT / "Packages" / "manifest.json"
MANIFEST_BASE = pathlib.Path(__file__).resolve().parents[1] / "Unity" / "manifest.json"


def safe_remove(path: pathlib.Path) -> None:
    if path.is_symlink() or path.is_file():
        path.unlink()
    elif path.is_dir():
        shutil.rmtree(path)


def clean_workspace() -> None:
    if MANIFEST_BASE.exists():
        shutil.copy2(MANIFEST_BASE, MANIFEST)
    for p in [
        ACTIVE_PACK,
        PROJECT / "Assets" / "ActivePack.meta",
        SA_MATERIALS,
        PROJECT / "Assets" / "SA" / "Materials.meta",
        GENERATED,
        PROJECT / "Assets" / "ShowcaseHarness" / "Generated.meta",
        REC_DIR,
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

    entries = {}
    with tarfile.open(pkg_file, "r:*") as tf:
        for member in tf.getmembers():
            if not member.isfile():
                continue
            parts = pathlib.PurePosixPath(member.name.lstrip("./")).parts
            if len(parts) < 2:
                continue
            guid, kind = parts[0], parts[1]
            if kind not in ("pathname", "asset", "asset.meta"):
                continue
            f = tf.extractfile(member)
            if f is None:
                continue
            entries.setdefault(guid, {})[kind] = f.read()

    written = 0
    dirs_created = 0
    skipped = 0
    for guid, blobs in entries.items():
        raw_path = blobs.get("pathname")
        if not raw_path:
            skipped += 1
            continue
        rel = raw_path.decode("utf-8", errors="replace").splitlines()[0].strip().replace("\\", "/")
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

        asset_bytes = blobs.get("asset")
        meta_bytes = blobs.get("asset.meta")
        if asset_bytes is not None:
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(asset_bytes)
            written += 1
        else:
            dest.mkdir(parents=True, exist_ok=True)
            dirs_created += 1

        if meta_bytes is not None:
            meta_dest = pathlib.Path(str(dest) + ".meta")
            meta_dest.parent.mkdir(parents=True, exist_ok=True)
            meta_dest.write_bytes(meta_bytes)

    rec_dir = REC_DIR
    rec_dir.mkdir(parents=True, exist_ok=True)
    summary = {
        "pkg_id": str(meta_info.get("id", pkg_dir.name.split("_")[0])),
        "slug": meta_info.get("slug", pkg_dir.name.split("_", 1)[1] if "_" in pkg_dir.name else pkg_dir.name),
        "name": meta_info.get("name", pkg_dir.name),
        "version": meta_info.get("version", ""),
        "files_written": written,
        "dirs_created": dirs_created,
        "skipped": skipped,
    }
    (rec_dir / "pack_meta.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    return summary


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
