using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SA;
using SA.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace ShowcaseHarness.Editor
{
    public static class PackAnalyzer
    {
        // Loading an FBX brings its meshes, materials and textures with it. A large pack has
        // over a thousand of them, so the scan releases everything it no longer references
        // every few files instead of holding the whole pack in memory at once.
        const int ReleaseEvery = 32;
        static int s_loadsSinceRelease;

        internal static void ReleaseLoadedAssets(bool force = false)
        {
            if (!force && ++s_loadsSinceRelease < ReleaseEvery)
                return;
            s_loadsSinceRelease = 0;
            GC.Collect();
            EditorUtility.UnloadUnusedAssetsImmediate(true);
        }

        public class CharacterGroup
        {
            public string Name;
            public string AssetPath;
            public GameObject Prefab;
            public List<AnimationClip> Clips = new List<AnimationClip>();
            public bool IsFallback;
            public string ClipsFrom;
        }

        public class PackAnalysis
        {
            public string PackId;
            public string Slug;
            public string Name;
            public List<CharacterGroup> Characters = new List<CharacterGroup>();
            public List<AnimationClip> AllClips = new List<AnimationClip>();
            public int UpgradedMaterialCount;
            public int RepairedMeshCount;
        }

        const string FallbackDir = "Assets/ShowcaseHarness/FallbackHumanoid";

        public static PackAnalysis AnalyzeActivePack(string packId, string slug, string packName)
        {
            var analysis = new PackAnalysis { PackId = packId, Slug = slug, Name = packName };
            const string rootDir = "Assets/ActivePack";

            var clipAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clipPathByClip = new Dictionary<AnimationClip, (string path, string guid, long id)>();
            foreach (var guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { rootDir }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (obj is AnimationClip clip && !clip.name.StartsWith("__preview__", StringComparison.Ordinal))
                    {
                        if (!clipPathByClip.ContainsKey(clip))
                        {
                            clipAssetPaths.Add(path);
                            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out string clipGuid, out long id) || string.IsNullOrEmpty(clipGuid) || id == 0)
                                throw new InvalidDataException($"Clip {clip.name} has no persistent asset identity.");
                            clipPathByClip.Add(clip, (path, clipGuid, id));
                        }
                    }
                }
                ReleaseLoadedAssets();
            }
            analysis.AllClips = clipPathByClip.OrderBy(c => c.Key.name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Value.guid, StringComparer.Ordinal).ThenBy(c => c.Value.id).Select(c => c.Key).ToList();
            var clipEntries = analysis.AllClips.Select(c =>
            {
                var p = clipPathByClip[c].path;
                var rel = p.StartsWith(rootDir + "/", StringComparison.OrdinalIgnoreCase) ? p.Substring(rootDir.Length + 1) : p;
                return (clip: c, path: p, relAlnum: StripAlnum(rel));
            }).ToList();

            // Transforms that generic clips move, by name. A model built from rigid pieces (no skinned
            // mesh) is a character when clips move the nodes its meshes sit on.
            var clipNodes = new Dictionary<AnimationClip, HashSet<string>>();
            foreach (var clip in analysis.AllClips)
                if (!clip.isHumanMotion)
                    clipNodes[clip] = new HashSet<string>(AnimationUtility.GetCurveBindings(clip)
                        .Where(b => b.type == typeof(Transform) && !string.IsNullOrEmpty(b.path))
                        .Select(b => b.path.Substring(b.path.LastIndexOf('/') + 1)), StringComparer.Ordinal);
            var animatedNodes = new HashSet<string>(clipNodes.Values.SelectMany(n => n), StringComparer.Ordinal);

            // Candidates keep plain data only. Holding the GameObjects would pin every model's
            // meshes and textures; the chosen characters are reloaded by path at the end.
            // A character is identified by the mesh assets it renders, so the same model saved as
            // several prefabs (one per render pipeline) or shipped as its source FBX is recorded once.
            var candidates = new List<(string path, string name, string meshKey, string meshShape, int meshCount, bool isPrefab, bool isHuman, bool isAnimModel, bool hasAnimator)>();
            var rigByPath = new Dictionary<string, RigShape>();
            void AddCandidate(string path, bool isPrefab)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) return;
                var anim = go.GetComponentInChildren<Animator>(true);
                var smrs = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var meshes = smrs.Select(s => (mesh: s.sharedMesh, name: s.name)).ToList();
                var skinBones = smrs.SelectMany(s => s.bones).Where(b => b != null).Select(b => b.name).ToList();
                if (smrs.Length == 0 && anim != null)
                {
                    foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var node = RiddenNode(filter.transform, go.transform, animatedNodes);
                        if (node == null || filter.sharedMesh == null || !filter.TryGetComponent<MeshRenderer>(out _)) continue;
                        meshes.Add((filter.sharedMesh, filter.name));
                        skinBones.Add(node.name);
                    }
                }
                if (meshes.Count > 0)
                {
                    bool isAnimModel = !isPrefab && clipAssetPaths.Contains(path) &&
                        (IsAnimationFolder(path, rootDir) || IsModelAtClipName(path));
                    // An animation file imported as Humanoid with Copy From Other gets no Animator; its importer still says Humanoid.
                    bool isHuman = anim != null && anim.avatar != null
                        ? anim.avatar.isHuman
                        : isAnimModel && AssetImporter.GetAtPath(path) is ModelImporter importer && importer.animationType == ModelImporterAnimationType.Human;
                    var meshKey = string.Join(",", meshes.Select(m => MeshKey(m.mesh, m.name, path)).OrderBy(x => x, StringComparer.Ordinal));
                    var meshShape = string.Join(",", smrs.Select(m => m.sharedMesh != null ? m.sharedMesh.vertexCount : 0).OrderBy(x => x));
                    candidates.Add((path, go.name, meshKey, meshShape, meshes.Count, isPrefab, isHuman, isAnimModel, anim != null));
                    rigByPath[path] = RigShape.Of(go, skinBones, isHuman);
                }
                ReleaseLoadedAssets();
            }
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { rootDir }))
                AddCandidate(AssetDatabase.GUIDToAssetPath(guid), true);
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { rootDir }))
                AddCandidate(AssetDatabase.GUIDToAssetPath(guid), false);
            ReleaseLoadedAssets(force: true);

            // An animation file that still carries its mesh is the same creature as the model whose rig it fits.
            // A pack that ships no such model (only animation files, one of them a T-pose) keeps one animation
            // file per body, preferring one with its own Animator: the others whose skinned meshes have the same
            // vertex counts are the same creature (the mesh can be renamed between exports), not more characters.
            var filteredCandidates = new List<(string path, string name, string meshKey, string meshShape, int meshCount, bool isPrefab, bool isHuman, bool isAnimModel, bool hasAnimator)>();
            foreach (var candidate in candidates.OrderBy(x => x.isAnimModel).ThenByDescending(x => x.hasAnimator).ThenBy(x => x.path, StringComparer.Ordinal))
            {
                if (candidate.isAnimModel && candidates.Any(d => !d.isAnimModel && rigByPath[candidate.path].FitsOn(rigByPath[d.path])))
                    continue;
                if (candidate.isAnimModel && filteredCandidates.Any(d => d.isAnimModel && d.isHuman == candidate.isHuman && d.meshShape == candidate.meshShape))
                    continue;
                filteredCandidates.Add(candidate);
            }

            if (filteredCandidates.Count > 0)
            {
                var seenSig = new HashSet<string>();
                var prefabsFirst = filteredCandidates.OrderByDescending(c => c.isPrefab).ThenBy(c => PipelineRank(c.path)).ThenByDescending(c => c.meshCount).ThenBy(c => c.path, StringComparer.Ordinal).ToList();
                var chosen = new List<(string path, string name, bool isHuman, string entityRootDir, HashSet<string> tokens, bool isAlt)>();
                foreach (var item in prefabsFirst)
                {
                    var entityRootDir = GetEntityRootDir(item.path, rootDir);
                    var sig = (item.isHuman ? "H:" : "G:") + item.meshKey;
                    if (seenSig.Add(sig))
                    {
                        var tokens = ExtractTokens(item.path, entityRootDir, rootDir);
                        bool isAlt = IsAltVariant(item.name) || IsAltVariant(Path.GetFileNameWithoutExtension(item.path));
                        chosen.Add((item.path, item.name, item.isHuman, entityRootDir, tokens, isAlt));
                    }
                }

                var commonRoot = ComputeCommonRoot(chosen.Select(c => c.entityRootDir).ToList());
                var groupsByIndex = new CharacterGroup[chosen.Count];
                for (int i = 0; i < chosen.Count; i++)
                {
                    groupsByIndex[i] = new CharacterGroup
                    {
                        Name = chosen[i].name,
                        AssetPath = chosen[i].path,
                        IsFallback = false,
                    };
                }

                // The character whose folder holds a clip: the deepest entity root above it, or -1.
                // Characters sharing that folder split its clips by the nodes each clip moves.
                // With a rig type given, only characters of that rig are considered.
                int OwnerOf((AnimationClip clip, string path, string relAlnum) entry, bool? humanRig = null)
                {
                    int owner = -1, ownerHits = 0;
                    clipNodes.TryGetValue(entry.clip, out var nodes);
                    for (int i = 0; i < chosen.Count; i++)
                    {
                        var erd = chosen[i].entityRootDir;
                        if ((humanRig != null && chosen[i].isHuman != humanRig) ||
                            erd.Length <= commonRoot.Length ||
                            !entry.path.StartsWith(erd + "/", StringComparison.OrdinalIgnoreCase))
                            continue;
                        int hits = nodes == null ? 0 : nodes.Count(rigByPath[chosen[i].path].Rest.ContainsKey);
                        int depth = owner < 0 ? -1 : chosen[owner].entityRootDir.Length;
                        if (erd.Length > depth || (erd.Length == depth && hits > ownerHits))
                        {
                            owner = i;
                            ownerHits = hits;
                        }
                    }
                    return owner;
                }

                void AssignRigClips(bool humanRig)
                {
                    var poolIndices = new List<int>();
                    for (int i = 0; i < chosen.Count; i++)
                    {
                        if (chosen[i].isHuman == humanRig)
                            poolIndices.Add(i);
                    }
                    if (poolIndices.Count == 0) return;

                    var rigClips = clipEntries.Where(e => e.clip.isHumanMotion == humanRig).ToList();
                    if (rigClips.Count == 0)
                    {
                        if (humanRig && chosen.Count == poolIndices.Count)
                            rigClips = clipEntries;
                        else
                            return;
                    }
                    // A generic clip filed deeper under a Humanoid character moves that character's transforms by path, so
                    // no generic character elsewhere can play it. Characters of both rig types can share a folder; each then
                    // keeps the clips of its rig. A Humanoid clip plays on any Humanoid, wherever it is filed (BoneCrusher's
                    // Humanoid takes sit beside a generic copy of the same file).
                    if (!humanRig)
                        rigClips = rigClips.Where(e =>
                        {
                            int any = OwnerOf(e), own = OwnerOf(e, humanRig);
                            return any < 0 || (own >= 0 && chosen[own].entityRootDir.Length == chosen[any].entityRootDir.Length);
                        }).ToList();
                    if (rigClips.Count == 0) return;

                    if (poolIndices.Count == 1)
                    {
                        groupsByIndex[poolIndices[0]].Clips.AddRange(rigClips.Select(e => e.clip));
                        return;
                    }

                    var unscopedClips = new List<(AnimationClip clip, string path, string relAlnum)>();
                    var matchedStrictIndices = new HashSet<int>();
                    foreach (var clipEntry in rigClips)
                    {
                        int bestIdx = OwnerOf(clipEntry, humanRig);
                        if (bestIdx >= 0)
                        {
                            groupsByIndex[bestIdx].Clips.Add(clipEntry.clip);
                            matchedStrictIndices.Add(bestIdx);
                        }
                        else
                        {
                            unscopedClips.Add(clipEntry);
                        }
                    }

                    if (unscopedClips.Count == 0) return;

                    var poolChars = poolIndices.Where(idx => !matchedStrictIndices.Contains(idx)).ToList();
                    if (poolChars.Count == 0)
                        poolChars = poolIndices;

                    if (poolChars.Count == 1)
                    {
                        groupsByIndex[poolChars[0]].Clips.AddRange(unscopedClips.Select(e => e.clip));
                        return;
                    }

                    int distinguishingCount = 0;
                    var bestForClip = new int[unscopedClips.Count];
                    for (int ci = 0; ci < unscopedClips.Count; ci++)
                    {
                        var relAlnum = unscopedClips[ci].relAlnum;
                        int bestIdx = -1;
                        int bestHitCount = -1;
                        int bestHitChars = -1;
                        int bestUnmatchedNeg = int.MinValue;
                        bool bestIsAlt = true;
                        int minHitCount = int.MaxValue;

                        foreach (int idx in poolChars)
                        {
                            var (hitCount, hitChars, unmatchedNeg) = ScoreTokenAffinity(relAlnum, chosen[idx].tokens);
                            bool isAlt = chosen[idx].isAlt;
                            if (hitCount < minHitCount) minHitCount = hitCount;
                            bool better = bestIdx < 0
                                || hitCount > bestHitCount
                                || (hitCount == bestHitCount && hitChars > bestHitChars)
                                || (hitCount == bestHitCount && hitChars == bestHitChars && unmatchedNeg > bestUnmatchedNeg)
                                || (hitCount == bestHitCount && hitChars == bestHitChars && unmatchedNeg == bestUnmatchedNeg && !isAlt && bestIsAlt);
                            if (better)
                            {
                                bestIdx = idx;
                                bestHitCount = hitCount;
                                bestHitChars = hitChars;
                                bestUnmatchedNeg = unmatchedNeg;
                                bestIsAlt = isAlt;
                            }
                        }
                        bestForClip[ci] = bestHitCount > 0 ? bestIdx : -1;
                        if (bestHitCount > minHitCount)
                            distinguishingCount++;
                    }

                    bool partitionedMode = distinguishingCount * 2 >= unscopedClips.Count || (!humanRig && distinguishingCount > 0);
                    if (partitionedMode)
                    {
                        int fallbackNonAlt = -1;
                        foreach (int idx in poolChars)
                        {
                            if (!chosen[idx].isAlt)
                            {
                                fallbackNonAlt = idx;
                                break;
                            }
                        }

                        var unmatchedClipIndices = new List<int>();
                        for (int ci = 0; ci < unscopedClips.Count; ci++)
                        {
                            int target = bestForClip[ci];
                            if (target >= 0)
                                groupsByIndex[target].Clips.Add(unscopedClips[ci].clip);
                            else
                                unmatchedClipIndices.Add(ci);
                        }

                        if (unmatchedClipIndices.Count > 0)
                        {
                            int activeNonAlt = -1;
                            if (humanRig)
                            {
                                foreach (int idx in poolChars)
                                {
                                    if (!chosen[idx].isAlt && groupsByIndex[idx].Clips.Count > 0)
                                    {
                                        activeNonAlt = idx;
                                        break;
                                    }
                                }
                            }
                            int fallbackTarget = activeNonAlt >= 0
                                ? activeNonAlt
                                : (fallbackNonAlt >= 0 ? fallbackNonAlt : poolChars[0]);
                            foreach (int ci in unmatchedClipIndices)
                                groupsByIndex[fallbackTarget].Clips.Add(unscopedClips[ci].clip);
                        }
                    }
                    else
                    {
                        var nonAltPool = poolChars.Where(idx => !chosen[idx].isAlt).ToList();
                        var targets = nonAltPool.Count > 0 ? nonAltPool : poolChars;
                        foreach (int idx in targets)
                            groupsByIndex[idx].Clips.AddRange(unscopedClips.Select(e => e.clip));
                    }
                }

                AssignRigClips(true);
                AssignRigClips(false);

                // A character left without clips (another model on the same rig took them) still gets
                // a short spread of the closest rig's clips, so its skinning, textures and props are recorded.
                var animated = groupsByIndex.Where(g => g.Clips.Count > 0).ToList();
                foreach (var group in groupsByIndex.Where(g => g.Clips.Count == 0))
                {
                    var shape = rigByPath[group.AssetPath];
                    var source = animated
                        .Where(g => shape.FitsOn(rigByPath[g.AssetPath]))
                        .OrderBy(g => shape.Distance(rigByPath[g.AssetPath]))
                        .FirstOrDefault();
                    if (source == null)
                        continue;
                    var sorted = source.Clips.OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase).ToList();
                    var take = Math.Min(SkinCheckClips, sorted.Count);
                    for (int i = 0; i < take; i++)
                        group.Clips.Add(sorted[take == 1 ? 0 : (int)Math.Round(i * (sorted.Count - 1) / (double)(take - 1))]);
                    group.ClipsFrom = source.Name;
                }

                foreach (var group in groupsByIndex.OrderBy(g => g.ClipsFrom != null))
                {
                    if (group.Clips.Count == 0)
                        continue;
                    group.Prefab = AssetDatabase.LoadAssetAtPath<GameObject>(group.AssetPath);
                    if (group.Prefab != null)
                        analysis.Characters.Add(group);
                }
            }

            if (analysis.Characters.Count == 0)
            {
                var fallback = EnsureFallbackHumanoid();
                var group = new CharacterGroup
                {
                    Name = "FallbackHumanoid",
                    AssetPath = AssetDatabase.GetAssetPath(fallback),
                    Prefab = fallback,
                    IsFallback = true,
                    Clips = new List<AnimationClip>(analysis.AllClips),
                };
                analysis.Characters.Add(group);
            }

            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { rootDir }))
            {
                var matPath = AssetDatabase.GUIDToAssetPath(guid);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                if (mat != null && UpgradeMaterialToUrpLit(mat))
                {
                    analysis.UpgradedMaterialCount++;
                    AssetDatabase.SaveAssetIfDirty(mat);
                }
                ReleaseLoadedAssets();
            }

            AssetDatabase.SaveAssets();
            return analysis;
        }

        public static bool UpgradeMaterialToUrpLit(Material mat)
        {
            if (mat == null || mat.shader == null) return false;
            var sName = mat.shader.name;
            if (sName == "Universal Render Pipeline/Lit" || sName == "Universal Render Pipeline/Simple Lit" || sName == "SA/Skinned Lit")
                return false;
            // URP Shader Graphs keep their own look on both sides: SA skins a copy of the graph itself.
            if (ShaderGraphSkinning.SkinnedShader(mat.shader) != null)
                return false;

            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null) return false;

            var mainName = FindTexture(mat, AlbedoNames, new[] { "albedo", "diffuse", "basecolor", "base_color", "maintex", "color" });
            Texture mainTex = mainName != null ? mat.GetTexture(mainName) : null;
            Vector2 scale = mainName != null ? mat.GetTextureScale(mainName) : Vector2.one;
            Vector2 offset = mainName != null ? mat.GetTextureOffset(mainName) : Vector2.zero;
            var colorName = new[] { "_BaseColor", "_Color", "_AlbedoColor", "_MainColor", "_Tint" }.FirstOrDefault(mat.HasProperty);
            Color color = colorName != null ? mat.GetColor(colorName) : Color.white;
            var bumpName = FindTexture(mat, new[] { "_BumpMap", "_NormalMap", "_Normal", "_Normals", "_NormalTex" }, new[] { "normal", "bump" });
            Texture bump = bumpName != null ? mat.GetTexture(bumpName) : null;
            float bumpScale = mat.HasProperty("_BumpScale") ? mat.GetFloat("_BumpScale") : 1f;
            var metName = FindTexture(mat, new[] { "_MetallicGlossMap", "_MetallicMap", "_MetallicSmoothness", "_MetallicTex" }, new[] { "metal" });
            Texture metMap = metName != null ? mat.GetTexture(metName) : null;
            float metallic = mat.HasProperty("_Metallic") ? mat.GetFloat("_Metallic") : 0f;
            float smoothness = mat.HasProperty("_Smoothness") ? mat.GetFloat("_Smoothness") : mat.HasProperty("_Glossiness") ? mat.GetFloat("_Glossiness") : 0.5f;
            var occName = FindTexture(mat, new[] { "_OcclusionMap", "_Occlusion", "_AmbientOcclusion", "_AOMap", "_AO" }, new[] { "occlusion" });
            Texture occ = occName != null ? mat.GetTexture(occName) : null;
            float occStr = mat.HasProperty("_OcclusionStrength") ? mat.GetFloat("_OcclusionStrength") : 1f;
            var emName = FindTexture(mat, new[] { "_EmissionMap", "_Emission", "_EmissiveMap", "_EmissiveColorMap", "_EmissionTex" }, new[] { "emiss" });
            Texture emMap = emName != null ? mat.GetTexture(emName) : null;
            Color emCol = mat.HasProperty("_EmissionColor") ? mat.GetColor("_EmissionColor") : Color.black;
            bool supportsEmissionKeyword = mat.shader != null && mat.shader.keywordSpace.FindKeyword("_EMISSION").isValid;
            bool emOn = supportsEmissionKeyword
                ? mat.IsKeywordEnabled("_EMISSION")
                : (mat.IsKeywordEnabled("_EMISSION") || emMap != null || emCol.maxColorComponent > 0f);
            int mode = mat.HasProperty("_Mode") ? Mathf.RoundToInt(mat.GetFloat("_Mode")) : 0;
            float cutoff = mat.HasProperty("_Cutoff") ? mat.GetFloat("_Cutoff") : 0.5f;

            mat.shader = urpLit;
            if (mainTex != null)
            {
                mat.SetTexture("_BaseMap", mainTex);
                mat.SetTextureScale("_BaseMap", scale);
                mat.SetTextureOffset("_BaseMap", offset);
            }
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            if (metMap != null)
            {
                mat.SetTexture("_MetallicGlossMap", metMap);
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
            if (bump != null)
            {
                mat.SetTexture("_BumpMap", bump);
                mat.SetFloat("_BumpScale", bumpScale);
                mat.EnableKeyword("_NORMALMAP");
            }
            if (occ != null)
            {
                mat.SetTexture("_OcclusionMap", occ);
                mat.SetFloat("_OcclusionStrength", occStr);
                mat.EnableKeyword("_OCCLUSIONMAP");
            }
            if (emOn)
            {
                mat.SetTexture("_EmissionMap", emMap);
                mat.SetColor("_EmissionColor", emCol);
                mat.globalIlluminationFlags |= MaterialGlobalIlluminationFlags.RealtimeDirectEmission;
                mat.EnableKeyword("_EMISSION");
            }
            else
            {
                mat.globalIlluminationFlags &= ~MaterialGlobalIlluminationFlags.RealtimeDirectEmission;
                mat.DisableKeyword("_EMISSION");
            }
            if (mode == 1)
            {
                mat.SetFloat("_AlphaClip", 1f);
                mat.SetFloat("_Cutoff", cutoff);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            }
            else if (mode == 2 || mode == 3)
            {
                mat.SetFloat("_Surface", 1f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.SetFloat("_ZWrite", 0f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            EditorUtility.SetDirty(mat);
            return true;
        }

        static readonly string[] AlbedoNames = { "_BaseMap", "_MainTex", "_BaseColorMap", "_Albedo", "_AlbedoMap", "_Diffuse", "_DiffuseMap", "_MainTexture", "_BaseColor_Map", "_Color_Map" };
        static readonly string[] NotAlbedo = { "normal", "bump", "mask", "emiss", "metal", "rough", "occlusion", "detail", "height", "spec", "gloss", "smooth", "matcap", "cube", "noise", "dissolve" };

        // Packs built with Amplify or custom graphs name their maps freely (_Albedo, _MetallicMap). Known
        // names come first; otherwise the first assigned texture whose name carries the map's keyword.
        static string FindTexture(Material mat, string[] names, string[] keywords)
        {
            foreach (var name in names)
                if (mat.HasProperty(name) && mat.GetTexture(name) != null)
                    return name;
            bool albedo = names == AlbedoNames;
            foreach (var name in mat.GetTexturePropertyNames())
            {
                var lower = name.ToLowerInvariant();
                if (mat.GetTexture(name) == null || !keywords.Any(lower.Contains))
                    continue;
                if (albedo ? NotAlbedo.Any(lower.Contains) : lower.Contains("detail"))
                    continue;
                return name;
            }
            return null;
        }

        public static GameObject EnsureFallbackHumanoid()
        {
            var prefabPath = FallbackDir + "/FallbackHumanoid.prefab";
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (existing != null)
                return existing;

            Directory.CreateDirectory(FallbackDir);
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var bodyMat = new Material(urpLit) { name = "FallbackBody" };
            bodyMat.SetColor("_BaseColor", new Color(0.28f, 0.45f, 0.68f, 1f));
            bodyMat.SetFloat("_Smoothness", 0.35f);
            AssetDatabase.CreateAsset(bodyMat, FallbackDir + "/FallbackBody.mat");

            var accentMat = new Material(urpLit) { name = "FallbackAccent" };
            accentMat.SetColor("_BaseColor", new Color(0.88f, 0.56f, 0.22f, 1f));
            accentMat.SetFloat("_Smoothness", 0.5f);
            AssetDatabase.CreateAsset(accentMat, FallbackDir + "/FallbackAccent.mat");

            var root = new GameObject("FallbackHumanoid");
            var bones = new List<Transform>();
            var humanMap = new List<(string bone, string human, Vector3 localPos, Vector3 size)>();

            void AddBone(Transform parent, string bName, string hName, Vector3 localPos, Vector3 boxSize)
            {
                var go = new GameObject(bName);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                bones.Add(go.transform);
                if (!string.IsNullOrEmpty(hName))
                    humanMap.Add((bName, hName, localPos, boxSize));
            }

            AddBone(root.transform, "Hips", "Hips", new Vector3(0f, 0.95f, 0f), new Vector3(0.26f, 0.14f, 0.16f));
            var hips = bones[0];
            AddBone(hips, "Spine", "Spine", new Vector3(0f, 0.12f, 0f), new Vector3(0.24f, 0.20f, 0.15f));
            var spine = bones.Last();
            AddBone(spine, "Chest", "Chest", new Vector3(0f, 0.22f, 0f), new Vector3(0.28f, 0.22f, 0.17f));
            var chest = bones.Last();
            AddBone(chest, "Neck", "Neck", new Vector3(0f, 0.22f, 0f), new Vector3(0.10f, 0.08f, 0.10f));
            var neck = bones.Last();
            AddBone(neck, "Head", "Head", new Vector3(0f, 0.10f, 0f), new Vector3(0.18f, 0.20f, 0.20f));

            AddBone(chest, "LeftShoulder", "LeftShoulder", new Vector3(-0.14f, 0.16f, 0f), new Vector3(0.10f, 0.09f, 0.09f));
            var lSh = bones.Last();
            AddBone(lSh, "LeftUpperArm", "LeftUpperArm", new Vector3(-0.12f, 0f, 0f), new Vector3(0.24f, 0.09f, 0.09f));
            var lUa = bones.Last();
            AddBone(lUa, "LeftLowerArm", "LeftLowerArm", new Vector3(-0.26f, 0f, 0f), new Vector3(0.24f, 0.08f, 0.08f));
            var lLa = bones.Last();
            AddBone(lLa, "LeftHand", "LeftHand", new Vector3(-0.24f, 0f, 0f), new Vector3(0.12f, 0.07f, 0.09f));

            AddBone(chest, "RightShoulder", "RightShoulder", new Vector3(0.14f, 0.16f, 0f), new Vector3(0.10f, 0.09f, 0.09f));
            var rSh = bones.Last();
            AddBone(rSh, "RightUpperArm", "RightUpperArm", new Vector3(0.12f, 0f, 0f), new Vector3(0.24f, 0.09f, 0.09f));
            var rUa = bones.Last();
            AddBone(rUa, "RightLowerArm", "RightLowerArm", new Vector3(0.26f, 0f, 0f), new Vector3(0.24f, 0.08f, 0.08f));
            var rLa = bones.Last();
            AddBone(rLa, "RightHand", "RightHand", new Vector3(0.24f, 0f, 0f), new Vector3(0.12f, 0.07f, 0.09f));

            AddBone(hips, "LeftUpperLeg", "LeftUpperLeg", new Vector3(-0.10f, -0.04f, 0f), new Vector3(0.11f, 0.40f, 0.11f));
            var lUl = bones.Last();
            AddBone(lUl, "LeftLowerLeg", "LeftLowerLeg", new Vector3(0f, -0.42f, 0f), new Vector3(0.09f, 0.40f, 0.09f));
            var lLl = bones.Last();
            AddBone(lLl, "LeftFoot", "LeftFoot", new Vector3(0f, -0.42f, 0f), new Vector3(0.10f, 0.07f, 0.22f));

            AddBone(hips, "RightUpperLeg", "RightUpperLeg", new Vector3(0.10f, -0.04f, 0f), new Vector3(0.11f, 0.40f, 0.11f));
            var rUl = bones.Last();
            AddBone(rUl, "RightLowerLeg", "RightLowerLeg", new Vector3(0f, -0.42f, 0f), new Vector3(0.09f, 0.40f, 0.09f));
            var rLl = bones.Last();
            AddBone(rLl, "RightFoot", "RightFoot", new Vector3(0f, -0.42f, 0f), new Vector3(0.10f, 0.07f, 0.22f));

            var mesh = BuildSegmentedHumanoidMesh(bones, humanMap);
            AssetDatabase.CreateAsset(mesh, FallbackDir + "/FallbackHumanoidMesh.asset");

            var meshGo = new GameObject("Body");
            meshGo.transform.SetParent(root.transform, false);
            var smr = meshGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.sharedMaterial = bodyMat;
            smr.bones = bones.ToArray();
            smr.rootBone = hips;

            var skeletonBones = new List<SkeletonBone>
            {
                new SkeletonBone { name = root.name, position = Vector3.zero, rotation = Quaternion.identity, scale = Vector3.one }
            };
            foreach (var b in bones)
                skeletonBones.Add(new SkeletonBone { name = b.name, position = b.localPosition, rotation = b.localRotation, scale = b.localScale });

            var desc = new HumanDescription
            {
                human = humanMap.Select(h => new HumanBone { boneName = h.bone, humanName = h.human, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
                skeleton = skeletonBones.ToArray(),
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                armStretch = 0.05f,
                legStretch = 0.05f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
            avatar.name = "FallbackHumanoidAvatar";
            AssetDatabase.CreateAsset(avatar, FallbackDir + "/FallbackHumanoidAvatar.asset");

            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;

            var prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            return prefab;
        }

        static Mesh BuildSegmentedHumanoidMesh(List<Transform> bones, List<(string bone, string human, Vector3 localPos, Vector3 size)> parts)
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            var weights = new List<BoneWeight>();
            var bindposes = new Matrix4x4[bones.Count];
            for (int b = 0; b < bones.Count; b++)
                bindposes[b] = bones[b].worldToLocalMatrix;

            for (int b = 0; b < bones.Count; b++)
            {
                var size = parts[b].size;
                Vector3 center = bones[b].position;
                if (parts[b].human.Contains("UpperArm") || parts[b].human.Contains("LowerArm"))
                    center += new Vector3(parts[b].human.StartsWith("Left") ? -size.x * 0.45f : size.x * 0.45f, 0f, 0f);
                else if (parts[b].human.Contains("Leg"))
                    center += new Vector3(0f, -size.y * 0.45f, 0f);
                else if (parts[b].human.Contains("Foot"))
                    center += new Vector3(0f, 0f, size.z * 0.25f);
                else if (parts[b].human == "Head")
                    center += new Vector3(0f, size.y * 0.45f, 0f);

                AppendBox(center, size, b, verts, norms, uvs, tris, weights);
            }

            var mesh = new Mesh { name = "FallbackHumanoidMesh" };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = bindposes;
            mesh.RecalculateBounds();
            return mesh;
        }

        static void AppendBox(Vector3 center, Vector3 size, int boneIndex, List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris, List<BoneWeight> weights)
        {
            Vector3 h = size * 0.5f;
            Vector3[] n = { Vector3.forward, Vector3.back, Vector3.up, Vector3.down, Vector3.right, Vector3.left };
            Vector3[,] corners =
            {
                { new Vector3(-h.x,-h.y,h.z), new Vector3(h.x,-h.y,h.z), new Vector3(h.x,h.y,h.z), new Vector3(-h.x,h.y,h.z) },
                { new Vector3(h.x,-h.y,-h.z), new Vector3(-h.x,-h.y,-h.z), new Vector3(-h.x,h.y,-h.z), new Vector3(h.x,h.y,-h.z) },
                { new Vector3(-h.x,h.y,h.z), new Vector3(h.x,h.y,h.z), new Vector3(h.x,h.y,-h.z), new Vector3(-h.x,h.y,-h.z) },
                { new Vector3(-h.x,-h.y,-h.z), new Vector3(h.x,-h.y,-h.z), new Vector3(h.x,-h.y,h.z), new Vector3(-h.x,-h.y,h.z) },
                { new Vector3(h.x,-h.y,h.z), new Vector3(h.x,-h.y,-h.z), new Vector3(h.x,h.y,-h.z), new Vector3(h.x,h.y,h.z) },
                { new Vector3(-h.x,-h.y,-h.z), new Vector3(-h.x,-h.y,h.z), new Vector3(-h.x,h.y,h.z), new Vector3(-h.x,h.y,-h.z) },
            };
            var bw = new BoneWeight { boneIndex0 = boneIndex, weight0 = 1f };
            for (int f = 0; f < 6; f++)
            {
                int v0 = verts.Count;
                for (int c = 0; c < 4; c++)
                {
                    verts.Add(center + corners[f, c]);
                    norms.Add(n[f]);
                    weights.Add(bw);
                }
                uvs.Add(new Vector2(0, 0));
                uvs.Add(new Vector2(1, 0));
                uvs.Add(new Vector2(1, 1));
                uvs.Add(new Vector2(0, 1));
                tris.Add(v0); tris.Add(v0 + 1); tris.Add(v0 + 2);
                tris.Add(v0); tris.Add(v0 + 2); tris.Add(v0 + 3);
            }
        }

        const int SkinCheckClips = 6;

        // The bones a model skins with and the rest position of every transform, kept as plain data.
        private sealed class RigShape
        {
            public bool IsHuman;
            public HashSet<string> SkinBones;
            public Dictionary<string, Vector3> Rest;

            public static RigShape Of(GameObject go, IEnumerable<string> skinBones, bool isHuman)
            {
                var rest = new Dictionary<string, Vector3>();
                foreach (var t in go.GetComponentsInChildren<Transform>(true))
                    if (!rest.ContainsKey(t.name))
                        rest[t.name] = t.localPosition;
                return new RigShape { IsHuman = isHuman, SkinBones = new HashSet<string>(skinBones), Rest = rest };
            }

            // Humanoid clips retarget to any humanoid; generic clips bind by name, so every bone this
            // model skins with must exist on the rig the clips were authored for.
            public bool FitsOn(RigShape other) =>
                IsHuman == other.IsHuman && (IsHuman || (SkinBones.Count > 0 && SkinBones.All(other.Rest.ContainsKey)));

            public float Distance(RigShape other) =>
                SkinBones.Where(other.Rest.ContainsKey).Sum(b => Vector3.Distance(Rest[b], other.Rest[b]));
        }

        private static string MeshKey(Mesh mesh, string rendererName, string ownerPath)
        {
            if (mesh != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long localId))
                return guid + ":" + localId;
            return (mesh != null ? mesh.name : rendererName) + "@" + ownerPath;
        }

        // The nearest node at or above a rigid mesh, below the model root, that a clip moves.
        private static Transform RiddenNode(Transform mesh, Transform root, HashSet<string> animatedNodes)
        {
            for (var t = mesh; t != null && t != root; t = t.parent)
                if (animatedNodes.Contains(t.name))
                    return t;
            return null;
        }

        private static readonly HashSet<string> UrpFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "urp", "universal", "universalrp", "lwrp" };
        private static readonly HashSet<string> OtherPipelineFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "hdrp", "highdefinition", "built-in", "builtin", "built_in", "birp", "standard" };

        // This project renders with URP, so a pack's URP prefab carries the pack's intended materials.
        private static int PipelineRank(string assetPath)
        {
            var segments = Path.GetDirectoryName(assetPath)?.Replace('\\', '/').Split('/') ?? Array.Empty<string>();
            if (segments.Any(UrpFolders.Contains)) return 0;
            if (segments.Any(OtherPipelineFolders.Contains)) return 2;
            return 1;
        }

        private static readonly HashSet<string> CategoryFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "prefab", "prefabs", "mesh", "meshes", "model", "models", "fbx",
            "character", "characters", "rig", "rigs", "skin", "skins",
            "source", "scene", "scenes", "assets"
        };

        private static readonly HashSet<string> AnimationFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "animations", "animation", "anim", "anims", "clips"
        };

        private static readonly HashSet<string> TokenStopwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "assets", "activepack", "fbx", "prefab", "animation", "animations", "anim",
            "meshes", "mesh", "model", "models", "skin", "rpg", "unity", "sk", "sm",
            "chr", "char", "character", "humanoid", "generic", "root", "motion", "in",
            "place", "demo", "all", "set", "pack", "man", "withcam", "body", "only",
            "bodyonly", "weapon", "wpn", "hit", "default", "base", "tpose", "pose",
            "lod", "lod0", "lod1", "lod2", "v1", "v2"
        };

        // Unity's naming convention: "Model@Clip.fbx" holds a clip for Model.
        private static bool IsModelAtClipName(string assetPath) =>
            Path.GetFileNameWithoutExtension(assetPath).IndexOf('@') > 0;

        private static bool IsAnimationFolder(string assetPath, string rootDir)
        {
            string normRoot = rootDir.Replace('\\', '/').TrimEnd('/');
            string normPath = assetPath.Replace('\\', '/');
            string rel = normPath.StartsWith(normRoot + "/", StringComparison.OrdinalIgnoreCase)
                ? normPath.Substring(normRoot.Length + 1)
                : normPath;
            string dir = (Path.GetDirectoryName(rel) ?? string.Empty).Replace('\\', '/');
            foreach (var seg in dir.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (AnimationFolders.Contains(seg))
                    return true;
            }
            return false;
        }

        private static string GetEntityRootDir(string assetPath, string rootDir)
        {
            string normRoot = rootDir.Replace('\\', '/').TrimEnd('/');
            string dir = (Path.GetDirectoryName(assetPath) ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            string prev = dir;
            while (dir.Length > normRoot.Length && dir.StartsWith(normRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                string leaf = Path.GetFileName(dir);
                if (!CategoryFolders.Contains(leaf))
                    return dir;
                prev = dir;
                dir = (Path.GetDirectoryName(dir) ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            }
            return prev;
        }

        private static string ComputeCommonRoot(List<string> dirs)
        {
            if (dirs == null || dirs.Count == 0) return string.Empty;
            var split = dirs.Select(d => d.Replace('\\', '/').TrimEnd('/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)).ToList();
            int minLen = split.Min(s => s.Length);
            int common = 0;
            for (int i = 0; i < minLen; i++)
            {
                string seg = split[0][i];
                bool allMatch = true;
                for (int j = 1; j < split.Count; j++)
                {
                    if (!string.Equals(split[j][i], seg, StringComparison.OrdinalIgnoreCase))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (!allMatch) break;
                common++;
            }
            return common == 0 ? string.Empty : string.Join("/", split[0].Take(common));
        }

        private static string StripAlnum(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        private static void AddTokensFromName(string name, HashSet<string> target)
        {
            if (string.IsNullOrEmpty(name)) return;
            var sb = new System.Text.StringBuilder();
            void Flush()
            {
                if (sb.Length >= 2)
                {
                    var tok = sb.ToString().ToLowerInvariant();
                    if (!TokenStopwords.Contains(tok))
                        target.Add(tok);
                }
                sb.Clear();
            }
            foreach (char ch in name)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(ch);
                else
                    Flush();
            }
            Flush();
        }

        private static HashSet<string> ExtractTokens(string assetPath, string entityRootDir, string rootDir)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddTokensFromName(Path.GetFileNameWithoutExtension(assetPath), tokens);
            if (tokens.Count == 0)
            {
                string normRoot = rootDir.Replace('\\', '/').TrimEnd('/');
                if (entityRootDir.Length > normRoot.Length)
                    AddTokensFromName(Path.GetFileName(entityRootDir), tokens);
            }
            return tokens;
        }

        private static bool IsAltVariant(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string low = name.ToLowerInvariant();
            string alnum = StripAlnum(low);
            return alnum.Contains("bodyonly")
                || low.Contains("_root")
                || low.Contains("lod1")
                || low.Contains("lod2")
                || low.Contains("lod3");
        }

        private static (int hitCount, int hitChars, int unmatchedNeg) ScoreTokenAffinity(string clipRelAlnum, HashSet<string> charTokens)
        {
            if (charTokens == null || charTokens.Count == 0)
                return (0, 0, 0);
            int hitCount = 0;
            int hitChars = 0;
            foreach (var tok in charTokens)
            {
                if (clipRelAlnum.Contains(tok))
                {
                    hitCount++;
                    hitChars += tok.Length;
                }
            }
            return (hitCount, hitChars, hitCount > 0 ? -(charTokens.Count - hitCount) : 0);
        }
    }
}
