using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using SA;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Debug = UnityEngine.Debug;

namespace ShowcaseHarness
{
    public partial class ShowcaseRecorder : MonoBehaviour
    {
        static System.Reflection.PropertyInfo PoseBufferProperty => typeof(SkinningSystem).GetProperty("PoseBuffer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        static System.Reflection.MethodInfo PoseBaseMethod => typeof(SkinningSystem).GetMethod("PoseBase", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        static GraphicsBuffer PoseBufferOf(SkinningSystem skinning) => (GraphicsBuffer)PoseBufferProperty.GetValue(skinning);

        static int PoseBaseOf(SkinningSystem skinning, Entity rigEntity) => (int)PoseBaseMethod.Invoke(skinning, new object[] { rigEntity });

        public string PackId = "";
        public string PackSlug = "";
        public string PackName = "";
        public string CharacterName = "";
        public int CharacterIndex = 0;
        public int CharacterCount = 1;
        public int ExtraBoneCount = 0;
        public int RigidAttachmentCount = 0;
        public GameObject LeftRoot;
        public Animator LeftAnimator;
        public Transform LeftFocusBone;
        public int FocusBoneIndex = 0;
        public Transform RightRigFocusPlaceholder;
        public Camera LeftCamera;
        public Camera RightCamera;
        public AnimationClip[] Clips = Array.Empty<AnimationClip>();
        public string[] ClipDisplayNames = Array.Empty<string>();
        public bool[] ClipFootIK = Array.Empty<bool>();
        // Mirror: SA plays each clip with ClipState.Mirror and is compared with Unity's plain pose reflected across the
        // character's left/right plane: bone b against its partner MirrorSource[b] (itself for a centre bone or a prop
        // nothing pairs with), turned by the two bones' rest difference. A prop off the centre plane with its own mesh
        // has no mirrored twin to borrow a rest from, so it is flipped across the mesh's thinnest local axis instead,
        // which lands a flat prop (a scythe, a sword) on its mirror image. A bone SA leaves unmirrored (-1, such as a
        // sword under one hand) keeps Unity's offset from its parent, so it follows the mirrored parent. Unity's panel
        // is drawn flipped, so the video shows the reflection beside SA's. Unity's own Humanoid mirror is not that
        // reflection: on Neophyte's stab a Mirror-ticked state spreads arms the plain pose holds down (7000.0.0a21),
        // and a clip copy with its Mirror setting is ignored by SampleAnimation.
        public bool Mirror;
        // In place: SA bakes every clip in place; Unity's Animator plays each clip through a playable with Apply Root
        // Motion off. ClipRootMotion says, per clip, which parts of the root's motion Unity drops.
        public bool InPlace;
        public string[] ClipRootMotion = Array.Empty<string>();
        public int[] MirrorSource = Array.Empty<int>();
        quaternion[] leftRestModel;
        int[] leftParent;
        int[] flatAxis;
        int[] parentsFirst;
        float3[] mirrorPos;
        quaternion[] mirrorRot;
        public string[] BonePaths = Array.Empty<string>();
        public string OutputDir = "/tmp/sa-rec";
        public int ClipStartIndex = 0;
        public int ClipEndIndex = -1;
        public int Width = 1280;
        public int Height = 720;
        public int Fps = 30;
        public Vector3 CameraOffset = new Vector3(0f, 1.3f, 3.2f);
        public Vector3 CameraLookOffset = new Vector3(0f, 0.9f, 0f);
        public Vector3 LeftOrigin = new Vector3(-100f, 0f, 0f);
        public Vector3 RightOrigin = new Vector3(100f, 0f, 0f);

        RenderTexture leftRt;
        RenderTexture rightRt;
        Texture2D leftTex;
        Texture2D rightTex;
        byte[] rgbaScratch;
        Process ffmpeg;
        Stream ffmpegInput;
        StreamWriter framesWriter;
        Transform[] leftBones;
        Vector3[] leftRestPos;
        Quaternion[] leftRestRot;
        Vector3[] leftRestScale;
        Transform[] leftAllTransforms;
        GameObject leftSampleTarget;
        float leftRestFocusY = 0.95f;

        [Serializable]
        public class ClipParityReport
        {
            public string character;
            public string clip;
#if UNITY_EDITOR
            public string guid;
            public long local_id;
#endif
            public bool foot_ik;
            public float duration_sec;
            public int frame_count;
            public int extra_bone_count;
            public int rigid_attachment_count;
            public long expected_bone_samples;
            public long compared_bone_samples;
            public long invalid_bone_samples;
            public float max_bone_rot_deg;
            public float max_bone_pos_cm;
            public float mean_bone_rot_deg;
            public float mean_bone_pos_cm;
            public string worst_bone;
            public string root_motion;
            public float unity_hips_travel_cm;
            public float sa_hips_travel_cm;
            public float max_height_gap_cm;
            public float mean_pixel_mad;
            public string status;
        }

        [Serializable]
        public class PackReport
        {
            public string pkg_id;
            public string slug;
            public string name;
            public int character_index;
            public int character_count;
            public string character_name;
            public int max_extra_bones;
            public int rigid_attachment_count;
            public int total_frames;
            public int fps;
            public int width;
            public int height;
            public List<ClipParityReport> clips = new List<ClipParityReport>();
        }

        static bool IsFinitePose(float4x4 pose) =>
            math.all(math.isfinite(pose.c0.xyz)) && math.all(math.isfinite(pose.c1.xyz)) &&
            math.all(math.isfinite(pose.c2.xyz)) && math.all(math.isfinite(pose.c3.xyz));

        static bool HasFullComparisonCoverage(bool mappingUnique, int rigBones, int referenceBones, long expectedSamples, long comparedSamples) =>
            mappingUnique && rigBones == referenceBones && expectedSamples > 0 && comparedSamples == expectedSamples;

        static int CountInvalidMirrorInputs(Transform[] bones)
        {
            int invalid = 0;
            for (int b = 0; b < bones.Length; b++)
                if (bones[b] != null && !IsFinitePose((float4x4)bones[b].localToWorldMatrix))
                    invalid++;
            return invalid;
        }

        IEnumerator Start()
        {
            Directory.CreateDirectory(OutputDir);
            var samplesDir = Path.Combine(OutputDir, "samples");
            Directory.CreateDirectory(samplesDir);

            Time.captureDeltaTime = 1f / Fps;
            Application.runInBackground = true;

            int mirrorRestInvalid = 0;
            bool mappingUnique = true;
            if (LeftRoot != null)
            {
                leftAllTransforms = LeftRoot.GetComponentsInChildren<Transform>(true);
                leftRestPos = new Vector3[leftAllTransforms.Length];
                leftRestRot = new Quaternion[leftAllTransforms.Length];
                leftRestScale = new Vector3[leftAllTransforms.Length];
                for (int i = 0; i < leftAllTransforms.Length; i++)
                {
                    leftRestPos[i] = leftAllTransforms[i].localPosition;
                    leftRestRot[i] = leftAllTransforms[i].localRotation;
                    leftRestScale[i] = leftAllTransforms[i].localScale;
                }
                leftBones = new Transform[BonePaths.Length];
                for (int b = 0; b < BonePaths.Length; b++)
                    leftBones[b] = string.IsNullOrEmpty(BonePaths[b]) ? LeftRoot.transform : LeftRoot.transform.Find(BonePaths[b]);
                if (Mirror)
                    mirrorRestInvalid = CountInvalidMirrorInputs(leftBones);
                foreach (var smr in LeftRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    smr.updateWhenOffscreen = true;
                leftRestModel = new quaternion[leftBones.Length];
                for (int b = 0; b < leftBones.Length; b++)
                    leftRestModel[b] = leftBones[b] != null ? OrthonormalRotation((float4x4)leftBones[b].localToWorldMatrix) : quaternion.identity;
                var boneIndex = new Dictionary<Transform, int>();
                for (int b = 0; b < leftBones.Length; b++)
                    if (leftBones[b] != null && !boneIndex.TryAdd(leftBones[b], b))
                        mappingUnique = false;
                leftParent = new int[leftBones.Length];
                var depth = new int[leftBones.Length];
                for (int b = 0; b < leftBones.Length; b++)
                {
                    leftParent[b] = leftBones[b] != null && leftBones[b].parent != null && boneIndex.TryGetValue(leftBones[b].parent, out var p) ? p : -1;
                    for (var t = leftBones[b]; t != null && t != LeftRoot.transform; t = t.parent)
                        depth[b]++;
                }
                parentsFirst = new int[leftBones.Length];
                for (int b = 0; b < parentsFirst.Length; b++)
                    parentsFirst[b] = b;
                Array.Sort((int[])depth.Clone(), parentsFirst);
                flatAxis = new int[leftBones.Length];
                for (int b = 0; b < leftBones.Length; b++)
                {
                    var filter = leftBones[b] != null ? leftBones[b].GetComponent<MeshFilter>() : null;
                    float offCentre = leftBones[b] != null ? Mathf.Abs(LeftRoot.transform.InverseTransformPoint(leftBones[b].position).x) : 0f;
                    flatAxis[b] = -1;
                    if (filter != null && filter.sharedMesh != null && offCentre > 0.01f)
                    {
                        var size = Vector3.Scale(filter.sharedMesh.bounds.size, leftBones[b].lossyScale);
                        size = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
                        flatAxis[b] = size.x <= size.y && size.x <= size.z ? 0 : size.y <= size.z ? 1 : 2;
                    }
                }
                mirrorPos = new float3[leftBones.Length];
                mirrorRot = new quaternion[leftBones.Length];
            }

            if (LeftAnimator != null && !Transitions && !InPlace)
            {
                LeftAnimator.runtimeAnimatorController = null;
                LeftAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                LeftAnimator.enabled = false;
            }
            leftSampleTarget = LeftAnimator != null ? LeftAnimator.gameObject : LeftRoot;
            leftRestFocusY = LeftFocusBone != null ? LeftFocusBone.position.y : 0.95f;

            int halfW = Width / 2;
            leftRt = new RenderTexture(halfW, Height, 24, RenderTextureFormat.ARGB32);
            leftRt.Create();
            rightRt = new RenderTexture(halfW, Height, 24, RenderTextureFormat.ARGB32);
            rightRt.Create();
            leftTex = new Texture2D(halfW, Height, TextureFormat.RGBA32, false);
            rightTex = new Texture2D(halfW, Height, TextureFormat.RGBA32, false);
            rgbaScratch = new byte[Width * Height * 4];

            LeftCamera.targetTexture = leftRt;
            LeftCamera.rect = new Rect(0f, 0f, 1f, 1f);
            LeftCamera.depth = 0;
            LeftCamera.enabled = true;
            RightCamera.targetTexture = rightRt;
            RightCamera.rect = new Rect(0f, 0f, 1f, 1f);
            RightCamera.depth = 1;
            RightCamera.enabled = true;

            var world = World.DefaultGameObjectInjectionWorld;
            EntityManager em = default;
            SkinningSystem skinning = null;
            EntityQuery rigQuery = default;
            Entity rigEntity = Entity.Null;

            for (int wait = 0; wait < 900; wait++)
            {
                world = World.DefaultGameObjectInjectionWorld;
                if (world != null && world.IsCreated)
                {
                    em = world.EntityManager;
                    skinning = world.GetExistingSystemManaged<SkinningSystem>();
                    rigQuery = em.CreateEntityQuery(
                        ComponentType.ReadOnly<Rig>(),
                        ComponentType.ReadOnly<ClipAsset>(),
                        ComponentType.ReadWrite<ClipState>());
                    if (rigQuery.CalculateEntityCount() > 0 && skinning != null && PoseBufferOf(skinning) != null)
                    {
                        using var entities = rigQuery.ToEntityArray(Allocator.Temp);
                        if (PoseBaseOf(skinning, entities[0]) >= 0)
                        {
                            rigEntity = entities[0];
                            break;
                        }
                    }
                }
                yield return null;
            }

            if (rigEntity == Entity.Null)
            {
                Debug.LogError("ShowcaseRecorder: Timed out waiting for SA ECS Rig + SkinningSystem.");
                File.WriteAllText(Path.Combine(OutputDir, "error.txt"), "Timed out waiting for SA ECS Rig + SkinningSystem");
                StopPlayMode();
                yield break;
            }

            var rawMp4 = Path.Combine(OutputDir, "raw.mp4");
            var framesJsonl = Path.Combine(OutputDir, "frames.jsonl");
            framesWriter = new StreamWriter(framesJsonl, false, Encoding.UTF8);

            var psi = new ProcessStartInfo
            {
                FileName = "ffmpeg",
                Arguments = $"-y -f rawvideo -pixel_format rgba -video_size {Width}x{Height} -framerate {Fps} -i - -vf vflip -c:v libx264 -preset medium -crf 20 -pix_fmt yuv420p -movflags +faststart \"{rawMp4}\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            ffmpeg = Process.Start(psi);
            ffmpeg.BeginErrorReadLine();
            ffmpegInput = ffmpeg.StandardInput.BaseStream;

            if (Transitions || BlendTrees || AllPairs)
            {
                if (AllPairs)
                    yield return RecordAllPairs(em, skinning, rigEntity);
                else if (BlendTrees)
                    yield return RecordBlendTrees(em, skinning, rigEntity);
                else
                    yield return RecordTransitions(em, skinning, rigEntity);
                framesWriter.Close();
                ffmpegInput.Close();
                ffmpeg.WaitForExit();
                File.WriteAllText(Path.Combine(OutputDir, "done.flag"), "OK\n");
                StopPlayMode();
                yield break;
            }

            var report = new PackReport
            {
                pkg_id = PackId,
                slug = PackSlug,
                name = PackName,
                character_index = CharacterIndex,
                character_count = CharacterCount,
                character_name = CharacterName,
                max_extra_bones = ExtraBoneCount,
                rigid_attachment_count = RigidAttachmentCount,
                fps = Fps,
                width = Width,
                height = Height,
            };

            int startClip = Mathf.Clamp(ClipStartIndex, 0, Mathf.Max(0, Clips.Length - 1));
            int endClip = ClipEndIndex < 0 ? Clips.Length - 1 : Mathf.Clamp(ClipEndIndex, startClip, Clips.Length - 1);

            var rigComp = em.GetComponentData<Rig>(rigEntity);
            int boneCount = rigComp.Value.Value.Bones.Length;
            var gpuPoseArr = new float4x4[boneCount];
            int totalRecordedFrames = 0;

            for (int w = 0; w < 3; w++)
            {
                PositionCamerasForCurrentPose(Vector3.zero);
                yield return null;
            }

            for (int c = startClip; c <= endClip; c++)
            {
                var clip = Clips[c];
                if (clip == null)
                    continue;
                string clipLabel = (c < ClipDisplayNames.Length && !string.IsNullOrEmpty(ClipDisplayNames[c])) ? ClipDisplayNames[c] : clip.name;
                float duration = Mathf.Max(0.1f, clip.length);
                int loops = duration < 1.0f ? 2 : 1;
                int clipFrames = Mathf.Clamp(Mathf.RoundToInt(duration * loops * Fps), 6, 1200);
                bool clipFootIK = c < ClipFootIK.Length && ClipFootIK[c];
                var footGoals = clipFootIK && !InPlace ? FootGoals.Create(LeftRoot.transform, LeftAnimator, clip) : null;
                var inPlacePlayback = InPlace ? InPlacePlayback.Create(LeftRoot.transform, LeftAnimator, clip, clipFootIK) : null;
                var travels = inPlacePlayback != null ? Travels(inPlacePlayback, clip) : null;

                float maxRot = 0f;
                float maxPos = 0f;
                double sumRot = 0;
                double sumPos = 0;
                long sampleCount = 0;
                long invalidSamples = 0;
                string worstBone = BonePaths.Length > 0 ? BonePaths[0] : "";
                bool failureSaved = false;
                float3 leftHipsStart = 0f;
                float3 rightHipsStart = 0f;
                float unityTravel = 0f;
                float saTravel = 0f;
                float maxHeightGap = 0f;
                double madSum = 0;
                int madCount = 0;

                for (int f = 0; f < clipFrames; f++)
                {
                    float totalSec = f / (float)Fps;
                    float clipSec = totalSec - Mathf.Floor(totalSec / duration) * duration;
                    if (clipSec >= duration - 1e-4f)
                        clipSec = 0f;
                    if (f == clipFrames - 1 && loops == 1 && totalSec >= duration - 2f / Fps)
                        clipSec = duration;
                    // A clip shorter than the 0.1 s display window holds its last pose, as SampleAnimation does
                    // past clip.length, so the phase is taken against the clip's own length.
                    float phase = clip.length > 0f ? Mathf.Clamp01(clipSec / clip.length) : 0f;

                    if (inPlacePlayback != null)
                    {
                        RestoreLeftRestPose();
                        inPlacePlayback.Evaluate(clipSec);
                    }
                    else
                    {
                        footGoals?.Evaluate(clipSec);
                        RestoreLeftRestPose();
                        clip.SampleAnimation(leftSampleTarget, clipSec);
                        footGoals?.Apply();
                    }

                    var clipBuffer = em.GetBuffer<ClipAsset>(rigEntity);
                    var clipId = Names.ClipAt(clipBuffer.AsNativeArray().AsReadOnlySpan(), c);
                    var states = em.GetBuffer<ClipState>(rigEntity);
                    states.Clear();
                    states.Add(new ClipState
                    {
                        Clip = clipId,
                        Mask = MaskId.Full,
                        Wrap = Wrap.Clamp,
                        Speed = 0f,
                        Phase = phase,
                        Weight = 1f,
                        Fade = 1f,
                        Mirror = Mirror
                    });

                    yield return null;

                    int poseBase = PoseBaseOf(skinning, rigEntity);
                    float frameMaxRot = 0f;
                    float frameMaxPos = 0f;
                    int frameWorst = -1;
                    Vector3 rightFocusOffset = Vector3.zero;
                    if (poseBase >= 0 && PoseBufferOf(skinning) != null && poseBase + boneCount <= PoseBufferOf(skinning).count)
                    {
                        PoseBufferOf(skinning).GetData(gpuPoseArr, 0, poseBase, boneCount);
                        if (FocusBoneIndex >= 0 && FocusBoneIndex < boneCount)
                        {
                            float3 fp = gpuPoseArr[FocusBoneIndex].c3.xyz;
                            rightFocusOffset = new Vector3(fp.x, 0f, fp.z);
                        }
                        bool mirrorFrameValid = true;
                        if (Mirror && leftBones != null)
                        {
                            int nonfinite = mirrorRestInvalid > 0 ? mirrorRestInvalid : CountInvalidMirrorInputs(leftBones);
                            invalidSamples += nonfinite;
                            mirrorFrameValid = nonfinite == 0;
                            if (mirrorFrameValid)
                                ReflectLeftPose();
                        }
                        // In place, SA's pose is Unity's with every bone the clip moves, and everything under it, moved
                        // back by the hips' horizontal travel since the clip's first frame, whether Unity dropped that
                        // travel or kept it baked into the pose. Bones the clip leaves still stay where Unity has them.
                        float3 inPlaceShift = 0f;
                        if (mirrorFrameValid && InPlace && leftBones != null && FocusBoneIndex < leftBones.Length && leftBones[FocusBoneIndex] != null)
                        {
                            float3 leftHips = (float3)leftBones[FocusBoneIndex].position - (float3)LeftOrigin;
                            float3 rightHips = gpuPoseArr[FocusBoneIndex].c3.xyz;
                            if (f == 0)
                            {
                                leftHipsStart = leftHips;
                                rightHipsStart = rightHips;
                            }
                            inPlaceShift = new float3(leftHips.x - leftHipsStart.x, 0f, leftHips.z - leftHipsStart.z);
                            unityTravel = math.max(unityTravel, math.length(inPlaceShift) * 100f);
                            saTravel = math.max(saTravel, math.length((rightHips - rightHipsStart).xz) * 100f);
                        }
                        for (int b = 0; mirrorFrameValid && b < boneCount; b++)
                        {
                            if (leftBones == null || b >= leftBones.Length || leftBones[b] == null)
                                continue;
                            float4x4 leftModel = Mirror ? new float4x4(mirrorRot[b], mirrorPos[b]) : (float4x4)leftBones[b].localToWorldMatrix;
                            float4x4 rightModel = gpuPoseArr[b];
                            if (!IsFinitePose(leftModel) || !IsFinitePose(rightModel))
                            {
                                invalidSamples++;
                                continue;
                            }
                            float3 leftPos = Mirror ? mirrorPos[b] : leftModel.c3.xyz - (float3)LeftOrigin - (travels != null && travels[b] ? inPlaceShift : 0f);
                            quaternion leftRot = Mirror ? mirrorRot[b] : OrthonormalRotation(leftModel);
                            float3 rightPos = rightModel.c3.xyz;
                            float posCm = math.distance(leftPos, rightPos) * 100f;
                            quaternion rightRot = OrthonormalRotation(rightModel);
                            // acos of a dot near 1 bottoms out near 0.09 degrees in float; atan2 of the relative rotation resolves smaller errors.
                            float4 relative = math.mul(math.conjugate(leftRot), rightRot).value;
                            float rotDeg = math.degrees(2f * math.atan2(math.length(relative.xyz), math.abs(relative.w)));
                            float3 leftC2 = math.normalizesafe(leftModel.c2.xyz, new float3(0f, 0f, 1f));
                            float3 rightC2 = math.normalizesafe(rightModel.c2.xyz, new float3(0f, 0f, 1f));
                            float c2Dot = math.clamp(math.dot(leftC2, rightC2), -1f, 1f);
                            if (c2Dot < 0f)
                                rotDeg = math.max(rotDeg, math.degrees(math.acos(c2Dot)));

                            if (!math.isfinite(rotDeg) || !math.isfinite(posCm))
                            {
                                invalidSamples++;
                                continue;
                            }

                            maxHeightGap = math.max(maxHeightGap, math.abs(leftPos.y - rightPos.y) * 100f);
                            sumRot += rotDeg;
                            sumPos += posCm;
                            sampleCount++;

                            if (rotDeg > frameMaxRot) { frameMaxRot = rotDeg; frameWorst = b; }
                            if (posCm > frameMaxPos) frameMaxPos = posCm;
                            if (rotDeg > maxRot) { maxRot = rotDeg; if (rotDeg >= maxPos) worstBone = BonePaths[b]; }
                            if (posCm > maxPos) { maxPos = posCm; if (posCm > maxRot) worstBone = BonePaths[b]; }
                        }
                    }

                    PositionCamerasForCurrentPose(rightFocusOffset);

                    WriteFrame();

                    float mad = ComputeHalfFrameMad(rgbaScratch, Width, Height);
                    // The first frame of a clip past the pass limits is kept as a picture, to show what differs.
                    if (!failureSaved && (frameMaxRot > 1.0f || frameMaxPos > 1.0f))
                    {
                        failureSaved = true;
                        File.WriteAllBytes(Path.Combine(samplesDir, $"fail_c{c:D3}_f{f:D4}.png"), EncodeFlippedPng(rgbaScratch, Width, Height));
                    }
                    if (f == clipFrames / 2)
                    {
                        madSum += mad;
                        madCount++;
                        if (c == startClip || c == (startClip + endClip) / 2 || c == endClip)
                        {
                            var png = EncodeFlippedPng(rgbaScratch, Width, Height);
                            File.WriteAllBytes(Path.Combine(samplesDir, $"sample_c{c:D3}_f{f:D4}.png"), png);
                        }
                    }

                    framesWriter.WriteLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "{{\"frame\":{0},\"clip_index\":{1},\"clip\":\"{2}\",\"clip_frame\":{3},\"clip_frames\":{4},\"time\":{5:F4},\"max_rot\":{6:F3},\"max_pos\":{7:F3},\"mad\":{8:F4},\"worst_rot_bone\":\"{9}\"}}",
                        totalRecordedFrames, c, EscapeJson(clipLabel), f, clipFrames, clipSec, frameMaxRot, frameMaxPos, mad,
                        frameWorst >= 0 && frameWorst < BonePaths.Length ? EscapeJson(BonePaths[frameWorst]) : ""));
                    totalRecordedFrames++;
                }

                long expectedSamples = (long)clipFrames * BonePaths.Length;
                bool pass = HasFullComparisonCoverage(mappingUnique, boneCount, BonePaths.Length, expectedSamples, sampleCount) &&
                    maxRot <= 1.0f && maxPos <= 1.0f && saTravel <= 1.0f;
                var result = new ClipParityReport
                {
                    character = CharacterName,
                    clip = clipLabel,
                    foot_ik = footGoals != null || (inPlacePlayback != null && clipFootIK),
                    duration_sec = duration,
                    frame_count = clipFrames,
                    extra_bone_count = ExtraBoneCount,
                    rigid_attachment_count = RigidAttachmentCount,
                    expected_bone_samples = expectedSamples,
                    compared_bone_samples = sampleCount,
                    invalid_bone_samples = invalidSamples,
                    max_bone_rot_deg = maxRot,
                    max_bone_pos_cm = maxPos,
                    mean_bone_rot_deg = sampleCount > 0 ? (float)(sumRot / sampleCount) : 0f,
                    mean_bone_pos_cm = sampleCount > 0 ? (float)(sumPos / sampleCount) : 0f,
                    worst_bone = worstBone,
                    root_motion = c < ClipRootMotion.Length ? ClipRootMotion[c] : "",
                    unity_hips_travel_cm = unityTravel,
                    sa_hips_travel_cm = saTravel,
                    max_height_gap_cm = maxHeightGap,
                    mean_pixel_mad = madCount > 0 ? (float)(madSum / madCount) : 0f,
                    status = pass ? "PASS" : "FAIL",
                };
#if UNITY_EDITOR
                if (!UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out result.guid, out result.local_id)
                    || string.IsNullOrEmpty(result.guid) || result.local_id == 0)
                    result.status = "FAIL";
#endif
                report.clips.Add(result);
                footGoals?.Dispose();
                inPlacePlayback?.Dispose();
            }

            report.total_frames = totalRecordedFrames;
            framesWriter.Flush();
            framesWriter.Close();
            ffmpegInput.Flush();
            ffmpegInput.Close();
            ffmpeg.WaitForExit();

            File.WriteAllText(Path.Combine(OutputDir, "report.json"), JsonUtility.ToJson(report, true));
            File.WriteAllText(Path.Combine(OutputDir, "done.flag"), "OK\n");

            StopPlayMode();
        }

