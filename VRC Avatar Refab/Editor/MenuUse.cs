// Part of Quick setup: which animator layers the Somnium menu can still change, and which ones always stay as they start.
// A color toggle without a button keeps its starting color for good, so the materials it used don't need slots of their own.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    static class MenuUse
    {
        const int MostMoves = 40;

        // The layers that react to these parameters, also by way of other layers.
        internal static HashSet<int> Live(AnimatorController controller, IEnumerable<string> parameters)
        {
            var moving = new HashSet<string>(parameters);
            var live = new HashSet<int>();
            var layers = controller.layers;
            var clips = layers.Select(l => l.stateMachine == null ? new List<AnimationClip>() : RestingTiles.States(l.stateMachine).SelectMany(s => Clips(s.motion)).Distinct().ToList()).ToList();
            var listens = layers.Select(l => l.stateMachine == null ? new HashSet<string>() : MenuPage.ParametersOf(l.stateMachine)).ToList();
            // An animation that moves a parameter by itself never stops, whatever the menu does.
            foreach (var clip in clips.SelectMany(c => c).Distinct())
                foreach (var binding in Parameters(clip))
                {
                    var keys = AnimationUtility.GetEditorCurve(clip, binding).keys;
                    if (keys.Any(k => !Mathf.Approximately(k.value, keys[0].value))) moving.Add(binding.propertyName);
                }
            for (bool more = true; more;)
            {
                more = false;
                for (int i = 0; i < layers.Length; i++)
                {
                    if (live.Contains(i) || layers[i].syncedLayerIndex < 0 && !listens[i].Overlaps(moving)) continue;
                    live.Add(i);
                    moving.UnionWith(clips[i].SelectMany(Parameters).Select(b => b.propertyName));
                    more = true;
                }
            }
            return live;
        }

        // The animations that the menu can change, also by way of other layers. VRCFury puts many toggles in one blend tree,
        // and there only the branches that react to the menu count.
        internal static HashSet<AnimationClip> Moving(AnimatorController controller, IEnumerable<string> parameters)
        {
            var moving = new HashSet<string>(parameters);
            var found = new HashSet<AnimationClip>();
            var layers = controller.layers;
            for (bool more = true; more;)
            {
                int before = moving.Count + found.Count;
                foreach (var layer in layers)
                {
                    if (layer.stateMachine == null) continue;
                    var states = RestingTiles.States(layer.stateMachine);
                    if (states.Count == 1 && states[0].motion is BlendTree) found.UnionWith(Branches((BlendTree)states[0].motion, moving));
                    else if (layer.syncedLayerIndex >= 0 || MenuPage.ParametersOf(layer.stateMachine).Overlaps(moving)) found.UnionWith(states.SelectMany(s => Clips(s.motion)));
                }
                moving.UnionWith(found.SelectMany(Parameters).Select(b => b.propertyName));
                more = moving.Count + found.Count > before;
            }
            return found;
        }

        static IEnumerable<AnimationClip> Branches(BlendTree tree, HashSet<string> moving)
        {
            bool direct = tree.blendType == BlendTreeType.Direct;
            bool all = !direct && (moving.Contains(tree.blendParameter) || tree.blendType != BlendTreeType.Simple1D && moving.Contains(tree.blendParameterY));
            foreach (var child in tree.children)
            {
                if (all || direct && moving.Contains(child.directBlendParameter))
                    foreach (var clip in Clips(child.motion)) yield return clip;
                else if (child.motion is BlendTree)
                    foreach (var clip in Branches((BlendTree)child.motion, moving)) yield return clip;
            }
        }

        static IEnumerable<EditorCurveBinding> Parameters(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator) && b.path.Length == 0);
        }

        internal static IEnumerable<AnimationClip> Clips(Motion motion)
        {
            var tree = motion as BlendTree;
            if (tree != null) return tree.children.SelectMany(c => Clips(c.motion));
            var clip = motion as AnimationClip;
            return clip != null ? new[] { clip } : new AnimationClip[0];
        }

        // Gives these meshes the materials they start with, and takes the swaps of toggles that nobody can use out of the animator.
        // Returns the names of those toggles. A slot where the answer isn't certain stays as it is.
        internal static List<string> Settle(GameObject avatar, AnimatorController controller, IEnumerable<SkinnedMeshRenderer> meshes, IEnumerable<string> parameters, Dictionary<string, float> defaults)
        {
            var live = Live(controller, parameters);
            var layers = controller.layers;
            var states = layers.Select(l => l.stateMachine == null ? new List<AnimatorState>() : RestingTiles.States(l.stateMachine)).ToList();
            var values = controller.parameters.ToDictionary(p => p.name, p =>
            {
                float value;
                if (defaults.TryGetValue(p.name, out value)) return value;
                return p.type == AnimatorControllerParameterType.Float ? p.defaultFloat : p.type == AnimatorControllerParameterType.Int ? p.defaultInt : p.defaultBool ? 1f : 0f;
            });
            var resting = new Dictionary<int, AnimatorState>();
            var settled = new HashSet<string>();
            var names = new List<string>();

            foreach (var mesh in meshes)
            {
                string path = AnimationUtility.CalculateTransformPath(mesh.transform, avatar.transform);
                Material[] materials = mesh.sharedMaterials;
                bool changed = false;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    string key = Key(path, slot);
                    var touching = Enumerable.Range(0, layers.Length).Where(i => states[i].Any(s => Clips(s.motion).Any(c => Swap(c, key) != null))).ToList();
                    if (touching.Count == 0 || touching.Any(i => live.Contains(i) || states[i].Any(s => s.motion is BlendTree && Clips(s.motion).Any(c => Swap(c, key) != null)))) continue;
                    Material worn = materials[slot];
                    bool sure = true;
                    // The last layer that has something to say wins.
                    foreach (int i in Enumerable.Reverse(touching))
                    {
                        if (i > 0 && layers[i].defaultWeight < 0.5f) continue;
                        if (!resting.ContainsKey(i)) resting[i] = Resting(layers[i].stateMachine, values);
                        var state = resting[i];
                        if (state == null) { sure = false; break; }
                        var clip = state.motion as AnimationClip;
                        var keys = clip != null ? Swap(clip, key) : null;
                        if (keys != null)
                        {
                            worn = At(keys, TimeOf(state, clip, values)) as Material;
                            break;
                        }
                        if (state.writeDefaultValues) break; // puts back what the mesh wears in the scene
                    }
                    if (!sure || worn == null) continue;
                    materials[slot] = worn;
                    changed = true;
                    settled.Add(key);
                    names.AddRange(touching.Select(i => Regex.Replace(layers[i].name, @"^\[VF\d+\]\s*", "")));
                }
                if (!changed) continue;
                Undo.RecordObject(mesh, "Combine materials");
                mesh.sharedMaterials = materials;
                PrefabUtility.RecordPrefabInstancePropertyModifications(mesh);
            }
            if (settled.Count == 0) return names;

            string folder = AssetDatabase.GetAssetPath(controller);
            folder = folder.Substring(0, folder.LastIndexOf('/'));
            var done = new Dictionary<AnimationClip, AnimationClip>();
            foreach (var state in states.SelectMany(s => s).Distinct())
            {
                var clip = state.motion as AnimationClip;
                if (clip == null) continue;
                AnimationClip copy;
                if (!done.TryGetValue(clip, out copy))
                {
                    var old = AnimationUtility.GetObjectReferenceCurveBindings(clip).Where(b => settled.Contains(b.path + "|" + b.propertyName)).ToList();
                    copy = clip;
                    if (old.Count > 0)
                    {
                        // The clip can be in use somewhere else, so the animator gets a copy.
                        copy = UnityEngine.Object.Instantiate(clip);
                        copy.name = clip.name;
                        foreach (var binding in old) AnimationUtility.SetObjectReferenceCurve(copy, binding, null);
                        AssetDatabase.CreateAsset(copy, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + string.Join("_", clip.name.Split(System.IO.Path.GetInvalidFileNameChars())) + ".anim"));
                    }
                    done.Add(clip, copy);
                }
                if (copy == clip) continue;
                state.motion = copy;
                EditorUtility.SetDirty(state);
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return names.Distinct().ToList();
        }

        // A slider often walks through one animation with a key for every color. Then the slider's value says where in it the avatar starts.
        static float TimeOf(AnimatorState state, AnimationClip clip, Dictionary<string, float> values)
        {
            float value;
            return state.timeParameterActive && values.TryGetValue(state.timeParameter, out value) ? Mathf.Clamp01(value) * clip.length : float.MaxValue;
        }

        // What a swap shows at this time. It stays the same until the next key.
        internal static UnityEngine.Object At(ObjectReferenceKeyframe[] keys, float time)
        {
            if (keys.Length == 0) return null;
            var found = keys[0].value;
            foreach (var key in keys) if (key.time <= time + 0.0001f) found = key.value;
            return found;
        }

        static string Key(string path, int slot)
        {
            return path + "|m_Materials.Array.data[" + slot + "]";
        }

        static ObjectReferenceKeyframe[] Swap(AnimationClip clip, string key)
        {
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                if (binding.path + "|" + binding.propertyName == key) return AnimationUtility.GetObjectReferenceCurve(clip, binding);
            return null;
        }

        // The state where a layer ends up when its parameters never change, or null when that isn't clear.
        static AnimatorState Resting(AnimatorStateMachine root, Dictionary<string, float> values)
        {
            var any = AnimatorCleanup.Machines(root).SelectMany(m => m.anyStateTransitions).ToList();
            var homes = new Dictionary<AnimatorState, AnimatorStateMachine>();
            foreach (var machine in AnimatorCleanup.Machines(root)) foreach (var child in machine.states) if (child.state != null) homes[child.state] = machine;
            var state = Enter(root, values, 0);
            for (int i = 0; state != null && i < MostMoves; i++)
            {
                var now = state;
                var next = any.Where(t => t.destinationState != now).Concat(now.transitions)
                    .FirstOrDefault(t => !t.mute && (t.conditions.Length > 0 || t.hasExitTime) && t.conditions.All(c => Holds(c, values)));
                if (next == null) return state;
                if (next.isExit) state = homes[state] == root ? Enter(root, values, 0) : null;
                else state = next.destinationState != null ? next.destinationState : next.destinationStateMachine != null ? Enter(next.destinationStateMachine, values, 0) : null;
                if (state == now) return state;
            }
            return null;
        }

        static AnimatorState Enter(AnimatorStateMachine machine, Dictionary<string, float> values, int depth)
        {
            if (depth > 10) return null;
            foreach (var entry in machine.entryTransitions.Where(t => !t.mute && t.conditions.All(c => Holds(c, values))))
                return entry.destinationState != null ? entry.destinationState : entry.destinationStateMachine != null ? Enter(entry.destinationStateMachine, values, depth + 1) : null;
            return machine.defaultState;
        }

        static bool Holds(AnimatorCondition condition, Dictionary<string, float> values)
        {
            float value;
            if (!values.TryGetValue(condition.parameter, out value)) return false;
            switch (condition.mode)
            {
                case AnimatorConditionMode.If: return value > 0.5f;
                case AnimatorConditionMode.IfNot: return value <= 0.5f;
                case AnimatorConditionMode.Greater: return value > condition.threshold;
                case AnimatorConditionMode.Less: return value < condition.threshold;
                case AnimatorConditionMode.Equals: return Mathf.Approximately(value, condition.threshold);
                default: return !Mathf.Approximately(value, condition.threshold);
            }
        }
    }
}
