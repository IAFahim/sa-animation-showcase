# Unity #19: exact local probe, not bake acceptance

The moment: before spending minutes baking, the operator can see exactly which rig and clip the optional probe would sample, and refuse a changed import. No licensed assets are included. No job was dispatched.

## Prepare the disposable editor project

Use Unity 7000.0.0a22 and a disposable, otherwise idle copy of the known imported Frank Slash Pack 141184 under Assets/ActivePack. Record how that independently verified pack and its import settings were obtained; the hard-coded pack number is a label, not validation. Preserve the originals. The historical failure used com.sa.unity 3e470718; for the improved budget diagnostic pin 4ee6d46273f63aaa4109736b8bb5def6e035731f separately. Record the actual pin and do not silently substitute a patched package for the original.

Use a clean local Showcase checkout at 7f7ae637f738f7a29289f8898e56d9407c0f55c9. Save this directory's exact-bake-batch.patch.txt outside the checkout. Verify SHA-256 8db49e6c4710c2f0a1c4a56827c7f50b45a254ffcbedfd0e065762af3746367d, then from that checkout:

```sh
git apply --check "$PATCH"
git apply "$PATCH"
```

This is a cumulative patch. Do not also apply the earlier selector. Install the patched harness/Unity/ShowcaseHarness in the project's Assets using the existing harness setup. Do not call the recorder/publisher. Ordinary preparation remains unchanged. The probe avoids the analyzer's explicit fallback creation, material upgrades and global SaveAssets; opening Unity itself may still import/write project files.

## Two invocations per pair

Use distinct logs per invocation and a fresh editor process; keep logs privately with the licensed project. Pair 1 = Humanoid / Frank_Rogue_Combination_All, pair 2 = Humanoid / Frank_Rogue_Hit_All, pair 3 = Generic / Frank_Rogue_Combinations_All. The rigs are SK_Frank_Rogue_Humanoid and SK_Frank_Rogue_Generic. Set N to the pair number; EDITOR, PROJECT and LOGDIR are local paths. Start with census:

```sh
"$EDITOR" -batchmode -quit -projectPath "$PROJECT" -logFile "$LOGDIR/issue19-$N-census.log" \
  -executeMethod ShowcaseHarness.Editor.Issue19Batch.Run -issue19Mode census -issue19Pair "$N"
```

Read the ISSUE19 CANDIDATE lines. They include the rig and clip GUID:signedLocalID, membership, asset dependency hashes, source duration and FPS. For asset paths of admitted same-name clips, the census also lists matching subassets omitted by the analyzer (inGroup=False). This is not a census of every matching file in the pack. Compare candidates with independent original asset/import records. Never select an ID from a name or duration alone, nor choose the first of ambiguous candidates. Without original provenance, label a run as a current local observation. For the intended inGroup=True row only, set all six variables to the literal values in the relevant row:

```sh
"$EDITOR" -batchmode -quit -projectPath "$PROJECT" -logFile "$LOGDIR/issue19-$N-probe.log" \
  -executeMethod ShowcaseHarness.Editor.Issue19Batch.Run -issue19Mode probe -issue19Pair "$N" \
  -issue19RigGuid "$RIG_GUID" -issue19RigId "$RIG_LOCAL_ID" -issue19RigHash "$RIG_HASH" \
  -issue19ClipGuid "$CLIP_GUID" -issue19ClipId "$CLIP_LOCAL_ID" -issue19ClipHash "$CLIP_HASH"
```

A changed hash, wrong identity or ambiguous admitted pair is refused. The hashes tie the two current invocations together, not to the historical sweep. ISSUE19 BEGIN identifies the invocation before the library probe. ISSUE19 PROBE and process exit 0 mean a nonempty receipt, **not** a successful bake. Distinguish invalid rig, measured budget rejection, uncreated/invalid blob, incomplete sampling and a completed sample row. Preserve full console/error output including inner exceptions. A process exit without a complete receipt leaves the cause unknown.

This is the optional Showcase library probe: full group for skeleton discovery, empty skin list, adaptive rate and probe defaults. It does not reproduce production authoring with different skeleton inputs, feet or in-place settings. Keep the actual grouped authoring/import replay and its three independent per-clip results separate. Do not close #19 from a synthetic test, census, or a successful optional sample alone.

## Offline control

The compiled batch entry and extracted pinned analyzer preparation tail were tested on .NET 10 in C# 9 mode with stand-ins for Unity asset APIs, pack discovery, and the downstream library probe. The entry performs one discovery; the probe takes that same analysis. All 27 assertions passed, including the three pair mappings, hidden alias rejection, signed and high-bit IDs, stale hashes, ambiguity, no preparation in census, and ordinary fallback/material preparation controls. Bypassing only the inspect early return dropped to 8/27. This was not Unity compilation, asset loading, or licensed bake validation. The existing exact-selector checks are separate.

To replay from a machine with Python 3, Git, .NET 10 and a local checkout of 7f7ae637, pass the pinned source directory (a clean checkout, without the patch) and the SDK's dotnet binary:

```sh
python3 replay.py.txt "$SHOWCASE_SOURCE" "$DOTNET"
```

The script works in a temporary directory and requires no network or Unity installation.
