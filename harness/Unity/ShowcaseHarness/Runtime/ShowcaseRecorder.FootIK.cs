using System;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace ShowcaseHarness
{
    public partial class ShowcaseRecorder
    {
        // Unity's side of a clip that an Animator state plays with Foot IK ticked: the legs come from a
        // clip playable solved with foot IK, the rest of the body from the plain sample. The solve runs
        // with the character at the world origin, where SA bakes it: Unity's foot IK twists the shin by
        // up to a degree or so depending on where the character stands, and the pose it reads back is local.
        sealed class FootGoals : IDisposable
        {
            static readonly HumanBodyBones[] Legs =
            {
                HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes,
                HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes,
            };

            readonly Animator animator;
            readonly Transform root;
            PlayableGraph graph;
            readonly AnimationClipPlayable playable;
            readonly Transform[] bones;
            readonly Vector3[] positions;
            readonly Quaternion[] rotations;

            FootGoals(Transform root, Animator animator, AnimationClip clip, Transform[] bones)
            {
                this.root = root;
                this.animator = animator;
                this.bones = bones;
                positions = new Vector3[bones.Length];
                rotations = new Quaternion[bones.Length];
                animator.enabled = true;
                graph = PlayableGraph.Create("Showcase.FootGoals");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "Showcase.FootGoals", animator);
                playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(true);
                output.SetSourcePlayable(playable);
            }

            public static FootGoals Create(Transform root, Animator animator, AnimationClip clip)
            {
                if (animator == null || animator.avatar == null || !animator.avatar.isHuman || clip == null || !clip.isHumanMotion || clip.legacy)
                    return null;
                var bones = new Transform[Legs.Length];
                var count = 0;
                foreach (var leg in Legs)
                {
                    var bone = animator.GetBoneTransform(leg);
                    if (bone != null)
                        bones[count++] = bone;
                }
                Array.Resize(ref bones, count);
                return count > 0 ? new FootGoals(root, animator, clip, bones) : null;
            }

            public void Evaluate(float time)
            {
                root.GetPositionAndRotation(out var position, out var rotation);
                root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                playable.SetTime(time);
                graph.Evaluate(0f);
                for (var i = 0; i < bones.Length; i++)
                {
                    positions[i] = bones[i].localPosition;
                    rotations[i] = bones[i].localRotation;
                }
                root.SetPositionAndRotation(position, rotation);
            }

            public void Apply()
            {
                for (var i = 0; i < bones.Length; i++)
                    bones[i].SetLocalPositionAndRotation(positions[i], rotations[i]);
            }

            public void Dispose()
            {
                if (graph.IsValid())
                    graph.Destroy();
                animator.enabled = false;
            }
        }
    }
}
