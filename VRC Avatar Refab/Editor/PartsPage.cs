// The first page of VRC Avatar Refab: the avatar's parts that only work in VRChat, what to do about each kind,
// and buttons to do it. Removing works on the avatar in the scene and can be undone with Ctrl+Z.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class PartsPage : ToolPage
    {
        class Row
        {
            public string Title, Advice, Button; // Button opens Step
            public int Step;
            public bool Important;
            public List<VRChatPart> Parts;
        }

        [SerializeField] string result = "";
        [SerializeField] string connected = "";
        List<string> exports = new List<string>();
        int export;
        string warning; // about the chosen export and this avatar
        bool blocks, anyway, done;
        List<Row> rows = new List<Row>();
        Vector2 scroll;

        protected override void OnTargetChanged()
        {
            result = connected = "";
            Check();
        }

        protected override void OnOpened()
        {
            Check();
        }

        void Check()
        {
            exports = AnimatorConnect.Exports();
            CheckExport();
            var parts = Window.CheckParts();
            rows = new List<Row>
            {
                NewRow(parts, PartKind.Fury, "VRCFury", true,
                    "Workaround: in the VRChat project, choose Tools > VRCFury > Build an Editor Test Copy and bring that copy here instead. Everything VRCFury adds is then part of the avatar. " +
                    "If you don't need these parts, remove them."),
                NewRow(parts, PartKind.Modular, "Modular Avatar", true,
                    "Workaround: in the VRChat project, choose Tools > Modular Avatar > Manual bake avatar and bring that copy here instead. If VRCFury is listed too, its test copy covers both. " +
                    "If you don't need these parts, remove them."),
                NewRow(parts, PartKind.Constraints, "Constraints", true,
                    "Somnium removes these on upload. Workaround: if one holds an item in place, use \"Attach to bone\" in step 1, then remove it. Remove the rest.", "Open step 1", 1),
                NewRow(parts, PartKind.Contacts, "Contacts", false,
                    "Remove. Touch reactions, such as headpats, have no replacement here. If a contact switched a toggle, give that toggle a menu button in step 7.", "Open step 7", 7),
                NewRow(parts, PartKind.PhysBones, "PhysBones", false,
                    "Workaround: step 5 rebuilds them with MagicaCloth 2 or Dynamic Bone, from the file that PhysBone Exporter saves in the VRChat project. The old scripts are safe to remove once you have that file.", "Open step 5", 5),
                NewRow(parts, PartKind.OtherVRChat, "Other VRChat scripts", false, "Remove. They do nothing in Somnium."),
                NewRow(parts, PartKind.Unknown, "Missing scripts of an unknown kind", false,
                    "Remove, unless you still plan to import the asset they belong to. Somnium removes missing scripts on upload." +
                    (avatar != null && avatar.scene.isDirty ? " Save the scene and check again, because this page reads their names from the saved file." : ""))
            };
            rows.RemoveAll(r => r.Parts.Count == 0);
        }

        void CheckExport()
        {
            export = Mathf.Clamp(export, 0, Mathf.Max(0, exports.Count - 1));
            blocks = anyway = done = false;
            warning = avatar != null && exports.Count > 0 ? AnimatorConnect.Problem(avatar, exports[export], out blocks, out done) : null;
        }

        static Row NewRow(List<VRChatPart> parts, PartKind kind, string title, bool important, string advice, string button = null, int step = 0)
        {
            return new Row { Title = title, Important = important, Advice = advice, Button = button, Step = step, Parts = parts.Where(p => p.Kind == kind).ToList() };
        }

        protected override void Draw()
        {
            ToolPage.Box("Lists the avatar's parts that only work in VRChat, with a recommendation for each. Work on a duplicate if this is your only copy.", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(avatar == null))
                    if (GUILayout.Button("Check again", GUILayout.Height(26))) EditorApplication.delayCall += Recheck;
                using (new EditorGUI.DisabledScope(rows.Count == 0))
                    if (CopyButton("Copy list", GUILayout.Height(26), GUILayout.Width(110))) EditorGUIUtility.systemCopyBuffer = Report();
            }
            // Up here, because the result of connecting the toggles can push the list far down.
            if (avatar != null)
                (rows.Count > 0 ? Verdict.Yellow("Found " + rows.Sum(r => r.Parts.Count) + " parts that only work in VRChat. " + (exports.Count > 0 || connected.Length > 0 ? "Scroll down for the list, below the toggles." : "They are listed below."))
                    : exports.Count > 0 && !done ? Verdict.Yellow("No parts that only work in VRChat, but the toggles aren't connected yet. Do that below.")
                    : Verdict.Green("OK to continue with step 1 or 2: this avatar has no parts that only work in VRChat.")).Draw();
            // Everything below scrolls together, because the result of connecting the toggles can be longer than the window.
            using (var view = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = view.scrollPosition;
                DrawContent();
            }
        }

        void DrawContent()
        {
            if (result.Length > 0) Verdict.Green(result).Draw();
            if (avatar == null)
            {
                ToolPage.Box("Pick your avatar at the top of the window.", MessageType.Warning);
                return;
            }
            DrawConnect();
            if (rows.Count == 0) return;
            string problem = Problem();
            if (problem != null) ToolPage.Box(problem, MessageType.Warning);

            foreach (var row in rows) DrawRow(row, problem != null);
            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(problem != null))
                if (GUILayout.Button("Remove everything on this list...", GUILayout.Height(26))) EditorApplication.delayCall += () => Remove("everything on this list", rows.SelectMany(r => r.Parts).ToList());
        }

        // Only when the package from PhysBone Exporter is in the project.
        void DrawConnect()
        {
            if (exports.Count == 0 && connected.Length == 0)
            {
                if (controller == null)
                    ToolPage.Box("No toggles package was found in this project. If you exported the toggles in the VRChat project, import the file ending in Animator.unitypackage (Assets > Import Package > Custom Package), then press \"Check again\".", MessageType.Info);
                return;
            }
            if (exports.Count > 0 && controller == null)
                ToolPage.Box("Leave \"Animator with the toggles\" empty for now. \"Connect the toggles\" below fills it in for you.", MessageType.Info);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Toggles from the VRChat project", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Puts the saved animator on this avatar and connects it to the converted materials.", EditorStyles.wordWrappedLabel);
                if (exports.Count > 0)
                {
                    if (warning != null) ToolPage.Box(warning, blocks ? MessageType.Error : MessageType.Info);
                    if (blocks) anyway = EditorGUILayout.ToggleLeft("Connect anyway, without those colors", anyway);
                    string gray = done ? "this avatar already has these toggles, so you don't need the button. Continue with the next step."
                        : EditorUtility.IsPersistent(avatar) ? "pick the avatar from the scene, not a prefab from the Project window."
                        : Application.isPlaying ? "leave Play mode first."
                        : blocks && !anyway ? "read the red message above. Fix it, or tick \"Connect anyway\"." : null;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        int chosen = EditorGUILayout.Popup(export, exports.Select(p => Path.GetFileName(Path.GetDirectoryName(p))).ToArray());
                        if (chosen != export)
                        {
                            export = chosen;
                            CheckExport();
                            GUIUtility.ExitGUI();
                        }
                        using (new EditorGUI.DisabledScope(gray != null))
                            if (GUILayout.Button(done ? "Already connected" : "Connect the toggles", GUILayout.Width(150))) EditorApplication.delayCall += Connect;
                    }
                    GrayedOut(gray);
                }
                if (connected.Length == 0) return;
                Verdict.Show(connected);
                EditorGUILayout.LabelField(connected, EditorStyles.wordWrappedLabel);
                if (CopyButton("Copy result", GUILayout.Width(110))) EditorGUIUtility.systemCopyBuffer = connected;
            }
        }

        void Connect()
        {
            if (avatar == null || export >= exports.Count) return;
            AnimatorController animator;
            string text;
            try
            {
                text = AnimatorConnect.Run(avatar, exports[export], out animator);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                animator = null;
                text = "The toggles could not be connected. " + e.Message;
            }
            connected = text;
            // The page clears its messages when the animator changes, so put this one back afterwards.
            if (animator != null)
            {
                Window.SetTarget(avatar, animator);
                Refresh(false);
                connected = text;
            }
            CheckExport();
            Repaint();
        }

        void DrawRow(Row row, bool blocked)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField((row.Important ? "Fix first: " : "") + row.Title + " (" + row.Parts.Count + ")", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(BuildToolCheck.Counts(row.Parts), EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField(row.Advice, EditorStyles.wordWrappedLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Select the objects", GUILayout.Width(130)))
                        Selection.objects = row.Parts.Where(p => p.Object != null).Select(p => (Object)p.Object).Distinct().ToArray();
                    if (row.Button != null && GUILayout.Button(row.Button, GUILayout.Width(110))) Window.GoTo(row.Step);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(blocked))
                        if (GUILayout.Button("Remove...", GUILayout.Width(110))) EditorApplication.delayCall += () => Remove(row.Title, row.Parts);
                }
            }
        }

        void Recheck()
        {
            result = "";
            Check();
            Repaint();
        }

        string Problem()
        {
            if (EditorUtility.IsPersistent(avatar)) return "To remove parts, use the avatar in the scene, not a prefab from the Project window.";
            if (PrefabUtility.IsPartOfPrefabInstance(avatar)) return "To remove parts, first right-click the avatar in the Hierarchy and choose Prefab > Unpack Completely.";
            return null;
        }

        void Remove(string what, List<VRChatPart> parts)
        {
            if (avatar == null || Problem() != null || Application.isPlaying) return;
            var scripts = parts.Where(p => p.Script != null).Select(p => p.Script).ToList();
            var broken = parts.Where(p => p.Script == null && p.Object != null).Select(p => p.Object).Distinct().ToList();
            // Unity can only take all the missing scripts off an object at once.
            var picked = new HashSet<VRChatPart>(parts);
            var extra = rows.SelectMany(r => r.Parts).Where(p => p.Script == null && broken.Contains(p.Object) && !picked.Contains(p)).ToList();
            string message = "Remove " + what + " from " + avatar.name + "? That is " + parts.Count + (parts.Count == 1 ? " script" : " scripts") + ". The objects themselves stay.";
            if (extra.Count > 0) message += "\n\nSome of the same objects have other missing scripts, and Unity can only remove those together: " + BuildToolCheck.Counts(extra) + ".";
            if (parts.Concat(extra).Any(p => p.Kind == PartKind.Fury || p.Kind == PartKind.Modular))
                message += "\n\nToggles and clothes set up with VRCFury or Modular Avatar won't be added to this copy. Use the workaround if you need them.";
            if (!EditorUtility.DisplayDialog("Remove VRChat parts", message + "\n\nYou can undo this with Ctrl+Z.", "Remove", "Cancel")) return;

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Remove VRChat parts");
            int removed = Remove(broken, scripts);
            EditorSceneManager.MarkSceneDirty(avatar.scene);
            Check();
            result = "Removed " + removed + (removed == 1 ? " script" : " scripts") + ". Save the scene to keep this.";
            Repaint();
        }

        static int Remove(List<GameObject> broken, List<Component> scripts)
        {
            int removed = RemoveMissing(broken);
            // Twice, because Unity refuses to remove a script while another one on the object still needs it.
            for (int pass = 0; pass < 2; pass++)
                foreach (var script in scripts.Where(s => s != null).ToList())
                {
                    if (pass == 0 && script.GetComponents<Component>().Any(c => c != null && c != script && Needs(c, script))) continue;
                    Undo.DestroyObjectImmediate(script);
                    if (script == null) removed++;
                }
            return removed;
        }

        // For Quick setup, which works on a copy: takes off every VRChat part and missing script.
        internal Outcome Auto()
        {
            var parts = BuildToolCheck.Find(avatar);
            if (parts.Count == 0) return Outcome.Skip("No parts that only work in VRChat.");
            int removed = Remove(parts.Where(p => p.Script == null && p.Object != null).Select(p => p.Object).Distinct().ToList(), parts.Where(p => p.Script != null).Select(p => p.Script).ToList());
            EditorSceneManager.MarkSceneDirty(avatar.scene);
            int left = Window.CheckParts().Count;
            return left > 0 ? Outcome.Check("Removed " + removed + " VRChat scripts, and " + left + " could not be removed.") : Outcome.Done("Removed " + removed + (removed == 1 ? " script that does" : " scripts that do") + " nothing in Somnium.");
        }

        static bool Needs(Component component, Component other)
        {
            return component.GetType().GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>()
                .SelectMany(r => new[] { r.m_Type0, r.m_Type1, r.m_Type2 }).Any(t => t != null && t.IsInstanceOfType(other));
        }

        // Also used by step 5. Returns how many scripts went.
        internal static int RemoveMissing(IEnumerable<GameObject> objects)
        {
            int removed = 0;
            foreach (var item in objects)
            {
                Undo.RegisterCompleteObjectUndo(item, "Remove missing scripts");
                removed += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(item);
            }
            return removed;
        }

        string Report()
        {
            var text = new StringBuilder("VRCHAT PARTS: " + avatar.name + "\n");
            foreach (var row in rows) text.AppendLine().AppendLine(row.Title + ": " + BuildToolCheck.Counts(row.Parts)).AppendLine(row.Advice);
            return text.ToString();
        }
    }
}
