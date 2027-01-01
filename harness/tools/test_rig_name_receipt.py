import contextlib
import io
import json
import os
import pathlib
import runpy
import shutil
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

TOOLS = pathlib.Path(__file__).resolve().parent
A, B = "Rig A", "Rig+A"
ROWS = [dict(clip=f"Clip{i}", guid=f"{i+1:032x}", local_id=4294967313+i, status="PASS", max_bone_rot_deg=.06,
             mean_bone_rot_deg=.04, max_bone_pos_cm=.08, mean_bone_pos_cm=.03, mean_pixel_mad=.001,
             frame_count=f, expected_bone_samples=f*8, compared_bone_samples=f*8, invalid_bone_samples=0)
        for i, f in enumerate([91, 91, 34, 50, 42])]

class RigNameReceiptTests(unittest.TestCase):
    def test_fresh_and_resume_never_publish_a_different_raw_character(self):
        # (name, planned raw labels, prior raw labels by disk index, fresh recorder labels,
        #  expected native stubs called, expected prepublish labels). None omits the report name.
        cases = [
            ("fresh-match", [A], None, [A], [0], [A]),
            ("fresh-different", [A], None, [B], [0], []),
            ("fresh-missing", [A], None, [None], [0], []),
            ("fresh-not-string", [A], None, [False], [0], []),
            ("resume-match-after-renumber", [A], [(7, A)], [A], [], [A]),
            ("resume-punctuation", [A], [(7, B)], [A], [0], [A]),
            ("resume-missing", [A], [(7, None)], [A], [0], [A]),
            ("resume-empty", [A], [(7, "")], [A], [0], [A]),
            ("resume-case-different-at-same-index", ["Rig_A"], [(0, A)], ["Rig_A"], [0], ["Rig_A"]),
            ("resume-bad-fresh", [A], [(7, B)], [B], [0], []),
            ("resume-truncation", ["X"*32+" B"], [(7, "X"*32+" A")], ["X"*32+" B"], [0], ["X"*32+" B"]),
            ("resume-unicode", ["Rig+東京"], [(7, "Rig 東京")], ["Rig+東京"], [0], ["Rig+東京"]),
            ("resume-two-distinct-raw-rigs", [A,B], [(0,B),(1,A)], [A,B], [], [A,B]),
        ]
        for label, names, prior, fresh, want_calls, want_publish in cases:
            with self.subTest(label=label), tempfile.TemporaryDirectory() as scratch:
                root = pathlib.Path(scratch)
                env = dict(SA_SHOWCASE_PROJECT=scratch, SA_REC_DIR=str(root/"r"),
                           SA_PACK_HOST="stub", SA_PACK_DIR="stub")
                with patch.dict(os.environ, env):
                    ns = runpy.run_path(str(TOOLS/"run_pack.py"))["main"].__globals__
                plan = root/"Temp/sa/showcase-pack-plan.json"
                plan.parent.mkdir(parents=True)
                plan.write_text(json.dumps(dict(characters=[dict(name=name, asset_path=f"Assets/Rig{ci}.prefab",
                    clips=[dict(name=r["clip"], guid=r["guid"], local_id=r["local_id"]) for r in ROWS])
                    for ci,name in enumerate(names)])), encoding="utf-8")
                calls, packs = [], []
                def write(folder, ci, raw):
                    folder.mkdir(parents=True, exist_ok=True)
                    report = dict(character_index=ci, character_count=len(names), clips=ROWS)
                    if raw is not None:
                        report["character_name"] = raw
                    (folder/"report.json").write_text(json.dumps(report), encoding="utf-8")
                    (folder/"done.flag").touch()
                def record(*args):
                    ci, path = args[3], args[-1]
                    calls.append(ci)
                    if path.exists():
                        shutil.rmtree(path)
                    write(path, ci, fresh[ci])
                def publish(args):
                    assert pathlib.Path(args[1]).name == "publish_pack.py" and "--pre-publish" in args
                    path = pathlib.Path(args[args.index("--report")+1])
                    row = json.loads(path.read_text())
                    expected_idx = int(path.parent.name.split("-",1)[0][4:])
                    self.assertEqual(row["character_index"], expected_idx)
                    self.assertEqual(row["character_count"], len(names))
                    packs.append(row.get("character_name"))
                    return types.SimpleNamespace(stdout=json.dumps(dict(mp4="stub", contact_sheet="stub", parity_report="stub")))
                ns.update(unity_is_alive=lambda:True,
                          inspect_pack=lambda *_:dict(total_clips=len(names)*len(ROWS), characters=[
                                  dict(index=ci, name=n, clip_count=len(ROWS)) for ci,n in enumerate(names)]),
                          record_part=record, run=publish)
                argv = ["run_pack.py", "--pkg-id", "pack", "--slug", "p", "--name", "P", "--record-only", "--skip-unpack"]
                if prior is not None:
                    argv.append("--resume")
                    for ci, raw in prior:
                        safe = ns["safe_name"](raw if isinstance(raw,str) and raw else names[0])
                        self.assertEqual(safe, ns["safe_name"](names[0]))
                        write(root/"r"/"pack"/f"char{ci}-{safe}", ci, raw)
                error = None
                output = io.StringIO()
                with patch("sys.argv", argv), contextlib.redirect_stdout(output), contextlib.redirect_stderr(io.StringIO()):
                    try:
                        ns["main"]()
                    except RuntimeError as exc:
                        error = str(exc)
                print(label, f"record={calls}, publish={packs}", error or "accepted")
                self.assertEqual(want_calls, calls)
                self.assertEqual(want_publish, packs)
                if want_publish:
                    self.assertIsNone(error)
                    self.assertEqual(len(want_publish), output.getvalue().count("parity: 5/5 PASS"))
                else:
                    self.assertIn("Recorded character does not match", error or "")
                    self.assertNotIn("5/5 PASS", output.getvalue())

if __name__ == "__main__":
    unittest.main()