        // Renders both cameras side by side into rgbaScratch and sends the frame to ffmpeg.
        void WriteFrame()
        {
            int halfW = Width / 2;
            LeftCamera.Render();
            RightCamera.Render();

            RenderTexture.active = leftRt;
            leftTex.ReadPixels(new Rect(0, 0, halfW, Height), 0, 0, false);
            leftTex.Apply(false, false);
            RenderTexture.active = rightRt;
            rightTex.ReadPixels(new Rect(0, 0, halfW, Height), 0, 0, false);
            rightTex.Apply(false, false);
            RenderTexture.active = null;

            var rawL = leftTex.GetRawTextureData<byte>();
            var rawR = rightTex.GetRawTextureData<byte>();
            int halfRow = halfW * 4;
            int fullRow = Width * 4;
            for (int y = 0; y < Height; y++)
            {
                if (Mirror)
                    for (int x = 0; x < halfW; x++)
                        NativeArray<byte>.Copy(rawL, y * halfRow + (halfW - 1 - x) * 4, rgbaScratch, y * fullRow + x * 4, 4);
                else
                    NativeArray<byte>.Copy(rawL, y * halfRow, rgbaScratch, y * fullRow, halfRow);
                NativeArray<byte>.Copy(rawR, y * halfRow, rgbaScratch, y * fullRow + halfRow, halfRow);
            }
            ffmpegInput.Write(rgbaScratch, 0, rgbaScratch.Length);
        }

