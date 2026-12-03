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
    // Transition mode: both sides play the same schedule of clip switches over time. The left side cross-fades with
    // Unity's Animator, the right side switches with SA's inertialization on the GPU. Every frame records each bone's
    // position relative to the hips (so travel cancels) for Unity, for SA as drawn, and for SA's raw clip states,
    // which is what a hard cut would draw. A switch looks natural when the drawn motion across it stays within the
    // motion the clips have on their own.
    public partial class ShowcaseRecorder
    {
        public bool Transitions;
        public float TransitionSeconds = 0.3f;
        // SA's own blend length; 0 means the same as Unity's. Lets a run ask which SA length matches a cross-fade.
        public float SaTransitionSeconds;
        public RuntimeAnimatorController LeftController;

        [Serializable]
        public class SwitchReport
        {
            public int frame;
            public string from;
            public string to;
            public bool interrupts_blend;
            public float cut_jump_cm;
            public float unity_peak_cm;
            public float sa_peak_cm;
            public string sa_peak_bone;
            public float normal_peak_cm;
            public float cut_accel_cm;
            public float unity_peak_accel_cm;
            public float sa_peak_accel_cm;
            public float normal_peak_accel_cm;
        }

        [Serializable]
        public class TransitionEvent
        {
            public int frame;
            public string clip;
        }

        [Serializable]
        public class TransitionReport
        {
            public string pkg_id;
            public string slug;
            public string name;
            public string character_name;
            public int fps;
            public float blend_seconds;
            public float sa_blend_seconds;
            public int total_frames;
            public int bone_count;
            public float settled_offset_cm;
            public List<TransitionEvent> events = new List<TransitionEvent>();
            public List<SwitchReport> switches = new List<SwitchReport>();
        }

        static bool IsEnding(AnimationClip clip)
        {
            var name = clip.name.ToLowerInvariant();
            return name.Contains("death") || name.Contains("die") || name.Contains("dead");
        }

        // Up to eight clips spread over the character's list; clips that end lying down go last.
        List<int> TransitionClips()
        {
            var picks = new List<int>();
            int count = Mathf.Min(Clips.Length, 8);
            for (int i = 0; i < count; i++)
            {
                int index = count == 1 ? 0 : Mathf.RoundToInt(i * (Clips.Length - 1) / (float)(count - 1));
                if (Clips[index] != null && !picks.Contains(index))
                    picks.Add(index);
            }
            picks.Sort((a, b) => IsEnding(Clips[a]).CompareTo(IsEnding(Clips[b])) != 0 ? IsEnding(Clips[a]).CompareTo(IsEnding(Clips[b])) : a.CompareTo(b));
            return picks;
        }

        string Label(int clip) => clip < ClipDisplayNames.Length && !string.IsNullOrEmpty(ClipDisplayNames[clip]) ? ClipDisplayNames[clip] : Clips[clip].name;

        IEnumerator RecordTransitions(EntityManager em, SkinningSystem skinning, Entity rigEntity)
        {
            if (LeftAnimator == null || LeftController == null || !em.HasBuffer<TransitionIntent>(rigEntity))
            {
                File.WriteAllText(Path.Combine(OutputDir, "error.txt"), "Transition run needs a left Animator, its controller and an inertialized SA rig");
                yield break;
            }

            LeftAnimator.runtimeAnimatorController = LeftController;
            LeftAnimator.applyRootMotion = false;
            LeftAnimator.updateMode = AnimatorUpdateMode.Normal;
            LeftAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            LeftAnimator.enabled = true;

            var picks = TransitionClips();
            int interrupted = picks.Count >= 4 ? picks.Count / 2 : -1;
            var schedule = new List<(int frame, int clip, bool interrupts)>();
            int end = 0;
            for (int k = 0; k < picks.Count; k++)
            {
                schedule.Add((end, picks[k], k > 0 && k - 1 == interrupted));
                float hold = k == interrupted ? 0.1f : Mathf.Clamp(Clips[picks[k]].length * 0.6f, 0.7f, 1.6f);
                end += Mathf.Max(1, Mathf.RoundToInt(hold * Fps));
            }
            int frames = end + Mathf.RoundToInt(0.5f * Fps);
            int blendFrames = Mathf.CeilToInt(TransitionSeconds * Fps);
            float saSeconds = SaTransitionSeconds > 0f ? SaTransitionSeconds : TransitionSeconds;
            int saBlendFrames = Mathf.CeilToInt(saSeconds * Fps);

            int bones = em.GetComponentData<Rig>(rigEntity).Value.Value.Bones.Length;
            var unity = new float3[frames, bones];
            var drawn = new float3[frames, bones];
            var cut = new float3[frames, bones];
            var gpuPose = new float4x4[bones];
            var model = new float4x4[bones];
            int focus = FocusBoneIndex >= 0 && FocusBoneIndex < bones ? FocusBoneIndex : 0;

            var report = new TransitionReport
            {
                pkg_id = PackId, slug = PackSlug, name = PackName, character_name = CharacterName,
                fps = Fps, blend_seconds = TransitionSeconds, sa_blend_seconds = saSeconds, total_frames = frames, bone_count = bones,
            };

            int next = 0;
            for (int f = 0; f < frames; f++)
            {
                while (next < schedule.Count && schedule[next].frame == f)
                {
                    var (_, clip, _) = schedule[next];
                    float seconds = next == 0 ? 0f : TransitionSeconds;
                    if (seconds <= 0f)
                        LeftAnimator.Play("c" + clip, 0, 0f);
                    else
                        LeftAnimator.CrossFadeInFixedTime("c" + clip, seconds, 0, 0f);
                    float sa = next == 0 ? 0f : saSeconds;
                    var states = em.GetBuffer<ClipState>(rigEntity);
                    var intents = em.GetBuffer<TransitionIntent>(rigEntity);
                    var id = Names.ClipAt(em.GetBuffer<ClipAsset>(rigEntity).AsNativeArray().AsReadOnlySpan(), clip);
                    var options = PlayOptions.Default.WithWrap(Clips[clip].isLooping ? Wrap.Loop : Wrap.Clamp);
                    TransitionPlayback.Play(ref states, ref intents, (uint)(next + 1), id, sa, options);
                    report.events.Add(new TransitionEvent { frame = f, clip = Label(clip) });
                    next++;
                }

                yield return null;

                var buffer = PoseBufferOf(skinning);
                int poseBase = PoseBaseOf(skinning, rigEntity);
                if (buffer == null || poseBase < 0 || poseBase + bones > buffer.count)
                {
                    File.WriteAllText(Path.Combine(OutputDir, "error.txt"), $"No GPU pose for the rig at frame {f}");
                    yield break;
                }
                buffer.GetData(gpuPose, 0, poseBase, bones);

                CutPose(em, rigEntity, model);

                float3 leftFocus = leftBones[focus] != null ? (float3)leftBones[focus].position - (float3)LeftOrigin : float3.zero;
                float3 drawnFocus = gpuPose[focus].c3.xyz;
                float3 cutFocus = model[focus].c3.xyz;
                for (int b = 0; b < bones; b++)
                {
                    float3 left = leftBones[b] != null ? (float3)leftBones[b].position - (float3)LeftOrigin : leftFocus;
                    unity[f, b] = left - new float3(leftFocus.x, 0f, leftFocus.z);
                    drawn[f, b] = gpuPose[b].c3.xyz - new float3(drawnFocus.x, 0f, drawnFocus.z);
                    cut[f, b] = model[b].c3.xyz - new float3(cutFocus.x, 0f, cutFocus.z);
                }

                PositionCamerasForCurrentPose(new Vector3(drawnFocus.x, 0f, drawnFocus.z));
                WriteFrame();
            }

            // Frames from a switch until its blend has finished; a cut also shows in the acceleration one frame later.
            bool Blending(int t) => Within(t, blendFrames);
            bool Within(int t, int length)
            {
                for (int e = 1; e < schedule.Count; e++)
                    if (t >= schedule[e].frame && t <= schedule[e].frame + length + 1)
                        return true;
                return false;
            }

            float settled = 0f;
            for (int t = 0; t < frames; t++)
                if (!Within(t, Mathf.Max(blendFrames, saBlendFrames)))
                    for (int b = 0; b < bones; b++)
                        settled = math.max(settled, math.distance(drawn[t, b], cut[t, b]) * 100f);
            report.settled_offset_cm = settled;

            for (int t = 0; t < frames; t++)
                framesWriter.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{{\"frame\":{0},\"jump_unity\":{1:F3},\"jump_sa\":{2:F3},\"jump_cut\":{3:F3},\"accel_unity\":{4:F3},\"accel_sa\":{5:F3},\"accel_cut\":{6:F3}}}",
                    t, Jump(unity, t, bones), Jump(drawn, t, bones), Jump(cut, t, bones), Accel(unity, t, bones), Accel(drawn, t, bones), Accel(cut, t, bones)));

            for (int e = 1; e < schedule.Count; e++)
            {
                int t0 = schedule[e].frame;
                int window = Mathf.Min(frames - 1, t0 + blendFrames + 1);
                int saWindow = Mathf.Min(frames - 1, t0 + saBlendFrames + 1);
                var row = new SwitchReport
                {
                    frame = t0,
                    from = Label(schedule[e - 1].clip),
                    to = Label(schedule[e].clip),
                    interrupts_blend = schedule[e].interrupts,
                };
                for (int t = t0; t <= window; t++)
                {
                    row.cut_jump_cm = math.max(row.cut_jump_cm, Jump(cut, t, bones));
                    row.unity_peak_cm = math.max(row.unity_peak_cm, Jump(unity, t, bones));
                    row.cut_accel_cm = math.max(row.cut_accel_cm, Accel(cut, t, bones));
                    row.unity_peak_accel_cm = math.max(row.unity_peak_accel_cm, Accel(unity, t, bones));
                }
                for (int t = t0; t <= saWindow; t++)
                {
                    float saJump = Jump(drawn, t, bones, out int saBone);
                    if (saJump > row.sa_peak_cm)
                    {
                        row.sa_peak_cm = saJump;
                        row.sa_peak_bone = saBone >= 0 && saBone < BonePaths.Length ? BonePaths[saBone] : "";
                    }
                    row.sa_peak_accel_cm = math.max(row.sa_peak_accel_cm, Accel(drawn, t, bones));
                }
                // The clips' own motion: the raw pose a short way either side of the switch, away from any switch.
                for (int t = Mathf.Max(2, t0 - 10); t <= Mathf.Min(frames - 1, window + 10); t++)
                {
                    if (Blending(t))
                        continue;
                    row.normal_peak_cm = math.max(row.normal_peak_cm, Jump(cut, t, bones));
                    row.normal_peak_accel_cm = math.max(row.normal_peak_accel_cm, Accel(cut, t, bones));
                }
                report.switches.Add(row);
            }

            File.WriteAllText(Path.Combine(OutputDir, "transitions.json"), JsonUtility.ToJson(report, true));
        }

        // The model-space pose of the rig's clip states alone, without any transition offset: what a hard cut draws.
        static void CutPose(EntityManager em, Entity rigEntity, float4x4[] model)
        {
            var rig = em.GetComponentData<Rig>(rigEntity).Value;
            ref var blob = ref rig.Value;
            var clips = em.GetBuffer<ClipAsset>(rigEntity).AsNativeArray().AsReadOnlySpan();
            var masks = em.GetBuffer<MaskAsset>(rigEntity).AsNativeArray().AsReadOnlySpan();
            var states = em.GetBuffer<ClipState>(rigEntity).AsNativeArray().AsReadOnlySpan();
            for (int b = 0; b < model.Length; b++)
            {
                var local = Evaluation.Bone(ref blob, clips, masks, states, b);
                var matrix = float4x4.TRS(local.Position, local.Rotation, local.Scale);
                int parent = blob.Bones[b].Parent;
                model[b] = parent >= 0 ? math.mul(model[parent], matrix) : matrix;
            }
        }

        static float Jump(float3[,] pose, int t, int bones) => Jump(pose, t, bones, out _);

        static float Jump(float3[,] pose, int t, int bones, out int bone)
        {
            bone = -1;
            if (t < 1)
                return 0f;
            float peak = 0f;
            for (int b = 0; b < bones; b++)
            {
                float d = math.distance(pose[t, b], pose[t - 1, b]);
                if (d > peak)
                {
                    peak = d;
                    bone = b;
                }
            }
            return peak * 100f;
        }

        static float Accel(float3[,] pose, int t, int bones)
        {
            if (t < 2)
                return 0f;
            float peak = 0f;
            for (int b = 0; b < bones; b++)
                peak = math.max(peak, math.length(pose[t, b] - 2f * pose[t - 1, b] + pose[t - 2, b]));
            return peak * 100f;
        }
    }
}
