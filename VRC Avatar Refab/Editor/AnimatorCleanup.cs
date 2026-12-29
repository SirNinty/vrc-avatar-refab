using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    // Removes toggles that no longer do anything, for example because their mesh was deleted.
    // A layer stays when one of its clips still changes something on the avatar, when it sets a parameter that such a layer
    // needs, or when it can't be judged. A parameter stays when a remaining layer or the Somnium menu uses it.
    class AnimatorCleanup
    {
        const string OutputParent = "Assets/AnimatorCleanup";

        readonly GameObject avatar;
        readonly AnimatorController controller;
        readonly string controllerPath;
        readonly HashSet<string> parameters;
        readonly HashSet<Transform> bones = new HashSet<Transform>(); // bones that move a mesh, and their parents
        readonly Dictionary<AnimationClip, bool> visible = new Dictionary<AnimationClip, bool>();
        readonly Dictionary<AnimationClip, HashSet<string>> written = new Dictionary<AnimationClip, HashSet<string>>();
        readonly HashSet<string> needed = new HashSet<string>();
        readonly HashSet<int> kept = new HashSet<int>();

        AnimatorCleanup(GameObject avatar, AnimatorController controller)
        {
            this.avatar = avatar;
            this.controller = controller;
            controllerPath = AssetDatabase.GetAssetPath(controller);
            parameters = new HashSet<string>(controller.parameters.Select(p => p.name));
            foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var bone in renderer.bones.Where(b => b != null))
                    for (var t = bone; t != null && bones.Add(t); t = t.parent) { }
        }

        public static string Run(GameObject avatar, AnimatorController controller, bool apply, out int leftovers)
        {
            var job = new AnimatorCleanup(avatar, controller);
            job.Judge();
            return job.Finish(apply, out leftovers);
        }

        // The parameters that still do something on the avatar. Being in the menu alone doesn't count.
        public static HashSet<string> Working(GameObject avatar, AnimatorController controller)
        {
            var job = new AnimatorCleanup(avatar, controller);
            job.Judge(false);
            return job.needed;
        }

        // ---------- What still does something ----------

        // Starts with the layers that change something on the avatar, then adds the ones that those depend on.
        void Judge(bool countMenu = true)
        {
            var layers = controller.layers;
            kept.Add(0); // Unity gives the first layer special treatment, so its place is never changed
            if (countMenu) needed.UnionWith(UsedByMenu());
            bool synced = layers.Any(l => l.syncedLayerIndex >= 0);
            int before;
            do
            {
                before = needed.Count + kept.Count;
                for (int i = 0; i < layers.Length; i++)
                {
                    if (!synced && !kept.Contains(i) && layers[i].stateMachine != null && !Machines(layers[i].stateMachine).Any(Matters)) continue;
                    kept.Add(i);
                    if (layers[i].stateMachine != null) foreach (var machine in Machines(layers[i].stateMachine)) Needs(machine);
                }
            }
            while (needed.Count + kept.Count != before);
        }

        internal static IEnumerable<AnimatorStateMachine> Machines(AnimatorStateMachine machine)
        {
            return new[] { machine }.Concat(machine.stateMachines.SelectMany(m => Machines(m.stateMachine)));
        }

        bool Matters(AnimatorStateMachine machine)
        {
            return machine.behaviours.Any(Runs) || machine.states.Any(s => s.state.behaviours.Any(Runs) || Matters(s.state.motion));
        }

        // VRChat's scripts, such as parameter drivers, are missing in this project. Unity can still list them, but they do nothing.
        static bool Runs(StateMachineBehaviour behaviour)
        {
            return behaviour != null && behaviour.GetType() != typeof(StateMachineBehaviour) && MonoScript.FromScriptableObject(behaviour) != null;
        }

        bool Matters(Motion motion)
        {
            var clip = motion as AnimationClip;
            if (clip != null) return IsVisible(clip) || written[clip].Overlaps(needed);
            var tree = motion as BlendTree;
            return tree != null && tree.children.Any(c => Matters(c.motion));
        }

        bool IsVisible(AnimationClip clip)
        {
            bool result;
            if (visible.TryGetValue(clip, out result)) return result;
            var sets = new HashSet<string>();
            foreach (var binding in AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
            {
                if (binding.type == typeof(Animator) && binding.path.Length == 0 && parameters.Contains(binding.propertyName)) sets.Add(binding.propertyName);
                else if (!result && Changes(binding)) result = true;
            }
            if (AnimationUtility.GetAnimationEvents(clip).Length > 0) result = true;
            visible.Add(clip, result);
            written.Add(clip, sets);
            return result;
        }

        // Whether an animated property still exists and can be noticed.
        bool Changes(EditorCurveBinding binding)
        {
            if (binding.type == typeof(Animator) && binding.path.Length == 0) return true; // the pose of the body
            if (binding.type == null) return false; // a script that is not in this project
            var target = AnimationUtility.GetAnimatedObject(avatar, binding);
            if (target == null) return false;

            var item = target as GameObject;
            if (item != null) return item == avatar || HasParts(item.transform);
            var transform = target as Transform;
            if (transform != null) return bones.Contains(transform) || transform.GetComponentsInChildren<Transform>(true).Any(bones.Contains) || HasParts(transform);

            var skinned = target as SkinnedMeshRenderer;
            if (skinned != null && binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                return skinned.sharedMesh != null && skinned.sharedMesh.GetBlendShapeIndex(binding.propertyName.Substring("blendShape.".Length)) >= 0;
            return true;
        }

        // An empty object, such as the target of an old constraint, can be switched or moved without anyone noticing.
        static bool HasParts(Transform root)
        {
            return root.GetComponentsInChildren<Component>(true).Any(c => c != null && !(c is Transform));
        }

        // ---------- Which parameters that needs ----------

        void Needs(AnimatorStateMachine machine)
        {
            Needs(machine.anyStateTransitions);
            Needs(machine.entryTransitions);
            foreach (var child in machine.stateMachines) Needs(machine.GetStateMachineTransitions(child.stateMachine));
            foreach (var state in machine.states.Select(s => s.state))
            {
                Needs(state.transitions);
                if (state.speedParameterActive) needed.Add(state.speedParameter);
                if (state.timeParameterActive) needed.Add(state.timeParameter);
                if (state.mirrorParameterActive) needed.Add(state.mirrorParameter);
                if (state.cycleOffsetParameterActive) needed.Add(state.cycleOffsetParameter);
                Needs(state.motion);
            }
        }

        void Needs(IEnumerable<AnimatorTransitionBase> transitions)
        {
            needed.UnionWith(transitions.SelectMany(t => t.conditions).Select(c => c.parameter));
        }

        void Needs(Motion motion)
        {
            var tree = motion as BlendTree;
            if (tree == null) return;
            bool trims = CanTrim(tree);
            if (tree.blendType != BlendTreeType.Direct) needed.Add(tree.blendParameter);
            if (tree.blendType != BlendTreeType.Direct && tree.blendType != BlendTreeType.Simple1D) needed.Add(tree.blendParameterY);
            foreach (var child in tree.children)
            {
                if (trims && !Matters(child.motion)) continue;
                if (tree.blendType == BlendTreeType.Direct) needed.Add(child.directBlendParameter);
                Needs(child.motion);
            }
        }

        // VRCFury puts many toggles side by side in one direct blend tree. There, each child stands on its own.
        bool CanTrim(BlendTree tree)
        {
            if (tree.blendType != BlendTreeType.Direct || AssetDatabase.GetAssetPath(tree) != controllerPath) return false;
            var normalized = new SerializedObject(tree).FindProperty("m_NormalizedBlendValues");
            return normalized != null && !normalized.boolValue;
        }

        // Every text in Somnium's animation settings, since the menu refers to parameters by name.
        IEnumerable<string> UsedByMenu()
        {
            var main = ToolkitWindow.FindMainAnimator(avatar);
            if (main == null) yield break;
            var property = main.serializedObject.GetIterator();
            while (property.Next(true))
                if (property.propertyType == SerializedPropertyType.String && parameters.Contains(property.stringValue)) yield return property.stringValue;
        }

        // ---------- Doing it ----------

        string Finish(bool apply, out int leftovers)
        {
            var layers = controller.layers;
            var goneLayers = layers.Where((l, i) => !kept.Contains(i)).Select(l => l.name).ToList();
            var gone = controller.parameters.Where(p => !needed.Contains(p.name)).Select(p => p.name).ToList();
            var trees = Trees(layers.Where((l, i) => kept.Contains(i)));
            int parts = trees.Sum(t => t.children.Count(c => !Matters(c.motion)));

            var log = new StringBuilder(apply ? "CLEAN UP TOGGLES: " : "CLEAN UP TOGGLES, PREVIEW (nothing changed): ");
            log.AppendLine(avatar.name).AppendLine("Animator: " + controllerPath);
            log.AppendLine("Parameters: " + parameters.Count + " -> " + (parameters.Count - gone.Count));
            log.AppendLine("Layers: " + layers.Length + " -> " + (layers.Length - goneLayers.Count));
            if (parts > 0) log.AppendLine("Leftover parts inside the remaining layers: " + parts);
            if (layers.Any(l => l.syncedLayerIndex >= 0)) log.AppendLine("No layers can be removed, because some of them are synced with each other.");
            leftovers = gone.Count + goneLayers.Count + parts;
            if (leftovers == 0) return log.AppendLine("Nothing to clean up.").ToString();

            if (apply) Apply(goneLayers.Count, gone, trees, log);
            log.AppendLine().AppendLine("Parameters that no longer do anything:").AppendLine("  " + string.Join("\n  ", gone.OrderBy(n => n)));
            log.AppendLine().AppendLine("Layers that no longer do anything:").AppendLine("  " + string.Join("\n  ", goneLayers));
            return log.ToString();
        }

        List<BlendTree> Trees(IEnumerable<AnimatorControllerLayer> layers)
        {
            var found = new HashSet<BlendTree>();
            foreach (var state in layers.Where(l => l.stateMachine != null).SelectMany(l => Machines(l.stateMachine)).SelectMany(m => m.states)) Collect(state.state.motion, found);
            return found.Where(t => CanTrim(t) && t.children.Any(c => Matters(c.motion))).ToList();
        }

        static void Collect(Motion motion, HashSet<BlendTree> found)
        {
            var tree = motion as BlendTree;
            if (tree != null && found.Add(tree)) foreach (var child in tree.children) Collect(child.motion, found);
        }

        void Apply(int layerCount, List<string> gone, List<BlendTree> trees, StringBuilder log)
        {
            AssetDatabase.SaveAssets();
            if (!AssetDatabase.IsValidFolder(OutputParent)) AssetDatabase.CreateFolder("Assets", "AnimatorCleanup");
            string backup = AssetDatabase.GenerateUniqueAssetPath(OutputParent + "/" + controller.name + " backup.controller");
            if (!AssetDatabase.CopyAsset(controllerPath, backup)) throw new IOException("Couldn't back up the animator, so nothing was changed.");

            var working = WorkingClips();
            try
            {
                foreach (var tree in trees)
                {
                    var children = tree.children;
                    var left = children.Where(c => Matters(c.motion)).ToArray();
                    if (left.Length == children.Length) continue;
                    tree.children = left;
                    EditorUtility.SetDirty(tree);
                }
                for (int i = controller.layers.Length - 1; i > 0; i--) if (!kept.Contains(i)) controller.RemoveLayer(i);
                var names = new HashSet<string>(gone);
                controller.parameters = controller.parameters.Where(p => !names.Contains(p.name)).ToArray();
                EditorUtility.SetDirty(controller);

                var lost = working.Except(WorkingClips()).ToList();
                if (lost.Count > 0) throw new InvalidOperationException(lost.Count + " working animations would be lost, such as " + lost[0].name + ".");
                AssetDatabase.SaveAssets();
            }
            catch (Exception e)
            {
                // The file on disk gets the backup's content and keeps its own id, so everything that uses it stays connected.
                AssetDatabase.SaveAssets();
                File.Copy(backup, controllerPath, true);
                AssetDatabase.ImportAsset(controllerPath, ImportAssetOptions.ForceUpdate);
                var restored = AssetDatabase.LoadMainAssetAtPath(controllerPath);
                if (restored != null)
                {
                    restored.name = Path.GetFileNameWithoutExtension(controllerPath);
                    EditorUtility.SetDirty(restored);
                    AssetDatabase.SaveAssets();
                }
                throw new InvalidOperationException("The animator was put back as it was. " + e.Message, e);
            }
            log.AppendLine("Working animations: " + working.Count + ", all still there");
            log.AppendLine("Backup: " + backup);
        }

        HashSet<AnimationClip> WorkingClips()
        {
            var clips = new HashSet<AnimationClip>();
            foreach (var state in controller.layers.Where(l => l.stateMachine != null).SelectMany(l => Machines(l.stateMachine)).SelectMany(m => m.states)) Clips(state.state.motion, clips);
            return new HashSet<AnimationClip>(clips.Where(IsVisible));
        }

        static void Clips(Motion motion, HashSet<AnimationClip> found)
        {
            var clip = motion as AnimationClip;
            if (clip != null) found.Add(clip);
            var tree = motion as BlendTree;
            if (tree != null) foreach (var child in tree.children) Clips(child.motion, found);
        }
    }
}