        // Which of Unity's bones the clip moves, or hang under one it moves, judged over the clip with SA's own
        // threshold for a bone that moves (ClipCompatibility.Differs).
        bool[] Travels(InPlacePlayback playback, AnimationClip clip)
        {
            const int samples = 60;
            int count = leftBones.Length;
            var firstPosition = new Vector3[count];
            var firstRotation = new Quaternion[count];
            var moving = new bool[count];
            for (int s = 0; s <= samples; s++)
            {
                RestoreLeftRestPose();
                playback.Evaluate(clip.length * s / samples);
                for (int b = 0; b < count; b++)
                {
                    if (leftBones[b] == null)
                        continue;
                    leftBones[b].GetLocalPositionAndRotation(out var position, out var rotation);
                    if (s == 0)
                    {
                        firstPosition[b] = position;
                        firstRotation[b] = rotation;
                    }
                    else if (!moving[b])
                        moving[b] = Mathf.Abs(Quaternion.Dot(rotation, firstRotation[b])) < 0.999999f || (position - firstPosition[b]).sqrMagnitude > 1e-8f;
                }
            }
            var travels = new bool[count];
            for (int b = 0; b < count; b++)
                for (int m = 0; m < count && !travels[b]; m++)
                    travels[b] = moving[m] && leftBones[b] != null && leftBones[m] != null && leftBones[b].IsChildOf(leftBones[m]);
            return travels;
        }

