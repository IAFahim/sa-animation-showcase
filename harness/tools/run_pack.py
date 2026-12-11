#!/usr/bin/env python3
import argparse
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import time
from collections import Counter

from parity_receipt import parity_failures

PROJECT = pathlib.Path(os.environ["SA_SHOWCASE_PROJECT"])
REC_DIR = pathlib.Path(os.environ.get("SA_REC_DIR", pathlib.Path.home() / ".cache" / "sa-rec"))  # on disk: /tmp is RAM on this machine
STAGE_DIR = pathlib.Path(os.environ.get("SA_STAGE_DIR", pathlib.Path.home() / ".cache" / "sa-pack-stage"))  # a staged .unitypackage can be several GB
TOOLS_DIR = pathlib.Path(__file__).resolve().parent
README_PATH = pathlib.Path(__file__).resolve().parents[2] / "README.md"
NIX_HOST = os.environ["SA_PACK_HOST"]
NIX_PACKS = os.environ["SA_PACK_DIR"]


def run(cmd, check=True, cwd=None):
    res = subprocess.run(cmd, text=True, capture_output=True, cwd=cwd)
    if check and res.returncode != 0:
        raise RuntimeError(
            f"Command failed ({res.returncode}): {' '.join(cmd)}\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        )
    return res


def unity_cli(args: list[str], check=True, timeout=60, reload_wait_sec=300.0):
    # A domain reload (after an import or recompile) leaves the editor's command server down for a while;
    # the CLI reports that as PIPELINE_UNREACHABLE, so wait it out instead of failing the pack.
    deadline = time.time() + reload_wait_sec
    while True:
        res = subprocess.run(
            ["unity", "command", "--timeout", str(int(timeout)), "--result-only", *args],
            text=True, capture_output=True, cwd=PROJECT, timeout=timeout + 30,
        )
        if res.returncode == 0 or "PIPELINE_UNREACHABLE" not in res.stdout or time.time() > deadline:
            break
        time.sleep(3.0)
    if check and res.returncode != 0:
        raise RuntimeError(
            f"unity command failed ({res.returncode}): {' '.join(args)}\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        )
    return res


def unity_eval(code: str, timeout=60, retries=15, sleep_sec=2.0) -> str:
    last_err = None
    for _ in range(retries):
        try:
            res = unity_cli(["script", "eval", "--code", code], check=True, timeout=timeout)
            out_lines = []
            for ln in res.stdout.splitlines():
                if ln.startswith("A new version of the Unity CLI") or ln.startswith("Run unity self-update"):
                    continue
                out_lines.append(ln)
            return "\n".join(out_lines).strip()
        except Exception as e:
            last_err = e
            time.sleep(sleep_sec)
    raise RuntimeError(f"unity_eval failed after {retries} attempts: {last_err}")


def unity_is_alive() -> bool:
    res = subprocess.run(
        ["pgrep", "-f", os.environ["SA_UNITY_EDITOR"]],
        text=True, capture_output=True,
    )
    return res.returncode == 0


def wait_for_edit_mode(timeout_sec: float = 120.0) -> None:
    deadline = time.time() + timeout_sec
    last_err = None
    while time.time() < deadline:
        try:
            state = unity_eval(
                'return $"{UnityEditor.EditorApplication.isPlaying}|{UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode}";',
                timeout=30, retries=1,
            ).strip().strip('"')
            if state == "False|False":
                return
            if state.startswith("True|"):
                unity_cli(["editor.playmode", "stop"], check=False, timeout=30)
            last_err = f"state={state}"
        except Exception as e:
            last_err = str(e)
        time.sleep(1.0)
    raise RuntimeError(f"Unity did not return to Edit Mode within {timeout_sec}s (last={last_err})")


def clip_keys(rows, label):
    if not isinstance(rows, list):
        return None
    keys = []
    seen = set()
    for row in rows:
        if not isinstance(row, dict):
            return None
        name, guid, local_id = row.get(label), row.get("guid"), row.get("local_id")
        if (not isinstance(name, str) or not isinstance(guid, str) or not re.fullmatch(r"[0-9a-f]{32}", guid)
                or type(local_id) is not int or local_id == 0 or not -(1 << 63) <= local_id < (1 << 63)
                or (guid, local_id) in seen):
            return None
        seen.add((guid, local_id))
        keys.append((name, guid, local_id))
    return keys


def recorded_part(part_dir: pathlib.Path) -> tuple[str, tuple] | None:
    report = part_dir / "report.json"
    if not ((part_dir / "done.flag").exists() and report.exists()):
        return None
    try:
        data = json.loads(report.read_text(encoding="utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return None
    if not isinstance(data, dict) or not isinstance(raw := data.get("character_name"), str) or not raw:
        return None
    clips = clip_keys(data.get("clips"), "clip")
    return (raw, tuple(clips)) if clips is not None else None


def reuse_parts(rec_root: pathlib.Path, planned: dict, character_count: int) -> set[str]:
    """Give every finished part the label the current plan uses for it, and drop the rest.

    Match the raw character label and ordered clips, not just the directory spelling.
    Ambiguous label-and-clip matches are re-recorded; even a unique match is not native asset identity.
    """
    parked = rec_root / ".reuse"
    if parked.exists():
        shutil.rmtree(parked)
    parked.mkdir()
    targets = Counter((label.partition("-")[2], receipt) for label, (_, receipt) in planned.items())
    finished, ambiguous, reused = {}, set(), set()
    for d in sorted(p for p in rec_root.glob("char*") if p.is_dir()):
        receipt = recorded_part(d)
        if receipt is None:
            shutil.rmtree(d)
            continue
        key = (d.name.partition("-")[2], receipt)
        if key in finished:
            ambiguous.add(key)
        finished[key] = d.rename(parked / d.name)
    for label, (ci, receipt) in planned.items():
        key = (label.partition("-")[2], receipt)
        if targets[key] != 1 or key in ambiguous:
            continue
        src = finished.pop(key, None)
        if src is None:
            continue
        dest = src.rename(rec_root / label)
        report = dest / "report.json"
        data = json.loads(report.read_text(encoding="utf-8"))
        data["character_index"], data["character_count"] = ci, character_count
        report.write_text(json.dumps(data, indent=2), encoding="utf-8")
        reused.add(label)
    shutil.rmtree(parked)
    return reused


def quarantine_parts(pub_dir: pathlib.Path, stems) -> None:
    suffixes = (".ass", "_side_by_side.mp4", "_contact_sheet.png", "_parity_report.json", "_notes.md")
    names = {stem + suffix for stem in stems for suffix in suffixes}
    files = [p for p in pub_dir.iterdir() if p.name in names and (p.is_file() or p.is_symlink())]
    if files:
        parked = pathlib.Path(tempfile.mkdtemp(prefix=".stale-pub-", dir=pub_dir.parent))
        summaries = (pub_dir / n for n in ("pack_summary.json", "release_notes.md", "gh_release_notes.md"))
        for path in (*files, *(p for p in summaries if p.is_file() or p.is_symlink())):
            path.replace(parked / path.name)


def safe_name(name: str) -> str:
    s = re.sub(r"[^A-Za-z0-9_-]+", "_", name).strip("_")[:32]
    return s or "char"


def split_chunks(total: int, max_clips: int) -> list[tuple[int, int]]:
    if total <= 0:
        return []
    return [(s, min(total - 1, s + max_clips - 1)) for s in range(0, total, max_clips)]


def unpack_pack(pkg_id: str, slug: str) -> None:
    stage_dir = STAGE_DIR / pkg_id
    if stage_dir.exists():
        shutil.rmtree(stage_dir)
    stage_dir.mkdir(parents=True, exist_ok=True)
    try:
        run(["rsync", "-av", f"{NIX_HOST}:{NIX_PACKS}/{pkg_id}_{slug}/", f"{stage_dir}/"])
        run([sys.executable, str(TOOLS_DIR / "unpack_pack.py"), "unpack", str(stage_dir)])
    finally:
        if stage_dir.exists():
            shutil.rmtree(stage_dir)


def inspect_pack(pkg_id: str, slug: str, name: str) -> dict:
    """Import the active pack and return its characters and clip counts; the plan lands in Temp/sa."""
    wait_for_edit_mode()
    inspect_code = (
        "UnityEditor.AssetDatabase.Refresh(UnityEditor.ImportAssetOptions.ForceSynchronousImport); "
        f"return ShowcaseHarness.Editor.ShowcaseSceneBuilder.InspectActivePack({json.dumps(pkg_id)}, {json.dumps(slug)}, {json.dumps(name)});"
    )
    pack_info = json.loads(unity_eval(inspect_code, timeout=600, retries=10, sleep_sec=2.0).splitlines()[-1].strip())
    if isinstance(pack_info, str):
        pack_info = json.loads(pack_info)
    if not pack_info.get("characters"):
        raise RuntimeError(f"InspectActivePack returned 0 characters for {pkg_id} ({slug}): {pack_info}")
    return pack_info


def record_part(pkg_id: str, slug: str, name: str, ci: int, start_clip: int, end_clip: int,
                part_dir: pathlib.Path, transitions: bool = False, mirror: bool = False, in_place: bool = False,
                clips_folder: str = "", blend_trees: bool = False, sa_blend_seconds: float = 0.0,
                all_pairs: bool = False, wait_seconds: float = 600.0) -> dict:
    """Build one character's scene, play it, wait for the recorder to finish in part_dir, and return the build summary."""
    if part_dir.exists():
        shutil.rmtree(part_dir)
    part_dir.mkdir(parents=True)
    wait_for_edit_mode()

    build_code = (
        f"return ShowcaseHarness.Editor.ShowcaseSceneBuilder.BuildForCharacter("
        f"{json.dumps(pkg_id)}, {json.dumps(slug)}, {json.dumps(name)}, {ci}, {start_clip}, {end_clip}, "
        f"{json.dumps(str(part_dir))}, {str(transitions).lower()}, {str(mirror).lower()}, {str(in_place).lower()}, "
        f"{json.dumps(clips_folder) if clips_folder else 'null'}, {str(blend_trees).lower()}, {sa_blend_seconds:.4f}f, "
        f"{str(all_pairs).lower()});"
    )
    build_out = unity_eval(build_code, timeout=180, retries=10, sleep_sec=2.0)
    print(f"[run_pack] Built {part_dir.name} (clips {start_clip}..{end_clip}): {build_out}", flush=True)
    build_info = json.loads(build_out.splitlines()[-1].strip())
    if isinstance(build_info, str):
        build_info = json.loads(build_info)
    if build_info.get("errors"):
        raise RuntimeError(f"BuildForCharacter errors in {part_dir.name}: {build_info['errors']}")

    unity_cli(["editor.playmode", "start"], check=True, timeout=60)

    done_flag = part_dir / "done.flag"
    error_txt = part_dir / "error.txt"
    deadline = time.time() + wait_seconds
    while time.time() < deadline:
        if error_txt.exists():
            raise RuntimeError(f"Recording error in {part_dir.name}: {error_txt.read_text(encoding='utf-8')}")
        if done_flag.exists():
            break
        if not unity_is_alive():
            raise RuntimeError(f"Unity process died during recording of {part_dir.name}")
        time.sleep(0.5)
    else:
        raise RuntimeError(f"Timed out after {wait_seconds:.0f}s waiting for {done_flag}")

    wait_for_edit_mode(timeout_sec=120.0)
    return build_info


def record_transitions(pkg_id: str, slug: str, name: str, skip_unpack: bool, sa_blend_seconds: float = 0.0) -> None:
    """Play each character through a schedule of clip switches: Unity cross-fades, SA inertializes.

    Every switch is printed with the largest frame-to-frame bone jump of a hard cut, Unity and SA
    beside the largest jump the clips make on their own nearby, so an unnatural switch stands out.
    """
    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    if not skip_unpack:
        unpack_pack(pkg_id, slug)
    out_root = REC_DIR / pkg_id / ("transitions" if sa_blend_seconds <= 0 else f"transitions-sa{sa_blend_seconds:.3f}")
    if out_root.exists():
        shutil.rmtree(out_root)
    for ch in inspect_pack(pkg_id, slug, name)["characters"]:
        ci, clip_count = int(ch["index"]), int(ch["clip_count"])
        if clip_count < 2:
            continue
        part_dir = out_root / f"char{ci}-{safe_name(str(ch['name']))}"
        record_part(pkg_id, slug, name, ci, 0, clip_count - 1, part_dir, transitions=True, sa_blend_seconds=sa_blend_seconds)
        data = json.loads((part_dir / "transitions.json").read_text(encoding="utf-8"))
        print(f"[transitions] {part_dir.name}: unity blend {data['blend_seconds']} s, sa blend {data['sa_blend_seconds']} s, {len(data['switches'])} switches, "
              f"settled offset {data['settled_offset_cm']:.4f} cm", flush=True)
        for s in data["switches"]:
            print(f"[transitions]   {s['from']} -> {s['to']}{' (interrupts)' if s['interrupts_blend'] else ''}: "
                  f"jump cut {s['cut_jump_cm']:.2f} unity {s['unity_peak_cm']:.2f} sa {s['sa_peak_cm']:.2f} ({s.get('sa_peak_bone', '').split('/')[-1]}) "
                  f"own {s['normal_peak_cm']:.2f} cm | accel cut {s['cut_accel_cm']:.2f} unity {s['unity_peak_accel_cm']:.2f} "
                  f"sa {s['sa_peak_accel_cm']:.2f} own {s['normal_peak_accel_cm']:.2f} cm", flush=True)


def record_blend_trees(pkg_id: str, slug: str, name: str, skip_unpack: bool) -> None:
    """Play an idle and eight looping walk directions through Unity 2D Simple Directional blend trees (8, 4 and 2
    directions) and through SA's directional blend, while the velocity sweeps full turns at three speeds.

    Unity's tree is set to SA's cycle phase each frame, so the bone error is the weights and the pose blending alone.
    Each segment prints the largest and median bone error and the largest one-frame bone move on each side.
    """
    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    if not skip_unpack:
        unpack_pack(pkg_id, slug)
    out_root = REC_DIR / pkg_id / "blend-trees"
    if out_root.exists():
        shutil.rmtree(out_root)
    for ch in inspect_pack(pkg_id, slug, name)["characters"]:
        ci, clip_count = int(ch["index"]), int(ch["clip_count"])
        part_dir = out_root / f"char{ci}-{safe_name(str(ch['name']))}"
        try:
            record_part(pkg_id, slug, name, ci, 0, 8, part_dir, blend_trees=True)
        except RuntimeError as error:
            print(f"[blend] {part_dir.name}: skipped, {error}", flush=True)
            continue
        data = json.loads((part_dir / "blend.json").read_text(encoding="utf-8"))
        for s in data["segments"]:
            print(f"[blend] {part_dir.name} {s['set']}, {s['segment']}: max {s['max_pos_cm']:.3f} cm "
                  f"median {s['median_pos_cm']:.3f} cm ({s['worst_bone'].split('/')[-1]} at frame {s['worst_frame']}) | "
                  f"largest one-frame move unity {s['unity_jump_cm']:.2f} sa {s['sa_jump_cm']:.2f} cm", flush=True)


def record_mirror(pkg_id: str, slug: str, name: str, skip_unpack: bool, max_clips: int) -> None:
    """Play each character's first max_clips clips with SA's Mirror, against Unity's plain pose reflected left to right.

    Each SA bone is compared with its mirror partner on Unity's side, reflected across the character's left/right
    plane; Unity's panel is drawn flipped. Parts land in <rec>/<pack>/mirror, one per character.
    """
    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    if not skip_unpack:
        unpack_pack(pkg_id, slug)
    out_root = REC_DIR / pkg_id / "mirror"
    if out_root.exists():
        shutil.rmtree(out_root)
    for ch in inspect_pack(pkg_id, slug, name)["characters"]:
        ci, clip_count = int(ch["index"]), int(ch["clip_count"])
        part_dir = out_root / f"char{ci}-{safe_name(str(ch['name']))}"
        built = record_part(pkg_id, slug, name, ci, 0, min(clip_count, max_clips) - 1, part_dir, mirror=True)
        print(f"[mirror] {part_dir.name}: {built['bone_count']} bones, {built['mirror_kept']} keep their pose, "
              f"{built['mirror_self_off_centre']} props mirror onto themselves, "
              f"{built['mirror_unmatched']} pairs more than 1 cm off the reflection at rest", flush=True)
        for note in built.get("mirror_notes", []):
            print(f"[mirror]   rest: {note}", flush=True)
        report_path = part_dir / "report.json"
        clips = json.loads(report_path.read_text(encoding="utf-8")).get("clips", []) if report_path.exists() else []
        if not clips:
            print(f"[mirror] {part_dir.name}: no clips recorded", flush=True)
            continue
        passed = sum(1 for c in clips if c.get("status") == "PASS")
        print(f"[mirror] {part_dir.name}: {passed}/{len(clips)} PASS | "
              f"max_rot={max(float(c.get('max_bone_rot_deg', 0.0)) for c in clips):.4f}deg | "
              f"max_pos={max(float(c.get('max_bone_pos_cm', 0.0)) for c in clips):.4f}cm", flush=True)
        for c in clips:
            print(f"[mirror]   {c.get('clip')}: {c.get('status')} rot {float(c.get('max_bone_rot_deg', 0.0)):.3f}deg "
                  f"pos {float(c.get('max_bone_pos_cm', 0.0)):.3f}cm worst {c.get('worst_bone')}", flush=True)


def record_in_place(pkg_id: str, slug: str, name: str, skip_unpack: bool, max_clips: int, clips_folder: str = "") -> None:
    """Play each character's first max_clips clips with root motion off: SA bakes them in place, Unity's Animator
    plays them with Apply Root Motion off. SA is compared with Unity's pose less the hips' horizontal travel, and its
    own hips must stay within 1 cm. Each clip is printed with what Unity does with its root motion, since a clip
    whose travel is baked into the pose keeps travelling in Unity. With clips_folder, every clip in that folder plays
    on each character instead, max_clips per part. Parts land in <rec>/<pack>/in-place.
    """
    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    if not skip_unpack:
        unpack_pack(pkg_id, slug)
    out_root = REC_DIR / pkg_id / "in-place"
    if out_root.exists():
        shutil.rmtree(out_root)
    for ch in inspect_pack(pkg_id, slug, name)["characters"]:
        ci, clip_count = int(ch["index"]), int(ch["clip_count"])
        if clips_folder:
            chunks = split_chunks(folder_clip_count(clips_folder), max_clips)
        else:
            chunks = [(0, min(clip_count, max_clips) - 1)]
        clips = []
        for k, (start, end) in enumerate(chunks, 1):
            part_dir = out_root / (f"char{ci}-{safe_name(str(ch['name']))}" + (f"-part{k}" if len(chunks) > 1 else ""))
            record_part(pkg_id, slug, name, ci, start, end, part_dir, in_place=True, clips_folder=clips_folder)
            report_path = part_dir / "report.json"
            clips += json.loads(report_path.read_text(encoding="utf-8")).get("clips", []) if report_path.exists() else []
        passed = sum(1 for c in clips if c.get("status") == "PASS")
        print(f"[in-place] char{ci}-{safe_name(str(ch['name']))}: {passed}/{len(clips)} PASS", flush=True)
        for c in clips:
            print(f"[in-place]   {c.get('clip')}: {c.get('status')} rot {float(c.get('max_bone_rot_deg', 0.0)):.3f}deg "
                  f"pos {float(c.get('max_bone_pos_cm', 0.0)):.3f}cm | hips travel unity {float(c.get('unity_hips_travel_cm', 0.0)):.1f} "
                  f"sa {float(c.get('sa_hips_travel_cm', 0.0)):.3f}cm height gap {float(c.get('max_height_gap_cm', 0.0)):.1f}cm | {c.get('root_motion')} | worst {str(c.get('worst_bone')).split('/')[-1]}", flush=True)


def folder_clip_count(clips_folder: str) -> int:
    """How many clips BuildForCharacter finds in clips_folder, counted the way it collects them."""
    code = (
        "var paths = System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select("
        f"UnityEditor.AssetDatabase.FindAssets(\"t:AnimationClip\", new[] {{ {json.dumps(clips_folder)} }}), UnityEditor.AssetDatabase.GUIDToAssetPath)); "
        "var count = 0; foreach (var path in paths) foreach (var asset in UnityEditor.AssetDatabase.LoadAllAssetsAtPath(path)) "
        "if (asset is UnityEngine.AnimationClip clip && !clip.name.StartsWith(\"__preview\", System.StringComparison.Ordinal)) count++; "
        "return count.ToString();"
    )
    return int(json.loads(unity_eval(code, timeout=180, retries=10, sleep_sec=2.0).splitlines()[-1].strip()))


def record_retarget(pkg_id: str, slug: str, name: str, clips_folder: str, max_clips: int) -> None:
    """Play every clip in clips_folder (an Assets/ or Packages/ path, usually another pack's Humanoid clips) on each
    character of the unpacked pack, SA against Unity playing the same clips on the same character, max_clips per part.
    Parts land in <rec>/<pack>/retarget. The pack must already be unpacked and the folder imported.
    """
    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    out_root = REC_DIR / pkg_id / "retarget"
    if out_root.exists():
        shutil.rmtree(out_root)
    total = folder_clip_count(clips_folder)
    chunks = split_chunks(total, max_clips)
    print(f"[retarget] {total} clips in {clips_folder}, {len(chunks)} part(s) per character", flush=True)
    for ch in inspect_pack(pkg_id, slug, name)["characters"]:
        ci = int(ch["index"])
        clips = []
        for k, (start, end) in enumerate(chunks, 1):
            part_dir = out_root / f"char{ci}-{safe_name(str(ch['name']))}-part{k}"
            record_part(pkg_id, slug, name, ci, start, end, part_dir, clips_folder=clips_folder)
            report_path = part_dir / "report.json"
            clips += json.loads(report_path.read_text(encoding="utf-8")).get("clips", []) if report_path.exists() else []
        passed = sum(1 for c in clips if c.get("status") == "PASS")
        print(f"[retarget] char{ci}-{safe_name(str(ch['name']))}: {passed}/{len(clips)} PASS of {total}", flush=True)
        for c in clips:
            print(f"[retarget]   {c.get('clip')}: {c.get('status')} rot {float(c.get('max_bone_rot_deg', 0.0)):.3f}deg "
                  f"pos {float(c.get('max_bone_pos_cm', 0.0)):.3f}cm | worst {str(c.get('worst_bone')).split('/')[-1]}", flush=True)


def record_all_pairs(pkg_id: str, slug: str, name: str, clips_folder: str, sa_blend_seconds: float) -> None:
    """SA alone switches between every ordered pair of each character's clips (or of clips_folder's clips), with three
    gates per switch: finite bones, settled on the new clip before the next switch, never faster than a hard cut.
    One part per character lands in <rec>/<pack>/allpairs. The pack must already be unpacked.
    """
    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    out_root = REC_DIR / pkg_id / "allpairs"
    if out_root.exists():
        shutil.rmtree(out_root)
    for ch in inspect_pack(pkg_id, slug, name)["characters"]:
        ci = int(ch["index"])
        part_dir = out_root / f"char{ci}-{safe_name(str(ch['name']))}"
        record_part(pkg_id, slug, name, ci, 0, -1, part_dir, clips_folder=clips_folder, sa_blend_seconds=sa_blend_seconds,
                    all_pairs=True, wait_seconds=7200.0)
        data = json.loads((part_dir / "allpairs.json").read_text(encoding="utf-8-sig"))
        print(f"[allpairs] {part_dir.name}: {data['passed']}/{data['switch_count']} switches pass over {data['clip_count']} clips "
              f"({data['total_frames']} frames, SA blend {data['sa_blend_seconds']:.3f} s); not finite {data['not_finite']}, "
              f"not settled {data['not_settled']}, faster than a cut {data['faster_than_cut']}", flush=True)
        for row in [r for r in data["switches"] if not r["pass"]][:20]:
            print(f"[allpairs]   FAIL {row['from']} -> {row['to']}: sa {row['sa_peak_cm']:.2f} cut {row['cut_peak_cm']:.2f} "
                  f"settled {row['settled_cm']:.4f} finite {row['finite']}", flush=True)


def record_pack(pkg_id: str, slug: str, name: str, skip_unpack: bool, max_clips: int, resume: bool = False) -> dict:
    rec_root = REC_DIR / pkg_id
    pub_dir = rec_root / "pub"
    pub_dir.mkdir(parents=True, exist_ok=True)
    recording = pub_dir / ".record-in-progress"
    recording.touch()

    if not unity_is_alive():
        raise RuntimeError("Headless Unity is not running. Start headless Vulkan Unity first.")
    if not skip_unpack:
        unpack_pack(pkg_id, slug)
    if not resume:
        for path in (*rec_root.iterdir(), *pub_dir.iterdir()):
            if path not in (pub_dir, recording):
                if path.is_dir() and not path.is_symlink():
                    shutil.rmtree(path)
                else:
                    path.unlink()

    pack_info = inspect_pack(pkg_id, slug, name)
    characters = pack_info["characters"]

    print(
        f"[run_pack] {pkg_id} ({slug}): {len(characters)} characters, "
        f"total_clips={pack_info.get('total_clips')}, upgraded_materials={pack_info.get('upgraded_materials')}",
        flush=True,
    )
    if int(pack_info.get("total_clips") or 0) == 0:
        mark_no_animations(pkg_id, rec_root)
        return {"no_animations": True}
    unassigned = pack_info.get("unassigned_clips") or []
    if unassigned:
        print(f"[run_pack] {len(unassigned)} clip(s) no character can play: {', '.join(unassigned)}", flush=True)

    plan = json.loads((PROJECT / "Temp" / "sa" / "showcase-pack-plan.json").read_text(encoding="utf-8"))
    planned_keys = [clip_keys(ch.get("clips"), "name") for ch in plan["characters"]]
    if any(keys is None for keys in planned_keys):
        raise RuntimeError("Invalid clip identity in plan. Run InspectActivePack again.")
    planned_parts = {
        f"char{ci}-{safe_name(str(ch['name']))}" + (f"-part{k}" if len(chunks) > 1 else ""):
            (ci, (str(ch["name"]), tuple(planned_keys[ci][a:b + 1])))
        for ch in characters
        for ci in [int(ch["index"])]
        for chunks in [split_chunks(int(ch["clip_count"]), max_clips)]
        for k, (a, b) in enumerate(chunks, start=1)
    }
    if resume:
        reused = reuse_parts(rec_root, planned_parts, len(characters))
        quarantine_parts(pub_dir, (f"{pkg_id}_{slug}_{label}" for label in planned_parts if label not in reused))
        # Published files of parts the plan no longer has must not reach the release.
        for f in pub_dir.iterdir():
            part = f.name.removeprefix(f"{pkg_id}_{slug}_")
            if part.startswith("char") and not any(part.startswith(l + "_") or part.startswith(l + ".") for l in planned_parts):
                f.unlink()

    contact_sheets = []
    parts_summary = []

    for ch in characters:
        ci = int(ch["index"])
        cname = str(ch["name"])
        clip_count = int(ch["clip_count"])
        if clip_count <= 0:
            raise RuntimeError(f"Character {ci} ({cname}) has 0 clips")
        chunks = split_chunks(clip_count, max_clips)
        sname = safe_name(cname)

        for k, (start_clip, end_clip) in enumerate(chunks, start=1):
            part_label = f"char{ci}-{sname}" + (f"-part{k}" if len(chunks) > 1 else "")
            part_dir = rec_root / part_label
            report_path = part_dir / "report.json"
            expected = planned_parts[part_label][1]
            if resume and recorded_part(part_dir) == expected:
                print(f"[run_pack] Reusing {part_label}, recorded by an earlier run", flush=True)
            else:
                record_part(pkg_id, slug, name, ci, start_clip, end_clip, part_dir)

            if not report_path.exists():
                raise RuntimeError(f"Missing report.json in {part_dir}")
            report = json.loads(report_path.read_text(encoding="utf-8"))
            if not isinstance(report, dict) or report.get("character_name") != expected[0]:
                raise RuntimeError(f"Recorded character does not match the planned name for {part_label}")
            clips = report.get("clips", [])
            if not clips:
                raise RuntimeError(f"Zero clips recorded in {report_path}")

            keys = clip_keys(clips, "clip")
            if (len(expected[1]) != end_clip - start_clip + 1
                    or keys is None or tuple(keys) != expected[1]):
                raise RuntimeError(f"Recorded clips do not match the planned order for {part_label}")

            failing = parity_failures(clips)
            if failing:
                print(f"[run_pack] FAILING CLIPS in {part_label}:", file=sys.stderr, flush=True)
                for fc in failing:
                    print(f"  {json.dumps(fc)}", file=sys.stderr, flush=True)
                raise RuntimeError(f"Parity gate failed for {part_label} ({len(failing)} failing clips)")

            passed = sum(1 for c in clips if c.get("status") == "PASS")
            max_rot = max(float(c.get("max_bone_rot_deg", 0.0)) for c in clips)
            max_pos = max(float(c.get("max_bone_pos_cm", 0.0)) for c in clips)
            mean_mad = sum(float(c.get("mean_pixel_mad", 0.0)) for c in clips) / len(clips)
            extra_bones = int(report.get("max_extra_bones") or 0)
            rigid_attach = int(report.get("rigid_attachment_count") or 0)

            print(
                f"[run_pack] {part_label} parity: {passed}/{len(clips)} PASS | "
                f"max_rot={max_rot:.4f}deg | max_pos={max_pos:.4f}cm | "
                f"mean_mad={mean_mad:.4f} | extra_bones={extra_bones} | rigid={rigid_attach}",
                flush=True,
            )

            pub_res = run([
                sys.executable, str(TOOLS_DIR / "publish_pack.py"),
                "--report", str(report_path),
                "--video", str(part_dir / "raw.mp4"),
                "--frames", str(part_dir / "frames.jsonl"),
                "--out-dir", str(pub_dir),
                "--part", part_label,
                "--pre-publish",
            ])
            pub_info = json.loads(pub_res.stdout)
            contact_sheets.append(pub_info["contact_sheet"])
            parts_summary.append({
                "part": part_label,
                "char_index": ci,
                "char_name": cname,
                "start_clip": start_clip,
                "end_clip": end_clip,
                "clips": len(clips),
                "passed": passed,
                "max_rot": max_rot,
                "max_pos": max_pos,
                "mean_mad": mean_mad,
                "extra_bones": extra_bones,
                "rigid_attachments": rigid_attach,
                "mp4": pub_info["mp4"],
                "contact_sheet": pub_info["contact_sheet"],
                "parity_report": pub_info["parity_report"],
            })

    summary = {
        "pkg_id": pkg_id,
        "slug": slug,
        "name": name,
        "characters": len(characters),
        "skin_checks": {str(ch["name"]): str(ch["clips_from"]) for ch in characters if ch.get("clips_from")},
        "unassigned_clips": unassigned,
        "parts": parts_summary,
        "contact_sheets": contact_sheets,
    }
    (pub_dir / "pack_summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    recording.unlink()
    print("\n=== CONTACT SHEETS FOR VISUAL INSPECTION ===", flush=True)
    for cs in contact_sheets:
        print(cs, flush=True)
    return summary


NO_ANIMATIONS_EXIT = 3  # record step: the pack has no animation clips, so there is nothing to publish


def set_readme_row(pkg_id: str, status: str, clips_col: str, rig_col: str, release_col: str) -> None:
    lines = README_PATH.read_text(encoding="utf-8").splitlines()
    for i, ln in enumerate(lines):
        m = re.match(rf"^\|\s*(\d+)\s*\|\s*{re.escape(pkg_id)}\s*\|\s*([^|]+?)\s*\|", ln)
        if m:
            lines[i] = f"| {m.group(1)} | {pkg_id} | {m.group(2).strip()} | {status} | {clips_col} | {rig_col} | {release_col} |"
            README_PATH.write_text("\n".join(lines) + "\n", encoding="utf-8")
            return
    raise RuntimeError(f"Could not find row for pkg_id={pkg_id} in {README_PATH}")


def mark_no_animations(pkg_id: str, rec_root: pathlib.Path) -> None:
    # A model-only pack has nothing to play side by side, so it gets a README status and no release.
    set_readme_row(pkg_id, "No animations", "0 (model only)", "-", "-")
    run([sys.executable, str(TOOLS_DIR / "unpack_pack.py"), "clean"])
    shutil.rmtree(rec_root, ignore_errors=True)
    print(f"[run_pack] {pkg_id}: the pack has no animation clips; README marks it 'No animations'", flush=True)


def update_readme(pkg_id: str, slug: str, pub_result: dict) -> None:
    tag = pub_result["release_tag"]
    url = f"https://github.com/IAFahim/sa-animation-showcase/releases/tag/{tag}"
    clips_col = f"{pub_result['total_clips']} ({pub_result['characters']} chars)"
    rig_col = (
        f"extra:{pub_result['max_extra_bones']} attach:{pub_result['max_rigid_attachments']} · "
        f"max {pub_result['max_bone_rot_deg']:.2f}° / {pub_result['max_bone_pos_cm']:.2f} cm"
    )
    release_col = f"[{tag}]({url})"
    set_readme_row(pkg_id, "Verified", clips_col, rig_col, release_col)


def publish_only(pkg_id: str, slug: str, name: str) -> dict:
    rec_root = REC_DIR / pkg_id
    pub_dir = rec_root / "pub"
    res = run([
        sys.executable, str(TOOLS_DIR / "publish_pack.py"),
        "--publish-only",
        "--pkg-id", pkg_id,
        "--slug", slug,
        "--name", name,
        "--pub-dir", str(pub_dir),
    ])
    pub_result = json.loads(res.stdout)
    update_readme(pkg_id, slug, pub_result)

    wait_for_edit_mode()
    run([sys.executable, str(TOOLS_DIR / "unpack_pack.py"), "clean"])
    if rec_root.exists():
        shutil.rmtree(rec_root)
    print(json.dumps(pub_result, indent=2), flush=True)
    return pub_result


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--pkg-id", required=True)
    ap.add_argument("--slug", required=True)
    ap.add_argument("--name", required=True)
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--record-only", action="store_true")
    mode.add_argument("--publish-only", action="store_true")
    mode.add_argument("--transitions", action="store_true",
                      help="record clip switches (Unity cross-fade beside SA inertialization) instead of parity")
    mode.add_argument("--mirror", action="store_true",
                      help="record clips with SA's Mirror against Unity's plain pose reflected left to right, instead of plain")
    mode.add_argument("--in-place", action="store_true",
                      help="record clips with root motion off: SA in place against Unity's Animator with Apply Root Motion off")
    mode.add_argument("--blend-trees", action="store_true",
                      help="compare SA's directional blend with Unity 8, 4 and 2 direction blend trees")
    mode.add_argument("--all-pairs", action="store_true",
                      help="SA alone switches between every ordered pair of clips, with no video; use --clips-folder for another folder's clips")
    mode.add_argument("--retarget-clips", metavar="ASSETS_FOLDER",
                      help="play every clip in this Assets/ folder on each character instead of its own clips")
    ap.add_argument("--skip-unpack", action="store_true")
    ap.add_argument("--clips-folder", default="", help="with --all-pairs or --in-place: play this Assets/ or Packages/ folder's clips instead of the pack's")
    ap.add_argument("--sa-blend-seconds", type=float, default=0.0,
                    help="with --transitions: SA's blend length; Unity keeps 0.3 s (default: the same as Unity's)")
    ap.add_argument("--max-clips", type=int, default=80)
    ap.add_argument("--resume", action="store_true",
                    help="keep parts an earlier run finished recording; record only the rest")
    args = ap.parse_args()

    if args.publish_only:
        publish_only(args.pkg_id, args.slug, args.name)
    elif args.transitions:
        record_transitions(args.pkg_id, args.slug, args.name, args.skip_unpack, args.sa_blend_seconds)
    elif args.mirror:
        record_mirror(args.pkg_id, args.slug, args.name, args.skip_unpack, args.max_clips)
    elif args.blend_trees:
        record_blend_trees(args.pkg_id, args.slug, args.name, args.skip_unpack)
    elif args.all_pairs:
        record_all_pairs(args.pkg_id, args.slug, args.name, args.clips_folder, args.sa_blend_seconds)
    elif args.retarget_clips:
        record_retarget(args.pkg_id, args.slug, args.name, args.retarget_clips, args.max_clips)
    elif args.in_place:
        record_in_place(args.pkg_id, args.slug, args.name, args.skip_unpack, args.max_clips, args.clips_folder or "")
    else:
        result = record_pack(args.pkg_id, args.slug, args.name, args.skip_unpack, args.max_clips, args.resume)
        if result.get("no_animations"):
            sys.exit(NO_ANIMATIONS_EXIT)
        if not args.record_only:
            publish_only(args.pkg_id, args.slug, args.name)


if __name__ == "__main__":
    main()
