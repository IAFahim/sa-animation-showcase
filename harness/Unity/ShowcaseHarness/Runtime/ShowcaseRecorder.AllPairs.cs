using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SA;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace ShowcaseHarness
{
    // All-pairs mode: SA alone switches between every ordered pair of the character's clips, once each, with no video.
    // One Eulerian circuit of the complete directed graph of clips visits every pair exactly once. Each switch holds
    // 12 to 24 frames so it lands at different points of its clip. Per switch it checks three gates: every drawn bone
    // is finite, the drawn pose has reached the clip's own pose before the next switch, and no bone moves further in
    // one frame inside the blend than the hard cut moves.
    public partial class ShowcaseRecorder
    {
        public bool AllPairs;
        public const float SettledLimitCm = 0.01f;

        [Serializable]
        public class PairReport
        {
            public int frame;
            public string from;
            public string to;
            public bool finite;
            public float settled_cm;
            public float sa_peak_cm;
            public string sa_peak_bone;
            public float cut_peak_cm;
            public float own_peak_cm;
            public bool pass;
        }

        [Serializable]
        public class AllPairsReport
        {
            public string pkg_id;
            public string slug;
            public string name;
            public string character_name;
            public int fps;
            public float sa_blend_seconds;
            public int clip_count;
            public int switch_count;
            public int total_frames;
            public int passed;
            public int not_finite;
            public int not_settled;
            public int faster_than_cut;
            public float settled_limit_cm;
            public List<PairReport> switches = new List<PairReport>();
        }

        static bool IsPose(AnimationClip clip) => clip.name.IndexOf("TPose", StringComparison.OrdinalIgnoreCase) >= 0;

        static List<int> EulerCircuit(int count)
        {
            var used = new int[count];
            var stack = new Stack<int>();
            var circuit = new List<int>();
            stack.Push(0);
            while (stack.Count > 0)
            {
                int from = stack.Peek();
                if (used[from] < count - 1)
                {
                    stack.Push((from + 1 + used[from]) % count);
                    used[from]++;
                }
                else
                    circuit.Add(stack.Pop());
            }
            circuit.Reverse();
            return circuit;
        }

        static int HoldFrames(int step) => 12 + step * 7 % 13;

        IEnumerator RecordAllPairs(EntityManager em, SkinningSystem skinning, Entity rigEntity)
        {
            if (!em.HasBuffer<TransitionIntent>(rigEntity))
            {
                File.WriteAllText(Path.Combine(OutputDir, "error.txt"), "All-pairs run needs an inertialized SA rig");
                yield break;
            }
            var clips = new List<int>();
            for (int c = 0; c < Clips.Length; c++)
                if (Clips[c] != null && !IsPose(Clips[c]))
                    clips.Add(c);
            if (clips.Count < 2)
            {
                File.WriteAllText(Path.Combine(OutputDir, "error.txt"), "All-pairs run needs at least two clips");
                yield break;
            }

            var order = EulerCircuit(clips.Count);
            float saSeconds = SaTransitionSeconds > 0f ? SaTransitionSeconds : TransitionSeconds;
            int blendFrames = Mathf.CeilToInt(saSeconds * Fps);
            int bones = em.GetComponentData<Rig>(rigEntity).Value.Value.Bones.Length;
            int focus = FocusBoneIndex >= 0 && FocusBoneIndex < bones ? FocusBoneIndex : 0;
            var gpuPose = new float4x4[bones];
            var model = new float4x4[bones];
            var drawn = new float3[bones];
            var cut = new float3[bones];
            var drawnBefore = new float3[bones];
            var cutBefore = new float3[bones];
            var report = new AllPairsReport
            {
                pkg_id = PackId, slug = PackSlug, name = PackName, character_name = CharacterName, fps = Fps,
                sa_blend_seconds = saSeconds, clip_count = clips.Count, switch_count = order.Count - 1, settled_limit_cm = SettledLimitCm,
            };

            int frame = 0;
            for (int step = 0; step < order.Count; step++)
            {
                int clip = clips[order[step]];
                var states = em.GetBuffer<ClipState>(rigEntity);
                var intents = em.GetBuffer<TransitionIntent>(rigEntity);
                var id = Names.ClipAt(em.GetBuffer<ClipAsset>(rigEntity).AsNativeArray().AsReadOnlySpan(), clip);
                var options = PlayOptions.Default.WithWrap(Clips[clip].isLooping ? Wrap.Loop : Wrap.Clamp);
                TransitionPlayback.Play(ref states, ref intents, (uint)(step + 1), id, step == 0 ? 0f : saSeconds, options);

                var row = new PairReport { frame = frame, from = step == 0 ? "" : Label(clips[order[step - 1]]), to = Label(clip), finite = true };
                int hold = step == order.Count - 1 ? blendFrames + 2 : HoldFrames(step);
                for (int f = 0; f < hold; f++, frame++)
                {
                    yield return null;
                    var buffer = PoseBufferOf(skinning);
                    int poseBase = PoseBaseOf(skinning, rigEntity);
                    if (buffer == null || poseBase < 0 || poseBase + bones > buffer.count)
                    {
                        File.WriteAllText(Path.Combine(OutputDir, "error.txt"), $"No GPU pose for the rig at frame {frame}");
                        yield break;
                    }
                    buffer.GetData(gpuPose, 0, poseBase, bones);
                    CutPose(em, rigEntity, model);

                    float3 drawnFocus = gpuPose[focus].c3.xyz;
                    float3 cutFocus = model[focus].c3.xyz;
                    float settled = 0f, saPeak = 0f, cutPeak = 0f;
                    int saBone = -1;
                    for (int b = 0; b < bones; b++)
                    {
                        drawnBefore[b] = drawn[b];
                        cutBefore[b] = cut[b];
                        drawn[b] = gpuPose[b].c3.xyz - new float3(drawnFocus.x, 0f, drawnFocus.z);
                        cut[b] = model[b].c3.xyz - new float3(cutFocus.x, 0f, cutFocus.z);
                        if (!math.all(math.isfinite(drawn[b])))
                            row.finite = false;
                        settled = math.max(settled, math.distance(drawn[b], cut[b]) * 100f);
                        if (frame == 0)
                            continue;
                        float saJump = math.distance(drawn[b], drawnBefore[b]) * 100f;
                        if (saJump > saPeak)
                        {
                            saPeak = saJump;
                            saBone = b;
                        }
                        cutPeak = math.max(cutPeak, math.distance(cut[b], cutBefore[b]) * 100f);
                    }
                    if (step > 0 && f <= blendFrames + 1)
                    {
                        if (saPeak > row.sa_peak_cm)
                        {
                            row.sa_peak_cm = saPeak;
                            row.sa_peak_bone = saBone >= 0 && saBone < BonePaths.Length ? BonePaths[saBone] : "";
                        }
                        row.cut_peak_cm = math.max(row.cut_peak_cm, cutPeak);
                    }
                    if (f > 0)
                        row.own_peak_cm = math.max(row.own_peak_cm, cutPeak);
                    row.settled_cm = settled;
                }

                if (step == 0)
                    continue;
                bool settles = row.settled_cm <= SettledLimitCm;
                bool withinCut = row.sa_peak_cm <= row.cut_peak_cm + 1e-3f;
                row.pass = row.finite && settles && withinCut;
                report.passed += row.pass ? 1 : 0;
                report.not_finite += row.finite ? 0 : 1;
                report.not_settled += settles ? 0 : 1;
                report.faster_than_cut += withinCut ? 0 : 1;
                report.switches.Add(row);
                framesWriter.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{{\"switch\":{0},\"frame\":{1},\"pass\":{2},\"sa_peak_cm\":{3:F3},\"cut_peak_cm\":{4:F3},\"settled_cm\":{5:F5}}}",
                    step, row.frame, row.pass ? "true" : "false", row.sa_peak_cm, row.cut_peak_cm, row.settled_cm));
            }

            report.total_frames = frame;
            File.WriteAllText(Path.Combine(OutputDir, "allpairs.json"), JsonUtility.ToJson(report, true));
        }
    }
}
