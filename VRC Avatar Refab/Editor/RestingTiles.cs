// How the merged parts are when no toggle decides about them. That is written into the first layer only, because later layers win:
// a value that says "visible" in a later layer would overrule every toggle of that part in the layers before it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    static class RestingTiles
    {
        internal static void Put(AnimatorController controller, Dictionary<EditorCurveBinding, float> values, string folder)
        {
            if (values.Count == 0) return;
            AnimatorControllerLayer[] layers = controller.layers;
            var states = layers[0].stateMachine != null ? States(layers[0].stateMachine) : new List<AnimatorState>();
            // The values can't go into a blend tree, because it mixes its clips.
            if (states.Count == 0 || states.Any(s => s.motion is BlendTree))
            {
                layers = AddLayer(controller, layers);
                states = States(layers[0].stateMachine);
            }

            var elsewhere = new HashSet<Motion>(layers.Skip(1).Where(l => l.stateMachine != null).SelectMany(l => States(l.stateMachine)).SelectMany(s => Clips(s.motion)));
            var copies = new Dictionary<Motion, AnimationClip>();
            foreach (AnimatorState state in states)
            {
                var clip = state.motion as AnimationClip;
                bool own = clip != null && AssetDatabase.GetAssetPath(clip).StartsWith("Assets/AvatarPartMerger/", StringComparison.Ordinal) && !elsewhere.Contains(clip);
                if (!own)
                {
                    AnimationClip copy;
                    if (clip == null || !copies.TryGetValue(clip, out copy))
                    {
                        copy = clip != null ? UnityEngine.Object.Instantiate(clip) : new AnimationClip();
                        copy.name = "Resting parts";
                        AssetDatabase.CreateAsset(copy, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + copy.name + ".anim"));
                        if (clip != null) copies.Add(clip, copy);
                    }
                    state.motion = clip = copy;
                    EditorUtility.SetDirty(state);
                }
                var there = new HashSet<string>(AnimationUtility.GetCurveBindings(clip).Select(Key));
                foreach (var value in values.Where(v => !there.Contains(Key(v.Key))))
                    AnimationUtility.SetEditorCurve(clip, value.Key, new AnimationCurve(new Keyframe(0, value.Value, float.PositiveInfinity, float.PositiveInfinity)));
                EditorUtility.SetDirty(clip);
            }
            EditorUtility.SetDirty(controller);
        }

        static AnimatorControllerLayer[] AddLayer(AnimatorController controller, AnimatorControllerLayer[] layers)
        {
            var machine = new AnimatorStateMachine { name = "Resting parts", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);
            machine.AddState("Resting parts").writeDefaultValues = true;
            layers[0].defaultWeight = 1; // Unity ignores the weight of the first layer, but not once it is the second
            foreach (var layer in layers) if (layer.syncedLayerIndex >= 0) layer.syncedLayerIndex++;
            layers = new[] { new AnimatorControllerLayer { name = controller.MakeUniqueLayerName("Resting parts"), stateMachine = machine, defaultWeight = 1 } }.Concat(layers).ToArray();
            controller.layers = layers;
            return layers;
        }

        static string Key(EditorCurveBinding binding)
        {
            return binding.path + "|" + binding.propertyName;
        }

        internal static List<AnimatorState> States(AnimatorStateMachine machine)
        {
            return AnimatorCleanup.Machines(machine).SelectMany(m => m.states).Select(s => s.state).Where(s => s != null).ToList();
        }

        static IEnumerable<Motion> Clips(Motion motion)
        {
            var tree = motion as BlendTree;
            return tree != null ? tree.children.SelectMany(c => Clips(c.motion)) : new[] { motion }.Where(m => m != null);
        }
    }
}
