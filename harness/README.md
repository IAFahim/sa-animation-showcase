# How the releases are made

This folder is the code that records and checks every release. No Asset Store files are stored here.

## What it does

For one Asset Store pack:

1. `tools/unpack_pack.py` copies the pack's `.unitypackage` into `Assets/ActivePack` of a Unity project. Scripts and dlls are skipped.
2. `Editor/PackAnalyzer.cs` finds the characters in the pack and gives each one its clips. A character is a model with a skinned mesh, or a model built from rigid pieces that the clips move (a golem made of rocks, a coffin lid). Each clip goes to the character whose rig it was made for. When several characters of one rig share a folder, a clip goes to the one whose nodes it animates. Clips that no character can play are listed in the pack summary.
3. `Editor/ShowcaseSceneBuilder.cs` builds one scene per character: the left copy plays each clip with Unity's `Animator`, the right copy is an SA rig (`com.sa.unity`, GPU skinning, Entities Graphics).
4. `Runtime/ShowcaseRecorder.cs` plays every clip on both sides, frame by frame. It compares every bone (rotation in degrees, position in cm) and the two halves of the picture, and writes `raw.mp4`, `frames.jsonl` and `report.json`.
5. `tools/run_pack.py` stops if any clip is over **1 degree or 1 cm** on any bone in any frame.
6. `tools/publish_pack.py` adds the text overlay, makes the contact sheets, backs everything up and creates the GitHub release.

## Run it

You need the newest Unity 7 editor, the `unity` CLI, `ffmpeg`, `gh`, and a Unity project made from `Unity/manifest.json`, with `ShowcaseHarness` in its `Assets` and Vulkan set for Linux.

```sh
export SA_SHOWCASE_PROJECT=/path/to/project
export SA_UNITY_EDITOR=/path/to/Editor/Unity
export SA_PACK_HOST=user@host
export SA_PACK_DIR=/path/on/host/packs
export SA_RELEASE_DIR=/path/on/host/releases

"$SA_UNITY_EDITOR" -batchmode -force-vulkan -projectPath "$SA_SHOWCASE_PROJECT" -logFile /tmp/showcase.log &

python3 tools/run_pack.py --pkg-id 141184 --slug frank-slash-pack-12-assets --name "Frank Slash Pack - 12 Assets"
```

That records the pack and publishes it. `--record-only` stops after recording so you can look at the contact sheets first, and `--publish-only` publishes a recording made that way.

`Unity/manifest.json` points at local checkouts of `com.sa.unity` and `sa-motion`. Change the `file:` paths to your own. The first run saves the project's `Packages/manifest.json` to `UserSettings/sa-manifest.base.json` and puts it back after every pack.

Recordings go to `~/.cache/sa-rec/<pkg-id>`; set `SA_REC_DIR` to put them somewhere else. The downloaded `.unitypackage` is staged in `~/.cache/sa-pack-stage/<pkg-id>` (`SA_STAGE_DIR`). Keep both off a RAM-backed `/tmp`: one pack's recordings take about 2 GB, and a staged package can be over 3 GB. If a run stops partway, run the same command again with `--resume`. A finished part is kept when its character and clip list still match the new plan, even if it now has a different number; any other part is recorded again.

Memory: a large pack (Frank Slash has 1,042 FBX files) peaks at about 10 GB in the Editor during the pack scan. The harness caps subscene bake workers at one, since each holds about 4 GB. Plan for 16 GB free.

## Clip switches

The parity run plays every clip on its own. To see how switching from one clip to another looks, run:

```sh
python3 tools/run_pack.py --pkg-id 335992 --slug stone-golem --name "Stone Golem" --transitions
```

Each character plays up to eight of its clips in a row, spread over its list, with clips that end lying down played last. One clip is cut short so that the next switch interrupts a blend that is still running. The left side cross-fades with Unity's `Animator` (0.3 s). The right side switches with SA's inertialization on the GPU (0.3 s), in place. The run writes `raw.mp4`, `frames.jsonl` and `transitions.json` to `~/.cache/sa-rec/<pkg-id>/transitions/<character>/`.

For every switch the run prints the largest frame-to-frame bone movement and acceleration (bone positions relative to the hips, so walking does not count) for four poses:

- **cut**: the new clip with no smoothing, which is what a hard cut draws.
- **unity**: Unity's cross-fade.
- **sa**: SA as drawn.
- **own**: the clips' own motion a few frames either side of the switch.

A switch looks natural when `sa` stays near `own` and far below `cut`. `settled offset` is how far SA ends up from the new clip once every blend has finished, and should be about zero.

## Optional library interpolation probe

`InterpolationProbe.MeasureLibrary` is a diagnostic separate from the release recorder. A measured row ends with `probeSamples` (completed comparisons, not distinct timestamps), `lastT`, `sourceDuration`, `bakedDuration`, and `lastBakedFrame` (the last fractional frame requested from the sampler; zero for a zero-length clip). The pinned baker copies the source duration exactly. An `invalid-duration` row means the source clock was invalid or the baked clock did not match; there are no maxima for that clip. An `invalid-rig` row reports the library’s skeleton validation error for the selected character and does not attempt a bake. Skeleton construction uses the whole character clip group even when the output is filtered, so a rig error is not attributed to an individual clip. The nominal 240 Hz grid and comparison count are unchanged. An `invalid-comparison` row gives the first failing sample and zero-based bone index when a rotation or position error is non-finite. Neither that row nor an `incomplete-sampling` row carries maxima; an uncreated or malformed bake still gets its own diagnostic.

Run the endpoint and coverage check without Unity or clip assets (requires .NET 10):

```sh
dotnet run --project tools/library-probe-check/Check.csproj --artifacts-path /tmp/showcase-probe-check
```
