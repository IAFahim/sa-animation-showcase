import contextlib, io, json, os, pathlib, runpy, sys, tempfile
from types import SimpleNamespace
from unittest import TestCase
from unittest.mock import patch
SRC = pathlib.Path(__file__).resolve().parent

class Remote(Exception):
    pass

def exercise(case):
    with tempfile.TemporaryDirectory() as d:
        t = pathlib.Path(d)
        root = t / 'rec' / 'pack'
        pub = root / 'pub'
        pub.mkdir(parents=True)
        os.environ.update(SA_SHOWCASE_PROJECT=str(t), SA_REC_DIR=str(t / 'rec'), SA_PACK_HOST='stub', SA_PACK_DIR='stub', SA_RELEASE_DIR='stub')
        n = runpy.run_path(str(SRC / 'run_pack.py'))['main'].__globals__
        p = runpy.run_path(str(SRC / 'publish_pack.py'))['main'].__globals__
        count = 10 if case in ('failure', 'retry') else 1
        names = ['Rig', 'Rig'] if case == 'planned-duplicate' else ['Rig']
        rows = [dict(clip=f'Idle{i}', guid=f'{i + 1:032x}', local_id=4294967313 + i, status='PASS', max_bone_rot_deg=0.08, mean_bone_rot_deg=0.03, max_bone_pos_cm=0.06, mean_bone_pos_cm=0.02, frame_count=91, expected_bone_samples=728, compared_bone_samples=728, invalid_bone_samples=0) for i in range(count)]
        clip_plan = [dict(name=r['clip'], guid=r['guid'], local_id=r['local_id']) for r in rows]
        plan = t / 'Temp' / 'sa' / 'showcase-pack-plan.json'
        plan.parent.mkdir(parents=True)
        plan.write_text(json.dumps(dict(characters=[dict(name=x, asset_path=f'Assets/Rig{i}.prefab', clips=clip_plan) for i, x in enumerate(names)])))
        calls = []
        packs = []

        def rr(raw, row, ci, origin):
            return dict(pkg_id='pack', slug='p', name='Pack', character_name=raw, character_index=ci, character_count=len(names), origin=origin, clips=[row])

        def prepack(part, receipt):
            stem = 'pack_p_' + part
            (pub / (stem + '_parity_report.json')).write_text(json.dumps(receipt))
            for ext in ('_side_by_side.mp4', '_contact_sheet.png'):
                (pub / (stem + ext)).write_text('stub')

        def raw(part, receipt):
            folder = root / part
            folder.mkdir(parents=True, exist_ok=True)
            (folder / 'report.json').write_text(json.dumps(receipt))
            (folder / 'done.flag').touch()

        def report_file(part):
            return pub / f'pack_p_{part}_parity_report.json'
        if count == 10:
            for i, row in enumerate(rows):
                part = f'char0-Rig-part{i + 1}'
                prepack(part, rr('Wrong+Rig' if i == 0 else 'Rig', row, 0, f'old_{i}'))
                raw(part, rr('Wrong+Rig' if i == 0 else 'Rig', row, 0, f'old_{i}'))
        elif case in ('planned-duplicate', 'source-duplicate'):
            for i in range(2):
                raw(f'char{i}-Rig', rr('Rig', rows[0], i, f'old_{i}'))
        else:
            raw('char7-Rig', rr('Rig', rows[0], 7, 'valid_old'))

        def record(*a):
            ci, j, _, part = a[3:]
            calls.append((ci, j))
            raw(part.name, rr('Wrong+Rig' if case == 'failure' else 'Rig', rows[j], ci, f'fresh_{ci}_{j}'))

        def prep(args):
            if '--publish-only' in args:
                previous = sys.argv
                try:
                    sys.argv = args[1:]
                    p['main']()
                finally:
                    sys.argv = previous
                raise AssertionError('aggregate publishing returned without the outbound sentinel')
            assert '--pre-publish' in args
            f = pathlib.Path(args[args.index('--report') + 1])
            r = json.loads(f.read_text())
            packs.append(r['origin'])
            prepack(f.parent.name, r)
            return SimpleNamespace(stdout=json.dumps(dict(mp4='s', contact_sheet='s', parity_report='s')))

        def invoke(fn, args):
            sys.argv = args
            try:
                with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    fn()
            except (RuntimeError, Remote) as e:
                return (type(e).__name__, str(e))
            return ('', '')
        n.update(unity_is_alive=lambda: True, inspect_pack=lambda *_: dict(total_clips=count, characters=[dict(index=i, name=x, clip_count=count) for i, x in enumerate(names)]), record_part=record, run=prep)
        p.update(run=lambda *_: (_ for _ in ()).throw(Remote('publish_pack outbound stub')), probe_video=lambda _: dict(), validate_video_stream=lambda *_: None, build_part_notes=lambda *_: 'stub')
        base = ['--pkg-id', 'pack', '--slug', 'p', '--name', 'Pack']
        err = invoke(n['main'], ['run_pack'] + base + ['--record-only', '--skip-unpack', '--resume', '--max-clips', '1'])

        def aggregates():
            return [invoke(n['main'], ['run_pack'] + base + ['--publish-only']), invoke(p['main'], ['publish_pack'] + base + ['--publish-only', '--pub-dir', str(pub)])]
        if case == 'failure':
            assert err[0] == 'RuntimeError' and 'Recorded character does not match' in err[1]
            assert calls == [(0, 0)] and (not packs)
            assert not report_file('char0-Rig-part1').exists()
            assert report_file('char0-Rig-part10').is_file()
            pending = aggregates()
            assert all((kind == 'RuntimeError' and 'Pack recording is incomplete' in msg for kind, msg in pending)), pending
            print(case, 'part1 purged; part10 intact and both aggregate entries blocked:', pending)
            legacy = t / 'standalone.json'
            data = rr(None, rows[0].copy(), 0, 'standalone')
            del data['character_name']
            for k in ('expected_bone_samples', 'compared_bone_samples', 'invalid_bone_samples'):
                del data['clips'][0][k]
            legacy.write_text(json.dumps(data))
            p.update(build_ass_subtitles=lambda *_: (_ for _ in ()).throw(Remote('native-independent direct packaging stub')))
            direct = invoke(p['main'], ['publish_pack', '--report', str(legacy), '--video', 'stub', '--frames', 'stub', '--out-dir', str(pub)])
            assert direct[0] == 'Remote'
            print('direct legacy despite managed pending marker:', direct)
        elif case == 'retry':
            assert err[0] == '' and calls == [(0, 0)] and (len(packs) == 10), packs
            assert json.loads(report_file('char0-Rig-part1').read_text())['origin'] == 'fresh_0_0'
            assert json.loads(report_file('char0-Rig-part10').read_text())['origin'] == 'old_9'
            complete = aggregates()
            assert all((kind == 'Remote' for kind, _ in complete)), complete
            print(case, 'replacement and retained part10 valid; both aggregate entries reached outbound stub', complete)
        else:
            pair = {'planned-duplicate': ([(0, 0), (1, 0)], ['fresh_0_0', 'fresh_1_0']), 'source-duplicate': ([(0, 0)], ['fresh_0_0']), 'unique': ([], ['valid_old'])}[case]
            assert err[0] == '' and (calls, packs) == pair, (err, calls, packs)
            print(case, calls, packs)

class RecordingIntegrityTests(TestCase):

    def test_ten_parts_and_interrupted_resume(self):
        for case in ('failure', 'retry', 'planned-duplicate', 'source-duplicate', 'unique'):
            with self.subTest(case=case), patch.dict(os.environ), patch.object(sys, 'argv', sys.argv.copy()):
                exercise(case)
