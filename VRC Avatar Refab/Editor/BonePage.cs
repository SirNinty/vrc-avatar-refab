// Step 6 of VRC Avatar Refab: trim bones and leftover toggles, and fix mixed Write Defaults.
//
// Skinned meshes often list bones that no vertex is attached to. Those still count towards a bone limit.
// This removes them from the meshes' lists. It never deletes bone objects, so animations, physics and
// the humanoid setup keep working, and the original mesh files are left alone: changed meshes are saved
// as copies in Assets/BoneTrimmer. Ctrl+Z puts the original meshes back.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class BonePage : ToolPage
    {
        const string OutputParent = "Assets/BoneTrimmer";

        class Plan
        {
            public SkinnedMeshRenderer Renderer;
            public Transform[] Bones;
            public bool[] Used;
            public string Problem;
            public int UsedCount { get { return Used.Count(u => u); } }
        }

        const int BoneLimit = 500; // Somnium's

        string result = "";
        [NonSerialized] Verdict bones, toggles, defaults;
        Vector2 scroll;

        protected override void OnTargetChanged()
        {
            bones = toggles = defaults = null;
            result = "";
        }

        protected override void Draw()
        {
            EditorGUILayout.LabelField("Press the three Previews first. Green means that you can skip that tool, yellow that there is something to look at.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.Space();
            ToolPage.Box("Removes bones that no vertex uses from the avatar's skinned meshes. No objects are deleted. " +
                                    "Press Preview first: it changes nothing.", MessageType.Info);
            bool ready = avatar != null && avatar.scene.IsValid() && !Application.isPlaying;
            if (!ready) ToolPage.Box("Pick the avatar from the scene, outside Play mode.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            using (new EditorGUI.DisabledScope(!ready))
            {
                if (GUILayout.Button("Preview", GUILayout.Height(28))) EditorApplication.delayCall += () => Run(false);
                if (GUILayout.Button("Trim bones", GUILayout.Height(28))) EditorApplication.delayCall += () => Run(true);
            }
            if (bones != null) bones.Draw();
            EditorGUILayout.Space();
            ToolPage.Box("Removes toggles from the animator that no longer do anything, for example because you deleted their mesh. " +
                                    "The animator is backed up first. Press Preview first: it changes nothing.", MessageType.Info);
            if (ready && controller == null) ToolPage.Box("Pick the animator at the top of the window.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            using (new EditorGUI.DisabledScope(!ready || controller == null))
            {
                if (GUILayout.Button("Preview ", GUILayout.Height(28))) EditorApplication.delayCall += () => CleanUp(false);
                if (GUILayout.Button("Clean up toggles", GUILayout.Height(28))) EditorApplication.delayCall += () => CleanUp(true);
            }
            if (toggles != null) toggles.Draw();
            EditorGUILayout.Space();
            ToolPage.Box("Fixes toggles that get stuck because the animator mixes Write Defaults on and off. It switches the setting on everywhere. " +
                                    "Only needed when Preview says that they are mixed.", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            using (new EditorGUI.DisabledScope(!ready || controller == null))
            {
                if (GUILayout.Button("Preview  ", GUILayout.Height(28))) EditorApplication.delayCall += () => FixDefaults(false);
                if (GUILayout.Button("Fix Write Defaults", GUILayout.Height(28))) EditorApplication.delayCall += () => FixDefaults(true);
            }
            if (defaults != null) defaults.Draw();
            if (ready && controller == null) GrayedOut("pick the animator at the top of the window.");
            if (result.Length == 0) return;
            if (CopyButton("Copy result")) EditorGUIUtility.systemCopyBuffer = result;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.TextArea(result, ReportStyle);
            EditorGUILayout.EndScrollView();
        }

        void FixDefaults(bool apply)
        {
            try
            {
                int toFix, outside;
                result = WriteDefaults.Run(avatar, controller, apply, out toFix, out outside);
                defaults = outside > 0 ? Verdict.Yellow("An animator outside the Assets folder is mixed, so this tool can't fix it. The result below names it.")
                    : toFix == 0 ? Verdict.Green("OK to skip: Write Defaults aren't mixed.")
                    : apply ? Verdict.Green("Done: Write Defaults are on everywhere now. Try your toggles in Play mode.")
                    : Verdict.Yellow("Write Defaults are mixed, so toggles can get stuck. Read the result below, then press Fix Write Defaults (" + toFix + " states).");
                result += "\n" + defaults.Text;
            }
            catch (Exception e)
            {
                defaults = Verdict.Red("Stopped because of an error. See the result below.");
                result = "Stopped because of an error: " + e.Message;
                Debug.LogException(e);
            }
            Repaint();
        }

        void CleanUp(bool apply)
        {
            try
            {
                int leftovers;
                result = AnimatorCleanup.Run(avatar, controller, apply, out leftovers);
                toggles = leftovers == 0 ? Verdict.Green("OK to skip: there are no leftover toggles.")
                    : apply ? Verdict.Green("Done: the leftovers are gone. Compare the toggles in step 9 checks that the others still work.")
                    : Verdict.Yellow("There are leftovers. Read the list below: if it has no toggle that you still use, press Clean up toggles.");
                result += "\n" + toggles.Text;
            }
            catch (Exception e)
            {
                toggles = Verdict.Red("Stopped because of an error. See the result below.");
                result = "Stopped because of an error: " + e.Message;
                Debug.LogException(e);
            }
            Repaint();
        }

        void Run(bool apply)
        {
            try
            {
                var plans = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => r.sharedMesh != null).Select(MakePlan).ToList();
                var log = new StringBuilder();
                log.AppendLine((apply ? "TRIM BONES: " : "TRIM BONES, PREVIEW: ") + avatar.name);
                foreach (var plan in plans)
                    log.AppendLine(plan.Renderer.name + ": " + (plan.Problem ??
                        plan.Bones.Length + " -> " + plan.UsedCount));

                var before = new HashSet<Transform>(plans.SelectMany(p => p.Bones).Where(b => b != null));
                var after = new HashSet<Transform>(plans.SelectMany(p =>
                    p.Problem != null ? p.Bones : p.Bones.Where((b, i) => p.Used[i])).Where(b => b != null));
                log.AppendLine("Different bones on the avatar: " + before.Count + " -> " + after.Count);

                if (apply)
                {
                    var changes = plans.Where(p => p.Problem == null && p.UsedCount < p.Bones.Length).ToList();
                    if (changes.Count == 0) log.AppendLine("Nothing to trim.");
                    else log.AppendLine("Saved in " + Apply(changes));
                }
                bones = BoneVerdict(before.Count, after.Count, apply);
                result = log.AppendLine().Append(bones.Text).ToString();
            }
            catch (Exception e)
            {
                bones = Verdict.Red("Stopped because of an error. See the result below.");
                result = "Stopped because of an error: " + e.Message;
                Debug.LogException(e);
            }
            Repaint();
        }

        // For Quick setup.
        internal Outcome AutoBones()
        {
            Run(false);
            if (bones.Failed) return Outcome.Stop("The bones could not be counted.", result);
            if (bones.Skip) return Outcome.Skip(bones.Text.Replace("OK to skip: ", ""));
            Run(true);
            return bones.Failed ? Outcome.Stop("The bones could not be trimmed.", result) : bones.Skip ? Outcome.Done(bones.Text.Replace("Done: ", ""), result) : Outcome.Check(bones.Text, result);
        }

        internal Outcome AutoDefaults()
        {
            int on, off;
            if (!MeshBoxes.Controllers(avatar, controller).Any(c => WriteDefaults.Mixed(c, out on, out off))) return Outcome.Skip("Write Defaults aren't mixed.");
            FixDefaults(true);
            return defaults.Failed ? Outcome.Stop("Write Defaults could not be fixed.", result)
                : Outcome.Check(defaults.Skip ? "The animator mixed two kinds of states (Write Defaults on and off), which can leave toggles stuck. They all have it on now, so try your toggles in Play mode." : defaults.Text, result);
        }

        static Verdict BoneVerdict(int before, int after, bool applied)
        {
            string of = " of " + BoneLimit + " bones";
            if (applied) return after <= BoneLimit ? Verdict.Green("Done: the avatar uses " + after + of + ".")
                : Verdict.Yellow("The avatar still uses " + after + of + ". Remove a part that has many bones of its own, such as hair or a tail.");
            if (before <= BoneLimit) return Verdict.Green("OK to skip: the avatar uses " + before + of + (after < before ? ", and trimming would save only " + (before - after) + "." : "."));
            return Verdict.Yellow("The avatar uses " + before + of + ". Press Trim bones to bring that to " + after + (after > BoneLimit ? ", which is still too many. Remove a part that has many bones of its own, such as hair or a tail." : "."));
        }

        static Plan MakePlan(SkinnedMeshRenderer renderer)
        {
            var mesh = renderer.sharedMesh;
            var plan = new Plan { Renderer = renderer, Bones = renderer.bones, Used = new bool[renderer.bones.Length] };
            if (plan.Bones.Length == 0) plan.Problem = "no bones, skipped";
            else if (mesh.bindposes.Length != plan.Bones.Length) plan.Problem = "bone list does not match its mesh, skipped";
            if (plan.Problem != null) return plan;

            var weights = mesh.GetAllBoneWeights();
            foreach (var weight in weights)
            {
                if (weight.weight <= 0f) continue;
                if (weight.boneIndex < 0 || weight.boneIndex >= plan.Used.Length)
                {
                    plan.Problem = "uses a bone that is not in its list, skipped";
                    return plan;
                }
                plan.Used[weight.boneIndex] = true;
            }
            if (plan.UsedCount == 0) plan.Problem = "no vertex weights, skipped";
            return plan;
        }

        string Apply(List<Plan> plans)
        {
            if (!AssetDatabase.IsValidFolder(OutputParent)) AssetDatabase.CreateFolder("Assets", "BoneTrimmer");
            string safeName = string.Concat(avatar.name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
            string folder = AssetDatabase.GenerateUniqueAssetPath(OutputParent + "/" + safeName);
            AssetDatabase.CreateFolder(OutputParent, Path.GetFileName(folder));

            // Every new mesh is made and saved before the avatar is touched, so an error leaves it unchanged.
            var made = new List<KeyValuePair<Plan, Mesh>>();
            foreach (var plan in plans)
            {
                var mesh = Trim(plan);
                AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(folder + "/" +
                    string.Concat(plan.Renderer.name.Split(Path.GetInvalidFileNameChars())) + ".asset"));
                made.Add(new KeyValuePair<Plan, Mesh>(plan, mesh));
            }
            AssetDatabase.SaveAssets();

            foreach (var pair in made)
            {
                var renderer = pair.Key.Renderer;
                Undo.RecordObject(renderer, "Trim bones");
                var shapes = new float[pair.Value.blendShapeCount];
                for (int i = 0; i < shapes.Length; i++) shapes[i] = renderer.GetBlendShapeWeight(i);
                var bounds = renderer.localBounds;
                renderer.sharedMesh = pair.Value;
                renderer.bones = pair.Key.Bones.Where((b, i) => pair.Key.Used[i]).ToArray();
                renderer.localBounds = bounds;
                for (int i = 0; i < shapes.Length; i++) renderer.SetBlendShapeWeight(i, shapes[i]);
                EditorUtility.SetDirty(renderer);
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(avatar.scene);
            return folder;
        }

        static Mesh Trim(Plan plan)
        {
            var source = plan.Renderer.sharedMesh;
            var newIndex = new int[plan.Used.Length];
            int next = 0;
            for (int i = 0; i < newIndex.Length; i++) newIndex[i] = plan.Used[i] ? next++ : 0;

            var mesh = Instantiate(source);
            mesh.name = source.name;
            var perVertex = new NativeArray<byte>(source.GetBonesPerVertex().ToArray(), Allocator.Temp);
            // Zero weights may point at a removed bone; index 0 is safe for them because they have no effect.
            var weights = new NativeArray<BoneWeight1>(source.GetAllBoneWeights().ToArray(), Allocator.Temp);
            for (int i = 0; i < weights.Length; i++)
            {
                var weight = weights[i];
                weight.boneIndex = weight.weight > 0f ? newIndex[weight.boneIndex] : 0;
                weights[i] = weight;
            }
            mesh.SetBoneWeights(perVertex, weights);
            perVertex.Dispose();
            weights.Dispose();
            mesh.bindposes = source.bindposes.Where((p, i) => plan.Used[i]).ToArray();
            return mesh;
        }
    }
}
