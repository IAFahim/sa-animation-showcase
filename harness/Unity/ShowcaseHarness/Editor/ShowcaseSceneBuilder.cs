using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SA;
using SA.Editor;
using Unity.Scenes;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace ShowcaseHarness.Editor
{
    public static class ShowcaseSceneBuilder
    {
        public const string GeneratedDir = "Assets/ShowcaseHarness/Generated";
        public const string MainScenePath = GeneratedDir + "/Showcase.unity";
        public const string SubScenePath = GeneratedDir + "/ShowcaseSub.unity";
        public const string PackPlanPath = "Temp/sa/showcase-pack-plan.json";

        // Each subscene bake worker keeps the character and its clips resident (about 4 GB on
        // Frank Slash), and Unity starts three by default. One is all a single-character
        // subscene needs. Unity ignores a count of 0, so 1 is the floor.
        static void LimitSubSceneBakeWorkers()
        {
            AssetDatabase.DesiredWorkerCount = 1;
            AssetDatabase.ForceToDesiredWorkerCount();
        }

        public static string BuildForCharacter(
            string packId,
            string slug,
            string packName,
            int charIndex,
            int clipStart = 0,
            int clipEnd = -1,
            string outputDir = "/tmp/sa-rec",
            bool transitions = false,
            bool mirror = false,
            bool inPlace = false,
            string clipsFolder = null,
            bool blendTrees = false,
            float saBlendSeconds = 0f,
            bool allPairs = false)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                EditorApplication.isPlaying = false;
            EditorSettings.enterPlayModeOptionsEnabled = false;
            LimitSubSceneBakeWorkers();

            Directory.CreateDirectory(GeneratedDir);
            var charGroup = PlannedCharacter(packId, charIndex, out var characterCount, out var upgradedMaterials);
            if (charGroup == null)
            {
                var analysis = PackAnalyzer.AnalyzeActivePack(packId, slug, packName);
                if (charIndex < 0 || charIndex >= analysis.Characters.Count)
                    throw new ArgumentOutOfRangeException(nameof(charIndex), $"charIndex {charIndex} out of range ({analysis.Characters.Count})");
                charGroup = analysis.Characters[charIndex];
                characterCount = analysis.Characters.Count;
                upgradedMaterials = analysis.UpgradedMaterialCount;
            }
            // Retargeting: the character plays every clip in another folder instead of its own, so clips made for a
            // different skeleton are compared with Unity playing the same clips on this character.
            if (!string.IsNullOrEmpty(clipsFolder))
                charGroup = new PackAnalyzer.CharacterGroup
                {
                    Name = charGroup.Name,
                    AssetPath = charGroup.AssetPath,
                    Prefab = charGroup.Prefab,
                    ClipsFrom = clipsFolder,
                    Clips = AssetDatabase.FindAssets("t:AnimationClip", new[] { clipsFolder })
                        .Select(AssetDatabase.GUIDToAssetPath).Distinct().OrderBy(path => path, StringComparer.Ordinal)
                        .SelectMany(path => AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>())
                        .Where(clip => !clip.name.StartsWith("__preview", StringComparison.Ordinal)).ToList()
                };
            // Blend trees: the character keeps only an idle and eight looping walk directions, in heading order, so the
            // recorder can drive the same set through a Unity blend tree and SA's blend.
            string blendMissing = null;
            if (blendTrees)
            {
                var picked = BlendTreeNames.Select(name => charGroup.Clips.FirstOrDefault(clip => clip != null && clip.name == name)).ToList();
                var missing = BlendTreeNames.Where((name, i) => picked[i] == null).ToArray();
                if (missing.Length > 0)
                    blendMissing = "no clip named " + string.Join(", ", missing);
                charGroup = new PackAnalyzer.CharacterGroup
                {
                    Name = charGroup.Name,
                    AssetPath = charGroup.AssetPath,
                    Prefab = charGroup.Prefab,
                    ClipsFrom = charGroup.ClipsFrom,
                    Clips = picked.Where(clip => clip != null).ToList()
                };
            }
            var main = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.55f, 0.62f, 0.72f, 1f);
            RenderSettings.ambientEquatorColor = new Color(0.32f, 0.35f, 0.40f, 1f);
            RenderSettings.ambientGroundColor = new Color(0.18f, 0.17f, 0.16f, 1f);

            var sunGo = new GameObject("Directional Light");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.4f;
            sun.color = new Color(1.0f, 0.97f, 0.92f, 1f);
            sun.shadows = LightShadows.Soft;
            sunGo.transform.rotation = Quaternion.Euler(48f, -32f, 0f);

            var fillGo = new GameObject("Fill Light");
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.45f;
            fill.color = new Color(0.75f, 0.84f, 1.0f, 1f);
            fillGo.transform.rotation = Quaternion.Euler(20f, 145f, 0f);

            var leftOrigin = new Vector3(-100f, 0f, 0f);
            var rightOrigin = new Vector3(100f, 0f, 0f);

            var floorMat = EnsureFloorMaterial();
            CreateStageFloor("LeftFloor", leftOrigin, floorMat);
            CreateStageFloor("RightFloor", rightOrigin, floorMat);

            var leftAnchor = new GameObject("LeftAnchor");
            leftAnchor.transform.position = leftOrigin;
            leftAnchor.transform.rotation = Quaternion.identity;

            var leftInstance = (GameObject)PrefabUtility.InstantiatePrefab(charGroup.Prefab);
            leftInstance.name = "Left_" + charGroup.Name;
            leftInstance.transform.SetParent(leftAnchor.transform, false);
            leftInstance.transform.localPosition = Vector3.zero;
            leftInstance.transform.localRotation = Quaternion.identity;
            // A model imported with Optimize Game Objects has no bone Transforms, so a disabled Animator cannot be sampled
            // and there is nothing to compare: expose them, as SA's conversion does. The pose Unity plays is the same.
            PrefabUtility.UnpackPrefabInstance(leftInstance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            foreach (var animator in leftInstance.GetComponentsInChildren<Animator>(true))
                if (!animator.hasTransformHierarchy)
                    AnimatorUtility.DeoptimizeTransformHierarchy(animator.gameObject);
            var leftAnimator = leftInstance.GetComponentInChildren<Animator>(true);
            // Unity's cross-fade needs an Animator, and a pack can keep one only on its FBX (Dual Sword's prefab has
            // none). Generic clips play on a bare Animator by path.
            if (leftAnimator == null && (transitions || inPlace || blendTrees))
                leftAnimator = leftInstance.AddComponent<Animator>();
            if (leftAnimator != null)
            {
                leftAnimator.runtimeAnimatorController = null;
                leftAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                leftAnimator.enabled = false;
            }
            foreach (var r in leftInstance.GetComponentsInChildren<Renderer>(true))
                SanitizeAndUpgradeMaterials(r);

            var leftCam = CreateCamera("LeftCamera", new Rect(0f, 0f, 0.5f, 1f));
            var rightCam = CreateCamera("RightCamera", new Rect(0.5f, 0f, 0.5f, 1f));

            EditorSceneManager.SaveScene(main, MainScenePath);
            var sub = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var rightInstance = (GameObject)PrefabUtility.InstantiatePrefab(charGroup.Prefab);
            PrefabUtility.UnpackPrefabInstance(rightInstance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            rightInstance.name = "Right_" + charGroup.Name;
            rightInstance.transform.position = rightOrigin;
            rightInstance.transform.rotation = Quaternion.identity;
            SceneManager.MoveGameObjectToScene(rightInstance, sub);

            // A missing script is a null component, and Entities dereferences every component of a companion GameObject
            // (lights, particles) when it writes the subscene, so a pack shipped without its VFX scripts fails to bake.
            foreach (var t in rightInstance.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);

            foreach (var r in rightInstance.GetComponentsInChildren<Renderer>(true))
                SanitizeAndUpgradeMaterials(r);

            var rigInit = rightInstance.GetComponent<RigAuthoring>() ?? rightInstance.AddComponent<RigAuthoring>();
            rigInit.DiscoverClips = false;
            rigInit.Clips = new List<AnimationClip>(charGroup.Clips);
            var rig = CharacterSetup.Configure(rightInstance);
            rig.Engine = Engine.Gpu;
            rig.SampleRate = 0f;
            // A transition run plays clips over time the way gameplay does: in place, with inertialized switches. An
            // in-place run bakes every clip in place against Unity's Animator with root motion off.
            rig.InPlace = transitions || inPlace || blendTrees || allPairs;
            rig.Inertialize = transitions || blendTrees || allPairs;
            rig.DiscoverClips = false;
            rig.Clips = new List<AnimationClip>(charGroup.Clips);
            rig.ClipOptions.Clear();
            // A clip played by a Foot IK state in the pack's controllers is baked with Unity's foot goals.
            var footIK = FootIKClips();
            foreach (var clip in charGroup.Clips.Where(footIK.Contains).Distinct())
                rig.ClipOptions.Add(new ClipSettings { Clip = clip, InPlace = transitions || inPlace || blendTrees || allPairs, ApplyFootIK = true });
            rig.Autoplay = charGroup.Clips.Count > 0 ? charGroup.Clips[0] : null;
            EditorUtility.SetDirty(rig);

            var skins = rightInstance.GetComponentsInChildren<SkinAuthoring>(true);
            var errors = new List<string>();
            var skeleton = (List<Transform>)typeof(CharacterSetup).Assembly.GetType("SA.Editor.RigBuilder").GetMethod("Skeleton").Invoke(null, new object[] { rightInstance.transform, rig.Clips, skins, errors, rig.ExtraBones });
            var bonePaths = skeleton.Select(b => AnimationUtility.CalculateTransformPath(b, rightInstance.transform)).ToArray();
            int mirrorKept = 0, mirrorUnmatched = 0, mirrorSelfOffCentre = 0;
            var mirrorNotes = new List<string>();
            var mirrorSource = mirror ? MirrorSources(rightInstance.transform, skeleton, mirrorNotes, out mirrorKept, out mirrorUnmatched, out mirrorSelfOffCentre) : Array.Empty<int>();
            // Every compared bone needs its Unity counterpart; a bone missing on the left would pass parity unchecked.
            var unmatched = bonePaths.Where(p => !string.IsNullOrEmpty(p) && leftInstance.transform.Find(p) == null).ToArray();
            if (unmatched.Length > 0)
                errors.Add($"{unmatched.Length} of {bonePaths.Length} SA bones have no Transform on Unity's side, e.g. {string.Join(", ", unmatched.Take(3))}");

            var skinBoneSet = new HashSet<Transform>();
            foreach (var s in skins)
                foreach (var b in s.Bones)
                    if (b != null) skinBoneSet.Add(b);

            var anim = rightInstance.GetComponentInChildren<Animator>(true);
            var humanBoneSet = new HashSet<Transform>();
            if (anim != null && anim.avatar != null && anim.avatar.isHuman)
                foreach (HumanBodyBones hb in Enum.GetValues(typeof(HumanBodyBones)))
                    if (hb != HumanBodyBones.LastBone)
                    {
                        var bt = anim.GetBoneTransform(hb);
                        if (bt != null) humanBoneSet.Add(bt);
                    }

            int extraBones = skeleton.Count(b => !skinBoneSet.Contains(b) && !humanBoneSet.Contains(b));
            int rigidCount = rightInstance.GetComponentsInChildren<MeshRenderer>(true).Count(m => m.GetComponent<SkinAuthoring>() != null);

            var focusPath = "";
            if (leftAnimator != null && leftAnimator.avatar != null && leftAnimator.avatar.isHuman)
            {
                var hips = leftAnimator.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null)
                    focusPath = AnimationUtility.CalculateTransformPath(hips, leftInstance.transform);
            }
            else if (skeleton.Count > 0)
            {
                int pelvisIdx = skeleton.FindIndex(b => b != null && (b.name.IndexOf("pelvis", StringComparison.OrdinalIgnoreCase) >= 0 || b.name.IndexOf("hips", StringComparison.OrdinalIgnoreCase) >= 0));
                focusPath = pelvisIdx >= 0 ? bonePaths[pelvisIdx] : bonePaths[0];
            }
            var leftFocus = string.IsNullOrEmpty(focusPath) ? leftInstance.transform : leftInstance.transform.Find(focusPath);
            int focusBoneIdx = Array.IndexOf(bonePaths, focusPath);
            if (focusBoneIdx < 0) focusBoneIdx = 0;

            var bounds = ComputeAggregateBounds(leftInstance);
            float height = Mathf.Max(0.8f, bounds.size.y);
            float radius = Mathf.Max(0.5f, Mathf.Max(bounds.extents.x, bounds.extents.z));
            float dist = Mathf.Max(2.6f, Mathf.Max(height * 1.85f, radius * 3.0f));
            var camOffset = new Vector3(0f, height * 0.65f, dist);
            var camLook = new Vector3(0f, height * 0.48f, 0f);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            EditorSceneManager.SaveScene(sub, SubScenePath);
            EditorSceneManager.CloseScene(sub, true);
            AssetDatabase.ImportAsset(SubScenePath, ImportAssetOptions.ForceUpdate);

            var subHolder = new GameObject("ShowcaseSub");
            var subScene = subHolder.AddComponent<SubScene>();
            subScene.SceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(SubScenePath);
            subScene.AutoLoadScene = true;

            var recGo = new GameObject("ShowcaseRecorder");
            var rec = recGo.AddComponent<ShowcaseRecorder>();
            rec.PackId = packId;
            rec.PackSlug = slug;
            rec.PackName = packName;
            rec.CharacterName = charGroup.Name;
            rec.CharacterIndex = charIndex;
            rec.CharacterCount = characterCount;
            rec.ExtraBoneCount = extraBones;
            rec.RigidAttachmentCount = rigidCount;
            rec.LeftRoot = leftInstance;
            rec.LeftAnimator = leftAnimator;
            rec.LeftFocusBone = leftFocus;
            rec.FocusBoneIndex = focusBoneIdx;
            rec.LeftCamera = leftCam;
            rec.RightCamera = rightCam;
            rec.Clips = charGroup.Clips.ToArray();
            rec.ClipDisplayNames = charGroup.Clips.Select(c => c != null ? c.name : "").ToArray();
            rec.BonePaths = bonePaths;
            rec.OutputDir = outputDir;
            rec.ClipStartIndex = clipStart;
            rec.ClipEndIndex = clipEnd;
            rec.CameraOffset = camOffset;
            rec.CameraLookOffset = camLook;
            rec.LeftOrigin = leftOrigin;
            rec.RightOrigin = rightOrigin;
            rec.ClipFootIK = charGroup.Clips.Select(c => c != null && footIK.Contains(c)).ToArray();
            rec.Transitions = transitions;
            rec.SaTransitionSeconds = saBlendSeconds;
            rec.AllPairs = allPairs;
            rec.LeftController = transitions ? TransitionController(charGroup.Clips, footIK) : null;
            rec.InPlace = inPlace;
            rec.BlendTrees = blendTrees && blendMissing == null;
            rec.LeftBlendController = rec.BlendTrees ? BlendTreeController(charGroup.Clips) : null;
            if (blendMissing != null)
                errors.Add(blendMissing);
            rec.ClipRootMotion = inPlace ? charGroup.Clips.Select(RootMotionNote).ToArray() : Array.Empty<string>();
            rec.Mirror = mirror;
            rec.MirrorSource = mirrorSource;

            EditorSceneManager.SaveScene(main, MainScenePath);
            AssetDatabase.SaveAssets();

            return JsonUtility.ToJson(new BuildSummary
            {
                character = charGroup.Name,
                character_count = characterCount,
                clip_count = charGroup.Clips.Count,
                bone_count = skeleton.Count,
                extra_bones = extraBones,
                rigid_attachments = rigidCount,
                upgraded_materials = upgradedMaterials,
                is_fallback = charGroup.IsFallback,
                mirror_kept = mirrorKept,
                mirror_unmatched = mirrorUnmatched,
                mirror_self_off_centre = mirrorSelfOffCentre,
                mirror_notes = mirrorNotes.ToArray(),
                errors = errors.ToArray(),
            });
        }

        // The idle, then the looping walk for each heading clockwise from forward, as the Dual Sword pack names them.
        static readonly string[] BlendTreeNames =
        {
            "Idle", "Walk_Loop_F_0", "Walk_Loop_F_R_45", "Walk_Loop_F_R_90", "Walk_Loop_B_R_45",
            "Walk_Loop_B_180", "Walk_Loop_B_L_45", "Walk_Loop_F_L_90", "Walk_Loop_F_L_45"
        };

        // One state per heading set, each a 2D Simple Directional tree with the idle at the centre and each heading one
        // unit out in its direction: b8 has all eight, b4 forward, right, back and left, b2 forward and back.
        static RuntimeAnimatorController BlendTreeController(IReadOnlyList<AnimationClip> clips)
        {
            var path = GeneratedDir + "/BlendTreeController.controller";
            AssetDatabase.DeleteAsset(path);
            var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(path);
            controller.AddParameter("x", AnimatorControllerParameterType.Float);
            controller.AddParameter("y", AnimatorControllerParameterType.Float);
            foreach (var set in new[] { 8, 4, 2 })
            {
                var state = controller.CreateBlendTreeInController("b" + set, out var tree, 0);
                tree.blendType = UnityEditor.Animations.BlendTreeType.SimpleDirectional2D;
                tree.blendParameter = "x";
                tree.blendParameterY = "y";
                tree.useAutomaticThresholds = false;
                tree.AddChild(clips[0], Vector2.zero);
                for (var heading = 0; heading < 8; heading += 8 / set)
                {
                    var angle = heading * Mathf.PI / 4f;
                    tree.AddChild(clips[1 + heading], new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)));
                }
            }
            AssetDatabase.SaveAssets();
            return controller;
        }

        // One state per clip, named by index, so the recorder can cross-fade with Unity's own Animator.
        static RuntimeAnimatorController TransitionController(IReadOnlyList<AnimationClip> clips, HashSet<AnimationClip> footIK)
        {
            var path = GeneratedDir + "/TransitionController.controller";
            AssetDatabase.DeleteAsset(path);
            var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(path);
            var machine = controller.layers[0].stateMachine;
            for (var i = 0; i < clips.Count; i++)
            {
                var state = machine.AddState("c" + i);
                state.motion = clips[i];
                state.iKOnFeet = clips[i] != null && footIK.Contains(clips[i]);
            }
            AssetDatabase.SaveAssets();
            return controller;
        }

        // The bone each SA bone plays when mirrored, from the table SA bakes into the rig: itself for a centre bone or a
        // prop nothing pairs with, -1 for one that keeps its own pose. The table is SA's, so the rest pose checks it:
        // unmatched counts pairs whose source, reflected at rest, lands more than 1 cm from the bone, and
        // selfOffCentre counts bones mirrored onto themselves more than 1 cm off the centre plane (props).
        static int[] MirrorSources(Transform root, List<Transform> skeleton, List<string> notes, out int kept, out int unmatched, out int selfOffCentre)
        {
            var table = (BoneMirror[])typeof(CharacterSetup).Assembly.GetType("SA.Editor.RigBuilder").GetMethod("MirrorTable").Invoke(null, new object[] { root, skeleton });
            kept = unmatched = selfOffCentre = 0;
            for (var b = 0; b < table.Length; b++)
            {
                var source = table[b].Source;
                if (source < 0)
                {
                    kept++;
                    continue;
                }
                var from = root.InverseTransformPoint(skeleton[source].position);
                var to = root.InverseTransformPoint(skeleton[b].position);
                var miss = Vector3.Distance(new Vector3(-from.x, from.y, from.z), to);
                if (miss <= 0.01f)
                    continue;
                notes.Add(string.Format(CultureInfo.InvariantCulture, "{0} <- {1} {2:F1} cm", skeleton[b].name, skeleton[source].name, miss * 100f));
                if (source == b)
                    selfOffCentre++;
                else
                    unmatched++;
            }
            return table.Select(m => m.Source).ToArray();
        }

        // What Unity does with a clip's root motion when the Animator's Apply Root Motion is off: a Humanoid clip, or a
        // Generic clip whose model names a root node, drops each part of the root's motion that is not baked into the
        // pose; any other Generic clip has no root motion to drop.
        static string RootMotionNote(AnimationClip clip)
        {
            if (clip == null)
                return "";
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            string Part(bool baked) => baked ? "kept" : "dropped";
            if (!clip.isHumanMotion && !clip.hasGenericRootTransform)
                return "Generic, no root node: Unity keeps all travel";
            return (clip.isHumanMotion ? "Humanoid" : "Generic root node") + $": travel {Part(settings.loopBlendPositionXZ)}, turn {Part(settings.loopBlendOrientation)}, height {Part(settings.loopBlendPositionY)}";
        }

        // Clips that some state in the pack's controllers plays with Foot IK ticked.
        static HashSet<AnimationClip> FootIKClips()
        {
            var result = new HashSet<AnimationClip>();
            foreach (var guid in AssetDatabase.FindAssets("t:AnimatorController t:AnimatorOverrideController", new[] { "Assets/ActivePack" }))
                AnimationDiscovery.FootIKClips(AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(AssetDatabase.GUIDToAssetPath(guid)), result);
            return result;
        }

        public static string InspectActivePack(string packId, string slug, string packName)
        {
            LimitSubSceneBakeWorkers();
            var analysis = PackAnalyzer.AnalyzeActivePack(packId, slug, packName);
            var list = new List<CharacterInfo>();
            var planned = new List<PlannedCharacterEntry>();
            for (int i = 0; i < analysis.Characters.Count; i++)
            {
                var cg = analysis.Characters[i];
                list.Add(new CharacterInfo
                {
                    index = i,
                    name = cg.Name,
                    asset_path = cg.AssetPath ?? "",
                    clip_count = cg.Clips.Count,
                    is_fallback = cg.IsFallback,
                    clips_from = cg.ClipsFrom ?? "",
                });
                planned.Add(new PlannedCharacterEntry
                {
                    name = cg.Name,
                    asset_path = cg.AssetPath ?? "",
                    is_fallback = cg.IsFallback,
                    clips = cg.Clips.Select(PlanClip).ToArray(),
                });
            }
            // Clips no character can play, such as a rigid prop's animation, are listed rather than dropped silently.
            var assigned = new HashSet<AnimationClip>(analysis.Characters.SelectMany(c => c.Clips));
            var summary = JsonUtility.ToJson(new PackInspectSummary
            {
                characters = list.ToArray(),
                total_clips = analysis.AllClips.Count,
                upgraded_materials = analysis.UpgradedMaterialCount,
                unassigned_clips = analysis.AllClips.Where(c => !assigned.Contains(c))
                    .Select(c => Path.GetFileName(AssetDatabase.GetAssetPath(c)) + " / " + c.name).ToArray(),
            });
            Directory.CreateDirectory(Path.GetDirectoryName(PackPlanPath));
            File.WriteAllText(PackPlanPath, JsonUtility.ToJson(new PackPlan
            {
                pack_id = packId,
                upgraded_materials = analysis.UpgradedMaterialCount,
                characters = planned.ToArray(),
            }));
            analysis = null;
            EditorUtility.UnloadUnusedAssetsImmediate(true);
            return summary;
        }

        static PackAnalyzer.CharacterGroup PlannedCharacter(string packId, int charIndex, out int characterCount, out int upgradedMaterials)
        {
            characterCount = 0;
            upgradedMaterials = 0;
            if (!File.Exists(PackPlanPath))
                return null;
            var plan = JsonUtility.FromJson<PackPlan>(File.ReadAllText(PackPlanPath));
            if (plan == null || plan.pack_id != packId || plan.characters == null || charIndex < 0 || charIndex >= plan.characters.Length)
                return null;
            var planned = plan.characters[charIndex];
            var model = string.IsNullOrEmpty(planned.asset_path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(planned.asset_path);
            if (model == null)
                return null;
            var group = new PackAnalyzer.CharacterGroup { Name = planned.name, AssetPath = planned.asset_path, Prefab = model, IsFallback = planned.is_fallback };
            var byGuid = new Dictionary<string, Dictionary<long, AnimationClip>>(StringComparer.Ordinal);
            var seen = new HashSet<AnimationClip>();
            foreach (var entry in planned.clips)
            {
                if (entry == null || string.IsNullOrEmpty(entry.guid) || entry.local_id == 0)
                    throw new InvalidDataException("Clip plan has no asset identity. Run InspectActivePack again.");
                if (!byGuid.TryGetValue(entry.guid, out var byId))
                {
                    byId = new Dictionary<long, AnimationClip>();
                    var path = AssetDatabase.GUIDToAssetPath(entry.guid);
                    if (string.IsNullOrEmpty(path))
                        throw new InvalidDataException($"Planned clip asset {entry.guid} no longer exists. Run InspectActivePack again.");
                    foreach (var clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>())
                        if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out string guid, out long id) && guid == entry.guid)
                            byId.Add(id, clip);
                    byGuid.Add(entry.guid, byId);
                    PackAnalyzer.ReleaseLoadedAssets();
                }
                if (!byId.TryGetValue(entry.local_id, out var found) || found.name != entry.name)
                    throw new InvalidDataException($"Planned clip {entry.guid}:{entry.local_id} changed. Run InspectActivePack again.");
                if (!seen.Add(found))
                    throw new InvalidDataException($"Duplicate clip {entry.guid}:{entry.local_id} in plan. Run InspectActivePack again.");
                group.Clips.Add(found);
            }
            characterCount = plan.characters.Length;
            upgradedMaterials = plan.upgraded_materials;
            return group;
        }

        static PlannedClipEntry PlanClip(AnimationClip clip)
        {
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out string guid, out long id) || string.IsNullOrEmpty(guid) || id == 0)
                throw new InvalidDataException($"Clip {clip.name} has no persistent asset identity.");
            return new PlannedClipEntry { path = AssetDatabase.GetAssetPath(clip), name = clip.name, guid = guid, local_id = id };
        }

        [Serializable]
        class PlannedClipEntry
        {
            public string guid;
            public long local_id;
            public string path;
            public string name;
        }

        [Serializable]
        class PlannedCharacterEntry
        {
            public string name;
            public string asset_path;
            public bool is_fallback;
            public PlannedClipEntry[] clips;
        }

        [Serializable]
        class PackPlan
        {
            public string pack_id;
            public int upgraded_materials;
            public PlannedCharacterEntry[] characters;
        }

        [Serializable]
        class CharacterInfo
        {
            public int index;
            public string name;
            public string asset_path;
            public int clip_count;
            public bool is_fallback;
            public string clips_from;
        }

        [Serializable]
        class PackInspectSummary
        {
            public CharacterInfo[] characters;
            public int total_clips;
            public int upgraded_materials;
            public string[] unassigned_clips;
        }

        [Serializable]
        class BuildSummary
        {
            public string character;
            public int character_count;
            public int clip_count;
            public int bone_count;
            public int extra_bones;
            public int rigid_attachments;
            public int upgraded_materials;
            public bool is_fallback;
            public int mirror_kept;
            public int mirror_unmatched;
            public int mirror_self_off_centre;
            public string[] mirror_notes;
            public string[] errors;
        }

        static Camera CreateCamera(string name, Rect rect)
        {
            var go = new GameObject(name);
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.11f, 0.125f, 0.16f, 1f);
            cam.fieldOfView = 38f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 200f;
            cam.rect = rect;
            var urpData = go.AddComponent<UniversalAdditionalCameraData>();
            urpData.renderShadows = true;
            return cam;
        }

        static void CreateStageFloor(string name, Vector3 origin, Material mat)
        {
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            plane.name = name;
            plane.transform.position = origin;
            plane.transform.localScale = new Vector3(4f, 1f, 4f);
            var mr = plane.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
        }

        static Material EnsureFloorMaterial()
        {
            var path = GeneratedDir + "/StageFloor.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
                return existing;

            var tex = new Texture2D(256, 256, TextureFormat.RGBA32, true);
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                {
                    bool line = x < 4 || y < 4;
                    bool sub = (x % 64 < 2) || (y % 64 < 2);
                    Color c = line ? new Color(0.28f, 0.34f, 0.42f, 1f) : sub ? new Color(0.20f, 0.23f, 0.28f, 1f) : new Color(0.15f, 0.17f, 0.20f, 1f);
                    tex.SetPixel(x, y, c);
                }
            tex.Apply();
            tex.wrapMode = TextureWrapMode.Repeat;
            AssetDatabase.CreateAsset(tex, GeneratedDir + "/StageGrid.asset");

            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = new Material(urpLit) { name = "StageFloor" };
            mat.SetTexture("_BaseMap", tex);
            mat.SetTextureScale("_BaseMap", new Vector2(20f, 20f));
            mat.SetFloat("_Smoothness", 0.25f);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        static Material EnsureFallbackWhiteMaterial()
        {
            var path = GeneratedDir + "/FallbackWhite.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
                return existing;
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = new Material(urpLit) { name = "FallbackWhite" };
            mat.SetColor("_BaseColor", new Color(0.78f, 0.78f, 0.80f, 1f));
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        static void SanitizeAndUpgradeMaterials(Renderer r)
        {
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null)
                {
                    mats[i] = EnsureFallbackWhiteMaterial();
                    changed = true;
                }
                else
                {
                    PackAnalyzer.UpgradeMaterialToUrpLit(mats[i]);
                }
            }
            if (changed)
                r.sharedMaterials = mats;
        }

        static Bounds ComputeAggregateBounds(GameObject root)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                return new Bounds(root.transform.position + Vector3.up, new Vector3(1f, 2f, 1f));
            var b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                b.Encapsulate(renderers[i].bounds);
            return b;
        }
    }
}
