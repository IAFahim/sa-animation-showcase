using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using SA;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace ShowcaseHarness
{
    // Blend-tree mode: an idle and eight looping walk directions play through a Unity 2D Simple Directional blend tree
    // on the left and SA's directional blend on the right, while the velocity sweeps a full turn at the clips' own
    // speed, at half of it and at one and a half times it. Each heading sits one unit out, the idle at the centre.
    // Unity's tree is set to SA's cycle phase every frame and evaluated by hand, so the two differ only in the weights
    // and in how the poses are blended. Bones are compared relative to the hips, so travel cancels.
    public partial class ShowcaseRecorder
    {
        public bool BlendTrees;
        public RuntimeAnimatorController LeftBlendController;

        [Serializable]
        public class BlendSegment
        {
            public string set;
            public string segment;
            public int start_frame;
            public int end_frame;
            public float max_pos_cm;
            public float median_pos_cm;
            public string worst_bone;
            public int worst_frame;
            public float unity_jump_cm;
            public float sa_jump_cm;
        }

        [Serializable]
        public class BlendReport
        {
            public string pkg_id;
            public string slug;
            public string name;
            public string character_name;
            public int fps;
            public int bone_count;
            public float warmup_seconds;
            public List<BlendSegment> segments = new List<BlendSegment>();
        }

        static readonly (string name, float seconds)[] BlendPath =
        {
            ("still", 0.5f), ("speed up forward", 1f), ("full turn at clip speed", 4f), ("full turn at half speed", 4f),
            ("full turn at 1.5x speed", 3f), ("slow to a stop", 1f), ("forward then snap to back", 1f)
        };

        static float2 BlendVelocity(float t)
        {
            float start = 0f;
            for (int s = 0; s < BlendPath.Length; s++)
            {
                float u = math.saturate((t - start) / BlendPath[s].seconds);
                if (t < start + BlendPath[s].seconds || s == BlendPath.Length - 1)
                {
                    switch (s)
                    {
                        case 0: return float2.zero;
                        case 1: return new float2(0f, u);
                        case 2: return Direction(u) * 1f;
                        case 3: return Direction(u) * 0.5f;
                        case 4: return Direction(u) * 1.5f;
                        case 5: return new float2(0f, 1.5f * (1f - u));
                        default: return new float2(0f, u < 0.5f ? 1f : -1f);
                    }
                }
                start += BlendPath[s].seconds;
            }
            return float2.zero;
        }

        static float2 Direction(float turn) => new float2(math.sin(turn * 2f * math.PI), math.cos(turn * 2f * math.PI));

        static int BlendSegmentOf(float t)
        {
            float start = 0f;
            for (int s = 0; s < BlendPath.Length; s++)
            {
                start += BlendPath[s].seconds;
                if (t < start)
                    return s;
            }
            return BlendPath.Length - 1;
        }

        IEnumerator RecordBlendTrees(EntityManager em, SkinningSystem skinning, Entity rigEntity)
        {
            if (LeftAnimator == null || LeftBlendController == null || !em.HasBuffer<TransitionIntent>(rigEntity) || Clips.Length < 9)
            {
                File.WriteAllText(Path.Combine(OutputDir, "error.txt"), "Blend-tree run needs a left Animator, its blend-tree controller, an inertialized SA rig and nine clips");
                yield break;
            }
            LeftAnimator.runtimeAnimatorController = null;
            LeftAnimator.applyRootMotion = false;
            LeftAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            LeftAnimator.enabled = true;
            var graph = PlayableGraph.Create("Showcase.BlendTree");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var controller = AnimatorControllerPlayable.Create(graph, LeftBlendController);
            var output = AnimationPlayableOutput.Create(graph, "Showcase.BlendTree", LeftAnimator);
            output.SetSourcePlayable(controller);

            float total = 0f;
            foreach (var step in BlendPath)
                total += step.seconds;
            int frames = Mathf.RoundToInt(total * Fps);
            const float warmup = 0.5f;
            int bones = em.GetComponentData<Rig>(rigEntity).Value.Value.Bones.Length;
            int focus = FocusBoneIndex >= 0 && FocusBoneIndex < bones ? FocusBoneIndex : 0;
            var gpuPose = new float4x4[bones];
            var report = new BlendReport
            {
                pkg_id = PackId, slug = PackSlug, name = PackName, character_name = CharacterName,
                fps = Fps, bone_count = bones, warmup_seconds = warmup,
            };

            foreach (var set in new[] { 8, 4, 2 })
            {
                var states = em.GetBuffer<ClipState>(rigEntity);
                states.Clear();
                var assets = em.GetBuffer<ClipAsset>(rigEntity).AsNativeArray().AsReadOnlySpan();
                var idle = Names.ClipAt(assets, 0);
                var headings = new NativeArray<DirectionalMotionClip>(8, Allocator.Persistent);
                for (int h = 0; h < 8; h++)
                    headings[h] = new DirectionalMotionClip { Clip = h % (8 / set) == 0 ? Names.ClipAt(assets, 1 + h) : ClipId.None, ReferenceSpeed = 1f };
                var playback = MotionPlayback.Default;
                var unity = new float3[frames, bones];
                var drawn = new float3[frames, bones];
                var error = new float[frames];
                var worstBone = new int[frames];

                for (int f = 0; f < frames; f++)
                {
                    float t = f / (float)Fps;
                    var velocity = BlendVelocity(t);
                    var motion = new DirectionalMotion { Velocity = velocity, Idle = idle, Blend = true, Playback = playback };
                    var ids = new NativeArray<ClipId>(Motions.MaxBlendEntries, Allocator.Temp);
                    var weights = new NativeArray<float>(Motions.MaxBlendEntries, Allocator.Temp);
                    var request = Motions.DirectionalBlend(motion, headings.AsReadOnlySpan(), ids.AsSpan(), weights.AsSpan());
                    states = em.GetBuffer<ClipState>(rigEntity);
                    var intents = em.GetBuffer<TransitionIntent>(rigEntity);
                    Motions.ApplyBlend(ref states, ref intents, true, f == 0, ids.AsSpan().Slice(0, request.Count), weights.AsSpan().Slice(0, request.Count), request);
                    ids.Dispose();
                    weights.Dispose();

                    yield return null;

                    var buffer = PoseBufferOf(skinning);
                    int poseBase = PoseBaseOf(skinning, rigEntity);
                    if (buffer == null || poseBase < 0 || poseBase + bones > buffer.count)
                    {
                        File.WriteAllText(Path.Combine(OutputDir, "error.txt"), $"No GPU pose for the rig at frame {f}");
                        headings.Dispose();
                        graph.Destroy();
                        yield break;
                    }
                    buffer.GetData(gpuPose, 0, poseBase, bones);

                    float phase = 0f, strongest = -1f;
                    foreach (var state in em.GetBuffer<ClipState>(rigEntity))
                        if (state.Synced && state.Weight * state.Fade > strongest)
                        {
                            strongest = state.Weight * state.Fade;
                            phase = state.Phase;
                        }
                    controller.SetFloat("x", velocity.x);
                    controller.SetFloat("y", velocity.y);
                    controller.Play("b" + set, 0, phase);
                    graph.Evaluate(0f);

                    float3 leftFocus = leftBones[focus] != null ? (float3)leftBones[focus].position - (float3)LeftOrigin : float3.zero;
                    float3 drawnFocus = gpuPose[focus].c3.xyz;
                    error[f] = 0f;
                    worstBone[f] = 0;
                    for (int b = 0; b < bones; b++)
                    {
                        float3 left = leftBones[b] != null ? (float3)leftBones[b].position - (float3)LeftOrigin : leftFocus;
                        unity[f, b] = left - new float3(leftFocus.x, 0f, leftFocus.z);
                        drawn[f, b] = gpuPose[b].c3.xyz - new float3(drawnFocus.x, 0f, drawnFocus.z);
                        if (leftBones[b] == null)
                            continue;
                        float d = math.distance(unity[f, b], drawn[f, b]) * 100f;
                        if (d > error[f])
                        {
                            error[f] = d;
                            worstBone[f] = b;
                        }
                    }

                    PositionCamerasForCurrentPose(new Vector3(drawnFocus.x, 0f, drawnFocus.z));
                    WriteFrame();
                    framesWriter.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{{\"set\":{0},\"frame\":{1},\"x\":{2:F3},\"y\":{3:F3},\"phase\":{4:F4},\"error_cm\":{5:F3}}}", set, f, velocity.x, velocity.y, phase, error[f]));
                }
                headings.Dispose();

                for (int s = 0; s < BlendPath.Length; s++)
                {
                    var row = new BlendSegment { set = set + " directions", segment = BlendPath[s].name, start_frame = -1 };
                    var sorted = new List<float>();
                    for (int f = 0; f < frames; f++)
                    {
                        float t = f / (float)Fps;
                        if (t < warmup || BlendSegmentOf(t) != s)
                            continue;
                        if (row.start_frame < 0)
                            row.start_frame = f;
                        row.end_frame = f;
                        sorted.Add(error[f]);
                        if (error[f] > row.max_pos_cm)
                        {
                            row.max_pos_cm = error[f];
                            row.worst_frame = f;
                            row.worst_bone = worstBone[f] < BonePaths.Length ? BonePaths[worstBone[f]] : "";
                        }
                        row.unity_jump_cm = math.max(row.unity_jump_cm, Jump(unity, f, bones));
                        row.sa_jump_cm = math.max(row.sa_jump_cm, Jump(drawn, f, bones));
                    }
                    if (sorted.Count == 0)
                        continue;
                    sorted.Sort();
                    row.median_pos_cm = sorted[sorted.Count / 2];
                    report.segments.Add(row);
                }
            }
            graph.Destroy();
            File.WriteAllText(Path.Combine(OutputDir, "blend.json"), JsonUtility.ToJson(report, true));
        }
    }
}
