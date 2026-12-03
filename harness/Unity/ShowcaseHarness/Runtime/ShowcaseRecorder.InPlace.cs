using System;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace ShowcaseHarness
{
    public partial class ShowcaseRecorder
    {
        // Unity's side of an in-place run: the clip plays through a playable on the Animator with Apply Root Motion
        // off, so Unity drops the root's motion exactly as a state would. A playable is set to each frame's time and
        // evaluated directly; replaying an Animator state per frame showed the previous state's fingers for a frame.
        // The caller restores the rest pose first, since a playable leaves bones its clip does not animate as they were.
        sealed class InPlacePlayback : IDisposable
        {
            readonly Transform root;
            PlayableGraph graph;
            readonly AnimationClipPlayable playable;
            readonly double end;

            InPlacePlayback(Transform root, Animator animator, AnimationClip clip, bool footIK)
            {
                this.root = root;
                graph = PlayableGraph.Create("Showcase.InPlace");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "Showcase.InPlace", animator);
                playable = AnimationClipPlayable.Create(graph, clip);
                end = clip.isLooping ? Math.Max(0.0, clip.length - 1e-5) : clip.length;
                playable.SetApplyFootIK(footIK);
                output.SetSourcePlayable(playable);
            }

            public static InPlacePlayback Create(Transform root, Animator animator, AnimationClip clip, bool footIK)
            {
                if (animator == null || clip == null || clip.legacy)
                    return null;
                animator.runtimeAnimatorController = null;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.enabled = true;
                return new InPlacePlayback(root, animator, clip, footIK);
            }

            // Evaluated with the character at the world origin, where SA bakes it, as FootGoals does. A looping clip
            // set to its full length wraps to its first frame, so its last frame is read just before the end.
            public void Evaluate(float time)
            {
                root.GetPositionAndRotation(out var position, out var rotation);
                root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                playable.SetTime(Math.Min(time, end));
                graph.Evaluate(0f);
                root.SetPositionAndRotation(position, rotation);
            }

            public void Dispose()
            {
                if (graph.IsValid())
                    graph.Destroy();
            }
        }
    }
}
