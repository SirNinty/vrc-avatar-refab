// Part of Quick setup: looks at an avatar before anything happens, and works out what it needs and what only the user can decide.
// It changes nothing.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal class QuickPlan
    {
        internal const int MaxTriangles = 500000, MaxSkinned = 20, MaxMeshes = 30, MaxSlots = 40, MaxMemory = 160;

        // A mesh that can be left out.
        internal class Piece
        {
            public Renderer Renderer;
            public long Triangles;
            public bool Cut;
            public string Why = ""; // why it is ticked already
        }

        // Something that no bone of the body moves. Only the user knows where it belongs.
        internal class Loose
        {
            public Transform Top; // what has to move to a bone
            public bool CanAttach;
            public List<Piece> Pieces = new List<Piece>();
            public int Choice; // the place in Choices
        }

        internal static readonly string[] Choices = { "Choose...", "Delete it", "Leave it as it is", "Attach to the head", "Attach to the chest", "Attach to the hips", "Attach to the left hand", "Attach to the right hand" };
        static readonly KeyValuePair<string, HumanBodyBones>[] Bones =
        {
            new KeyValuePair<string, HumanBodyBones>("Head", HumanBodyBones.Head), new KeyValuePair<string, HumanBodyBones>("Chest", HumanBodyBones.Chest),
            new KeyValuePair<string, HumanBodyBones>("Hips", HumanBodyBones.Hips), new KeyValuePair<string, HumanBodyBones>("LeftHand", HumanBodyBones.LeftHand),
            new KeyValuePair<string, HumanBodyBones>("RightHand", HumanBodyBones.RightHand)
        };
        internal const int Delete = 1, Leave = 2, FirstBone = 3;

        internal readonly List<Piece> Pieces = new List<Piece>();
        internal readonly List<Loose> Unattached = new List<Loose>();
        internal string Blocker;        // why this avatar can't be set up, or null
        internal string Export;         // the toggles to connect, or null
        internal string ExportProblem;  // why those don't belong to this avatar, or null
        internal bool Connected;        // the avatar has its toggles already
        internal string UploadTools;    // VRCFury or Modular Avatar parts that were never built in, or ""
        internal string Physics = "";   // the PhysBone file that belongs to it
        internal bool NoPhysBones;      // there is a file, and it says that the avatar has none
        internal bool Finished;         // went through the toolkit before
        internal int Skinned, Slots;
        internal double Memory;

        internal long Triangles { get { return Pieces.Where(p => !Gone(p)).Sum(p => p.Triangles); } }
        internal long AllTriangles { get { return Pieces.Sum(p => p.Triangles); } }
        internal IEnumerable<GameObject> Cuts { get { return Pieces.Where(Gone).Select(p => p.Renderer.gameObject); } }

        bool Gone(Piece piece)
        {
            return piece.Cut || Unattached.Any(l => l.Choice == Delete && l.Pieces.Contains(piece));
        }

        internal static QuickPlan Make(GameObject avatar, AnimatorController controller)
        {
            var plan = new QuickPlan();
            if (EditorUtility.IsPersistent(avatar)) { plan.Blocker = "Use the avatar in the scene, not a prefab from the Project window."; return plan; }
            if (avatar.GetComponent<Animator>() == null) { plan.Blocker = "This object has no Animator. Pick the avatar's top object in the Hierarchy."; return plan; }
            if (ToolkitWindow.FindMainAnimator(avatar) == null)
            {
                plan.Blocker = "This is not a Somnium avatar yet. Convert it first with Somnium SDK > Avatar Converter, then pick the avatar that the converter makes.";
                return plan;
            }
            plan.Finished = MenuPage.InMenu(avatar) != null || avatar.name.Contains("(merged)");
            plan.UploadTools = BuildToolCheck.Warning(BuildToolCheck.Find(avatar));
            plan.FindToggles(avatar, controller);
            plan.Physics = FindPhysics(avatar, plan.Export, out plan.NoPhysBones);
            plan.FindPieces(avatar, controller != null ? controller : plan.Export != null && plan.ExportProblem == null ? AnimatorConnect.AnimatorOf(plan.Export) : null);
            return plan;
        }

        void FindToggles(GameObject avatar, AnimatorController controller)
        {
            foreach (string export in AnimatorConnect.Exports().OrderByDescending(e => Named(avatar, AnimatorConnect.AvatarOf(e))).ThenByDescending(File.GetLastWriteTimeUtc))
            {
                bool blocks, done;
                string problem = AnimatorConnect.Problem(avatar, export, out blocks, out done);
                if (done) { Connected = true; Export = null; ExportProblem = null; return; }
                // The helper object with the materials fits only its own export. Without it, only the name says whose toggles these are.
                bool fits = !blocks && (Named(avatar, AnimatorConnect.AvatarOf(export)) || avatar.GetComponentsInChildren<Transform>(true).Any(t => t.name == AnimatorConnect.HelperName));
                if (fits) { Export = export; ExportProblem = null; return; }
                if (Export == null && controller == null)
                {
                    Export = export;
                    ExportProblem = blocks ? problem : "These toggles were exported from \"" + AnimatorConnect.AvatarOf(export) + "\", and this avatar has another name. Go on only if it is the same avatar.";
                }
            }
            Connected = controller != null;
        }

        static bool Named(GameObject avatar, string name)
        {
            return name.Length > 0 && avatar.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        [Serializable]
        class PhysicsHeader
        {
            public string Format = "", Avatar = "";
            public List<PhysicsPage.Bone> Bones = new List<PhysicsPage.Bone>();
        }

        // The PhysBone file that belongs to the avatar, or "". "none" is true when there is one that says the avatar has no PhysBones.
        internal static string FindPhysics(GameObject avatar, string export, out bool none)
        {
            none = false;
            string beside = export != null ? Path.GetDirectoryName(export).Replace('\\', '/') : null;
            foreach (string path in AssetDatabase.FindAssets("PhysBones t:TextAsset").Select(AssetDatabase.GUIDToAssetPath).Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Distinct()
                         .OrderByDescending(p => beside != null && Path.GetDirectoryName(p).Replace('\\', '/') == beside).ThenByDescending(File.GetLastWriteTimeUtc))
            {
                PhysicsHeader data;
                try { data = JsonUtility.FromJson<PhysicsHeader>(File.ReadAllText(path)); }
                catch (ArgumentException) { continue; }
                if (data == null || data.Format != "PhysBoneExport") continue;
                if (!(beside != null && Path.GetDirectoryName(path).Replace('\\', '/') == beside) && !Named(avatar, data.Avatar)) continue;
                none = data.Bones.Count == 0;
                return none ? "" : path;
            }
            return "";
        }

        void FindPieces(GameObject avatar, AnimatorController animator)
        {
            var root = avatar.transform;
            var renderers = avatar.GetComponentsInChildren<Renderer>(true).Where(r => (r is SkinnedMeshRenderer || r is MeshRenderer) && r.name != AnimatorConnect.HelperName).ToList();
            foreach (var renderer in renderers) Pieces.Add(new Piece { Renderer = renderer, Triangles = Count(renderer) });
            Skinned = renderers.Count(r => r is SkinnedMeshRenderer);
            Slots = renderers.Sum(r => r.sharedMaterials.Length);
            Memory = ValidatePage.TextureMemory(avatar);

            var hips = MeshAdvice.FindHips(avatar);
            var advice = MeshAdvice.For(avatar, renderers, r => Pieces.First(p => p.Renderer == r).Triangles);
            var shown = animator != null ? ShownBy(animator) : null;
            var body = renderers.OfType<SkinnedMeshRenderer>().Where(r => r.sharedMesh != null).OrderByDescending(r => r.sharedMesh.blendShapeCount).FirstOrDefault();
            foreach (var piece in Pieces)
            {
                var kind = advice[piece.Renderer].Kind;
                if (kind == AdviceKind.Cut) piece.Why = advice[piece.Renderer].Reason;
                else if (shown != null && piece.Renderer != body && NeverShown(piece.Renderer, root, shown)) piece.Why = "It is switched off, and no toggle switches it on.";
                piece.Cut = piece.Why.Length > 0;
                if (kind == AdviceKind.Attach && !piece.Cut) AddLoose(piece, root, hips);
            }
            Pieces.Sort((a, b) => a.Cut != b.Cut ? (a.Cut ? -1 : 1) : b.Triangles.CompareTo(a.Triangles));
        }

        void AddLoose(Piece piece, Transform root, Transform hips)
        {
            var top = piece.Renderer.transform;
            while (top.parent != null && top.parent != root && !hips.IsChildOf(top.parent)) top = top.parent;
            var known = Unattached.Find(l => l.Top == top);
            if (known == null) Unattached.Add(known = new Loose { Top = top, CanAttach = top != root });
            known.Pieces.Add(piece);
            // A mesh with bones goes where its bones go, so those have to be in there as well.
            var skinned = piece.Renderer as SkinnedMeshRenderer;
            if (skinned != null && skinned.bones.Any(b => b != null && !b.IsChildOf(top))) known.CanAttach = false;
        }

        static long Count(Renderer renderer)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = skinned != null ? skinned.sharedMesh : filter != null ? filter.sharedMesh : null;
            long total = 0;
            for (int i = 0; mesh != null && i < mesh.subMeshCount; i++) if (mesh.GetTopology(i) == MeshTopology.Triangles) total += mesh.GetIndexCount(i) / 3;
            return total;
        }

        // The places of the objects and meshes that some animation switches on.
        static HashSet<string> ShownBy(AnimatorController animator)
        {
            var shown = new HashSet<string>();
            foreach (var clip in animator.animationClips.Where(c => c != null).Distinct())
                foreach (var binding in AnimationUtility.GetCurveBindings(clip).Where(b => b.propertyName == "m_IsActive" || b.propertyName == "m_Enabled"))
                {
                    string key = Key(binding.path, binding.propertyName == "m_Enabled");
                    if (shown.Contains(key)) continue;
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    if (curve != null && curve.keys.Any(k => k.value > 0.5f)) shown.Add(key);
                }
            return shown;
        }

        static string Key(string path, bool mesh)
        {
            return (mesh ? "mesh|" : "object|") + path;
        }

        static bool NeverShown(Renderer renderer, Transform root, HashSet<string> shown)
        {
            if (!renderer.enabled && !shown.Contains(Key(AnimationUtility.CalculateTransformPath(renderer.transform, root), true))) return true;
            for (var t = renderer.transform; t != null && t != root; t = t.parent)
                if (!t.gameObject.activeSelf && !shown.Contains(Key(AnimationUtility.CalculateTransformPath(t, root), false))) return true;
            return false;
        }

        internal static Transform BoneOf(GameObject avatar, int choice)
        {
            var bone = Bones[choice - FirstBone];
            var found = MeshAdvice.FindBone(avatar, bone.Key, bone.Value);
            return found != null || bone.Key != "Chest" ? found : MeshAdvice.FindBone(avatar, "Spine", HumanBodyBones.Spine); // not every avatar has a chest bone
        }
    }
}
