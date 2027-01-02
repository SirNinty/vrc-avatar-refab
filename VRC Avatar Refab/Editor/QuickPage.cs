// Quick setup: does all nine steps of VRC Avatar Refab in one go.
//
// It looks at the avatar first (QuickPlan.cs), and only asks what it can't know: which meshes may go, where a loose item belongs,
// and what to do when a file is missing. Then it runs the same tools as the steps, on a copy of the avatar.
// Every result is listed afterwards, with a button to the step where it can be changed.

using System;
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
    public class QuickPage : ToolPage
    {
        const string OutputParent = "Assets/QuickSetup";

        // What one stage did. Kept when Unity reloads its scripts.
        [Serializable]
        class Line
        {
            public string Name = "", Text = "", Detail = "";
            public int Level, Step;
            public bool Open;
        }

        [Serializable]
        class Move
        {
            public Transform Item;
            public int Choice;
        }

        class Stage
        {
            public readonly string Name;
            public readonly int Step; // where the result can be changed
            public readonly Func<QuickPage, Outcome> Run;
            public Stage(string name, int step, Func<QuickPage, Outcome> run) { Name = name; Step = step; Run = run; }
        }

        static readonly Stage[] Stages =
        {
            new Stage("Copy the avatar", 0, p => p.Copy()),
            new Stage("Connect the toggles", 0, p => p.Connect()),
            new Stage("Remove VRChat parts", 0, p => p.Window.Ready<PartsPage>().Auto()),
            new Stage("Attach loose items", 1, p => p.Attach()),
            new Stage("Leave out meshes", 2, p => p.Cut()),
            new Stage("Merge parts", 3, p => p.Merge()),
            new Stage("Choose the menu", 7, p => p.controller == null ? Outcome.Skip("There are no toggles.") : p.Window.Ready<MenuPage>().Choose(p.colors, p.gestures, p.always, p.never)),
            new Stage("Combine materials", 4, p => p.Combine()),
            new Stage("Add physics", 5, p => p.AddPhysics()),
            new Stage("Trim bones", 6, p => p.Window.Ready<BonePage>().AutoBones()),
            new Stage("Fix stuck toggles", 6, p => p.controller == null ? Outcome.Skip("There are no toggles.") : p.Window.Ready<BonePage>().AutoDefaults()),
            new Stage("Build the menu", 7, p => p.controller == null ? Outcome.Skip("There are no toggles, so there is no menu to make.") : p.Window.Ready<MenuPage>().Auto(p.colors, p.gestures, p.always, p.never)),
            new Stage("Fit the sounds", 9, p => p.Window.Ready<ValidatePage>().AutoSounds()),
            new Stage("Fit the pictures", 9, p => p.Window.Ready<ValidatePage>().AutoPictures()),
            new Stage("Fit the mesh boxes", 9, p => p.Window.Ready<ValidatePage>().AutoBoxes()),
            new Stage("Lock materials", 8, p => p.Window.Ready<LockPage>().Auto()),
            new Stage("Compare the toggles", 9, p => p.Window.Ready<ValidatePage>().AutoCompare(p.made.Count > 0 && p.made[0] != p.work ? p.made[0] : null)),
            new Stage("Final check", 9, p => p.Window.Ready<ValidatePage>().AutoCheck())
        };

        // The choices
        [SerializeField] bool colors = true, gestures = true, hands;
        [SerializeField] int system;
        [SerializeField] string file = ""; // chosen by hand
        [SerializeField] bool noToggles, wrongToggles, noPhysics, noUploadTools, tooMany;

        // Parameters whose items the user wants in the menu, or doesn't.
        [SerializeField] List<string> always = new List<string>(), never = new List<string>();
        [NonSerialized] MenuPage menu; // works out what fits, once the user asks for the list
        [NonSerialized] List<MenuPage.Row> rows;
        static readonly string[] MenuChoices = { "Let the tool decide", "Always", "Never" };
        Vector2 menuScroll;

        // The run
        [SerializeField] GameObject original, work;
        [SerializeField] AnimatorController originalController;
        [SerializeField] List<GameObject> made = new List<GameObject>(), cuts = new List<GameObject>();
        [SerializeField] List<Move> moves = new List<Move>();
        [SerializeField] List<Line> lines = new List<Line>();
        [SerializeField] string export = "", physics = "";
        [SerializeField] bool running, ownClips;
        [SerializeField] int next;
        [NonSerialized] bool waiting; // a stage is about to start. Lost when Unity reloads its scripts, and then the page offers to go on.

        [NonSerialized] QuickPlan plan;
        bool showMeshes;
        Vector2 scroll, meshScroll;

        bool Halted { get { return running && !waiting; } }

        protected override void OnTargetChanged()
        {
            if (running || avatar != null && avatar == work) return; // the run moved on to its own copy
            lines.Clear();
            made.Clear();
            noToggles = wrongToggles = noPhysics = noUploadTools = tooMany = false;
            file = "";
            always.Clear();
            never.Clear();
            Look();
        }

        protected override void OnOpened()
        {
            if (running || lines.Count > 0) return;
            if (avatar == null) PickAvatar();
            Look();
        }

        internal override void OnProjectChanged()
        {
            if (!running && lines.Count == 0) Look();
        }

        // When there is only one converted avatar in the scene, that must be it.
        void PickAvatar()
        {
            var found = Enumerable.Range(0, EditorSceneManager.sceneCount).Select(EditorSceneManager.GetSceneAt).Where(s => s.isLoaded).SelectMany(s => s.GetRootGameObjects())
                .SelectMany(r => r.GetComponentsInChildren<Animator>()).Select(a => a.gameObject).Where(g => ToolkitWindow.FindMainAnimator(g) != null).ToList();
            found.RemoveAll(g => found.Any(o => o != g && g.transform.IsChildOf(o.transform)));
            if (found.Count != 1) return;
            var only = found[0];
            EditorApplication.delayCall += () => { if (only != null && Window != null && avatar == null) Window.SetTarget(only, ToolkitWindow.FindController(only)); };
        }

        // Keeps the choices that were made already.
        void Look()
        {
            var old = plan;
            CloseMenu();
            plan = avatar != null ? QuickPlan.Make(avatar, controller) : null;
            if (plan == null) return;
            if (old != null)
            {
                foreach (var piece in plan.Pieces)
                {
                    var before = old.Pieces.Find(p => p.Renderer == piece.Renderer);
                    if (before != null) piece.Cut = before.Cut;
                }
                foreach (var loose in plan.Unattached)
                {
                    var before = old.Unattached.Find(l => l.Top == loose.Top);
                    if (before != null) loose.Choice = before.Choice;
                }
            }
            showMeshes |= plan.AllTriangles > QuickPlan.MaxTriangles;
            Repaint();
        }

        // ---------- Window ----------

        protected override void Draw()
        {
            using (var view = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = view.scrollPosition;
                if (running || lines.Count > 0) DrawRun();
                else DrawPlan();
            }
        }

        void DrawPlan()
        {
            if (avatar == null)
            {
                ToolPage.Box("Gets a VRChat avatar ready for Somnium Space in one go.\n\n" +
                    "1. In your VRChat project, open Tools > PhysBone Exporter, pick the avatar and press Export everything.\n" +
                    "2. In this project, import the toggles package (Assets > Import Package > Custom Package). Then convert the avatar with Somnium SDK > Avatar Converter.\n" +
                    "3. Pick the new avatar at the top of this window.", MessageType.Info);
                return;
            }
            if (plan == null) Look();
            if (plan.Blocker != null)
            {
                ToolPage.Box(plan.Blocker, MessageType.Warning);
                CheckAgain();
                return;
            }
            ToolPage.Box("Does all nine steps in one go, on a copy. Your avatar stays in the scene, switched off. Answer what is below, then press the button. You can change everything afterwards in the steps on the left.", MessageType.Info);
            if (plan.Finished) ToolPage.Box("This avatar has been through the toolkit before. It's better to start from the one that came out of Somnium's converter. It is normally still in the scene, switched off.", MessageType.Warning);

            DrawToggles();
            DrawUploadTools();
            DrawLoose();
            DrawMeshes();
            DrawPhysics();
            DrawMenu();

            EditorGUILayout.Space();
            string gray = Missing();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(gray != null))
                    if (GUILayout.Button("Set up this avatar", GUILayout.Height(40))) EditorApplication.delayCall += Begin;
                CheckAgain(40);
            }
            GrayedOut(gray);
            EditorGUILayout.LabelField("This can take several minutes, and Unity doesn't respond in the meantime. Somnium's limits: " + Counts(), EditorStyles.wordWrappedMiniLabel);
        }

        void CheckAgain(float height = 26)
        {
            if (GUILayout.Button("Check again", GUILayout.Height(height), GUILayout.Width(110))) EditorApplication.delayCall += Look;
        }

        string Counts()
        {
            return string.Join(", ", new[]
            {
                Count("triangles", plan.Triangles, QuickPlan.MaxTriangles, null), Count("skinned meshes", plan.Skinned, QuickPlan.MaxSkinned, "will be merged"),
                Count("material slots", plan.Slots, QuickPlan.MaxSlots, "will be lowered"), Count("MB of pictures", (long)Math.Ceiling(plan.Memory), QuickPlan.MaxMemory, "will be made smaller")
            }) + ".";
        }

        static string Count(string what, long now, long most, string fix)
        {
            return now.ToString("N0") + " of " + most.ToString("N0") + " " + what + (now > most && fix != null ? " (" + fix + ")" : "");
        }

        // The first thing that still needs an answer, or null.
        string Missing()
        {
            if (plan.Export == null && !plan.Connected && !noToggles) return "import the toggles package first, or tick the box to go on without toggles.";
            if (plan.Export != null && plan.ExportProblem != null && !wrongToggles) return "read the message about the toggles. Fix it, or tick the box under it.";
            if (plan.UploadTools.Length > 0 && !noUploadTools) return "read the message about VRCFury or Modular Avatar. Fix it, or tick the box under it.";
            if (plan.Unattached.Any(l => l.Choice == 0)) return "choose what to do with every item that doesn't follow the body.";
            if (plan.Triangles > QuickPlan.MaxTriangles && !tooMany) return "tick more meshes to leave out, or tick the box to do that later.";
            if (PhysicsPage.SystemNames.Length > 0 && !plan.NoPhysBones && !noPhysics && PhysicsFile().Length == 0) return "choose the PhysBone file, or tick the box to go on without physics.";
            return null;
        }

        static void Heading(string text)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(text, EditorStyles.boldLabel);
        }

        void DrawToggles()
        {
            Heading("Toggles");
            if (plan.Export == null)
            {
                if (plan.Connected) { Verdict.Green("The avatar has its toggles: " + (controller != null ? controller.name : "connected") + ".").Draw(); return; }
                ToolPage.Box("No toggles were found in this project. In the VRChat project, press Export everything in PhysBone Exporter, then import the file ending in Animator.unitypackage here.", MessageType.Warning);
                noToggles = EditorGUILayout.ToggleLeft("This avatar has no toggles, so go on without them", noToggles);
                return;
            }
            if (plan.ExportProblem == null)
            {
                Verdict.Green("Found the toggles of " + AnimatorConnect.AvatarOf(plan.Export) + ". They will be connected.").Draw();
                return;
            }
            ToolPage.Box(plan.ExportProblem, MessageType.Warning);
            wrongToggles = EditorGUILayout.ToggleLeft("Use these toggles anyway. Some colors may not change", wrongToggles);
        }

        void DrawUploadTools()
        {
            if (plan.UploadTools.Length == 0) return;
            ToolPage.Box(plan.UploadTools, MessageType.Warning);
            noUploadTools = EditorGUILayout.ToggleLeft("Go on without what these tools add", noUploadTools);
        }

        void DrawLoose()
        {
            if (plan.Unattached.Count == 0) return;
            Heading("Items that don't follow the body (" + plan.Unattached.Count + ")");
            EditorGUILayout.LabelField("A VRChat script held these in place, and Somnium has no such script. Where do they belong?", EditorStyles.wordWrappedLabel);
            foreach (var loose in plan.Unattached)
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent(loose.Top.name, string.Join(", ", loose.Pieces.Select(p => p.Renderer.name))), EditorStyles.linkLabel, GUILayout.Width(220))) EditorGUIUtility.PingObject(loose.Top);
                    loose.Choice = EditorGUILayout.Popup(loose.Choice, loose.CanAttach && CanMove() ? QuickPlan.Choices : QuickPlan.Choices.Take(QuickPlan.FirstBone).ToArray(), GUILayout.Width(200));
                    GUILayout.Label(loose.Pieces.Sum(p => p.Triangles).ToString("N0") + " triangles", EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                }
            if (plan.Unattached.Count > 1 && GUILayout.Button("Delete all of these", GUILayout.Width(150))) foreach (var loose in plan.Unattached) loose.Choice = QuickPlan.Delete;
            if (!CanMove()) EditorGUILayout.LabelField("To attach one to a bone instead, use Attach to bone in step 1 first. This avatar's toggles are connected already, and moving it here would break them on the original.", EditorStyles.wordWrappedMiniLabel);
        }

        // Moving an item means changing the animations that look for it. That is only safe when this run makes its own copy of them.
        bool CanMove()
        {
            return plan.Export != null || controller == null;
        }

        void DrawMeshes()
        {
            long now = plan.Triangles;
            int ticked = plan.Pieces.Count(p => p.Cut);
            Heading("Meshes to leave out");
            (now > QuickPlan.MaxTriangles
                ? Verdict.Yellow("The avatar has " + now.ToString("N0") + " triangles, and Somnium allows " + QuickPlan.MaxTriangles.ToString("N0") + ". Tick clothes, hair or props below that you don't need, until it fits. Nothing else can lower this number.")
                : Verdict.Green(now.ToString("N0") + " of " + QuickPlan.MaxTriangles.ToString("N0") + " triangles" + (ticked > 0 ? ", without the " + ticked + (ticked == 1 ? " mesh that is" : " meshes that are") + " ticked below." : ". You don't have to leave anything out."))).Draw();
            showMeshes = EditorGUILayout.Foldout(showMeshes, ticked + " of " + plan.Pieces.Count + " meshes left out" + (plan.Pieces.Any(p => p.Cut && p.Why.Length > 0) ? ". Some were ticked for you, because nobody would see them" : ""), true);
            if (showMeshes)
            {
                meshScroll = EditorGUILayout.BeginScrollView(meshScroll, EditorStyles.helpBox, GUILayout.Height(Mathf.Min(220, 12 + plan.Pieces.Count * 20)));
                foreach (var piece in plan.Pieces)
                {
                    if (piece.Renderer == null) continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        piece.Cut = EditorGUILayout.Toggle(piece.Cut, GUILayout.Width(18));
                        if (GUILayout.Button(piece.Renderer.name, EditorStyles.linkLabel, GUILayout.Width(220))) { Selection.activeObject = piece.Renderer.gameObject; EditorGUIUtility.PingObject(piece.Renderer); }
                        GUILayout.Label(piece.Triangles.ToString("N0"), GUILayout.Width(80));
                        GUILayout.Label(new GUIContent(piece.Why, piece.Why), EditorStyles.miniLabel, GUILayout.MinWidth(40));
                    }
                }
                EditorGUILayout.EndScrollView();
            }
            if (now > QuickPlan.MaxTriangles) tooMany = EditorGUILayout.ToggleLeft("Go on anyway. I'll lower the triangles later", tooMany);
        }

        string PhysicsFile()
        {
            return file.Length > 0 && File.Exists(file) ? file : plan.Physics;
        }

        void DrawPhysics()
        {
            Heading("Physics");
            var systems = PhysicsPage.SystemNames;
            if (systems.Length == 0)
            {
                ToolPage.Box("MagicaCloth 2 or Dynamic Bone is not in this project, so hair and clothes won't swing. Import one of them first if you want physics. You can also add physics later, in step 5.", MessageType.Info);
                return;
            }
            string found = PhysicsFile();
            if (plan.NoPhysBones && found.Length == 0) { Verdict.Green("This avatar has no PhysBones, so there are no physics to add.").Draw(); return; }
            if (found.Length > 0)
            {
                Verdict.Green("Found the PhysBones: " + Path.GetFileName(found) + ".").Draw();
                system = Mathf.Clamp(system, 0, systems.Length - 1);
                if (systems.Length > 1) system = EditorGUILayout.Popup("Physics system", system, systems);
                hands = EditorGUILayout.ToggleLeft("Hands can touch hair and clothes", hands);
            }
            else ToolPage.Box("No PhysBone file was found for this avatar. Export everything in PhysBone Exporter puts it in the toggles package. If you saved it separately, choose it here.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(found.Length > 0 ? "Choose another file..." : "Choose the PhysBone file...", GUILayout.Width(180))) EditorApplication.delayCall += Choose;
                noPhysics = EditorGUILayout.ToggleLeft("Go on without physics", noPhysics);
            }
        }

        void Choose()
        {
            string picked = EditorUtility.OpenFilePanel("PhysBone settings", file.Length > 0 ? Path.GetDirectoryName(file) : "", "json");
            if (!string.IsNullOrEmpty(picked)) file = picked;
            Repaint();
        }

        void DrawMenu()
        {
            if (plan.Export == null && !plan.Connected) return;
            Heading("Menu");
            EditorGUI.BeginChangeCheck();
            colors = EditorGUILayout.ToggleLeft("Players can change colors", colors);
            gestures = EditorGUILayout.ToggleLeft("Hand signs change the face, if the avatar has that (VR only)", gestures);
            if (EditorGUI.EndChangeCheck() && rows != null) EditorApplication.delayCall += ListMenu;
            if (rows == null)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Choose what goes in...", GUILayout.Width(180), GUILayout.Height(24))) EditorApplication.delayCall += ListMenu;
                    GUILayout.Label("Somnium's menu has room for 21 buttons. When an avatar has more toggles, the tool picks. Look here first if some matter more to you.", EditorStyles.wordWrappedLabel);
                }
                return;
            }
            EditorGUILayout.LabelField("In the menu: " + rows.Count(r => r.In) + " of " + rows.Count + ". Set the ones you care about to Always. What is left out keeps its starting look, and can't be changed in the game.", EditorStyles.wordWrappedLabel);
            if (rows.Any(r => !r.In && r.Parts.Any(always.Contains))) ToolPage.Box("Not everything that you set to Always fits. Set something else to Never, or back to Let the tool decide.", MessageType.Warning);
            menuScroll = EditorGUILayout.BeginScrollView(menuScroll, EditorStyles.helpBox, GUILayout.Height(Mathf.Min(260, 12 + rows.Count * 20)));
            foreach (var row in rows)
                using (new EditorGUILayout.HorizontalScope())
                {
                    int now = row.Parts.Any(always.Contains) ? 1 : row.Parts.Any(never.Contains) ? 2 : 0;
                    GUILayout.Label(new GUIContent((row.In ? "\u2713  " : "\u2013  ") + row.Label, string.Join(", ", row.Parts)), GUILayout.Width(220));
                    int picked = EditorGUILayout.Popup(now, MenuChoices, GUILayout.Width(150));
                    GUILayout.Label(new GUIContent(row.Where, row.Where), EditorStyles.miniLabel, GUILayout.MinWidth(40));
                    if (picked == now) continue;
                    always.RemoveAll(row.Parts.Contains);
                    never.RemoveAll(row.Parts.Contains);
                    if (picked > 0) (picked == 1 ? always : never).AddRange(row.Parts);
                    EditorApplication.delayCall += ListMenu;
                }
            EditorGUILayout.EndScrollView();
        }

        void ListMenu()
        {
            if (avatar == null || plan == null || running) return;
            var animator = plan.Export != null ? AnimatorConnect.AnimatorOf(plan.Export) : controller;
            if (animator == null) return;
            if (menu == null)
            {
                menu = CreateInstance<MenuPage>();
                menu.hideFlags = HideFlags.HideAndDontSave;
                menu.Window = Window;
                menu.StandInAvatar = avatar;
                menu.StandInController = animator;
            }
            rows = menu.Preview(colors, gestures, always, never).OrderByDescending(r => r.In).ToList();
            Repaint();
        }

        void CloseMenu()
        {
            if (menu != null) DestroyImmediate(menu);
            menu = null;
            rows = null;
        }

        void OnDisable()
        {
            CloseMenu();
        }

        void DrawRun()
        {
            if (running && waiting) ToolPage.Box("Working on it: " + Stages[next].Name + " (" + (next + 1) + " of " + Stages.Length + ").", MessageType.Info);
            else if (Halted) DrawHalted();
            else DrawDone();

            foreach (var line in lines) DrawLine(line);
            if (running && waiting) return;
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (CopyButton("Copy result", GUILayout.Height(26), GUILayout.Width(110))) EditorGUIUtility.systemCopyBuffer = Report();
                using (new EditorGUI.DisabledScope(original == null))
                    if (GUILayout.Button(new GUIContent("Start over...", "Deletes the copies that Quick setup made, and goes back to the avatar you started with."), GUILayout.Height(26), GUILayout.Width(110))) EditorApplication.delayCall += StartOver;
            }
        }

        void DrawHalted()
        {
            var last = lines.LastOrDefault();
            bool stopped = last != null && last.Level == (int)Level.Stopped;
            ToolPage.Box(stopped ? "Stopped at \"" + Stages[next].Name + "\". The last line below says why. Fix it, or do this step yourself with the button beside it, then press Try again. Your own avatar has not been changed."
                : "Unity was interrupted before \"" + Stages[next].Name + "\". Press Go on to finish.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(stopped ? "Try again" : "Go on", GUILayout.Height(30))) EditorApplication.delayCall += () => Resume(false);
                // Nothing works without the copy.
                if (stopped && next > 0 && GUILayout.Button("Skip this and go on", GUILayout.Height(30))) EditorApplication.delayCall += () => Resume(true);
            }
        }

        void DrawDone()
        {
            var check = lines.LastOrDefault();
            bool ready = check != null && check.Level == (int)Level.Done;
            (ready ? Verdict.Green("Done, and ready to upload.") : Verdict.Yellow("Done, but not ready to upload yet. The last line below lists what is left.")).Draw();
            ToolPage.Box("1. Save the scene with Ctrl+S.\n2. Press Play. This window turns into the in-game menu, so you can try every button.\n3. " +
                         (ready ? "Upload the avatar with Somnium's Build and Upload." : "Go through the yellow lines below. The button beside each one opens the step where you can change it."), MessageType.Info);
        }

        void DrawLine(Line line)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope())
                {
                    var level = (Level)line.Level;
                    string text = line.Name + ": " + line.Text;
                    if (level == Level.Skipped) EditorGUILayout.LabelField("\u2013  " + text, EditorStyles.wordWrappedLabel);
                    else (level == Level.Stopped ? Verdict.Red(text) : level == Level.Check ? Verdict.Yellow(text) : Verdict.Green(text)).Draw();
                    if (line.Detail.Length > 0)
                    {
                        line.Open = EditorGUILayout.Foldout(line.Open, "Details", true);
                        if (line.Open) EditorGUILayout.LabelField(line.Detail, EditorStyles.wordWrappedMiniLabel);
                    }
                }
                if (line.Level == (int)Level.Check || line.Level == (int)Level.Stopped)
                    using (new EditorGUI.DisabledScope(running && waiting))
                        if (GUILayout.Button(line.Step == 0 ? "Open VRChat parts" : "Open step " + line.Step, GUILayout.Width(130), GUILayout.Height(24))) Window.GoTo(line.Step);
            }
        }

        string Report()
        {
            var text = new StringBuilder("QUICK SETUP " + Edition.Version + ": " + (original != null ? original.name : "?") + "\n");
            foreach (var line in lines)
            {
                text.AppendLine().AppendLine("[" + (Level)line.Level + "] " + line.Name + ": " + line.Text);
                if (line.Detail.Length > 0) text.AppendLine(line.Detail);
            }
            return text.ToString();
        }

        // ---------- Running ----------

        void Begin()
        {
            if (avatar == null || Application.isPlaying) return;
            Look(); // something may have changed in the scene
            if (plan == null || plan.Blocker != null || Missing() != null) return;
            original = avatar;
            originalController = controller;
            work = null;
            made.Clear();
            lines.Clear();
            export = plan.Export ?? "";
            physics = noPhysics || PhysicsPage.SystemNames.Length == 0 ? "" : PhysicsFile();
            cuts = plan.Cuts.ToList();
            moves = plan.Unattached.Where(l => l.Choice >= QuickPlan.FirstBone).Select(l => new Move { Item = l.Top, Choice = l.Choice }).ToList();
            ownClips = false;
            next = 0;
            running = true;
            Queue();
        }

        // Waits a moment, so the window can show which stage is next.
        void Queue()
        {
            waiting = true;
            Repaint();
            EditorApplication.delayCall += () => EditorApplication.delayCall += RunNext;
        }

        void Resume(bool skip)
        {
            if (!Halted || Application.isPlaying) return;
            var last = lines.LastOrDefault();
            if (last != null && last.Level == (int)Level.Stopped)
            {
                if (skip)
                {
                    last.Level = (int)Level.Check;
                    last.Text = "Skipped by you. " + last.Text;
                    next++;
                }
                else lines.Remove(last);
            }
            // The step may have been done by hand, which can move on to another copy.
            if (avatar != null && work != null && avatar != work)
            {
                if (!made.Contains(avatar) && avatar != original) made.Add(avatar);
                if (avatar != original) work = avatar;
                else Window.SetTarget(work, ToolkitWindow.FindController(work));
            }
            if (next >= Stages.Length) Finish();
            else Queue();
        }

        void RunNext()
        {
            if (this == null || !running || !waiting) return;
            if (Application.isPlaying || next > 0 && work == null)
            {
                waiting = false; // the page offers to go on, or to start over
                Repaint();
                return;
            }
            var stage = Stages[next];
            Outcome outcome;
            try
            {
                EditorUtility.DisplayProgressBar("Quick setup", stage.Name + " (" + (next + 1) + " of " + Stages.Length + ")", (float)next / Stages.Length);
                outcome = stage.Run(this);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                outcome = Outcome.Stop("Stopped because of an error: " + e.Message, e.ToString());
            }
            finally { EditorUtility.ClearProgressBar(); }

            lines.Add(new Line { Name = stage.Name, Step = stage.Step, Level = (int)outcome.Level, Text = outcome.Text.Trim(), Detail = (outcome.Detail ?? "").Trim() });
            waiting = false;
            if (outcome.Level == Level.Stopped) { Repaint(); return; }
            next++;
            if (next < Stages.Length) Queue();
            else Finish();
        }

        void Finish()
        {
            running = waiting = false;
            if (work != null)
            {
                Selection.activeGameObject = work;
                EditorSceneManager.MarkSceneDirty(work.scene);
            }
            Repaint();
        }

        void StartOver()
        {
            if (original == null || Application.isPlaying) return;
            var copies = made.Where(m => m != null && m != original).ToList();
            if (!EditorUtility.DisplayDialog("Start over", "Delete " + (copies.Count == 0 ? "nothing" : string.Join(" and ", copies.Select(c => c.name))) + " from the scene, and go back to " + original.name + "?\n\n" +
                "Anything you changed on " + (copies.Count == 1 ? "that copy" : "those copies") + " is lost. Pictures that were made smaller stay that way, because the original uses the same ones. Step 9 can make them larger again.", "Start over", "Cancel")) return;
            foreach (var copy in copies) Undo.DestroyObjectImmediate(copy);
            Undo.RecordObject(original, "Start over");
            original.SetActive(true);
            running = waiting = false;
            lines.Clear();
            made.Clear();
            work = null;
            plan = null;
            EditorSceneManager.MarkSceneDirty(original.scene);
            Window.SetTarget(original, originalController);
            Look();
        }

        // ---------- The stages that are not a step of their own ----------

        Outcome Copy()
        {
            var scene = new HashSet<string>(original.scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Select(t => t.name));
            string name = original.name + " (Somnium)";
            // A menu made for an earlier copy is saved under its name.
            for (int i = 2; new[] { name, name + " (merged)" }.Any(n => scene.Contains(n) || MenuPage.HasSettings(n)); i++) name = original.name + " (Somnium " + i + ")";

            var before = original.GetComponentsInChildren<Transform>(true);
            work = Instantiate(original, original.transform.parent);
            work.name = name;
            work.SetActive(true);
            Undo.RegisterCreatedObjectUndo(work, "Quick setup");
            made.Add(work);
            // The copy has the same hierarchy, so everything matches up by its place in this list.
            var after = work.GetComponentsInChildren<Transform>(true);
            var match = new Dictionary<Transform, Transform>();
            for (int i = 0; i < before.Length; i++) match[before[i]] = after[i];
            cuts = cuts.Where(c => c != null).Select(c => match[c.transform].gameObject).ToList();
            foreach (var move in moves) move.Item = match[move.Item];

            MenuPage.Forget(original, work);
            Undo.RecordObject(original, "Quick setup");
            original.SetActive(false);
            Window.SetTarget(work, originalController);
            return Outcome.Done("Made " + name + ". Your own avatar is switched off, and keeps its meshes, toggles and menu.",
                "Both use the same pictures. If those need too much memory, they get smaller on your own avatar too. Its Poiyomi materials can also be unlocked, which only matters when you upload it.");
        }

        Outcome Connect()
        {
            if (export.Length > 0)
            {
                AnimatorController animator;
                string report = AnimatorConnect.Run(work, export, out animator);
                if (animator == null) return Outcome.Stop("The toggles could not be connected.", report);
                ownClips = AssetDatabase.GetAssetPath(animator).StartsWith("Assets/Connected Animators/", StringComparison.Ordinal);
                Window.SetTarget(work, animator);
                bool look = report.Contains("Still pointing at VRChat materials") || report.Contains("Not converted, so toggles") || report.Contains("was exported without the materials");
                return look ? Outcome.Check("Connected, but some colors may not change or may look pink. The details say which.", report) : Outcome.Done("Connected " + animator.name + ".", report);
            }
            if (controller == null) return Outcome.Skip("This avatar has no toggles.");

            // Later stages change the animator, and the original still uses this one.
            string path = AssetDatabase.GetAssetPath(controller);
            if (!AssetDatabase.IsValidFolder(OutputParent)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(OutputParent));
            AssetDatabase.SaveAssets();
            string target = AssetDatabase.GenerateUniqueAssetPath(OutputParent + "/" + Path.GetFileNameWithoutExtension(path) + ".controller");
            if (!AssetDatabase.CopyAsset(path, target)) return Outcome.Stop("The animator could not be copied.");
            var copy = AssetDatabase.LoadAssetAtPath<AnimatorController>(target);
            var main = ToolkitWindow.FindMainAnimator(work);
            if (main != null)
            {
                main.objectReferenceValue = copy;
                main.serializedObject.ApplyModifiedProperties();
            }
            work.GetComponent<Animator>().runtimeAnimatorController = copy;
            Window.SetTarget(work, copy);
            return Outcome.Done("The toggles were connected already. The copy has its own animator now.");
        }

        Outcome Attach()
        {
            if (moves.Count == 0) return Outcome.Skip("No items had to move to a bone.");
            if (controller != null && !ownClips) return Outcome.Check("The items stay where they are, because moving them would change the original's animations. Use Attach to bone in step 1.");
            List<string> attached = new List<string>(), stuck = new List<string>(); // stuck: the avatar doesn't have the bone that was chosen
            foreach (var move in moves.Where(m => m.Item != null))
            {
                var bone = QuickPlan.BoneOf(work, move.Choice);
                if (bone == null) { stuck.Add(move.Item.name); continue; }
                if (move.Item.parent == bone) continue;
                // Animations find an object by its place, so no two can have the same.
                string name = move.Item.name;
                for (int i = 2; bone.Find(move.Item.name) != null; i++) move.Item.name = name + " " + i;
                string from = PathBelow(move.Item.parent, name);
                Undo.SetTransformParent(move.Item, bone, "Attach to bone");
                if (controller != null) Follow(from, AnimationUtility.CalculateTransformPath(move.Item, work.transform));
                attached.Add(name + " to " + bone.name);
            }
            AssetDatabase.SaveAssets();
            string left = stuck.Count == 0 ? "" : " This avatar doesn't have the bone you chose for " + string.Join(", ", stuck) + ", so use Attach to bone in step 1 for that.";
            if (attached.Count == 0) return stuck.Count > 0 ? Outcome.Check(left) : Outcome.Skip("The items are on their bones already.");
            return Outcome.Check("Attached " + string.Join(", ", attached) + ". Check in the scene that " + (attached.Count == 1 ? "it is" : "they are") + " in the right place, and move " + (attached.Count == 1 ? "it" : "them") + " if not." + left);
        }

        string PathBelow(Transform parent, string name)
        {
            string path = AnimationUtility.CalculateTransformPath(parent, work.transform);
            return path.Length == 0 ? name : path + "/" + name;
        }

        // Makes the animations look for an item in its new place.
        void Follow(string from, string to)
        {
            Func<string, bool> inside = p => p == from || p.StartsWith(from + "/", StringComparison.Ordinal);
            foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
            {
                var curves = AnimationUtility.GetCurveBindings(clip).Where(b => inside(b.path)).ToList();
                var swaps = AnimationUtility.GetObjectReferenceCurveBindings(clip).Where(b => inside(b.path)).ToList();
                foreach (var binding in curves)
                {
                    // Where it was in the old place means nothing in the new one.
                    bool place = binding.path == from && binding.type == typeof(Transform) && !binding.propertyName.StartsWith("m_LocalScale", StringComparison.Ordinal);
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    AnimationUtility.SetEditorCurve(clip, binding, null);
                    if (place) continue;
                    var moved = binding;
                    moved.path = to + binding.path.Substring(from.Length);
                    AnimationUtility.SetEditorCurve(clip, moved, curve);
                }
                foreach (var binding in swaps)
                {
                    var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                    AnimationUtility.SetObjectReferenceCurve(clip, binding, null);
                    var moved = binding;
                    moved.path = to + binding.path.Substring(from.Length);
                    AnimationUtility.SetObjectReferenceCurve(clip, moved, keys);
                }
                if (curves.Count + swaps.Count > 0) EditorUtility.SetDirty(clip);
            }
        }

        Outcome Cut()
        {
            cuts.RemoveAll(c => c == null);
            if (cuts.Count == 0) return Outcome.Skip("Every mesh stays.");
            var cut = CutPlan.Make(work, controller, cuts);
            string report = cut.Report();
            bool used = cut.Users.Count > 0;
            int count = cut.Delete();
            cuts.Clear();
            string text = "Left out " + count + (count == 1 ? " mesh." : " meshes.");
            return used ? Outcome.Check(text + " Other parts pointed at them, and the details name those.", report) : Outcome.Done(text, report);
        }

        Outcome Merge()
        {
            var outcome = Window.Ready<MergePage>().Auto();
            if (avatar != null && avatar != work)
            {
                work = avatar; // the merged copy
                made.Add(work);
            }
            return outcome;
        }

        Outcome Combine()
        {
            var chosen = controller != null ? Window.Ready<MenuPage>() : null;
            return Window.Ready<MaterialPage>().Auto(chosen != null ? chosen.Chosen() : null, chosen != null ? chosen.Defaults(controller) : new Dictionary<string, float>());
        }

        Outcome AddPhysics()
        {
            if (physics.Length == 0) return Outcome.Skip("No physics to add.");
            return Window.Ready<PhysicsPage>().Auto(physics, system, hands);
        }
    }
}