        void RestoreLeftRestPose()
        {
            if (leftAllTransforms == null)
                return;
            for (int i = 0; i < leftAllTransforms.Length; i++)
            {
                if (leftAllTransforms[i] == null)
                    continue;
                leftAllTransforms[i].localPosition = leftRestPos[i];
                leftAllTransforms[i].localRotation = leftRestRot[i];
                leftAllTransforms[i].localScale = leftRestScale[i];
            }
            LeftRoot.transform.localPosition = Vector3.zero;
            LeftRoot.transform.localRotation = Quaternion.identity;
        }

        void PositionCamerasForCurrentPose(Vector3 rightFocusOffset)
        {
            float leftY = LeftFocusBone != null ? Mathf.Max(0f, LeftFocusBone.position.y - leftRestFocusY) : 0f;
            Vector3 leftCenter = LeftFocusBone != null
                ? new Vector3(LeftFocusBone.position.x, leftY, LeftFocusBone.position.z)
                : LeftOrigin;
            Vector3 rightCenter = RightOrigin + new Vector3(rightFocusOffset.x, leftY, rightFocusOffset.z);

            LeftCamera.transform.position = leftCenter + CameraOffset;
            LeftCamera.transform.LookAt(leftCenter + CameraLookOffset);
            RightCamera.transform.position = rightCenter + CameraOffset;
            RightCamera.transform.LookAt(rightCenter + CameraLookOffset);
        }

