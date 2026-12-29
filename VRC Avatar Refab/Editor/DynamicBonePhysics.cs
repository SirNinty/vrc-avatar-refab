// Part of step 5 of VRC Avatar Refab: PhysBone settings as Dynamic Bone.
// It finds Dynamic Bone by name, so the toolkit also compiles without it. Made with Dynamic Bone 1.3.4.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal class DynamicBonePhysics : PhysicsSystem
    {
        internal const int MaxComponents = 50, MaxBones = 256, MaxColliders = 64, MaxChecks = 320; // from Somnium's documentation, except MaxBones: its upload check allows 320, but the game stops at 256 (from AvatarForge)

        static readonly Type BoneType = Find("DynamicBone"), ColliderType = Find("DynamicBoneCollider"), PlaneType = Find("DynamicBonePlaneCollider");

        // "Roots" lets one component move several chains. Dynamic Bone has it since version 1.3.
        public static bool Available { get { return BoneType != null && ColliderType != null && PlaneType != null && BoneType.GetField("m_Roots") != null; } }

        public override string Name { get { return "Dynamic Bone"; } }
        public override string Prefix { get { return "DB_"; } }
        public override bool CanIgnore { get { return true; } }
        public override bool CanKeepInside { get { return true; } }
        public override bool PushesAtRest { get { return true; } }
        public override int CheckLimit { get { return MaxChecks; } }
        public override int ComponentLimit { get { return MaxComponents; } }
        public override int CountChain(Transform start, HashSet<Transform> ignore) { return CountFrom(start, ignore); }

        static Type Find(string name)
        {
            return AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null && typeof(MonoBehaviour).IsAssignableFrom(t));
        }

        public override void AddPhysics(GameObject on, PhysicsPage.Group group, List<Component> colliders, float size)
        {
            var from = group.Settings;
            var to = new SerializedObject(on.AddComponent(BoneType));
            // Dynamic Bone measures its radius and forces in the scale of the object it is on.
            float own = Mathf.Max(Mathf.Abs(on.transform.lossyScale.x), 0.00001f);

            Fill(to.FindProperty("m_Roots"), group.Starts);
            Fill(to.FindProperty("m_Exclusions"), group.Ignore);
            Fill(to.FindProperty("m_Colliders"), colliders);

            float elasticity = Elasticity(from.Pull);
            to.FindProperty("m_Elasticity").floatValue = elasticity;
            to.FindProperty("m_Damping").floatValue = Damping(elasticity, from.Spring);
            to.FindProperty("m_Inert").floatValue = Mathf.Clamp(from.Immobile, 0f, 0.8f); // at 1 nothing swings at all
            to.FindProperty("m_Radius").floatValue = group.Radius * size / own;
            if (group.Thickness != null) to.FindProperty("m_RadiusDistrib").animationCurveValue = group.Thickness;
            else if (from.RadiusCurve != null && from.RadiusCurve.length > 1) to.FindProperty("m_RadiusDistrib").animationCurveValue = from.RadiusCurve;

            // Dynamic Bone's stiffness is really an angle limit, so PhysBone limits carry over through it.
            float angle = PhysicsPage.Angle(from);
            float least = Mathf.Clamp01(from.Stiffness) * 0.5f;
            bool curved = from.Limit != 0 && from.AngleCurve != null && from.AngleCurve.length > 1;
            to.FindProperty("m_Stiffness").floatValue = curved ? 1f : Mathf.Max(least, Stiffness(angle));
            if (curved)
                to.FindProperty("m_StiffnessDistrib").animationCurveValue = new AnimationCurve(Bends(group).Select(b => new Keyframe(b.Key / 1000f, Mathf.Max(least, Stiffness(b.Value)))).ToArray());

            // "Gravity" is cancelled in the pose the avatar starts in, as with a gravity falloff of 1. "Force" always pulls.
            var pull = Vector3.down * (GravityForce(from.Gravity, elasticity, BoneLength(group)) / own);
            to.FindProperty("m_Gravity").vector3Value = pull * Mathf.Clamp01(from.GravityFalloff);
            to.FindProperty("m_Force").vector3Value = pull * (1f - Mathf.Clamp01(from.GravityFalloff));
            to.ApplyModifiedPropertiesWithoutUndo();
        }

        public override Component AddCollider(GameObject on, int kind, float radius, float height, bool inside)
        {
            var collider = on.AddComponent(kind == 2 ? PlaneType : ColliderType);
            var to = new SerializedObject(collider);
            to.FindProperty("m_Direction").intValue = 1; // Y
            to.FindProperty("m_Bound").intValue = inside ? 1 : 0;
            if (kind != 2)
            {
                to.FindProperty("m_Radius").floatValue = radius;
                to.FindProperty("m_Height").floatValue = kind == 1 ? height : 0f;
            }
            to.ApplyModifiedPropertiesWithoutUndo();
            return collider;
        }

        public override void Report(Transform root, StringBuilder log, List<string> warnings)
        {
            var all = root.GetComponentsInChildren(BoneType, true);
            Total("Dynamic Bone components", all.Length, MaxComponents, log, warnings);
            Total("Dynamic Bone moving bones", all.Sum(b => CountAll(b)), MaxBones, log, warnings);
            Total("Dynamic Bone colliders", root.GetComponentsInChildren(ColliderType, true).Length + root.GetComponentsInChildren(PlaneType, true).Length, MaxColliders, log, warnings);
            Total("Dynamic Bone collision checks", all.Sum(b => CountBones(b) * CountColliders(b)), MaxChecks, log, warnings);
        }

        // ---- PhysBone settings in Dynamic Bone's terms. Every step of its simulation is 1/60 of a second. ----

        // How much of the way back to its place a bone moves in one step.
        internal static float Elasticity(float pull)
        {
            return Mathf.Clamp(pull * 0.5f, 0.01f, 1f);
        }

        // A spring of 0 comes to rest without swinging past, and a spring of 1 keeps bouncing.
        internal static float Damping(float elasticity, float spring)
        {
            return Mathf.Lerp(Mathf.Min(0.9f, 2f * Mathf.Sqrt(elasticity)), 0.05f, Mathf.Clamp01(spring));
        }

        // Dynamic Bone keeps the end of a bone within 2 x length x (1 - stiffness) of its place. That distance is 2 x length x sin(angle / 2).
        internal static float Stiffness(float angle)
        {
            return 1f - Mathf.Sin(Mathf.Clamp(angle, 0f, 180f) * 0.5f * Mathf.Deg2Rad);
        }

        // How far each bone may bend, by its place along the chain (0 to 1000). Dynamic Bone stores the limit on the next bone, and measures it
        // from the resting pose. Without this, a fringe of two bones would get the loose end of the curve instead of its stiff start.
        static SortedDictionary<int, float> Bends(PhysicsPage.Group group)
        {
            var bends = new SortedDictionary<int, float>();
            foreach (var start in group.Starts)
            {
                float longest = PhysicsPage.Longest(start, group.Ignore);
                if (longest > 0f) AddBends(start, 0f, 0f, longest, group, bends);
            }
            if (bends.Count == 0) bends[0] = PhysicsPage.Angle(group.Settings);
            return bends;
        }

        static void AddBends(Transform bone, float length, float before, float longest, PhysicsPage.Group group, SortedDictionary<int, float> bends)
        {
            foreach (var child in bone.Cast<Transform>().Where(c => !group.Ignore.Contains(c)))
            {
                float end = length + Vector3.Distance(bone.position, child.position), together, other;
                float bend = PhysicsPage.Bend(group.Settings, before, length / longest, end / longest, out together);
                int place = Mathf.RoundToInt(end / longest * 1000f);
                bends[place] = bends.TryGetValue(place, out other) ? Mathf.Min(other, bend) : bend;
                AddBends(child, end, together, longest, group, bends);
            }
        }

        // The force that holds a level bone about "gravity" of the way down, against the elasticity.
        internal static float GravityForce(float gravity, float elasticity, float length)
        {
            return gravity * elasticity * length;
        }

        static float BoneLength(PhysicsPage.Group group)
        {
            var lengths = group.Starts.SelectMany(s => s.GetComponentsInChildren<Transform>(true).Where(t => t != s)).Select(t => Vector3.Distance(t.position, t.parent.position)).ToList();
            return lengths.Count == 0 ? 0f : lengths.Average();
        }

        // ---- Counting, also for step 9 ----

        internal static int CountBones(Component bone)
        {
            var from = new SerializedObject(bone);
            var skip = new HashSet<Transform>(Items(from.FindProperty("m_Exclusions")));
            var roots = new HashSet<Transform>(Items(from.FindProperty("m_Roots")));
            var root = from.FindProperty("m_Root") != null ? from.FindProperty("m_Root").objectReferenceValue as Transform : null;
            if (root != null) roots.Add(root);
            return roots.Sum(r => CountFrom(r, skip));
        }

        // The way the game counts, which includes excluded bones.
        internal static int CountAll(Component bone)
        {
            var from = new SerializedObject(bone);
            var roots = new HashSet<Transform>(Items(from.FindProperty("m_Roots")));
            var root = from.FindProperty("m_Root") != null ? from.FindProperty("m_Root").objectReferenceValue as Transform : null;
            if (root != null) roots.Add(root);
            return roots.Sum(r => CountFrom(r, new HashSet<Transform>()));
        }

        internal static int CountColliders(Component bone)
        {
            return Items(new SerializedObject(bone).FindProperty("m_Colliders")).Count();
        }

        static int CountFrom(Transform bone, HashSet<Transform> skip)
        {
            return 1 + bone.Cast<Transform>().Where(c => !skip.Contains(c)).Sum(c => CountFrom(c, skip));
        }

        static IEnumerable<Transform> Items(SerializedProperty list)
        {
            if (list == null || !list.isArray) yield break;
            for (int i = 0; i < list.arraySize; i++)
            {
                var item = list.GetArrayElementAtIndex(i).objectReferenceValue as Component;
                if (item != null) yield return item.transform;
            }
        }

        static void Fill(SerializedProperty list, IEnumerable<Component> items)
        {
            list.ClearArray();
            foreach (var item in items)
            {
                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = item;
            }
        }
    }
}
