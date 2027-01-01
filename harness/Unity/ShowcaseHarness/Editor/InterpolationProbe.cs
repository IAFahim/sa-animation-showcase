using System;
using System.Globalization;
using System.Linq;
using System.Text;
using SA.Editor;
using UnityEditor;
using UnityEngine;

namespace ShowcaseHarness.Editor
{
    // Measures how far SA's playback drifts from Unity between baked samples.
    // SA bakes one pose per sample (clip.length * f / (frames - 1)) and blends neighbours with a
    // reconstruction mode; Unity evaluates the clip's curves at any time. The probe rebuilds SA's
    // playback from the same samples and compares it with Unity at ProbeHz, so the result holds for
    // any frame rate a game runs at.
    //   linear   - lerp / nlerp (SA 0.3.x)
    //   catmull  - Catmull-Rom from neighbouring samples (no extra data)
    //   hermite  - cubic Hermite with one baked tangent per sample (central difference of Unity's curve)
    //   hermite2 - cubic Hermite with separate in / out tangents per sample (one-sided differences)
    public static class InterpolationProbe
    {
        const int ProbeHz = 240;
        const float Epsilon = 2.5e-4f;

        public static string Measure(string packId, string slug, string packName, int charIndex, string sampleRates, string mode)
        {
            var analysis = PackAnalyzer.AnalyzeActivePack(packId, slug, packName);
            var group = analysis.Characters[charIndex];
            var go = (GameObject)PrefabUtility.InstantiatePrefab(group.Prefab);
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            try
            {
                var animator = go.GetComponentInChildren<Animator>(true);
                var target = animator != null ? animator.gameObject : go;
                var bones = go.GetComponentsInChildren<Transform>(true);
                var parent = bones.Select(b => Array.IndexOf(bones, b.parent)).ToArray();
                var rest = bones.Select(b => new Local(b.localPosition, b.localRotation, b.localScale)).ToArray();
                var frameCount = typeof(CharacterSetup).Assembly.GetType("SA.Editor.RigBuilder").GetMethod("FrameCount");
                var sb = new StringBuilder();
                foreach (var token in sampleRates.Split(','))
                {
                    var rate = float.Parse(token, CultureInfo.InvariantCulture);
                    float worstRot = 0f, worstPos = 0f, sumRot = 0f;
                    string worstRotClip = "", worstPosClip = "";
                    var clips = 0;
                    foreach (var clip in group.Clips)
                    {
                        var frames = (int)frameCount.Invoke(null, new object[] { clip, rate });
                        var (rot, pos) = MeasureClip(clip, frames, target, bones, parent, rest, mode);
                        if (rot > worstRot) { worstRot = rot; worstRotClip = clip.name; }
                        if (pos > worstPos) { worstPos = pos; worstPosClip = clip.name; }
                        sumRot += rot;
                        clips++;
                    }
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "rate={0} {1} max_rot={2:F3}deg ({3}) max_pos={4:F3}cm ({5}) mean_clip_max_rot={6:F3}deg; ",
                        rate == 0f ? "native" : rate.ToString(CultureInfo.InvariantCulture), mode,
                        worstRot, worstRotClip, worstPos, worstPosClip, clips > 0 ? sumRot / clips : 0f);
                }
                return sb.ToString();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static Unity.Entities.BlobAssetReference<SA.Clip> BakeForLibraryProbe(Type builder, object[] arguments, out string rejection)
        {
            var methods = builder.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var method = methods.SingleOrDefault(m => m.Name == "BuildClipWithBudget" && m.GetParameters().Length > arguments.Length &&
                m.GetParameters()[arguments.Length].IsOut);
            var hasBudget = method != null;
            method ??= methods.Single(m => m.Name == "BuildClip" && m.GetParameters().Length >= arguments.Length);
            var inputs = method.GetParameters().Select((p, i) => i < arguments.Length ? arguments[i] :
                hasBudget && i == arguments.Length ? null : p.DefaultValue).ToArray();
            var blob = (Unity.Entities.BlobAssetReference<SA.Clip>)method.Invoke(null, inputs);
            rejection = null;
            if (!blob.IsCreated && hasBudget)
            {
                var budget = inputs[arguments.Length];
                var budgetType = budget?.GetType();
                if (budgetType?.GetProperty("Fits")?.GetValue(budget) is bool fits && !fits)
                    rejection = budgetType.GetMethod("Rejection", new[] { typeof(AnimationClip) })?.Invoke(budget, new[] { arguments[2] }) as string;
            }
            return blob;
        }

        // Measures the shipped library path (RigBuilder bake + Sampling.At) against Unity's SampleAnimation
        // at ProbeHz, in model space under the skeleton's top bones, and lists the worst moments per clip.
        public static string MeasureLibrary(string packId, string slug, string packName, int charIndex, string clipFilter)
        {
            var analysis = PackAnalyzer.AnalyzeActivePack(packId, slug, packName);
            var group = analysis.Characters[charIndex];
            var go = (GameObject)PrefabUtility.InstantiatePrefab(group.Prefab);
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var builder = typeof(CharacterSetup).Assembly.GetType("SA.Editor.RigBuilder");
            object Call(string name, params object[] args)
            {
                var m = builder.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).First(x => x.Name == name && x.GetParameters().Length >= args.Length);
                var all = m.GetParameters().Select((pi, i) => i < args.Length ? args[i] : pi.DefaultValue).ToArray();
                return m.Invoke(null, all);
            }
            var sb = new StringBuilder();
            try
            {
                var animator = go.GetComponentInChildren<Animator>(true);
                var root = animator != null ? animator.transform : go.transform;
                var all = go.GetComponentsInChildren<Transform>(true);
                var rest = all.Select(t => new Local(t.localPosition, t.localRotation, t.localScale)).ToArray();
                var errors = new System.Collections.Generic.List<string>();
                var skeleton = (System.Collections.Generic.List<Transform>)Call("Skeleton", root, group.Clips.ToArray(), new SA.SkinAuthoring[0], errors);
                var selected = group.Clips.Where(clip => string.IsNullOrEmpty(clipFilter) || clip.name.Contains(clipFilter));
                if (errors.Count != 0)
                {
                    var reason = string.Join("; ", errors);
                    foreach (var clip in selected)
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=invalid-rig rig={1}: {2}\n", clip.name, group.Name, reason);
                    return sb.ToString();
                }
                var count = skeleton.Count;
                var parents = skeleton.Select(t => skeleton.IndexOf(t.parent)).ToArray();
                var order = ParentOrder(parents);
                var rigId = (Unity.Entities.Hash128)Call("RigId", root, skeleton);
                // Bake skeleton signature, not an avatar or importer identity.
                var bakeRigId = rigId.IsValid ? rigId.ToString() : "unavailable";
                // The bake folds motion of the animated root object into the top bones, so Unity is read in
                // the root's rest frame: world transforms relative to where the root stood before sampling.
                var rootRestInv = root.worldToLocalMatrix;
                var rootRestRotInv = Quaternion.Inverse(root.rotation);
                foreach (var clip in selected)
                {
                    for (var i = 0; i < all.Length; i++)
                    {
                        all[i].localPosition = rest[i].Position; all[i].localRotation = rest[i].Rotation; all[i].localScale = rest[i].Scale;
                    }
                    var key = (Unity.Entities.Hash128)Call("ClipKey", root, clip, 0f, rigId);
                    var blob = BakeForLibraryProbe(builder, new object[] { root, skeleton, clip, 0f, rigId, key }, out var rejection);
                    if (!blob.IsCreated)
                    {
                        if (string.IsNullOrEmpty(rejection))
                            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=not-created (no budget diagnostic)\n", clip.name);
                        else
                            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=budget-rejected: {1}\n", clip.name, rejection);
                        continue;
                    }
                    try
                    {
                        ref var baked = ref blob.Value;
                        if (count == 0 || baked.FrameCount < 2 || baked.Samples.Length != (long)count * baked.FrameCount)
                        {
                            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=invalid-bake bones={1} frames={2} samples={3}\n",
                                clip.name, count, baked.FrameCount, baked.Samples.Length);
                            continue;
                        }
                        var duration = clip.length;
                        if (!LibraryProbeCoverage.SameDuration(duration, baked.Duration))
                        {
                            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=invalid-duration bakedDuration={1:R} sourceDuration={2:R}\n", clip.name, baked.Duration, duration);
                            continue;
                        }
                        var unity = new SA.BonePose[count];
                        var sa = new SA.BonePose[count];
                        var lin = new SA.BonePose[count];
                        var worst = new System.Collections.Generic.List<(float rot, float pos, float t, string rotBone, string posBone, int rotIndex, int posIndex, float linRot, float linPos)>();
                        var lastFrame = 0f;
                        var steps = Mathf.CeilToInt(duration * ProbeHz);
                        var invalidSample = false;
                        for (var s = 0; s <= steps; s++)
                        {
                            var t = LibraryProbeCoverage.Time(s, steps, ProbeHz, duration);
                            // Humanoid sampling depends on the pose left by the previous sample, so each
                            // sample starts from rest like the bake's captures do.
                            for (var i = 0; i < all.Length; i++)
                            {
                                all[i].localPosition = rest[i].Position; all[i].localRotation = rest[i].Rotation; all[i].localScale = rest[i].Scale;
                            }
                            clip.SampleAnimation(root.gameObject, t);
                            var frame = baked.Duration > 0f ? Mathf.Clamp01(t / baked.Duration) * (baked.FrameCount - 1) : 0f;
                            lastFrame = frame;
                            var first = Mathf.Min((int)frame, baked.FrameCount - 1);
                            var next = Mathf.Min(first + 1, baked.FrameCount - 1);
                            for (var b = 0; b < count; b++)
                            {
                                unity[b] = new SA.BonePose { Position = rootRestInv.MultiplyPoint3x4(skeleton[b].position), Rotation = rootRestRotInv * skeleton[b].rotation, Scale = 1f };
                                sa[b] = SA.Sampling.At(ref baked, count, b, frame);
                                lin[b] = SA.PoseAlgebra.Lerp(baked.Samples[first * count + b], baked.Samples[next * count + b], frame - first);
                            }
                            var mu = unity;
                            var ms = ModelSpace(sa, parents, order);
                            var ml = ModelSpace(lin, parents, order);
                            float rot = 0f, pos = 0f, linRot = 0f, linPos = 0f;
                            string rotBone = "", posBone = "";
                            int rotIndex = -1, posIndex = -1;
                            for (var b = 0; b < count; b++)
                            {
                                var r = Angle(mu[b].Rotation, ms[b].Rotation);
                                var p = Unity.Mathematics.math.distance(mu[b].Position, ms[b].Position) * 100f;
                                var lr = Angle(mu[b].Rotation, ml[b].Rotation);
                                var lp = Unity.Mathematics.math.distance(mu[b].Position, ml[b].Position) * 100f;
                                if (!LibraryProbeCoverage.FiniteErrors(r, p, lr, lp))
                                {
                                    sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=invalid-comparison sample={1} t={2:R} bone={3} saRot={4:R} saPos={5:R} linRot={6:R} linPos={7:R}\n", clip.name, s, t, b, r, p, lr, lp);
                                    invalidSample = true;
                                    break;
                                }
                                if (r > rot) { rot = r; rotBone = skeleton[b].name; rotIndex = b; }
                                var nextPos = Mathf.Max(pos, p);
                                if (!nextPos.Equals(pos))
                                {
                                    posIndex = nextPos > 0f ? b : -1;
                                    posBone = posIndex >= 0 ? skeleton[posIndex].name : "";
                                }
                                pos = nextPos;
                                linRot = Mathf.Max(linRot, lr);
                                linPos = Mathf.Max(linPos, lp);
                            }
                            if (invalidSample) break;
                            worst.Add((rot, pos, t, rotBone, posBone, rotIndex, posIndex, linRot, linPos));
                        }
                        if (invalidSample) continue;
                        var (firstT, lastT) = worst.Count == 0 ? (float.NaN, float.NaN) : (worst[0].t, worst[worst.Count - 1].t);
                        if (!LibraryProbeCoverage.IsComplete(worst.Count, steps, firstT, lastT, duration))
                        {
                            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} status=incomplete-sampling probeSamples={1}/{2} lastT={3:R} sourceDuration={4:R}\n",
                                clip.name, worst.Count, (long)steps + 1, lastT, duration);
                            continue;
                        }
                        var maxRot = worst.Max(w => w.rot);
                        var maxPos = worst.Max(w => w.pos);
                        var rotPeak = worst.First(w => w.rot.Equals(maxRot));
                        var posPeak = worst.First(w => w.pos.Equals(maxPos));
                        var top = worst.OrderByDescending(w => Mathf.Max(w.rot, w.pos)).Take(3).ToList();
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0} frames={1} dur={2:F4} fps={3:F1} | max sa rot={4:F3} pos={5:F3} | max lin rot={6:F3} pos={7:F3} | peaks: rotBone={8} rotT={9:F4} posBone={10} posT={11:F4} rotIndex={12} posIndex={13} | worst:",
                            clip.name, baked.FrameCount, baked.Duration, clip.frameRate, maxRot, maxPos, worst.Max(w => w.linRot), worst.Max(w => w.linPos),
                            rotPeak.rotBone, rotPeak.t, posPeak.posBone, posPeak.t, rotPeak.rotIndex, posPeak.posIndex);
                        foreach (var w in top)
                            sb.AppendFormat(CultureInfo.InvariantCulture, " t={0:F4}(f{1:F2}) rotBone={2} rot={3:F3} posBone={4} pos={5:F3} lin={6:F3}/{7:F3} rotIndex={8} posIndex={9};", w.t, baked.Duration > 0f ? w.t / baked.Duration * (baked.FrameCount - 1) : 0f, w.rotBone, w.rot, w.posBone, w.pos, w.linRot, w.linPos, w.rotIndex, w.posIndex);
                        sb.AppendFormat(CultureInfo.InvariantCulture, " probeSamples={0} lastT={1:R} sourceDuration={2:R} bakedDuration={3:R} lastBakedFrame={4:R}", worst.Count, lastT, duration, baked.Duration, lastFrame);
                        sb.Append(" | clipId=");
                        if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out string guid, out long fileId)
                            && !string.IsNullOrEmpty(guid) && fileId != 0)
                            sb.Append(guid).Append(':').Append(fileId.ToString(CultureInfo.InvariantCulture));
                        else
                            sb.Append("unavailable");
                        sb.Append(" | bakeRigId=").Append(bakeRigId);
                        sb.Append('\n');
                    }
                    finally
                    {
                        blob.Dispose();
                    }
                }
                return sb.ToString();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static int[] ParentOrder(int[] parents)
        {
            int Depth(int b)
            {
                int d = 0;
                while (parents[b] >= 0)
                {
                    b = parents[b];
                    if (++d >= parents.Length)
                        throw new InvalidOperationException("Cyclic skeleton.");
                }
                return d;
            }
            return Enumerable.Range(0, parents.Length).OrderBy(Depth).ToArray();
        }

        static SA.BonePose[] ModelSpace(SA.BonePose[] local, int[] parents, int[] order)
        {
            var identity = new SA.BonePose { Position = Unity.Mathematics.float3.zero, Rotation = Unity.Mathematics.quaternion.identity, Scale = 1f };
            foreach (var b in order)
            {
                var pose = parents[b] < 0 ? identity : local[parents[b]];
                var l = local[b];
                local[b] = new SA.BonePose { Position = pose.Position + Unity.Mathematics.math.rotate(pose.Rotation, pose.Scale * l.Position), Rotation = Unity.Mathematics.math.mul(pose.Rotation, l.Rotation), Scale = pose.Scale * l.Scale };
            }
            return local;
        }

        static float Angle(Unity.Mathematics.quaternion a, Unity.Mathematics.quaternion b)
        {
            var r = Unity.Mathematics.math.mul(Unity.Mathematics.math.conjugate(a), b).value;
            var vectorLength = Unity.Mathematics.math.length(r.xyz);
            var scalarMagnitude = Unity.Mathematics.math.abs(r.w);
            return LibraryProbeCoverage.ValidAngleParts(vectorLength, scalarMagnitude)
                ? Unity.Mathematics.math.degrees(2f * Unity.Mathematics.math.atan2(vectorLength, scalarMagnitude))
                : float.NaN;
        }

        readonly struct Local
        {
            public readonly Vector3 Position;
            public readonly Quaternion Rotation;
            public readonly Vector3 Scale;
            public Local(Vector3 p, Quaternion r, Vector3 s) { Position = p; Rotation = r; Scale = s; }
        }

        // Value and per-frame derivatives (in = arriving from the previous sample, out = leaving to the next).
        struct Key
        {
            public Vector3 P, PIn, POut;
            public Vector4 R, RIn, ROut;
            public Vector3 S, SIn, SOut;
        }

        static (float rot, float pos) MeasureClip(AnimationClip clip, int frames, GameObject target, Transform[] bones, int[] parent, Local[] rest, string mode)
        {
            var n = bones.Length;
            var frameSeconds = frames > 1 ? clip.length / (frames - 1) : 0f;
            var keys = new Key[frames, n];
            var before = new Local[n];
            var at = new Local[n];
            var after = new Local[n];
            for (var f = 0; f < frames; f++)
            {
                var t = f * frameSeconds;
                Pose(clip, t, target, bones, rest, at);
                var hasBefore = f > 0;
                var hasAfter = f < frames - 1;
                if (hasBefore) Pose(clip, t - Epsilon, target, bones, rest, before);
                if (hasAfter) Pose(clip, t + Epsilon, target, bones, rest, after);
                var scale = frameSeconds / Epsilon;
                for (var b = 0; b < n; b++)
                {
                    var q = Q(at[b].Rotation);
                    var k = new Key { P = at[b].Position, R = q, S = at[b].Scale };
                    var pIn = Vector3.zero; var pOut = Vector3.zero;
                    var rIn = Vector4.zero; var rOut = Vector4.zero;
                    var sIn = Vector3.zero; var sOut = Vector3.zero;
                    if (hasBefore)
                    {
                        pIn = (at[b].Position - before[b].Position) * scale;
                        rIn = (q - Align(Q(before[b].Rotation), q)) * scale;
                        sIn = (at[b].Scale - before[b].Scale) * scale;
                    }
                    if (hasAfter)
                    {
                        pOut = (after[b].Position - at[b].Position) * scale;
                        rOut = (Align(Q(after[b].Rotation), q) - q) * scale;
                        sOut = (after[b].Scale - at[b].Scale) * scale;
                    }
                    if (!hasBefore) { pIn = pOut; rIn = rOut; sIn = sOut; }
                    if (!hasAfter) { pOut = pIn; rOut = rIn; sOut = sIn; }
                    if (mode == "hermite")
                    {
                        pIn = pOut = (pIn + pOut) * 0.5f;
                        rIn = rOut = (rIn + rOut) * 0.5f;
                        sIn = sOut = (sIn + sOut) * 0.5f;
                    }
                    k.PIn = pIn; k.POut = pOut; k.RIn = rIn; k.ROut = rOut; k.SIn = sIn; k.SOut = sOut;
                    keys[f, b] = k;
                }
            }

            var steps = Mathf.CeilToInt(clip.length * ProbeHz);
            var unity = new Local[n];
            var sa = new Local[n];
            var worldPos = new Vector3[n];
            var worldRot = new Quaternion[n];
            var worldScale = new Vector3[n];
            var saPos = new Vector3[n];
            var saRot = new Quaternion[n];
            var saScale = new Vector3[n];
            float maxRot = 0f, maxPos = 0f;
            for (var j = 0; j <= steps; j++)
            {
                var t = Mathf.Min(clip.length, j / (float)ProbeHz);
                Pose(clip, t, target, bones, rest, unity);
                var frame = frameSeconds > 0f ? t / frameSeconds : 0f;
                var first = Mathf.Clamp(Mathf.FloorToInt(frame), 0, frames - 1);
                var next = Mathf.Min(first + 1, frames - 1);
                var x = Mathf.Clamp01(frame - first);
                for (var b = 0; b < n; b++)
                    sa[b] = Reconstruct(keys, frames, first, next, b, x, mode);
                World(unity, parent, worldPos, worldRot, worldScale);
                World(sa, parent, saPos, saRot, saScale);
                for (var b = 0; b < n; b++)
                {
                    maxPos = Mathf.Max(maxPos, Vector3.Distance(worldPos[b], saPos[b]) * 100f);
                    maxRot = Mathf.Max(maxRot, Quaternion.Angle(worldRot[b], saRot[b]));
                }
            }
            for (var b = 0; b < n; b++)
            {
                bones[b].localPosition = rest[b].Position;
                bones[b].localRotation = rest[b].Rotation;
                bones[b].localScale = rest[b].Scale;
            }
            return (maxRot, maxPos);
        }

        static Local Reconstruct(Key[,] keys, int frames, int first, int next, int b, float x, string mode)
        {
            var a = keys[first, b];
            var c = keys[next, b];
            if (mode == "linear" || first == next)
                return new Local(Vector3.LerpUnclamped(a.P, c.P, x), ToQ(Vector4.LerpUnclamped(a.R, Align(c.R, a.R), x).normalized), Vector3.LerpUnclamped(a.S, c.S, x));
            if (mode == "catmull")
            {
                var p = keys[Mathf.Max(first - 1, 0), b];
                var d = keys[Mathf.Min(next + 1, frames - 1), b];
                var rc = Align(c.R, a.R);
                var rp = Align(p.R, a.R);
                var rd = Align(d.R, rc);
                return new Local(
                    Hermite(a.P, c.P, (c.P - p.P) * 0.5f, (d.P - a.P) * 0.5f, x),
                    ToQ(Hermite(a.R, rc, (rc - rp) * 0.5f, (rd - a.R) * 0.5f, x).normalized),
                    Hermite(a.S, c.S, (c.S - p.S) * 0.5f, (d.S - a.S) * 0.5f, x));
            }
            var flip = Vector4.Dot(a.R, c.R) < 0f ? -1f : 1f;
            return new Local(
                Hermite(a.P, c.P, a.POut, c.PIn, x),
                ToQ(Hermite(a.R, c.R * flip, a.ROut, c.RIn * flip, x).normalized),
                Hermite(a.S, c.S, a.SOut, c.SIn, x));
        }

        static Vector3 Hermite(Vector3 p0, Vector3 p1, Vector3 m0, Vector3 m1, float x)
        {
            var r = Hermite((Vector4)p0, (Vector4)p1, (Vector4)m0, (Vector4)m1, x);
            return new Vector3(r.x, r.y, r.z);
        }

        static Vector4 Hermite(Vector4 p0, Vector4 p1, Vector4 m0, Vector4 m1, float x)
        {
            var x2 = x * x;
            var x3 = x2 * x;
            return (2f * x3 - 3f * x2 + 1f) * p0 + (x3 - 2f * x2 + x) * m0 + (-2f * x3 + 3f * x2) * p1 + (x3 - x2) * m1;
        }

        static void Pose(AnimationClip clip, float t, GameObject target, Transform[] bones, Local[] rest, Local[] output)
        {
            for (var b = 0; b < bones.Length; b++)
            {
                bones[b].localPosition = rest[b].Position;
                bones[b].localRotation = rest[b].Rotation;
                bones[b].localScale = rest[b].Scale;
            }
            clip.SampleAnimation(target, t);
            for (var b = 0; b < bones.Length; b++)
                output[b] = new Local(bones[b].localPosition, bones[b].localRotation, bones[b].localScale);
        }

        static void World(Local[] local, int[] parent, Vector3[] pos, Quaternion[] rot, Vector3[] scale)
        {
            for (var b = 0; b < local.Length; b++)
            {
                var up = parent[b];
                if (up < 0)
                {
                    pos[b] = local[b].Position;
                    rot[b] = local[b].Rotation;
                    scale[b] = local[b].Scale;
                    continue;
                }
                pos[b] = pos[up] + rot[up] * Vector3.Scale(scale[up], local[b].Position);
                rot[b] = rot[up] * local[b].Rotation;
                scale[b] = Vector3.Scale(scale[up], local[b].Scale);
            }
        }

        static Vector4 Q(Quaternion q) => new Vector4(q.x, q.y, q.z, q.w);
        static Quaternion ToQ(Vector4 v) => new Quaternion(v.x, v.y, v.z, v.w);
        static Vector4 Align(Vector4 q, Vector4 reference) => Vector4.Dot(q, reference) < 0f ? -q : q;
    }
}
