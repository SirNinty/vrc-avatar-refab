// Step 8 of VRC Avatar Refab: lock materials.
//
// Poiyomi shaders must be locked before a build, or they turn pink. The upload locks the materials the avatar
// is wearing, but can miss the ones that only an animation puts on, such as the other colors of a jacket.
// This finds both kinds and locks them with Poiyomi's own Lock All command.
// To undo: select the materials, then right-click > Thry > Materials > Unlock All.

using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class LockPage : ToolPage
    {
        static readonly string[] LockCommands = { "Assets/Thry/Materials/Lock All", "Assets/Poiyomi/Materials/Lock Materials" };

        string result = "";
        Vector2 scroll;
        Verdict verdict;

        protected override void OnTargetChanged()
        {
            verdict = null;
            result = "";
        }

        protected override void Draw()
        {
            ToolPage.Box("Finds every Poiyomi material the avatar wears or can switch to, and locks the ones that are still unlocked. " +
                                    "Run it before each upload. Other shaders, such as lilToon, don't need locking. It also marks the settings that sliders fade, such as the darkness of sunglasses. Those sliders only move while the materials are locked.", MessageType.Info);
            using (new EditorGUI.DisabledScope(avatar == null || Application.isPlaying))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Check", GUILayout.Height(28))) EditorApplication.delayCall += Check;
                if (GUILayout.Button("Lock them all", GUILayout.Height(28))) EditorApplication.delayCall += Lock;
            }
            GrayedOut(avatar == null ? "pick your avatar at the top of the window." : Application.isPlaying ? "leave Play mode first." : null);
            if (verdict != null) verdict.Draw();
            if (result.Length == 0) return;
            if (CopyButton("Copy result")) EditorGUIUtility.systemCopyBuffer = result;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.TextArea(result, ReportStyle);
            EditorGUILayout.EndScrollView();
        }

        // Every lockable material, and whether the avatar wears it now.
        Dictionary<Material, bool> Find()
        {
            var found = new Dictionary<Material, bool>();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                    if (CanLock(material)) found[material] = true;

            var clips = Controllers().SelectMany(c => c.animationClips).Where(c => c != null).Distinct();
            foreach (var clip in clips)
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    foreach (var key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                    {
                        var material = key.value as Material;
                        if (CanLock(material) && !found.ContainsKey(material)) found[material] = false;
                    }
            return found;
        }

        // The animators the avatar uses: the ones on Animator components, and the Main Animator in Somnium's avatar settings.
        List<RuntimeAnimatorController> Controllers()
        {
            var controllers = avatar.GetComponentsInChildren<Animator>(true).Select(a => a.runtimeAnimatorController).ToList();
            foreach (var component in avatar.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null) continue; // missing script
                var property = new SerializedObject(component).FindProperty("AnimationsConfig.MainAnimator");
                if (property != null && property.propertyType == SerializedPropertyType.ObjectReference)
                    controllers.Add(property.objectReferenceValue as RuntimeAnimatorController);
            }
            controllers.Add(controller); // the one picked at the top of the window
            return controllers.Where(c => c != null).Distinct().ToList();
        }

        static bool CanLock(Material material)
        {
            return material != null && material.shader != null && material.HasProperty("_ShaderOptimizerEnabled");
        }

        static bool IsLocked(Material material)
        {
            return material.shader.name.StartsWith("Hidden/Locked/");
        }

        // The same search as Lock, without changing anything.
        void Check()
        {
            if (avatar == null) return;
            var clips = Controllers().SelectMany(c => c.animationClips).Where(c => c != null).Distinct().ToList();
            var faded = AnimatorConnect.MarkFromExport(avatar, clips, false).ToList();
            faded.AddRange(Fades.Repair(avatar, clips, null, new List<string>(), false));
            faded = faded.Distinct().ToList();
            var found = Find();
            int open = found.Keys.Count(m => !IsLocked(m));
            result = Report("LOCK MATERIALS, check only", found);
            if (faded.Count > 0) result += "\nSliders on these materials won't fade yet: " + string.Join(", ", faded.Select(m => m.name)) + "\n";
            if (open + faded.Count > 0)
                verdict = Verdict.Yellow("Press Lock them all" + (open > 0 ? ": " + open + (open == 1 ? " material is" : " materials are") + " still unlocked" : ": everything is locked") +
                                         (faded.Count > 0 ? (open > 0 ? ", and " : ", but ") + "the sliders of " + faded.Count + (faded.Count == 1 ? " material need" : " materials need") + " repairing." : "."));
            else if (found.Count == 0) verdict = Verdict.Green("OK to skip: this avatar has no Poiyomi materials, and only those need locking.");
            else if (Controllers().Count == 0) verdict = Verdict.Yellow("The worn materials are locked, but there is no animator, so materials that only a toggle uses weren't checked.");
            else verdict = Verdict.Green("OK to skip: every Poiyomi material is locked.");
            result += "\n" + verdict.Text;
            Repaint();
        }

        void Lock()
        {
            if (avatar == null) return;
            onlyLighting = false;
            var unsure = new List<string>();
            var clips = Controllers().SelectMany(c => c.animationClips).Where(c => c != null).Distinct().ToList();
            var faded = AnimatorConnect.MarkFromExport(avatar, clips).ToList();
            faded.AddRange(Fades.Repair(avatar, clips, AnimatorConnect.Unlock, unsure));
            var open = Find().Keys.Where(m => !IsLocked(m)).ToArray();
            if (open.Length > 0)
            {
                var before = Selection.objects;
                Selection.objects = open;
                if (!LockCommands.Any(EditorApplication.ExecuteMenuItem))
                {
                    result = "Poiyomi's lock command was not found. The " + open.Length + " unlocked materials are now selected in the " +
                             "Project window. Right-click one of them there and look for Thry > Materials > Lock All.";
                    verdict = Verdict.Yellow("The materials are not locked yet. The result below says how to do it by hand.");
                    Repaint();
                    return;
                }
                AssetDatabase.SaveAssets();
                Selection.objects = before;
            }
            result = Report("LOCK MATERIALS, " + open.Length + " needed locking", Find());
            if (faded.Count > 0) result += "\nSliders repaired, so they fade these materials again: " + string.Join(", ", faded.Select(m => m.name).Distinct()) + "\n";
            if (unsure.Count > 0) result += "\nAnimations also change these settings, but no material marks them as animated, so they stay still now that the materials are locked:\n  " +
                string.Join("\n  ", unsure.Distinct().Take(20)) + (unsure.Distinct().Count() > 20 ? "\n  and more" : "") +
                "\nIf a slider stopped working, unlock its material, right-click the setting in the Inspector, mark it as animated, and lock again.\n";
            int left = Find().Keys.Count(m => !IsLocked(m));
            if (left == 0 && unsure.Count > 0)
            {
                // Lighting, and settings that no button in the menu moves, are nothing to worry about.
                var menu = MenuPage.InMenu(avatar);
                var moving = new HashSet<string>();
                if (menu != null && controller != null)
                {
                    var layers = controller.layers;
                    var used = MenuUse.Live(controller, menu).Where(i => layers[i].stateMachine != null).SelectMany(i => RestingTiles.States(layers[i].stateMachine)).SelectMany(s => MenuUse.Clips(s.motion)).Distinct();
                    moving.UnionWith(Fades.Uses(used).Select(u => u.Property + " on " + u.Path.Substring(u.Path.LastIndexOf('/') + 1)));
                }
                onlyLighting = unsure.All(u => Fades.IsLighting(u.Split(' ')[0]) || menu != null && controller != null && !moving.Contains(u));
            }
            verdict = left > 0 ? Verdict.Yellow(left + (left == 1 ? " material is" : " materials are") + " still unlocked. The result below names them.")
                : unsure.Count > 0 ? Verdict.Yellow("Everything is locked, but some sliders may no longer move. The result below names them.")
                : Verdict.Green("Done: every Poiyomi material is locked.");
            result += "\n" + verdict.Text;
            Repaint();
        }

        bool onlyLighting; // the sliders that may not move only change the brightness of a few materials

        // For Quick setup.
        internal Outcome Auto()
        {
            if (Find().Count == 0) return Outcome.Skip("No Poiyomi materials, and only those need locking.");
            Lock();
            return verdict.Skip || onlyLighting ? Outcome.Done("Every Poiyomi material is locked.", result) : Outcome.Check(verdict.Text, result);
        }

        string Report(string title, Dictionary<Material, bool> materials)
        {
            var open = materials.Where(m => !IsLocked(m.Key)).OrderBy(m => m.Key.name).ToList();
            var log = new StringBuilder();
            log.AppendLine(title + ": " + avatar.name);
            var controllers = Controllers();
            log.AppendLine(controllers.Count == 0
                ? "No animator found on the avatar, so materials that only an animation uses are NOT checked. Set up the menu first."
                : "Animators checked: " + string.Join(", ", controllers.Select(c => c.name)));
            log.AppendLine("Poiyomi materials: " + materials.Count + " (" + materials.Count(m => m.Value) + " worn, " +
                           materials.Count(m => !m.Value) + " only in animations)");
            log.AppendLine("Still unlocked: " + open.Count);
            if (materials.Count == 0) log.AppendLine("Nothing to do here: only Poiyomi materials need locking.");
            foreach (var pair in open)
                log.AppendLine("  " + pair.Key.name + (pair.Value ? " (worn)" : " (animation)") + "  " + AssetDatabase.GetAssetPath(pair.Key));
            return log.ToString();
        }
    }
}
