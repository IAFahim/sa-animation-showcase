import contextlib
import io
import json
import os
import pathlib
import runpy
import tempfile
import unittest
from unittest.mock import patch

TOOLS = pathlib.Path(__file__).resolve().parent
FULL = dict(expected_bone_samples=24, compared_bone_samples=24, invalid_bone_samples=0)
ROW = dict(clip="walk", status="PASS", max_bone_rot_deg=0.3, max_bone_pos_cm=0.4,
           mean_bone_rot_deg=0.2, mean_bone_pos_cm=0.3, frame_count=3)


class CoverageHandoffTests(unittest.TestCase):
    def test_coverage_receipts_at_packaging_boundaries(self):
        cases = [
            ({}, True), (FULL, True),
            (FULL | {"compared_bone_samples": 23}, False),
            (FULL | {"invalid_bone_samples": 1}, False),
            ({"compared_bone_samples": 24}, False),
            (FULL | {"invalid_bone_samples": False}, False),
            (FULL | {"compared_bone_samples": 24.0}, False),
            (FULL | {"compared_bone_samples": "24"}, False),
            (FULL | {"invalid_bone_samples": -1}, False),
            (FULL | {"expected_bone_samples": 0, "compared_bone_samples": 0}, False),
            (FULL | {"compared_bone_samples": 25}, False),
        ]
        receipts = [([ROW | counts], accepted) for counts, accepted in cases]
        receipts.extend([
            ([ROW | FULL | {"frame_count": 91, "expected_bone_samples": 8, "compared_bone_samples": 8}], False),
            ([ROW | FULL | {"frame_count": 91, "expected_bone_samples": 727, "compared_bone_samples": 727}], False),
            ([ROW | FULL | {"frame_count": 91, "expected_bone_samples": 728, "compared_bone_samples": 728}], True),
            ([ROW | FULL | {"frame_count": 0}], False),
            ([ROW | FULL | {"frame_count": True}], False),
            ([ROW | FULL | {"frame_count": 3.0}], False),
            ([{key: value for key, value in (ROW | FULL).items() if key != "frame_count"}], False),
        ])
        receipts.append(([ROW | FULL, ROW | {"clip": "run"}], False))
        receipts.append(([ROW | FULL, ROW | FULL | {"clip": "run"}], True))
        for clips, accepted in receipts:
            for entry in ("record", "resume", "prepublish", "direct", "publish-only"):
                with self.subTest(clips=clips, entry=entry), tempfile.TemporaryDirectory() as tmp:
                    self.run_case(pathlib.Path(tmp), clips, entry, accepted)

    def run_case(self, root, clips, entry, accepted):
        cfg = dict(SA_SHOWCASE_PROJECT=str(root), SA_REC_DIR=str(root / "rec"),
                   SA_PACK_HOST="stub", SA_PACK_DIR=str(root), SA_RELEASE_DIR=str(root))
        record = entry in ("record", "resume")
        with patch.dict(os.environ, cfg):
            module = "run_pack.py" if record else "publish_pack.py"
            ns = runpy.run_path(str(TOOLS / module))["main"].__globals__
        if record:
            clips = [row | {"guid": "a" * 32, "local_id": i + 1} for i, row in enumerate(clips)]
        data = {"pkg_id": "1", "slug": "slug", "character_index": 0, "character_count": 1, "clips": clips}
        if record:
            data["character_name"] = "rig"
        receipt = json.dumps(data)

        def hit_packaging(*args):
            raise StopIteration("packaging sentinel")

        def write_part(*args):
            out = args[-1]
            out.mkdir(parents=True, exist_ok=True)
            (out / "report.json").write_text(receipt)
            (out / "done.flag").touch()

        if record:
            plan = root / "Temp" / "sa" / "showcase-pack-plan.json"
            plan.parent.mkdir(parents=True)
            plan.write_text(json.dumps({"characters": [{"clips": [{"name": c["clip"], "guid": c["guid"], "local_id": c["local_id"]} for c in clips]}]}))
            ns.update(unity_is_alive=lambda: True,
                      inspect_pack=lambda *_: {"characters": [{"index": 0, "name": "rig", "clip_count": len(clips)}],
                                              "total_clips": len(clips)},
                      record_part=write_part, run=hit_packaging)
            if entry == "resume":
                write_part(root / "rec" / "1" / "char0-rig")
                ns.update(record_part=lambda *_: self.fail("resume rerecorded its matching clip"))
            argv = ["run_pack"]
            target = lambda: ns["record_pack"]("1", "slug", "pack", True, 80, resume=entry == "resume")
        else:
            report = root / "part_parity_report.json"
            report.write_text(receipt)
            (root / "part_side_by_side.mp4").touch()
            (root / "part_contact_sheet.png").write_bytes(b"stub")
            ns.update(build_ass_subtitles=hit_packaging, probe_video=lambda _: {},
                      validate_video_stream=lambda *_: None, run=hit_packaging)
            if entry == "publish-only":
                argv = ["publish_pack", "--publish-only", "--pkg-id", "1", "--slug", "slug",
                        "--name", "pack", "--pub-dir", str(root)]
            else:
                argv = ["publish_pack", "--report", str(report), "--video", "stub", "--frames", "stub",
                        "--out-dir", str(root)]
                if entry == "prepublish":
                    argv.append("--pre-publish")
            target = ns["main"]
        with patch("sys.argv", argv), contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            if accepted:
                with self.assertRaisesRegex(StopIteration, "sentinel"):
                    target()
            else:
                with self.assertRaisesRegex(RuntimeError, "(?i)parity|coverage"):
                    target()


if __name__ == "__main__":
    unittest.main()
