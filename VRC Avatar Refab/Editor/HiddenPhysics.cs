// Part of step 5 of VRC Avatar Refab: physics on parts that a toggle hides by shrinking their bones to nothing.
//
// Many avatars switch hairstyles, ears and tails this way. VRChat's PhysBones cope with a bone of size 0, or the avatar switched
// them off too. MagicaCloth and Dynamic Bone don't: the bones lose their shape, and stay broken when the part is shown again.
// So the physics of such a part gets an object of its own, and the animations that shrink the part switch that object off.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal class HiddenPhysics
    {
        const float Nothing = 0.001f; // a size this small counts as hidden
        static readonly string[] Axes = { "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z" };

        readonly Transform root;
        readonly List<AnimationClip> clips;
        readonly Dictionary<Transform, List<AnimationClip>> sizes = new Dictionary<Transform, List<AnimationClip>>(); // bones that some animation shrinks to nothing
        readonly Dictionary<Transform, Transform> switches = new Dictionary<Transform, Transform>();
        readonly HashSet<Transform> startHidden = new HashSet<Transform>();
        readonly List<string> resized = new List<string>();

        public HiddenPhysics(Transform root, IEnumerable<AnimationClip> all)
        {
            this.root = root;
            clips = all.Where(c => c != null && AssetDatabase.GetAssetPath(c).StartsWith("Assets/", StringComparison.Ordinal)).Distinct().ToList();
            var found = new Dictionary<string, List<AnimationClip>>();
            foreach (var clip in clips)
                foreach (string path in AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Transform) && Axes.Contains(b.propertyName)).Select(b => b.path).Distinct())
                {
                    if (!found.ContainsKey(path)) found.Add(path, new List<AnimationClip>());
                    found[path].Add(clip);
                }
            foreach (var pair in found)
            {
                var bone = root.Find(pair.Key);
                if (bone == null || bone == root) continue;
                bool hides = pair.Value.Any(c => Keys(c, pair.Key).Any(k => k.Value.magnitude < Nothing));
                bool shows = pair.Value.Any(c => Keys(c, pair.Key).Any(k => k.Value.magnitude >= Nothing));
                bool hiddenNow = bone.localScale.magnitude < Nothing;
                if (hides || shows && hiddenNow) sizes.Add(bone, pair.Value);
            }
        }

        // Takes out the switches that an earlier run added. Copies of an avatar can share their animations, so it leaves the ones that another copy still uses.
        public int Clear()
        {
            var others = root.gameObject.scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Animator>(true)).Select(a => a.transform).Where(t => t != root).ToList();
            int cleared = 0;
            foreach (var clip in clips)
            {
                var old = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(GameObject) && b.path.Split('/').Any(n => n.StartsWith("MC_While_") || n.StartsWith("DB_While_")) && !others.Any(o => o.Find(b.path) != null)).ToList();
                if (old.Count == 0) continue;
                Undo.RegisterCompleteObjectUndo(clip, "Physics of hidden parts");
                foreach (var binding in old) AnimationUtility.SetEditorCurve(clip, binding, null);
                EditorUtility.SetDirty(clip);
                cleared++;
            }
            return cleared;
        }

        // The physics takes its shape from the avatar as it stands in the scene, so parts that are hidden there get their real size first.
        public void Unhide(Transform start)
        {
            foreach (var bone in Above(start).Where(b => b.localScale.magnitude < Nothing))
            {
                string path = AnimationUtility.CalculateTransformPath(bone, root);
                var keys = sizes[bone].SelectMany(c => Keys(c, path)).Select(k => k.Value).ToList();
                // An animator goes back to the scene's size when nothing animates it. Only change that if the animations also do the hiding.
                if (!keys.Any(k => k.magnitude < Nothing)) startHidden.Add(bone);
                else
                {
                    Undo.RecordObject(bone, "Show hidden part");
                    bone.localScale = keys.OrderByDescending(k => k.magnitude).First();
                    if (bone.localScale.magnitude < Nothing) bone.localScale = Vector3.one;
                    resized.Add(bone.name);
                }
            }
        }

        // The object that has to hold the physics of this bone. It sits in "holder", with one level for each bone that can hide it.
        public Transform SwitchFor(Transform start, Transform holder, Func<string, Transform, Transform> make, string prefix)
        {
            foreach (var bone in Above(start))
            {
                // A bone can need a switch in more than one place, so the search is by place and name.
                string name = prefix + "While_" + bone.name;
                var known = holder.Cast<Transform>().FirstOrDefault(t => switches.ContainsKey(t) && switches[t] == bone);
                for (int i = 2; known == null && holder.Find(name) != null; i++) name = prefix + "While_" + bone.name + "_" + i;
                holder = known != null ? known : make(name, holder);
                switches[holder] = bone;
            }
            return holder;
        }

        public string Key(Transform start)
        {
            return string.Join(",", Above(start).Select(b => b.GetInstanceID().ToString()));
        }

        // Makes every animation that sizes a bone also switch its physics.
        public void Connect(StringBuilder log, List<string> warnings)
        {
            var changed = new HashSet<AnimationClip>();
            foreach (var pair in switches)
            {
                string target = AnimationUtility.CalculateTransformPath(pair.Key, root), path = AnimationUtility.CalculateTransformPath(pair.Value, root);
                foreach (var clip in sizes[pair.Value])
                {
                    var keys = Keys(clip, path).Select(k => new Keyframe(k.Key, k.Value.magnitude < Nothing ? 0f : 1f, float.PositiveInfinity, float.PositiveInfinity)).ToArray();
                    if (keys.Length == 0) continue;
                    if (changed.Add(clip)) Undo.RegisterCompleteObjectUndo(clip, "Physics of hidden parts");
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(target, typeof(GameObject), "m_IsActive"), new AnimationCurve(keys));
                    EditorUtility.SetDirty(clip);
                }
                if (startHidden.Contains(pair.Value)) pair.Key.gameObject.SetActive(false);
            }
            if (switches.Count == 0) return;
            AssetDatabase.SaveAssets();
            log.AppendLine("Physics that switches off while its part is hidden: " + string.Join(", ", switches.Values.Select(b => b.name).Distinct()) + " (in " + changed.Count + " animations)");
            if (resized.Count > 0)
                log.AppendLine("Now visible in the Scene view, because the physics needs their real size: " + string.Join(", ", resized.Distinct()) + ". The toggles still hide them in Play mode and in Somnium.");
            if (startHidden.Count > 0)
                warnings.Add("Hidden at the start, so check that these move when you switch them on: " + string.Join(", ", startHidden.Select(b => b.name)));
        }

        // The bones that can hide this one, from the outside in.
        List<Transform> Above(Transform start)
        {
            var above = new List<Transform>();
            for (var t = start; t != null && t != root; t = t.parent) if (sizes.ContainsKey(t)) above.Insert(0, t);
            return above;
        }

        // The size at every moment where one of its axes has a key.
        static List<KeyValuePair<float, Vector3>> Keys(AnimationClip clip, string path)
        {
            var axes = Axes.Select(a => AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), a))).ToArray();
            return axes.Where(c => c != null).SelectMany(c => c.keys).Select(k => k.time).Distinct().OrderBy(t => t)
                .Select(t => new KeyValuePair<float, Vector3>(t, new Vector3(At(axes[0], t), At(axes[1], t), At(axes[2], t)))).ToList();
        }

        static float At(AnimationCurve curve, float time)
        {
            return curve == null || curve.length == 0 ? 1f : curve.Evaluate(time);
        }
    }
}
