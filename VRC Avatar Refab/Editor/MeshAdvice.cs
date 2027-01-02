// Spots meshes that are unlikely to work in Somnium, for step 2. It only gives advice and changes nothing.
//
// Somnium's converter leaves VRChat's scripts and constraints behind, so there is nothing left on the object to read.
// What gives these meshes away is where they are: a mesh that no bone moves was held in place by one of those scripts.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal enum AdviceKind { None, Check, Attach, Cut }

    internal class MeshAdvice
    {
        internal static readonly MeshAdvice Nothing = new MeshAdvice(AdviceKind.None, "", "");

        const int EffectTriangles = 500; // effects are usually flat shapes with a special shader
        static readonly string[] EffectWords = { "contact", "particle", "world" };

        internal readonly AdviceKind Kind;
        internal readonly string Label;
        internal readonly string Reason;

        MeshAdvice(AdviceKind kind, string label, string reason)
        {
            Kind = kind;
            Label = label;
            Reason = reason;
        }

        internal static Dictionary<Renderer, MeshAdvice> For(GameObject avatar, IEnumerable<Renderer> meshes, Func<Renderer, long> triangles)
        {
            var list = meshes.ToList();
            var root = avatar.transform;
            var hips = FindHips(avatar);
            var materials = list.SelectMany(r => r.sharedMaterials).Where(m => m != null && m.shader != null).Distinct().ToList();
            // On an avatar made with Poiyomi or lilToon, Somnium's converter gives Unity's plain shader to the materials it can't convert.
            bool toon = materials.Count(m => Shaders.IsPoiyomi(m) || Shaders.IsLilToon(m)) * 2 > materials.Count;
            return list.ToDictionary(r => r, r => One(r, root, hips, toon, triangles(r)));
        }

        static MeshAdvice One(Renderer renderer, Transform root, Transform hips, bool toon, long triangles)
        {
            if (hips != null && !Follows(renderer, hips))
            {
                if (LooksLikeEffect(renderer.transform, root))
                    return new MeshAdvice(AdviceKind.Cut, "Cut", "Part of a VRChat effect. Nothing on the body moves it, and the scripts that did don't work in Somnium.");
                return new MeshAdvice(AdviceKind.Attach, "Attach or cut", "No bone of the body moves this, so it won't follow the avatar. If you want to keep it, attach it to a bone in step 1. Otherwise cut it.");
            }
            var plain = renderer.sharedMaterials.Where(m => toon && m != null && m.shader != null && m.shader.name.StartsWith("Universal Render Pipeline/")).ToList();
            if (plain.Count == 0) return Nothing;
            if (!(renderer is SkinnedMeshRenderer) && triangles <= EffectTriangles && plain.Count == renderer.sharedMaterials.Length)
                return new MeshAdvice(AdviceKind.Cut, "Cut", "A small effect whose special shader doesn't work in Somnium.");
            return new MeshAdvice(AdviceKind.Check, "Check its look", "Uses Unity's plain shader, probably because its own couldn't be converted: " + string.Join(", ", plain.Select(m => m.name).Distinct()) + ". Keep it if it looks right.");
        }

        // True when the object has a mesh that no bone of the body moves.
        internal static bool NeedsBone(GameObject item, Transform hips)
        {
            return hips != null && item.GetComponentsInChildren<Renderer>(true).Any(r => (r is SkinnedMeshRenderer || r is MeshRenderer) && !Follows(r, hips));
        }

        static bool Follows(Renderer renderer, Transform hips)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            var bones = skinned != null ? skinned.bones.Where(b => b != null).ToList() : new List<Transform>();
            return bones.Count > 0 ? bones.Any(b => b.IsChildOf(hips)) : renderer.transform.IsChildOf(hips);
        }

        // Goes by the names of the objects around the mesh, not by its own name.
        static bool LooksLikeEffect(Transform mesh, Transform root)
        {
            for (var t = mesh.parent; t != null && t != root; t = t.parent)
                if (EffectWords.Any(w => t.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            return false;
        }

        internal static Transform FindHips(GameObject avatar)
        {
            return FindBone(avatar, "Hips", HumanBodyBones.Hips);
        }

        internal static Transform FindBone(GameObject avatar, string human, HumanBodyBones bone)
        {
            var animator = avatar.GetComponent<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman) return null;
            // From the rig first, because Animator.GetBoneTransform doesn't answer for an avatar that is switched off.
            string name = animator.avatar.humanDescription.human.Where(h => h.humanName == human).Select(h => h.boneName).FirstOrDefault();
            var found = avatar.GetComponentsInChildren<Transform>(true).Where(t => t.name == name)
                .OrderByDescending(t => t.GetComponentsInChildren<Transform>(true).Length).FirstOrDefault();
            return found != null || !avatar.activeInHierarchy ? found : animator.GetBoneTransform(bone);
        }
    }
}
