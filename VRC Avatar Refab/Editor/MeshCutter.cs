// Works out what deleting meshes does to the rest of an avatar, and deletes them. Used by step 2.
//
// An object is only deleted when nothing that stays needs it. If it holds another mesh, or is a bone of one,
// just the mesh is taken off and the object stays.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal class CutPlan
    {
        internal class Item
        {
            public GameObject Object;
            public string Path;
            public string Kept;   // why the object has to stay, or null when it is deleted
            public string Inside; // what else is deleted with it, or ""
        }

        // The object around deleted meshes, when none of the meshes that stay need it.
        internal class Group
        {
            public GameObject Object;
            public string Path;
            public string Inside;
            public bool Chosen;
            public bool Leftover; // never had a mesh, or lost it earlier
        }

        internal readonly List<Item> Items = new List<Item>();
        internal readonly List<Group> Groups = new List<Group>();
        internal readonly List<string> Users = new List<string>();   // parts that stay, but point to something deleted
        internal readonly List<string> Options = new List<string>(); // animations that will show nothing
        internal int LooseBones;                                     // bones that only the deleted meshes used

        GameObject avatar;

        internal bool IsStale { get { return avatar == null || Items.Any(i => i.Object == null) || Groups.Any(g => g.Object == null); } }

        internal static CutPlan Make(GameObject avatar, AnimatorController controller, IEnumerable<GameObject> cuts)
        {
            var plan = new CutPlan { avatar = avatar };
            var root = avatar.transform;
            var cut = new HashSet<Transform>(cuts.Where(c => c != null).Select(c => c.transform));
            var renderers = avatar.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToList();
            var staying = renderers.Where(r => !cut.Contains(r.transform)).ToList();

            // Everything the remaining meshes and the skeleton need, with all the objects above them.
            var meshes = WithParents(staying.Select(r => r.transform), root);
            var bones = WithParents(staying.OfType<SkinnedMeshRenderer>().SelectMany(Bones).Concat(Skeleton(avatar)), root);
            Func<Transform, bool> needed = t => t == root || meshes.Contains(t) || bones.Contains(t);

            var tops = new List<Transform>();
            foreach (var t in cut.OrderBy(t => PathOf(root, t)))
            {
                var item = new Item { Object = t.gameObject, Path = PathOf(root, t), Inside = "" };
                plan.Items.Add(item);
                if (needed(t))
                {
                    item.Kept = t == root ? "it is the avatar itself" : meshes.Contains(t) ? "another mesh is inside it" : "it is a bone, or has one inside it";
                    continue;
                }
                item.Inside = Contents(t, cut);
                var top = t;
                while (top.parent != null && !needed(top.parent)) top = top.parent;
                if (top != t && !cut.Contains(top) && !tops.Contains(top)) tops.Add(top);
            }

            var leftovers = root.Cast<Transform>().Where(t => !needed(t) && !cut.Contains(t) && !tops.Contains(t) && IsLeftover(t)).ToList();
            var users = FindUsers(avatar, plan.Items.Where(i => i.Kept == null).Select(i => i.Object.transform).Concat(tops).Concat(leftovers).ToList(), cut);
            leftovers.RemoveAll(t => users.Any(u => u.Value.IsChildOf(t)));
            foreach (var top in tops)
            {
                string inside = Contents(top, cut);
                // Ticked for you only when there is nothing in it but the deleted meshes.
                plan.Groups.Add(new Group { Object = top.gameObject, Path = PathOf(root, top), Inside = inside, Chosen = inside.Length == 0 && !users.Any(u => u.Value.IsChildOf(top)) });
            }
            plan.Groups.AddRange(leftovers.Select(t => new Group { Object = t.gameObject, Path = PathOf(root, t), Inside = Contents(t, cut), Leftover = true }));
            plan.Users.AddRange(users.Select(u => u.Key));
            plan.LooseBones = renderers.OfType<SkinnedMeshRenderer>().Where(r => cut.Contains(r.transform)).SelectMany(Bones).Distinct().Count(b => !needed(b));
            if (controller != null) plan.FindOptions(controller, new HashSet<Transform>(staying.Select(r => r.transform)), cut);
            return plan;
        }

        // Returns how many meshes went. One Ctrl+Z brings everything back.
        internal int Delete()
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Delete meshes");
            int group = Undo.GetCurrentGroup();
            int count = Items.Count;
            foreach (var item in Items.Where(i => i.Kept != null && i.Object != null))
            {
                // Cloth has to go first, because it needs the mesh.
                foreach (var cloth in item.Object.GetComponents<Cloth>()) Undo.DestroyObjectImmediate(cloth);
                foreach (var renderer in item.Object.GetComponents<Renderer>().Where(r => r is SkinnedMeshRenderer || r is MeshRenderer)) Undo.DestroyObjectImmediate(renderer);
                foreach (var filter in item.Object.GetComponents<MeshFilter>()) Undo.DestroyObjectImmediate(filter);
            }
            // An object can be gone already, together with the one around it.
            foreach (var target in Groups.Where(g => g.Chosen).Select(g => g.Object).Concat(Items.Where(i => i.Kept == null).Select(i => i.Object)))
                if (target != null) Undo.DestroyObjectImmediate(target);
            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkSceneDirty(avatar.scene);
            return count;
        }

        internal string Report()
        {
            var text = new StringBuilder("What deleting the cut meshes changes\n");
            foreach (var item in Items)
                text.AppendLine((item.Kept == null ? "delete | " : "mesh only | ") + item.Path + (item.Kept != null ? " | stays because " + item.Kept : item.Inside.Length > 0 ? " | with " + item.Inside : ""));
            foreach (var group in Groups)
                text.AppendLine((group.Chosen ? "delete " : "keep ") + (group.Leftover ? "leftover | " : "group | ") + group.Path + (group.Inside.Length > 0 ? " | also has " + group.Inside : " | nothing else in it"));
            foreach (string user in Users) text.AppendLine("still used | " + user);
            if (Options.Count > 0) text.AppendLine("toggle options that will show nothing | " + string.Join(", ", Options));
            if (LooseBones > 0) text.AppendLine("bones no mesh will use | " + LooseBones);
            return text.ToString();
        }

        static IEnumerable<Transform> Bones(SkinnedMeshRenderer renderer)
        {
            return renderer.bones.Concat(new[] { renderer.rootBone }).Where(b => b != null);
        }

        static IEnumerable<Transform> Skeleton(GameObject avatar)
        {
            var animator = avatar.GetComponent<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman) return new Transform[0];
            // From the names in the rig, because Animator.GetBoneTransform doesn't answer for an avatar that is switched off.
            var names = new HashSet<string>(animator.avatar.humanDescription.human.Select(h => h.boneName));
            return avatar.GetComponentsInChildren<Transform>(true).Where(t => names.Contains(t.name));
        }

        // Nothing but empty objects, sounds, particles and lights. Anything with a script or a collider may still have a job.
        static bool IsLeftover(Transform top)
        {
            return top.name != AnimatorConnect.HelperName && top.GetComponentsInChildren<Component>(true)
                .All(c => c == null || c is Transform || c is AudioSource || c is ParticleSystem || c is ParticleSystemRenderer || c is Light);
        }

        static HashSet<Transform> WithParents(IEnumerable<Transform> targets, Transform root)
        {
            var all = new HashSet<Transform>();
            foreach (var target in targets)
                for (var t = target; t != null && t != root && all.Add(t); t = t.parent) { }
            return all;
        }

        static string PathOf(Transform root, Transform t)
        {
            return t == root ? t.name : AnimationUtility.CalculateTransformPath(t, root);
        }

        // Components below an object, other than the meshes that are cut anyway.
        static string Contents(Transform top, HashSet<Transform> cut)
        {
            return string.Join(", ", top.GetComponentsInChildren<Component>(true)
                .Where(c => c != null && !(c is Transform) && !(cut.Contains(c.transform) && (c is Renderer || c is MeshFilter)) && !(c is ParticleSystemRenderer))
                .GroupBy(c => ObjectNames.NicifyVariableName(c.GetType().Name))
                .OrderByDescending(g => g.Count())
                .Select(g => g.Count() + " x " + g.Key));
        }

        // Scripts and settings outside the deleted objects that point to something in them, such as eye tracking or a collider list.
        static List<KeyValuePair<string, Transform>> FindUsers(GameObject avatar, List<Transform> deleted, HashSet<Transform> cut)
        {
            var found = new List<KeyValuePair<string, Transform>>();
            var gone = new HashSet<Transform>(deleted.SelectMany(d => d.GetComponentsInChildren<Transform>(true)));
            foreach (var component in avatar.GetComponentsInChildren<Component>(true))
            {
                if (component == null || component is Transform || component is Renderer || gone.Contains(component.transform)) continue;
                var seen = new HashSet<Transform>();
                using (var data = new SerializedObject(component))
                {
                    var property = data.GetIterator();
                    while (property.Next(true))
                    {
                        if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                        var value = property.objectReferenceValue;
                        var target = value is GameObject ? ((GameObject)value).transform : value is Component ? ((Component)value).transform : null;
                        if (target == null || target == component.transform || !seen.Add(target)) continue;
                        // On an object that stays, only its mesh goes.
                        if (!gone.Contains(target) && !(cut.Contains(target) && value is Renderer)) continue;
                        found.Add(new KeyValuePair<string, Transform>(
                            ObjectNames.NicifyVariableName(component.GetType().Name) + " on " + component.name + " uses " + target.name, target));
                    }
                }
            }
            return found;
        }

        // Animations that switch on a deleted mesh and none of the meshes that stay.
        void FindOptions(AnimatorController controller, HashSet<Transform> staying, HashSet<Transform> cut)
        {
            var root = avatar.transform;
            var targets = new Dictionary<string, Transform>();
            foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
            {
                bool showsCut = false, showsOther = false;
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    bool active = binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive";
                    bool enabled = typeof(Renderer).IsAssignableFrom(binding.type) && binding.propertyName == "m_Enabled";
                    if (!active && !enabled) continue;
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    if (curve == null || curve.length == 0 || curve[curve.length - 1].value < 0.5f) continue;
                    Transform target;
                    if (!targets.TryGetValue(binding.path, out target)) targets.Add(binding.path, target = root.Find(binding.path));
                    if (target == null) continue;
                    var shown = target.GetComponentsInChildren<Renderer>(true);
                    if (shown.Any(r => staying.Contains(r.transform))) showsOther = true;
                    else if (shown.Any(r => cut.Contains(r.transform))) showsCut = true;
                }
                if (showsCut && !showsOther) Options.Add(clip.name);
            }
            Options.Sort();
        }
    }
}