        static quaternion Reflect(quaternion q) => new quaternion(q.value.x, -q.value.y, -q.value.z, q.value.w);

        // Reflect(R) turned 180 degrees so that, with the reflection, it flips only the given local axis.
        static quaternion FlatFlip(int axis) => axis == 1 ? new quaternion(0f, 0f, 1f, 0f) : axis == 2 ? new quaternion(0f, 1f, 0f, 0f) : quaternion.identity;

        // Unity's plain pose as the mirror should show it, parents before children, relative to LeftOrigin.
        void ReflectLeftPose()
        {
            foreach (int b in parentsFirst)
            {
                if (leftBones[b] == null)
                    continue;
                var world = (float4x4)leftBones[b].localToWorldMatrix;
                int source = b < MirrorSource.Length ? MirrorSource[b] : -1;
                int parent = leftParent[b];
                if (source >= 0 && source < leftBones.Length && leftBones[source] != null)
                {
                    var from = (float4x4)leftBones[source].localToWorldMatrix;
                    float3 p = from.c3.xyz - (float3)LeftOrigin;
                    mirrorPos[b] = new float3(-p.x, p.y, p.z);
                    var turn = source == b && flatAxis[b] >= 0 ? FlatFlip(flatAxis[b]) : math.mul(math.inverse(Reflect(leftRestModel[source])), leftRestModel[b]);
                    mirrorRot[b] = math.mul(Reflect(OrthonormalRotation(from)), turn);
                }
                else if (parent >= 0 && leftBones[parent] != null)
                {
                    var parentWorld = (float4x4)leftBones[parent].localToWorldMatrix;
                    var toParent = math.inverse(OrthonormalRotation(parentWorld));
                    mirrorPos[b] = mirrorPos[parent] + math.mul(mirrorRot[parent], math.mul(toParent, world.c3.xyz - parentWorld.c3.xyz));
                    mirrorRot[b] = math.mul(mirrorRot[parent], math.mul(toParent, OrthonormalRotation(world)));
                }
                else
                {
                    mirrorPos[b] = world.c3.xyz - (float3)LeftOrigin;
                    mirrorRot[b] = OrthonormalRotation(world);
                }
            }
        }

