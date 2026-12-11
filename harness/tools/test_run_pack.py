import contextlib
import io
import json
import os
import pathlib
import runpy
import tempfile
import types
import unittest
from unittest.mock import patch


class PackReceiptTests(unittest.TestCase):
    def test_only_valid_ordered_receipts_reach_prepublish(self):
        def row(clip, **overrides):
            return dict(
                clip=clip, guid="a" * 32, local_id=ord(clip), status="PASS", max_bone_rot_deg=1, max_bone_pos_cm=1,
                mean_bone_rot_deg=0.5, mean_bone_pos_cm=0.5,
                mean_pixel_mad=0.1, sa_hips_travel_cm=0,
            ) | overrides

        no_rotation = row("A")
        del no_rotation["max_bone_rot_deg"]
        legacy = row("A")
        del legacy["sa_hips_travel_cm"]
        same = [row(n) | {"clip": "Idle"} for n in ("A", "B")]
        cases = {
            "same_name_distinct_assets": (same, True),
            "same_name_swapped_assets": (same[::-1], False),
            "same_name_duplicate": ([same[0], same[0]], False),
            "valid_at_boundary": ([row("A"), row("B")], True),
            "legacy_without_travel": ([legacy, row("B")], True),
            "poisoned_rotation_mean": ([row("A", mean_bone_rot_deg=float("nan")), row("B")], False),
            "infinite_travel": ([row("A", sa_hips_travel_cm=float("inf")), row("B")], False),
            "missing_clip": ([row("A")], False),
            "wrong_order": ([row("B"), row("A")], False),
            "missing_rotation": ([no_rotation, row("B")], False),
            "nan_rotation": ([row("A", max_bone_rot_deg=float("nan")), row("B")], False),
            "negative_position": ([row("A", max_bone_pos_cm=-1), row("B")], False),
            "string_position": ([row("A", max_bone_pos_cm="0.5"), row("B")], False),
            "boolean_position": ([row("A", max_bone_pos_cm=True), row("B")], False),
            "over_limit": ([row("A", max_bone_pos_cm=1.00001), row("B")], False),
            "explicit_failure": ([row("A", status="FAIL"), row("B")], False),
        }
        for name, (clips, should_publish) in cases.items():
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                root = pathlib.Path(directory)
                config = dict(SA_SHOWCASE_PROJECT=directory, SA_REC_DIR=directory + "/rec",
                              SA_PACK_HOST="stub", SA_PACK_DIR=directory)
                with patch.dict(os.environ, config):
                    record_pack = runpy.run_path(str(pathlib.Path(__file__).with_name("run_pack.py")))["record_pack"]
                plan = root / "Temp" / "sa" / "showcase-pack-plan.json"
                plan.parent.mkdir(parents=True)
                entries = [{"name": "Idle" if name.startswith("same_name_") else n,
                            "guid": "a" * 32, "local_id": ord(n)} for n in ("A", "B")]
                plan.write_text(json.dumps({"characters": [{"clips": entries}]}), encoding="utf-8")
                published = []

                def record_part(*args):
                    part = args[-1]
                    part.mkdir(parents=True)
                    (part / "report.json").write_text(json.dumps({"character_name": "rig", "clips": clips}), encoding="utf-8")

                def prepublish(args):
                    published.append(args)
                    return types.SimpleNamespace(stdout=json.dumps(
                        dict(mp4="stub", contact_sheet="stub", parity_report="stub")))

                record_pack.__globals__.update(
                    unity_is_alive=lambda: True,
                    inspect_pack=lambda *_: {"characters": [{"index": 0, "name": "rig", "clip_count": 2}],
                                             "total_clips": 2},
                    record_part=record_part, run=prepublish,
                )
                with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    if should_publish:
                        self.assertEqual(2, record_pack("1", "slug", "pack", True, 12)["parts"][0]["passed"])
                    else:
                        with self.assertRaises(RuntimeError):
                            record_pack("1", "slug", "pack", True, 12)
                self.assertEqual(int(should_publish), len(published))


if __name__ == "__main__":
    unittest.main()
