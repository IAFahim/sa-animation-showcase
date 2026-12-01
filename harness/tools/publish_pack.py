#!/usr/bin/env python3
import argparse
import json
import os
import pathlib
import shutil
import subprocess
import sys

REPO_DIR = pathlib.Path(__file__).resolve().parents[2]
GH_REPO = "IAFahim/sa-animation-showcase"
NIX_HOST = os.environ["SA_PACK_HOST"]
NIX_RELEASES = os.environ["SA_RELEASE_DIR"]
MAX_MP4_BYTES = 2 * 1024 * 1024 * 1024


def run(cmd, check=True):
    res = subprocess.run(cmd, text=True, capture_output=True)
    if check and res.returncode != 0:
        raise RuntimeError(
            f"Command failed ({res.returncode}): {' '.join(cmd)}\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        )
    return res


def probe_video(video_path: pathlib.Path) -> dict:
    res = run([
        "ffprobe", "-v", "error",
        "-select_streams", "v:0",
        "-show_entries", "stream=codec_name,pix_fmt,width,height,nb_frames,r_frame_rate,duration",
        "-of", "json",
        str(video_path),
    ])
    data = json.loads(res.stdout)
    streams = data.get("streams", [])
    if not streams:
        raise RuntimeError(f"No video stream in {video_path}")
    s = streams[0]
    nb = int(s.get("nb_frames") or 0)
    if nb <= 0:
        raise RuntimeError(f"Video {video_path} has nb_frames={nb}")
    return s


def fmt_ass_time(sec: float) -> str:
    cs = max(0, int(round(sec * 100)))
    h = cs // 360000
    cs %= 360000
    m = cs // 6000
    cs %= 6000
    s = cs // 100
    cs %= 100
    return f"{h}:{m:02d}:{s:02d}.{cs:02d}"


def build_ass_subtitles(report: dict, frames_jsonl: pathlib.Path, ass_path: pathlib.Path) -> None:
    fps = int(report.get("fps") or 30)
    w = int(report.get("width") or 1280)
    h = int(report.get("height") or 720)
    pack_title = f"{report.get('name', '')} [pkg {report.get('pkg_id', '')}]"
    char_name = report.get("character_name", "")
    extra = int(report.get("max_extra_bones") or 0)
    rigid = int(report.get("rigid_attachment_count") or 0)
    clip_count = len(report.get("clips", []))

    header = f"""[Script Info]
ScriptType: v4.00+
PlayResX: {w}
PlayResY: {h}
WrapStyle: 0

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: TopLeft,DejaVu Sans,20,&H00FFFFFF,&H00FFFFFF,&H00101010,&H80000000,1,0,0,0,100,100,0,0,3,6,0,7,14,14,10,1
Style: TopRight,DejaVu Sans,20,&H007FFFD4,&H00FFFFFF,&H00101010,&H80000000,1,0,0,0,100,100,0,0,3,6,0,9,14,14,10,1
Style: BottomBar,DejaVu Sans Mono,16,&H00F2F2F2,&H00FFFFFF,&H00101010,&H99000000,1,0,0,0,100,100,0,0,3,6,0,1,14,14,10,1

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""
    events = []
    rows = [json.loads(line) for line in frames_jsonl.read_text(encoding="utf-8-sig").splitlines() if line.strip()]
    if rows:
        total_dur = len(rows) / float(fps)
        events.append(f"Dialogue: 1,0:00:00.00,{fmt_ass_time(total_dur)},TopLeft,,0,0,0,,Left: Unity Built-in (Animator)")
        events.append(f"Dialogue: 1,0:00:00.00,{fmt_ass_time(total_dur)},TopRight,,0,0,0,,Right: SA ECS (GPU Skinning)")
        start_clip_idx = int(rows[0]["clip_index"])
        step = 3
        for idx in range(0, len(rows), step):
            r = rows[idx]
            t0 = idx / float(fps)
            t1 = min(len(rows), idx + step) / float(fps)
            global_idx = int(r["clip_index"]) + 1
            local_idx = int(r["clip_index"]) - start_clip_idx + 1
            clip_tag = f"Clip {local_idx}/{clip_count} (#{global_idx})" if start_clip_idx > 0 else f"Clip {local_idx}/{clip_count}"
            text = (
                f"{pack_title} | Char: {char_name} | "
                f"{clip_tag}: {r['clip']} ({int(r['clip_frame'])+1}/{int(r['clip_frames'])}) | "
                f"Bones +E:{extra} R:{rigid} | MaxParity: {r['max_rot']:.2f}deg / {r['max_pos']:.2f}cm | MAD: {r['mad']:.4f}"
            )
            text = text.replace("{", "(").replace("}", ")")
            events.append(f"Dialogue: 0,{fmt_ass_time(t0)},{fmt_ass_time(t1)},BottomBar,,0,0,0,,{text}")

    ass_path.write_text(header + "\n".join(events) + "\n", encoding="utf-8")


def burn_hud(raw_mp4: pathlib.Path, ass_path: pathlib.Path, out_mp4: pathlib.Path) -> None:
    vf = f"drawbox=x=639:y=0:w=2:h=720:color=white@0.85:t=fill,ass='{ass_path}'"
    run([
        "ffmpeg", "-y", "-i", str(raw_mp4),
        "-vf", vf,
        "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
        "-movflags", "+faststart",
        str(out_mp4),
    ])


def make_contact_sheet(video_path: pathlib.Path, out_png: pathlib.Path, stream_info: dict) -> None:
    nb_frames = int(stream_info.get("nb_frames") or 1)
    cols, rows = 3, 4
    total_tiles = cols * rows
    step = max(1, nb_frames // (total_tiles + 1))
    vf = f"select='not(mod(n,{step}))',scale=640:360,tile={cols}x{rows}"
    run([
        "ffmpeg", "-y", "-i", str(video_path),
        "-vf", vf,
        "-frames:v", "1",
        str(out_png),
    ])
    if not out_png.exists() or out_png.stat().st_size == 0:
        raise RuntimeError(f"Failed to generate contact sheet {out_png}")


def build_part_notes(report: dict, stream_info: dict, part_label: str = "") -> str:
    clips = report.get("clips", [])
    passed = sum(1 for c in clips if c.get("status") == "PASS")
    failed = len(clips) - passed
    max_rot = max((c.get("max_bone_rot_deg", 0.0) for c in clips), default=0.0)
    max_pos = max((c.get("max_bone_pos_cm", 0.0) for c in clips), default=0.0)
    mean_mad = sum(c.get("mean_pixel_mad", 0.0) for c in clips) / max(1, len(clips))
    title = report.get("name", report.get("slug", "Unknown Pack"))
    if part_label:
        title = f"{title} ({part_label})"
    lines = [
        f"# {title}",
        "",
        f"- **Package ID:** {report.get('pkg_id')} (`{report.get('slug')}`)",
        "- **Side-by-Side Layout:** Left = `Unity Built-in (Animator)` | Right = `SA ECS (GPU Skinning + SA/Skinned Lit)`",
        f"- **Character:** `{report.get('character_name', '')}` ({int(report.get('character_index', 0)) + 1}/{int(report.get('character_count', 1))})",
        f"- **Clips Verified:** {passed}/{len(clips)} PASS ({failed} FAIL)",
        f"- **Extra Bones:** {report.get('max_extra_bones', 0)} | **Rigid Attachments:** {report.get('rigid_attachment_count', 0)}",
        f"- **Max Bone Parity Error:** {max_rot:.3f}° / {max_pos:.3f} cm (gate: `<= 1.0° / 1.0 cm`)",
        f"- **Mean Mid-Clip Visual MAD:** {mean_mad:.4f}",
        f"- **Video:** {stream_info.get('width')}x{stream_info.get('height')} {stream_info.get('codec_name')} ({stream_info.get('nb_frames')} frames)",
        "",
        "| Character | Clip | Frames | Extra Bones | Max Rot (deg) | Max Pos (cm) | Worst Bone | Status |",
        "|---|---|---:|---:|---:|---:|---|---|",
    ]
    for c in clips[:80]:
        lines.append(
            f"| {c.get('character')} | {c.get('clip')}{' (Foot IK)' if c.get('foot_ik') else ''} | {c.get('frame_count', 0)} | {c.get('extra_bone_count', 0)} | "
            f"{c.get('max_bone_rot_deg', 0.0):.3f} | {c.get('max_bone_pos_cm', 0.0):.3f} | `{c.get('worst_bone')}` | {c.get('status')} |"
        )
    if len(clips) > 80:
        lines.append(f"| ... | *({len(clips) - 80} more clips in parity_report.json)* | | | | | | |")
    return "\n".join(lines) + "\n"


def validate_video_stream(stream_info: dict, mp4_path: pathlib.Path) -> None:
    if stream_info.get("codec_name") != "h264":
        raise RuntimeError(f"Expected h264 video in {mp4_path}, got {stream_info.get('codec_name')}")
    if int(stream_info.get("width") or 0) != 1280 or int(stream_info.get("height") or 0) != 720:
        raise RuntimeError(
            f"Expected 1280x720 video in {mp4_path}, got {stream_info.get('width')}x{stream_info.get('height')}"
        )
    size_bytes = mp4_path.stat().st_size
    if size_bytes <= 0 or size_bytes >= MAX_MP4_BYTES:
        raise RuntimeError(f"Video {mp4_path} size invalid: {size_bytes} bytes")


def publish_all(pkg_id: str, slug: str, name: str, pub_dir: pathlib.Path) -> dict:
    report_files = sorted(pub_dir.glob("*_parity_report.json"))
    if not report_files:
        raise RuntimeError(f"No *_parity_report.json files found in {pub_dir}")

    summary_path = pub_dir / "pack_summary.json"
    skin_checks = json.loads(summary_path.read_text(encoding="utf-8")).get("skin_checks", {}) if summary_path.exists() else {}
    total_clips = 0
    total_passed = 0
    skin_check_clips = 0
    overall_max_rot = 0.0
    overall_max_pos = 0.0
    mad_sum = 0.0
    characters_seen = []
    max_extra = 0
    max_rigid = 0
    foot_ik_clips = 0

    mp4_files = []
    png_files = []
    json_files = []
    part_sections = []

    for rpt_path in report_files:
        stem = rpt_path.name[:-len("_parity_report.json")]
        mp4_path = pub_dir / f"{stem}_side_by_side.mp4"
        png_path = pub_dir / f"{stem}_contact_sheet.png"
        notes_path = pub_dir / f"{stem}_notes.md"

        if not mp4_path.exists():
            raise RuntimeError(f"Missing MP4 for {stem}: {mp4_path}")
        if not png_path.exists() or png_path.stat().st_size == 0:
            raise RuntimeError(f"Missing/empty contact sheet for {stem}: {png_path}")

        stream_info = probe_video(mp4_path)
        validate_video_stream(stream_info, mp4_path)

        report = json.loads(rpt_path.read_text(encoding="utf-8"))
        clips = report.get("clips", [])
        if not clips:
            raise RuntimeError(f"Zero clips in {rpt_path}")

        for c in clips:
            rot = float(c.get("max_bone_rot_deg", 0.0))
            pos = float(c.get("max_bone_pos_cm", 0.0))
            mad = float(c.get("mean_pixel_mad", 0.0))
            if c.get("status") != "PASS" or rot > 1.0 or pos > 1.0:
                raise RuntimeError(
                    f"Clip parity gate failed in {rpt_path.name}: {c.get('character')} / {c.get('clip')} "
                    f"status={c.get('status')} rot={rot:.4f} pos={pos:.4f}"
                )
            if report.get("character_name", "") in skin_checks:
                skin_check_clips += 1
            else:
                total_clips += 1
                total_passed += 1
            if c.get("foot_ik"):
                foot_ik_clips += 1
            overall_max_rot = max(overall_max_rot, rot)
            overall_max_pos = max(overall_max_pos, pos)
            mad_sum += mad

        character = report.get("character_index", report.get("character_name") or None)
        if character is not None and character not in characters_seen:
            characters_seen.append(character)
        max_extra = max(max_extra, int(report.get("max_extra_bones") or 0))
        max_rigid = max(max_rigid, int(report.get("rigid_attachment_count") or 0))

        mp4_files.append(mp4_path)
        png_files.append(png_path)
        json_files.append(rpt_path)

        if notes_path.exists():
            raw_notes = notes_path.read_text(encoding="utf-8").splitlines()
            body_lines = []
            for idx, ln in enumerate(raw_notes):
                if idx == 0 and ln.startswith("# "):
                    continue
                if ln.startswith("- **Package ID:**") or ln.startswith("- **Side-by-Side Layout:**"):
                    continue
                body_lines.append(ln)
            part_label = stem
            prefix = f"{pkg_id}_{slug}_"
            if stem.startswith(prefix):
                part_label = stem[len(prefix):]
            part_sections.append(f"## Part: `{part_label}`\n" + "\n".join(body_lines).strip() + "\n")
        else:
            part_sections.append(build_part_notes(report, stream_info, stem))

    mean_mad = mad_sum / max(1, total_clips + skin_check_clips)
    header_lines = [
        f"# {name}",
        "",
        f"- **Package ID:** {pkg_id} (`{slug}`)",
        "- **Side-by-Side Layout:** Left = `Unity Built-in (Animator)` | Right = `SA ECS (GPU Skinning + SA/Skinned Lit)`",
        f"- **Characters / Parts:** {len(characters_seen)} character(s), {len(report_files)} video part(s)",
        f"- **Total Clips Verified:** {total_passed}/{total_clips} PASS (0 FAIL)",
        *([f"- **Skin Checks:** {len(skin_checks)} more character(s) on a shared rig play a spread of its clips "
           f"({skin_check_clips} recordings, all PASS): "
           + ", ".join(f"{c} (clips from {src})" for c, src in skin_checks.items())] if skin_checks else []),
        f"- **Max Extra Bones / Rigid Attachments:** {max_extra} / {max_rigid}",
        *([f"- **Foot IK:** {foot_ik_clips} recording(s) play a clip from an Animator state with Foot IK ticked; "
           "both sides solve the feet to the goals stored in the clip"] if foot_ik_clips else []),
        f"- **Overall Max Bone Parity Error:** {overall_max_rot:.3f}° / {overall_max_pos:.3f} cm (gate: `<= 1.0° / 1.0 cm`)",
        f"- **Mean Mid-Clip Visual MAD:** {mean_mad:.4f}",
        "",
    ]
    full_notes = "\n".join(header_lines) + "\n".join(part_sections)
    release_notes_path = pub_dir / "release_notes.md"
    release_notes_path.write_text(full_notes, encoding="utf-8")

    remote_dir = f"{NIX_RELEASES}/{pkg_id}-{slug}"
    run(["ssh", "-o", "BatchMode=yes", NIX_HOST, f"mkdir -p '{remote_dir}'"])
    # The backup mirrors this publish: files left from an earlier run of the pack are removed.
    run([
        "rsync", "-av", "--delete",
        *[f"--include={pattern}" for pattern in ("*.mp4", "*.png", "*.json", "*.md")],
        "--exclude=*",
        f"{pub_dir}/", f"{NIX_HOST}:{remote_dir}/",
    ])

    gh_notes_path = release_notes_path
    extra_assets = []
    if len(full_notes) > 110000:
        compact_parts = []
        for sec in part_sections:
            head_lines = []
            for ln in sec.splitlines():
                if ln.startswith("| Character |"):
                    break
                head_lines.append(ln)
            head_lines.append("_Full per-clip table attached in `release_notes.md` and `*_parity_report.json` assets._")
            compact_parts.append("\n".join(head_lines).strip() + "\n")
        compact_notes = "\n".join(header_lines) + "\n".join(compact_parts)
        if len(compact_notes) > 110000:
            compact_notes = compact_notes[:109900] + "\n\n_(Truncated; see attached `release_notes.md`)_\n"
        gh_notes_path = pub_dir / "gh_release_notes.md"
        gh_notes_path.write_text(compact_notes, encoding="utf-8")
        extra_assets.append(str(release_notes_path))

    tag = f"{pkg_id}-{slug}"
    title = f"{name} ({pkg_id})"
    upload_assets = [str(p) for p in (mp4_files + png_files + json_files)] + extra_assets
    exists = subprocess.run(
        ["gh", "release", "view", tag, "--repo", GH_REPO],
        text=True, capture_output=True,
    ).returncode == 0
    if not exists:
        run([
            "gh", "release", "create", tag,
            *upload_assets,
            "--repo", GH_REPO,
            "--title", title,
            "--notes-file", str(gh_notes_path),
        ])
    else:
        run([
            "gh", "release", "upload", tag,
            *upload_assets,
            "--repo", GH_REPO,
            "--clobber",
        ])
        run([
            "gh", "release", "edit", tag,
            "--repo", GH_REPO,
            "--title", title,
            "--notes-file", str(gh_notes_path),
        ])
        # A re-published pack replaces its release: assets this run did not produce are stale.
        uploaded = {pathlib.Path(p).name for p in upload_assets}
        listed = subprocess.run(
            ["gh", "release", "view", tag, "--repo", GH_REPO, "--json", "assets", "-q", ".assets[].name"],
            text=True, capture_output=True, check=True,
        ).stdout.splitlines()
        for stale in sorted(set(listed) - uploaded):
            run(["gh", "release", "delete-asset", tag, stale, "--repo", GH_REPO, "--yes"])

    return {
        "release_tag": tag,
        "parts": len(report_files),
        "total_clips": total_clips,
        "total_passed": total_passed,
        "characters": len(characters_seen),
        "max_extra_bones": max_extra,
        "max_rigid_attachments": max_rigid,
        "max_bone_rot_deg": overall_max_rot,
        "max_bone_pos_cm": overall_max_pos,
        "mean_pixel_mad": mean_mad,
        "release_notes": str(release_notes_path),
        "remote_dir": remote_dir,
    }


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--report", type=pathlib.Path)
    ap.add_argument("--video", type=pathlib.Path)
    ap.add_argument("--frames", type=pathlib.Path)
    ap.add_argument("--out-dir", type=pathlib.Path)
    ap.add_argument("--part", default="")
    ap.add_argument("--pre-publish", action="store_true")
    ap.add_argument("--publish-only", action="store_true")
    ap.add_argument("--pkg-id", default="")
    ap.add_argument("--slug", default="")
    ap.add_argument("--name", default="")
    ap.add_argument("--pub-dir", type=pathlib.Path)
    args = ap.parse_args()

    if args.publish_only:
        if not args.pkg_id or not args.slug or not args.name or not args.pub_dir:
            ap.error("--publish-only requires --pkg-id, --slug, --name, and --pub-dir")
        result = publish_all(args.pkg_id, args.slug, args.name, args.pub_dir)
        print(json.dumps(result, indent=2))
        return

    if not args.report or not args.video or not args.frames or not args.out_dir:
        ap.error("--report, --video, --frames, and --out-dir are required unless --publish-only is specified")

    args.out_dir.mkdir(parents=True, exist_ok=True)
    report = json.loads(args.report.read_text(encoding="utf-8"))
    pkg_id = str(report["pkg_id"])
    slug = str(report["slug"])
    stem = f"{pkg_id}_{slug}" + (f"_{args.part}" if args.part else "")
    ass_path = args.out_dir / f"{stem}.ass"
    final_mp4 = args.out_dir / f"{stem}_side_by_side.mp4"
    contact_png = args.out_dir / f"{stem}_contact_sheet.png"
    parity_json = args.out_dir / f"{stem}_parity_report.json"
    notes_md = args.out_dir / f"{stem}_notes.md"

    build_ass_subtitles(report, args.frames, ass_path)
    burn_hud(args.video, ass_path, final_mp4)
    stream_info = probe_video(final_mp4)
    validate_video_stream(stream_info, final_mp4)
    make_contact_sheet(final_mp4, contact_png, stream_info)
    parity_json.write_text(json.dumps(report, indent=2), encoding="utf-8")
    notes_text = build_part_notes(report, stream_info, args.part)
    notes_md.write_text(notes_text, encoding="utf-8")

    result = {
        "mp4": str(final_mp4),
        "mp4_bytes": final_mp4.stat().st_size,
        "contact_sheet": str(contact_png),
        "parity_report": str(parity_json),
        "notes_md": str(notes_md),
        "stream": stream_info,
    }
    if not args.pre_publish:
        remote_dir = f"{NIX_RELEASES}/{pkg_id}-{slug}"
        run(["ssh", "-o", "BatchMode=yes", NIX_HOST, f"mkdir -p '{remote_dir}'"])
        run(["rsync", "-av", str(final_mp4), str(contact_png), str(parity_json), f"{NIX_HOST}:{remote_dir}/"])
        tag = f"{pkg_id}-{slug}"
        title = f"{report.get('name', slug)} ({pkg_id})"
        exists = subprocess.run(
            ["gh", "release", "view", tag, "--repo", GH_REPO],
            text=True, capture_output=True,
        ).returncode == 0
        if not exists:
            run([
                "gh", "release", "create", tag,
                str(final_mp4), str(contact_png), str(parity_json),
                "--repo", GH_REPO,
                "--title", title,
                "--notes-file", str(notes_md),
            ])
        else:
            run([
                "gh", "release", "upload", tag,
                str(final_mp4), str(contact_png), str(parity_json),
                "--repo", GH_REPO,
                "--clobber",
            ])
        result["release_tag"] = tag
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