        static quaternion OrthonormalRotation(float4x4 m)
        {
            float3 c0 = math.normalizesafe(m.c0.xyz, new float3(1f, 0f, 0f));
            float3 c1 = math.normalizesafe(m.c1.xyz - c0 * math.dot(c0, m.c1.xyz), new float3(0f, 1f, 0f));
            float3 c2 = math.normalizesafe(math.cross(c0, c1), new float3(0f, 0f, 1f));
            return new quaternion(new float3x3(c0, c1, c2));
        }

        static float ComputeHalfFrameMad(byte[] rgba, int width, int height)
        {
            int halfW = width / 2;
            long diffSum = 0;
            long count = 0;
            for (int y = 0; y < height; y += 2)
            {
                int row = y * width * 4;
                for (int x = 0; x < halfW; x += 2)
                {
                    int li = row + x * 4;
                    int ri = row + (x + halfW) * 4;
                    diffSum += Math.Abs(rgba[li] - rgba[ri]) + Math.Abs(rgba[li + 1] - rgba[ri + 1]) + Math.Abs(rgba[li + 2] - rgba[ri + 2]);
                    count += 3;
                }
            }
            return count > 0 ? (float)(diffSum / (count * 255.0)) : 0f;
        }

        static byte[] EncodeFlippedPng(byte[] rgba, int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.LoadRawTextureData(rgba);
            tex.Apply(false, false);
            byte[] png = ImageConversion.EncodeToPNG(tex);
            Destroy(tex);
            return png;
        }

        static string EscapeJson(string s) => string.IsNullOrEmpty(s) ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        static void StopPlayMode()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#endif
        }

        void OnDestroy()
        {
            if (leftRt != null) { leftRt.Release(); Destroy(leftRt); }
            if (rightRt != null) { rightRt.Release(); Destroy(rightRt); }
            if (leftTex != null) Destroy(leftTex);
            if (rightTex != null) Destroy(rightTex);
        }
    }
}
