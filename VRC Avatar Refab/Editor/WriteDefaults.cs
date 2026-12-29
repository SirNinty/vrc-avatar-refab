// Part of step 6 of VRC Avatar Refab: gives every state in the animator the same Write Defaults setting.
//
// With Write Defaults on, whatever a state doesn't animate goes back to its default. With it off, it keeps its last value.
// Both work, but an animator that mixes them can leave toggles stuck. This switches it on everywhere, because that needs no extra
// animations, and says beforehand which states will behave differently.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    static class WriteDefaults
    {
        class Place
        {
            public string Layer;
            public AnimatorState State;
            public List<EditorCurveBinding> Held; // animated by other states of its layer, but not by this one
        }

        // How many states have it on and off. Direct blend trees need it on, so animators that have it off elsewhere are not a mix.
        public static bool Mixed(AnimatorController controller, out int on, out int off)
        {
            var states = controller.layers.SelectMany(States).ToList();
            on = states.Count(s => s.writeDefaultValues);
            off = states.Count - on;
            return off > 0 && states.Any(s => s.writeDefaultValues && !(s.motion is BlendTree));
        }

        // One line for the final check, or null when nothing is wrong.
        public static string Warning(AnimatorController controller)
        {
            int on, off;
            if (!Mixed(controller, out on, out off)) return null;
            return controller.name + " mixes Write Defaults: on in " + on + " states and off in " + off + ". Toggles can get stuck because of that. If any do, step 6 can fix it.";
        }

        public static string Run(GameObject avatar, AnimatorController controller, bool apply, out int toFix, out int outside)
        {
            toFix = outside = 0; // states to switch on, and mixed animators that can't be changed
            var log = new StringBuilder(apply ? "WRITE DEFAULTS: " : "WRITE DEFAULTS, PREVIEW (nothing changed): ").AppendLine(avatar.name);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Write Defaults");
            bool changed = false;
            foreach (var each in MeshBoxes.Controllers(avatar, controller))
            {
                string path = AssetDatabase.GetAssetPath(each);
                int on, off;
                bool mixed = Mixed(each, out on, out off);
                log.AppendLine().AppendLine(each.name + ": on in " + on + " states, off in " + off);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    log.AppendLine("Left alone, because it is outside the Assets folder.");
                    if (mixed) outside++;
                    continue;
                }
                if (!mixed)
                {
                    log.AppendLine(off == 0 || on == 0 ? "Not mixed, so there is nothing to fix." : "Only blend trees have it on, which is how it should be. There is nothing to fix.");
                    continue;
                }

                var places = each.layers.SelectMany(Off).ToList();
                toFix += places.Count;
                var different = places.Where(p => p.Held.Count > 0).ToList();
                log.AppendLine((apply ? "Switched on: " : "To switch on: ") + places.Count + " states. " + (places.Count - different.Count) + " of them look exactly the same afterwards.");
                if (different.Count > 0)
                {
                    log.AppendLine("These " + different.Count + " used to keep what the state before them left behind. Now it goes back to its default, so try them in Play mode:");
                    foreach (var place in different.Take(30))
                        log.AppendLine("  " + place.Layer + " > " + place.State.name + ": " + string.Join(", ", place.Held.Select(Name).Distinct().Take(4)) + (place.Held.Select(Name).Distinct().Count() > 4 ? " and more" : ""));
                    if (different.Count > 30) log.AppendLine("  and " + (different.Count - 30) + " more");
                }
                if (!apply) continue;
                foreach (var place in places)
                {
                    Undo.RecordObject(place.State, "Write Defaults");
                    place.State.writeDefaultValues = true;
                    EditorUtility.SetDirty(place.State);
                }
                changed = true;
            }
            if (changed)
            {
                AssetDatabase.SaveAssets();
                log.AppendLine().AppendLine("Ctrl+Z undoes this. Try your toggles in Play mode with step 7.");
            }
            return log.ToString();
        }

        static IEnumerable<AnimatorState> States(AnimatorControllerLayer layer)
        {
            return layer.stateMachine == null ? Enumerable.Empty<AnimatorState>() : AnimatorCleanup.Machines(layer.stateMachine).SelectMany(m => m.states).Select(s => s.state);
        }

        static IEnumerable<Place> Off(AnimatorControllerLayer layer)
        {
            var animated = States(layer).ToDictionary(s => s, s => new HashSet<EditorCurveBinding>(Bindings(s.motion)));
            var all = new HashSet<EditorCurveBinding>(animated.Values.SelectMany(b => b));
            return animated.Where(s => !s.Key.writeDefaultValues).Select(s => new Place { Layer = layer.name, State = s.Key, Held = all.Where(b => !s.Value.Contains(b)).ToList() });
        }

        static IEnumerable<EditorCurveBinding> Bindings(Motion motion)
        {
            var clip = motion as AnimationClip;
            if (clip != null) return AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip));
            var tree = motion as BlendTree;
            return tree != null ? tree.children.SelectMany(c => Bindings(c.motion)) : Enumerable.Empty<EditorCurveBinding>();
        }

        // "Hat" for an object that is switched, "Body Smile" for a blend shape.
        static string Name(EditorCurveBinding binding)
        {
            string item = binding.path.Substring(binding.path.LastIndexOf('/') + 1);
            string property = binding.propertyName.Replace("blendShape.", "").Replace("material.", "");
            return binding.propertyName == "m_IsActive" || binding.propertyName == "m_Enabled" ? item : (item + " " + property).Trim();
        }
    }
}
