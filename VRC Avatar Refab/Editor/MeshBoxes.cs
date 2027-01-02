// Part of step 9 of VRC Avatar Refab: measures the invisible box around every mesh.
//
// Unity draws a mesh only while its box is in view. Somnium refuses an avatar whose boxes are too big together, also
// while an animation plays. This finds the mesh that causes it, and fits boxes with some room left for moving.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    [Serializable]
    class MeshBoxes
    {
        // Boxes that stay below this in any direction still fit when the body turns.
        const float Safe = 4.3f;
        // Room added around a fitted mesh on every side, in metres.
        const float Room = 0.35f;

        class Row
        {
            public Renderer Renderer;
            public Vector3 Still, Moving;
        }

        [SerializeField] bool open;
        List<Row> rows; // null means not measured yet
        GameObject seen;
        string result = "";
        ToolPage.Verdict verdict;
        Vector2 scroll;

        public void Draw(GameObject avatar, AnimatorController controller)
        {
            open = EditorGUILayout.Foldout(open, "Mesh boxes and animations (if Somnium says the bounds are too big, or its check freezes)", true, EditorStyles.foldoutHeader);
            if (!open) return;
            if (seen != avatar) { rows = null; result = ""; verdict = null; }
            ToolPage.Box("Every mesh has an invisible box that decides when it is drawn. Somnium allows 5 x 6 x 5 m for all of them together, also while an animation plays. " +
                                    "Measure finds the largest ones and changes nothing. Fit makes only the boxes that are too big smaller, and leaves room for moving arms.", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(avatar == null || Application.isPlaying || (avatar != null && EditorUtility.IsPersistent(avatar))))
                {
                    if (GUILayout.Button("Measure the boxes", GUILayout.Height(24))) EditorApplication.delayCall += () => Run(avatar, controller, false);
                    if (GUILayout.Button("Fit the boxes that are too big", GUILayout.Height(24))) EditorApplication.delayCall += () => Run(avatar, controller, true);
                }
                using (new EditorGUI.DisabledScope(controller == null))
                    if (GUILayout.Button(new GUIContent("List the animations", "Shows how much Somnium's check has to go through. Use it if that check freezes."), GUILayout.Height(24)))
                    {
                        seen = avatar;
                        result = ListClips(controller);
                    }
                using (new EditorGUI.DisabledScope(controller == null || avatar == null || Application.isPlaying))
                    if (GUILayout.Button(new GUIContent("Shorten endless animations", "Some VRChat tools add timers that run for months. They make Somnium's check freeze."), GUILayout.Height(24)))
                        EditorApplication.delayCall += () =>
                        {
                            seen = avatar;
                            try { result = Shorten(avatar, controller); }
                            catch (Exception e) { result = "Stopped because of an error: " + e.Message; Debug.LogException(e); }
                            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                        };
                using (new EditorGUI.DisabledScope(result.Length == 0))
                    if (ToolPage.CopyButton("Copy result", GUILayout.Height(24), GUILayout.Width(110))) EditorGUIUtility.systemCopyBuffer = result;
            }
            if (Application.isPlaying) ToolPage.Box("Leave Play mode first.", MessageType.Warning);
            else ToolPage.GrayedOut(avatar == null ? "pick your avatar at the top of the window."
                : EditorUtility.IsPersistent(avatar) ? "pick the avatar from the scene, not a prefab from the Project window."
                : controller == null ? "pick the animator at the top of the window to use the two buttons for animations." : null);
            if (verdict != null) verdict.Draw();
            if (result.Length > 0)
            {
                scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(200));
                EditorGUILayout.TextArea(result, ToolPage.ReportStyle);
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.Space();
        }

        void Run(GameObject avatar, AnimatorController controller, bool fit)
        {
            if (avatar == null) return;
            seen = avatar;
            var text = new StringBuilder();
            verdict = null;
            text.AppendLine("MESH BOXES: " + avatar.name);
            if (!avatar.activeInHierarchy) text.AppendLine("Warning: this avatar is switched off.");
            try
            {
                EditorUtility.DisplayProgressBar("Mesh boxes", "Measuring the meshes and the animations", 0.5f);
                Measure(avatar, controller, fit ? null : text);
                if (fit)
                {
                    Fit(text);
                    Measure(avatar, controller, text);
                    text.AppendLine().AppendLine("Save the scene, then run Somnium's own check again.");
                }
            }
            catch (Exception e)
            {
                verdict = ToolPage.Verdict.Red("Stopped because of an error. See the result below.");
                text.AppendLine("Stopped because of an error: " + e.Message);
                Debug.LogException(e);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            result = text.ToString();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        // For Quick setup.
        internal ToolPage.Outcome Auto(GameObject avatar, AnimatorController controller)
        {
            int endless = EndlessClips(avatar, controller).Count;
            string shortened = endless > 0 ? Shorten(avatar, controller) : "";
            int left = EndlessClips(avatar, controller).Count;
            Run(avatar, controller, true);
            string detail = (shortened + "\n" + result).Trim(), text = endless > 0 ? "Shortened " + (endless - left) + (endless - left == 1 ? " endless animation. " : " endless animations. ") : "";
            if (left > 0) return ToolPage.Outcome.Check(text + left + " endless animations are left, and Somnium's check can freeze on those.", detail);
            return verdict == null || !verdict.Skip ? ToolPage.Outcome.Check(text + (verdict != null ? verdict.Text : "The mesh boxes could not be measured."), detail) : ToolPage.Outcome.Done(text + "The mesh boxes fit.", detail);
        }

        const float Endless = 600; // seconds
        const float Short = 10;

        // Every animator the avatar uses: the one picked in the window and the one Somnium plays.
        internal static List<AnimatorController> Controllers(GameObject avatar, AnimatorController controller)
        {
            var main = ToolkitWindow.FindMainAnimator(avatar);
            var animator = avatar.GetComponent<Animator>();
            return new[] { controller, main != null ? main.objectReferenceValue as AnimatorController : null,
                           animator != null ? animator.runtimeAnimatorController as AnimatorController : null }.Where(c => c != null).Distinct().ToList();
        }

        internal static List<AnimationClip> EndlessClips(GameObject avatar, AnimatorController controller)
        {
            return Controllers(avatar, controller).SelectMany(c => c.animationClips).Where(c => c != null && c.length > Endless).Distinct().ToList();
        }

        // VRCFury and face tracking templates measure time with a value that climbs evenly for 10,000,000 seconds.
        // A short one that repeats climbs just as fast, so whatever reads it keeps working.
        static string Shorten(GameObject avatar, AnimatorController controller)
        {
            var text = new StringBuilder();
            text.AppendLine("ENDLESS ANIMATIONS: " + avatar.name);
            text.AppendLine("Animators checked: " + string.Join(", ", Controllers(avatar, controller).Select(c => c.name)));
            var clips = EndlessClips(avatar, controller);
            int changed = 0;
            foreach (var clip in clips)
            {
                float length = clip.length;
                var curves = AnimationUtility.GetCurveBindings(clip).ToDictionary(b => b, b => AnimationUtility.GetEditorCurve(clip, b));
                string path = AssetDatabase.GetAssetPath(clip);
                string reason = !path.StartsWith("Assets/", StringComparison.Ordinal) ? "it is outside the Assets folder"
                    : curves.Values.Any(c => c == null || c.length > 2) || AnimationUtility.GetObjectReferenceCurveBindings(clip).Length > 0 || AnimationUtility.GetAnimationEvents(clip).Length > 0
                        ? "it does more than count time" : null;
                if (reason != null)
                {
                    text.AppendLine("Left alone: " + clip.name + ", " + Number(length) + " s, because " + reason + ".");
                    continue;
                }
                Undo.RegisterCompleteObjectUndo(clip, "Shorten endless animations");
                foreach (var pair in curves)
                {
                    float start = pair.Value.length > 0 ? pair.Value.keys[0].value : 0;
                    float end = start;
                    if (pair.Value.length == 2)
                    {
                        var first = pair.Value.keys[0];
                        var last = pair.Value.keys[1];
                        end = start + (last.value - first.value) * Short / Mathf.Max(last.time - first.time, 0.0001f);
                    }
                    AnimationUtility.SetEditorCurve(clip, pair.Key, AnimationCurve.Linear(0, start, Short, end));
                }
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.startTime = 0;
                settings.stopTime = Short;
                settings.loopTime = true;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                EditorUtility.SetDirty(clip);
                text.AppendLine("Shortened: " + clip.name + ", from " + Number(length) + " s to " + Number(clip.length) + " s, repeating (" + path + ")");
                changed++;
            }
            if (changed > 0) AssetDatabase.SaveAssets();
            if (clips.Count == 0) text.AppendLine("None found, so nothing changed.");
            text.AppendLine().AppendLine("What is left:");
            foreach (var each in Controllers(avatar, controller))
            {
                var all = each.animationClips.Where(c => c != null).Distinct().ToList();
                text.AppendLine(each.name + ": " + all.Count + " animations, " + all.Sum(c => Frames(c)).ToString("N0", CultureInfo.InvariantCulture) +
                                " frames, longest " + Number(all.Count > 0 ? all.Max(c => c.length) : 0) + " s");
            }
            return text.ToString();
        }

        static string Number(float value)
        {
            return value.ToString("#,0.##", CultureInfo.InvariantCulture);
        }

        // Somnium's check goes through the animations one by one, so very long ones, or very many, can keep it busy for ages.
        static string ListClips(AnimatorController controller)
        {
            var text = new StringBuilder();
            var clips = controller.animationClips.Where(c => c != null).Distinct().ToList();
            text.AppendLine("ANIMATIONS: " + controller.name);
            text.AppendLine(clips.Count + " animations, " + clips.Sum(c => Frames(c)).ToString("N0", CultureInfo.InvariantCulture) + " frames in total, " +
                            clips.Count(c => Frames(c) <= 2) + " of them with 2 frames or less");
            text.AppendLine().AppendLine("Longest animations:");
            foreach (var clip in clips.OrderByDescending(c => Frames(c)).Take(15))
                text.AppendLine(clip.name + ": " + clip.length.ToString("0.##", CultureInfo.InvariantCulture) + " s at " +
                                clip.frameRate.ToString("0.##", CultureInfo.InvariantCulture) + " fps, " + Frames(clip).ToString("N0", CultureInfo.InvariantCulture) + " frames");
            var odd = clips.Where(c => !(c.frameRate > 0) || float.IsInfinity(c.frameRate) || float.IsNaN(c.length) || float.IsInfinity(c.length)).ToList();
            if (odd.Count > 0) text.AppendLine().AppendLine("Broken length or frame rate: " + string.Join(", ", odd.Select(c => c.name)));

            text.AppendLine().AppendLine("Layers with the most animations:");
            var layers = controller.layers.Where(l => l.stateMachine != null).Select(l =>
            {
                var found = new HashSet<AnimationClip>();
                Collect(l.stateMachine, found);
                return new { l.name, found.Count, Total = found.Sum(c => Frames(c)) };
            }).ToList();
            foreach (var layer in layers.OrderByDescending(l => l.Count).Take(25))
                text.AppendLine(layer.name + ": " + layer.Count + " animations, " + layer.Total.ToString("N0", CultureInfo.InvariantCulture) + " frames");
            text.AppendLine("(" + layers.Count + " layers in all)");
            return text.ToString();
        }

        static double Frames(AnimationClip clip)
        {
            double frames = Math.Ceiling((double)clip.length * clip.frameRate);
            return double.IsNaN(frames) || double.IsInfinity(frames) ? 0 : Math.Max(1, frames);
        }

        static void Collect(AnimatorStateMachine machine, HashSet<AnimationClip> found)
        {
            foreach (var state in machine.states) Collect(state.state.motion, found);
            foreach (var child in machine.stateMachines) Collect(child.stateMachine, found);
        }

        static void Collect(Motion motion, HashSet<AnimationClip> found)
        {
            var clip = motion as AnimationClip;
            if (clip != null) found.Add(clip);
            var tree = motion as BlendTree;
            if (tree != null) foreach (var child in tree.children) Collect(child.motion, found);
        }

        // Fills the rows. Writes the outcome too when a text is given.
        void Measure(GameObject avatar, AnimatorController controller, StringBuilder text)
        {
            rows = avatar.GetComponentsInChildren<Renderer>(true)
                .Where(r => (r is SkinnedMeshRenderer && ((SkinnedMeshRenderer)r).sharedMesh != null) ||
                            (r is MeshRenderer && r.GetComponent<MeshFilter>() != null && r.GetComponent<MeshFilter>().sharedMesh != null))
                .Select(r => new Row { Renderer = r, Still = BoxOf(r).size }).ToList();
            if (rows.Count == 0) { if (text != null) text.AppendLine("No meshes found."); return; }
            Vector3 still = Together(rows).size;

            Vector3 worst = Vector3.zero;
            string worstClip = "";
            int measured = 0;
            var clips = controller != null ? controller.animationClips.Where(c => c != null).Distinct().ToArray() : new AnimationClip[0];
            if (clips.Length > 0 && !AnimationMode.InAnimationMode())
            {
                AnimationMode.StartAnimationMode();
                try
                {
                    foreach (var clip in clips)
                    {
                        AnimationMode.BeginSampling();
                        AnimationMode.SampleAnimationClip(avatar, clip, 0);
                        AnimationMode.EndSampling();
                        measured++;
                        Vector3 size = Together(rows).size;
                        if (Excess(size) > Excess(worst)) { worst = size; worstClip = clip.name; }
                        foreach (var row in rows)
                        {
                            Vector3 own = BoxOf(row.Renderer).size;
                            if (Excess(own) > Excess(row.Moving)) row.Moving = own;
                        }
                    }
                }
                finally
                {
                    AnimationMode.StopAnimationMode();
                }
            }
            if (text == null) return;

            bool fits = ValidatePage.BoxFits(still) && ValidatePage.BoxFits(worst);
            verdict = !fits ? ToolPage.Verdict.Yellow("The boxes are too big for Somnium. Press Fit the boxes that are too big, or cut the mesh at the top of the list if that has been done already.")
                : clips.Length > 0 && measured == 0 ? ToolPage.Verdict.Yellow("The boxes fit while the avatar stands still, but the animations weren't measured. Close the preview in the Animation window and measure again.")
                : ToolPage.Verdict.Green("OK to skip: the boxes fit within Somnium's limit.");
            text.AppendLine("Limit for all boxes together: 5 x 6 x 5 m");
            text.AppendLine("All together, standing still: " + Metres(still) + (ValidatePage.BoxFits(still) ? "  OK" : "  TOO BIG"));
            if (measured > 0)
                text.AppendLine("All together, largest at the start of " + measured + " animations: " + Metres(worst) + " (" + worstClip + ")" + (ValidatePage.BoxFits(worst) ? "  OK" : "  TOO BIG"));
            else text.AppendLine(clips.Length > 0 ? "Animations not measured. Close the preview in the Animation window first." : "No animations to measure.");
            text.AppendLine().AppendLine("Each mesh, largest first (still / in animations):");
            foreach (var row in rows.OrderByDescending(r => Mathf.Max(Excess(r.Still), Excess(r.Moving))))
            {
                Transform space = SpaceOf(row.Renderer);
                text.AppendLine(row.Renderer.name + ": " + Metres(row.Still) + (measured > 0 ? " / " + Metres(row.Moving) : "") +
                                "  (follows " + space.name + (row.Renderer.gameObject.activeInHierarchy ? "" : ", switched off") + ")");
            }
        }

        void Fit(StringBuilder text)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Fit mesh boxes");
            int group = Undo.GetCurrentGroup();
            int changed = 0;
            var baked = new Mesh();
            foreach (var row in rows)
            {
                var skinned = row.Renderer as SkinnedMeshRenderer;
                if (skinned == null) continue;
                Transform space = SpaceOf(skinned);
                Vector3 scale = space.lossyScale;
                scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
                if (scale.x < 1e-6f || scale.y < 1e-6f || scale.z < 1e-6f) continue;
                if (Turned(Vector3.Scale(skinned.localBounds.size, scale)) <= Safe) continue;

                skinned.BakeMesh(baked, true);
                Vector3[] vertices = baked.vertices;
                if (vertices.Length == 0) continue;
                Matrix4x4 toSpace = space.worldToLocalMatrix * skinned.transform.localToWorldMatrix;
                var box = new Bounds(toSpace.MultiplyPoint3x4(vertices[0]), Vector3.zero);
                foreach (Vector3 vertex in vertices) box.Encapsulate(toSpace.MultiplyPoint3x4(vertex));

                // Less room if the mesh itself is already large.
                float room = Mathf.Clamp((Safe - Turned(Vector3.Scale(box.size, scale))) / 3f, 0.05f, Room);
                box.Expand(new Vector3(2 * room / scale.x, 2 * room / scale.y, 2 * room / scale.z));
                Vector3 before = row.Still;
                Undo.RecordObject(skinned, "Fit mesh boxes");
                skinned.localBounds = box;
                PrefabUtility.RecordPrefabInstancePropertyModifications(skinned);
                EditorUtility.SetDirty(skinned);
                text.AppendLine("Fitted " + skinned.name + ": " + Metres(before) + " is now " + Metres(BoxOf(skinned).size));
                changed++;
            }
            UnityEngine.Object.DestroyImmediate(baked);
            Undo.CollapseUndoOperations(group);
            if (changed > 0) EditorSceneManager.MarkSceneDirty(seen.scene);
            text.AppendLine(changed == 0 ? "No box was too big, so nothing changed." : "Undo (Ctrl+Z) puts the old boxes back.").AppendLine();
        }

        // The widest a box can get when it is turned around one of its own directions.
        static float Turned(Vector3 size)
        {
            return Mathf.Max(new Vector2(size.x, size.y).magnitude, new Vector2(size.y, size.z).magnitude, new Vector2(size.x, size.z).magnitude);
        }

        // How far a size goes past the limit: 1 is exactly at it.
        static float Excess(Vector3 size)
        {
            return Mathf.Max(size.x / 5f, size.y / 6f, size.z / 5f);
        }

        static Transform SpaceOf(Renderer renderer)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            return skinned != null && skinned.rootBone != null ? skinned.rootBone : renderer.transform;
        }

        static Bounds BoxOf(Renderer renderer)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            return ValidatePage.WorldBox(SpaceOf(renderer), skinned != null ? skinned.localBounds : renderer.GetComponent<MeshFilter>().sharedMesh.bounds);
        }

        static Bounds Together(List<Row> rows)
        {
            Bounds all = BoxOf(rows[0].Renderer);
            foreach (var row in rows) all.Encapsulate(BoxOf(row.Renderer));
            return all;
        }

        static string Metres(Vector3 size)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.00} x {1:0.00} x {2:0.00} m", size.x, size.y, size.z);
        }
    }
}
