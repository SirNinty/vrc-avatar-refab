// Step 2 of VRC Avatar Refab: see what is over the limits, and delete what you don't need.
//
// Ticking "Cut" only recalculates the totals. The Cut tab shows what deleting the ticked meshes changes in the Hierarchy,
// and nothing is deleted until you press its button. Your mesh and material files are never touched, and Ctrl+Z brings everything back.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class MeshReportPage : ToolPage
    {
        // Somnium Space limits, from its avatar validation screen (December 2026).
        const long MaxTriangles = 500000;
        const int MaxMeshes = 30;
        const int MaxSkinned = 20;
        const int MaxSlots = 40, MaxMemory = 160;

        class Row
        {
            public GameObject Object;
            public string Name;
            public string Path;
            public bool Skinned;
            public string State;
            public bool Shown;
            public long Triangles;
            public int BlendShapes;
            public Material[] Materials;
            public string MaterialNames;
            public int SharesWith; // other meshes that use at least one of the same materials
            public bool Cut;
            public MeshAdvice Advice = MeshAdvice.Nothing;
        }

        class MaterialRow
        {
            public Material Material;
            public string Name;
            public string Shader;
            public int Slots;
            public List<Row> Users = new List<Row>();
            public string UserNames;
        }

        class Totals
        {
            public long Triangles;
            public int Meshes;
            public int Skinned;
            public int Slots;
            public int UniqueMaterials;
        }

        enum SortBy { Name, Type, State, Triangles, BlendShapes, Slots, SharesWith, Advice }

        List<Row> rows = new List<Row>();
        List<MaterialRow> materialRows = new List<MaterialRow>();
        SortBy sortBy = SortBy.Triangles;
        bool descending = true;
        int tab;
        string search = "";
        Vector2 scroll;
        [NonSerialized] GUIStyle overStyle; // Unity would keep styles of an older version after an update
        [NonSerialized] GUIStyle numberStyle;
        // For the mesh list: no space around the cells, so they line up with the headings.
        [NonSerialized] GUIStyle cellStyle, cellNumberStyle, cellBoldStyle, cellLinkStyle, cellTickStyle;
        CutPlan plan;
        string planFor = "";
        string result = "";

        const int CutTab = 2;

        void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndo;
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
        }

        // Undo can bring deleted meshes back.
        void OnUndo()
        {
            if (Window == null || avatar == null || rows.Count == MeshCount()) return;
            result = "";
            Rescan();
            Repaint();
        }

        int MeshCount()
        {
            return avatar.GetComponentsInChildren<Renderer>(true).Count(r => r is SkinnedMeshRenderer || r is MeshRenderer);
        }

        // Reads the avatar again and keeps the ticks.
        void Rescan()
        {
            var ticked = new HashSet<GameObject>(rows.Where(r => r.Cut && r.Object != null).Select(r => r.Object));
            Scan();
            foreach (Row row in rows) row.Cut = ticked.Contains(row.Object);
        }

        protected override void OnTargetChanged()
        {
            result = "";
            search = "";
            Scan();
        }

        // Earlier steps change the numbers. Keep the list if something is ticked, because a scan clears the ticks.
        protected override void OnOpened()
        {
            if (!rows.Any(r => r.Cut)) Scan();
        }

        // ---------- Reading the avatar ----------

        [NonSerialized] List<Verdict> early;

        // Problems that step 9 would report too. They have nothing to do with the steps in between, so it's better to know them now.
        void FindEarly()
        {
            early = new List<Verdict>();
            double memory = ValidatePage.TextureMemory(avatar);
            if (memory > MaxMemory)
                early.Add(Verdict.Yellow("The pictures use about " + memory.ToString("0") + " MB of texture memory, and Somnium allows " + MaxMemory
                    + ". Go to step 9, open Picture sizes, choose Save memory and press Suggest what to make smaller. You can do that now or at the end."));
            foreach (var clip in MeshBoxes.EndlessClips(avatar, controller))
                early.Add(Verdict.Yellow(clip.name + " is an animation of " + clip.length.ToString("N0") + " seconds, and Somnium's check freezes on it. Go to step 9, open Mesh boxes and press Shorten endless animations. Do this after step 6, because that may remove it."));
        }

        void Scan()
        {
            rows.Clear();
            early = null;
            if (avatar != null) FindEarly();
            materialRows.Clear();
            plan = null;
            scroll = Vector2.zero;
            if (avatar == null) return;

            Transform root = avatar.transform;
            foreach (Renderer renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var skinned = renderer as SkinnedMeshRenderer;
                if (skinned == null && !(renderer is MeshRenderer)) continue; // particles, trails, lines

                Mesh mesh;
                if (skinned != null)
                {
                    mesh = skinned.sharedMesh;
                }
                else
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    mesh = filter != null ? filter.sharedMesh : null;
                }

                var row = new Row
                {
                    Object = renderer.gameObject,
                    Name = renderer.name,
                    Path = PathFrom(root, renderer.transform),
                    Skinned = skinned != null,
                    Triangles = CountTriangles(mesh),
                    BlendShapes = mesh != null ? mesh.blendShapeCount : 0,
                    Materials = renderer.sharedMaterials
                };
                row.MaterialNames = string.Join(", ", row.Materials.Select(MaterialName));
                row.Shown = renderer.enabled && IsOn(root, renderer.transform);
                row.State = mesh == null ? "No mesh"
                    : IsEditorOnly(root, renderer.transform) ? "EditorOnly"
                    : row.Shown ? "Shown" : "Hidden";
                rows.Add(row);
            }

            var advice = MeshAdvice.For(avatar, rows.Select(r => r.Object.GetComponent<Renderer>()), r => rows.First(row => row.Object == r.gameObject).Triangles);
            foreach (Row row in rows) row.Advice = advice[row.Object.GetComponent<Renderer>()];

            BuildMaterialRows();
            Sort();
        }

        void BuildMaterialRows()
        {
            var byMaterial = new Dictionary<Material, MaterialRow>();
            foreach (Row row in rows)
            {
                foreach (Material material in row.Materials)
                {
                    if (material == null) continue;
                    MaterialRow entry;
                    if (!byMaterial.TryGetValue(material, out entry))
                    {
                        entry = new MaterialRow
                        {
                            Material = material,
                            Name = material.name,
                            Shader = material.shader != null ? material.shader.name : "(none)"
                        };
                        byMaterial.Add(material, entry);
                    }
                    entry.Slots++;
                    if (!entry.Users.Contains(row)) entry.Users.Add(row);
                }
            }

            foreach (MaterialRow entry in byMaterial.Values)
                entry.UserNames = string.Join(", ", entry.Users.Select(u => u.Name));

            foreach (Row row in rows)
            {
                row.SharesWith = row.Materials
                    .Where(m => m != null)
                    .SelectMany(m => byMaterial[m].Users)
                    .Distinct()
                    .Count(other => other != row);
            }

            materialRows = byMaterial.Values
                .OrderByDescending(m => m.Users.Count)
                .ThenBy(m => m.Name)
                .ToList();
        }

        // Uses index counts, so it also works on meshes without Read/Write enabled.
        static long CountTriangles(Mesh mesh)
        {
            if (mesh == null) return 0;
            long total = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                long indices = mesh.GetIndexCount(i);
                MeshTopology topology = mesh.GetTopology(i);
                if (topology == MeshTopology.Triangles) total += indices / 3;
                else if (topology == MeshTopology.Quads) total += indices / 2;
            }
            return total;
        }

        // The avatar root's own on/off state is ignored, so a hidden avatar still reports properly.
        static bool IsOn(Transform root, Transform t)
        {
            for (; t != null && t != root; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        static bool IsEditorOnly(Transform root, Transform t)
        {
            for (; t != null && t != root; t = t.parent)
                if (t.CompareTag("EditorOnly")) return true;
            return false;
        }

        static string PathFrom(Transform root, Transform t)
        {
            if (t == root) return t.name;
            string path = t.name;
            for (t = t.parent; t != null && t != root; t = t.parent) path = t.name + "/" + path;
            return path;
        }

        static string MaterialName(Material material)
        {
            return material != null ? material.name : "(empty slot)";
        }

        static Totals Sum(IEnumerable<Row> source)
        {
            var totals = new Totals();
            var unique = new HashSet<Material>();
            foreach (Row row in source)
            {
                totals.Triangles += row.Triangles;
                totals.Meshes++;
                if (row.Skinned) totals.Skinned++;
                totals.Slots += row.Materials.Length;
                foreach (Material material in row.Materials)
                    if (material != null) unique.Add(material);
            }
            totals.UniqueMaterials = unique.Count;
            return totals;
        }

        void Sort()
        {
            Func<Row, IComparable> key;
            switch (sortBy)
            {
                case SortBy.Name: key = r => r.Name; break;
                case SortBy.Type: key = r => r.Skinned ? "Skinned" : "Static"; break;
                case SortBy.State: key = r => r.State; break;
                case SortBy.BlendShapes: key = r => r.BlendShapes; break;
                case SortBy.Slots: key = r => r.Materials.Length; break;
                case SortBy.Advice: key = r => r.Advice.Kind; break;
                case SortBy.SharesWith: key = r => r.SharesWith; break;
                default: key = r => r.Triangles; break;
            }
            rows = (descending ? rows.OrderByDescending(key) : rows.OrderBy(key))
                .ThenByDescending(r => r.Triangles)
                .ToList();
        }

        // ---------- Window ----------

        protected override void Draw()
        {
            if (cellStyle == null)
            {
                overStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleRight };
                overStyle.normal.textColor = new Color(0.9f, 0.3f, 0.25f);
                numberStyle = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight };
                cellStyle = Cell(EditorStyles.label, TextAnchor.MiddleLeft);
                cellNumberStyle = Cell(EditorStyles.label, TextAnchor.MiddleRight);
                cellBoldStyle = Cell(EditorStyles.boldLabel, TextAnchor.MiddleLeft);
                cellLinkStyle = Cell(EditorStyles.linkLabel, TextAnchor.MiddleLeft);
                cellTickStyle = new GUIStyle(EditorStyles.toggle) { margin = new RectOffset(0, 0, 1, 1) };
            }

            EditorGUILayout.Space();
            if (avatar == null)
            {
                ToolPage.Box("Pick your avatar at the top of the window.", MessageType.Info);
                return;
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Rescan (clears Cut ticks)"))
            {
                result = "";
                Scan();
                Redraw();
            }
            if (CopyButton("Copy report"))
            {
                EditorGUIUtility.systemCopyBuffer = BuildText();
                ShowNotification(new GUIContent("Report copied"));
            }
            if (GUILayout.Button("Save CSV"))
            {
                SaveCsv();
                Redraw();
            }
            EditorGUILayout.EndHorizontal();

            DrawTotals();

            int newTab = GUILayout.Toolbar(tab, new[] { "Meshes (" + rows.Count + ")", "Materials (" + materialRows.Count + ")", "Cut (" + rows.Count(r => r.Cut) + ")" });
            if (newTab != tab)
            {
                tab = newTab;
                scroll = Vector2.zero;
                Redraw();
            }

            if (tab == 0) DrawMeshes();
            else if (tab == CutTab) DrawCuts();
            else DrawMaterials();
        }

        static GUIStyle Cell(GUIStyle source, TextAnchor alignment)
        {
            return new GUIStyle(source) { alignment = alignment, margin = new RectOffset(0, 0, 1, 1), padding = new RectOffset(6, 6, 0, 0), clipping = TextClipping.Clip, wordWrap = false };
        }

        // The layout has changed mid-event, so stop here and draw again from the top.
        void Redraw()
        {
            Repaint();
            GUIUtility.ExitGUI();
        }

        // Only triangles and meshes that don't bend have to be cut here. Steps 3 and 4 lower the rest.
        static Verdict CutVerdict(Totals all, Totals kept)
        {
            string triangles = all.Triangles.ToString("N0") + " of " + MaxTriangles.ToString("N0") + " triangles";
            if (all.Triangles > MaxTriangles)
                return Verdict.Yellow("The avatar has " + triangles + (kept.Triangles <= MaxTriangles ? ". The meshes you ticked are enough to make it fit, so delete them on the Cut tab." : ". Tick meshes that you can do without in the Cut column."));
            if (all.Meshes - all.Skinned >= MaxMeshes)
                return Verdict.Yellow("The avatar has " + (all.Meshes - all.Skinned) + " meshes that step 3 can't merge, because they aren't skinned. Cut some of them. Somnium allows " + MaxMeshes + " meshes in all.");
            return Verdict.Green("OK to skip: the avatar has " + triangles + ", so nothing has to be cut." +
                (all.Meshes > MaxMeshes || all.Skinned > MaxSkinned ? " Step 3 lowers the number of meshes." : all.Slots > MaxSlots ? " Steps 3 and 4 lower the material slots." : ""));
        }

        void DrawTotals()
        {
            Totals all = Sum(rows);
            Totals shown = Sum(rows.Where(r => r.Shown));
            Totals kept = Sum(rows.Where(r => !r.Cut));

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("", GUILayout.Width(130));
            foreach (string heading in new[] { "Everything", "Shown now", "After cuts", "Somnium limit" })
                GUILayout.Label(heading, numberStyle, GUILayout.Width(100));
            EditorGUILayout.EndHorizontal();

            DrawTotal("Triangles", all.Triangles, shown.Triangles, kept.Triangles, MaxTriangles);
            DrawTotal("Meshes", all.Meshes, shown.Meshes, kept.Meshes, MaxMeshes);
            DrawTotal("Skinned meshes", all.Skinned, shown.Skinned, kept.Skinned, MaxSkinned);
            DrawTotal("Material slots", all.Slots, shown.Slots, kept.Slots, MaxSlots);
            DrawTotal("Different materials", all.UniqueMaterials, shown.UniqueMaterials, kept.UniqueMaterials, -1);
            EditorGUILayout.EndVertical();
            CutVerdict(all, kept).Draw();
            if (early != null) foreach (Verdict verdict in early) verdict.Draw();
        }

        void DrawTotal(string label, long all, long shown, long kept, long limit)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(130));
            foreach (long value in new[] { all, shown, kept })
                GUILayout.Label(value.ToString("N0"), limit >= 0 && value > limit ? overStyle : numberStyle, GUILayout.Width(100));
            GUILayout.Label(limit >= 0 ? limit.ToString("N0") : "-", numberStyle, GUILayout.Width(100));
            EditorGUILayout.EndHorizontal();
        }

        void DrawMeshes()
        {
            DrawAdvice();
            var found = rows.Where(r => search.Trim().Length == 0 || r.Path.IndexOf(search.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            EditorGUILayout.BeginHorizontal();
            string newSearch = EditorGUILayout.TextField(new GUIContent("Search", "Finds meshes by name, or by the name of an object they are inside."), search);
            GUILayout.Label(found.Count + " of " + rows.Count, numberStyle, GUILayout.Width(70));
            bool tickAll = GUILayout.Button("Tick these", GUILayout.Width(90));
            bool untickAll = GUILayout.Button("Untick these", GUILayout.Width(90));
            EditorGUILayout.EndHorizontal();
            if (tickAll || untickAll)
            {
                foreach (Row row in found) row.Cut = tickAll;
                Redraw();
            }
            if (newSearch != search)
            {
                search = newSearch;
                scroll = Vector2.zero;
                Redraw();
            }

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("Cut", cellStyle, GUILayout.Width(30));
            Header("Mesh", SortBy.Name, 200);
            Header("Triangles", SortBy.Triangles, 80);
            Header("Type", SortBy.Type, 65);
            Header("State", SortBy.State, 75);
            Header("Slots", SortBy.Slots, 50);
            Header("Shares with", SortBy.SharesWith, 85);
            Header("Blendshapes", SortBy.BlendShapes, 90);
            Header("Advice", SortBy.Advice, 100);
            GUILayout.Label("Materials", cellStyle, GUILayout.MinWidth(40));
            EditorGUILayout.EndHorizontal();

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (Row row in found)
            {
                Rect line = EditorGUILayout.BeginHorizontal();
                if (row.Advice.Kind != AdviceKind.None && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, Highlight(row.Advice.Kind));
                row.Cut = GUILayout.Toggle(row.Cut, GUIContent.none, cellTickStyle, GUILayout.Width(30));
                if (GUILayout.Button(new GUIContent(row.Name, row.Path), cellLinkStyle, GUILayout.Width(200)))
                    Reveal(row.Object);
                GUILayout.Label(row.Triangles.ToString("N0"), cellNumberStyle, GUILayout.Width(80));
                GUILayout.Label(row.Skinned ? "Skinned" : "Static", cellStyle, GUILayout.Width(65));
                GUILayout.Label(row.State, cellStyle, GUILayout.Width(75));
                GUILayout.Label(row.Materials.Length.ToString(), cellNumberStyle, GUILayout.Width(50));
                GUILayout.Label(row.SharesWith.ToString(), cellNumberStyle, GUILayout.Width(85));
                GUILayout.Label(row.BlendShapes.ToString(), cellNumberStyle, GUILayout.Width(90));
                GUILayout.Label(new GUIContent(row.Advice.Label, row.Advice.Reason), row.Advice.Kind == AdviceKind.Cut ? cellBoldStyle : cellStyle, GUILayout.Width(100));
                // Cut off at the edge of the window instead of making the list scroll sideways.
                GUILayout.Label(new GUIContent(row.MaterialNames, row.MaterialNames), cellStyle, GUILayout.MinWidth(40));
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        static Color Highlight(AdviceKind kind)
        {
            return kind == AdviceKind.Cut ? new Color(0.9f, 0.2f, 0.15f, 0.3f)
                : kind == AdviceKind.Attach ? new Color(1f, 0.55f, 0f, 0.28f)
                : new Color(1f, 0.9f, 0.2f, 0.16f);
        }

        void DrawAdvice()
        {
            int cut = rows.Count(r => r.Advice.Kind == AdviceKind.Cut), attach = rows.Count(r => r.Advice.Kind == AdviceKind.Attach);
            if (cut + attach == 0) return;
            string text = cut == 0 ? "" : Count(cut, "mesh looks", "meshes look") + " like part of a VRChat effect that doesn't work in Somnium. We recommend cutting " + (cut == 1 ? "it" : "them") + " (red). ";
            if (attach > 0) text += Count(attach, "mesh doesn't", "meshes don't") + " follow the body: attach " + (attach == 1 ? "it" : "them") + " to a bone in step 1, or cut " + (attach == 1 ? "it" : "them") + " (orange). ";
            text += "Yellow ones only need a look. Point at the Advice column to see why.";
            bool tick;
            using (new EditorGUILayout.HorizontalScope())
            {
                ToolPage.Box(text, MessageType.Warning);
                using (new EditorGUI.DisabledScope(!rows.Any(r => r.Advice.Kind == AdviceKind.Cut && !r.Cut)))
                    tick = GUILayout.Button("Tick recommended", GUILayout.Width(130), GUILayout.Height(38));
            }
            if (!tick) return;
            foreach (Row row in rows.Where(r => r.Advice.Kind == AdviceKind.Cut)) row.Cut = true;
            Redraw();
        }

        void Header(string label, SortBy column, float width)
        {
            string arrow = sortBy != column ? "" : descending ? " ▼" : " ▲";
            if (!GUILayout.Button(label + arrow, EditorStyles.toolbarButton, GUILayout.Width(width))) return;
            descending = sortBy == column ? !descending : column != SortBy.Name;
            sortBy = column;
            Sort();
            Redraw();
        }

        void DrawMaterials()
        {
            ToolPage.Box("Meshes listed on the same line already share a material, so they are the easiest to merge.", MessageType.None);
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("Material", GUILayout.Width(200));
            GUILayout.Label("Meshes", GUILayout.Width(55));
            GUILayout.Label("Slots", GUILayout.Width(45));
            GUILayout.Label("Shader", GUILayout.Width(200));
            GUILayout.Label("Used by");
            EditorGUILayout.EndHorizontal();

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (MaterialRow entry in materialRows)
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(entry.Name, EditorStyles.linkLabel, GUILayout.Width(200)))
                    Reveal(entry.Material);
                GUILayout.Label(entry.Users.Count.ToString(), GUILayout.Width(55));
                GUILayout.Label(entry.Slots.ToString(), GUILayout.Width(45));
                GUILayout.Label(new GUIContent(entry.Shader, entry.Shader), GUILayout.Width(200));
                GUILayout.Label(new GUIContent(entry.UserNames, entry.UserNames), EditorStyles.wordWrappedLabel);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        // ---------- Cutting ----------

        // Only before a layout, so the controls stay the same for the rest of the event.
        void RefreshPlan()
        {
            if (Event.current.type != EventType.Layout) return;
            if (rows.Any(r => r.Object == null)) Rescan(); // something was deleted by hand
            string wanted = string.Join("\n", rows.Where(r => r.Cut).Select(r => r.Path).OrderBy(p => p));
            if (plan != null && planFor == wanted && !plan.IsStale) return;
            planFor = wanted;
            plan = CutPlan.Make(avatar, controller, rows.Where(r => r.Cut).Select(r => r.Object));
        }

        void DrawCuts()
        {
            RefreshPlan();
            if (result.Length > 0) Verdict.Green(result).Draw();
            if (plan == null || plan.Items.Count + plan.Groups.Count == 0)
            {
                if (result.Length == 0) ToolPage.Box("Tick Cut next to the meshes you don't need, on the Meshes tab. This tab then shows what deleting them changes.", MessageType.Info);
                return;
            }

            bool inProject = EditorUtility.IsPersistent(avatar);
            if (inProject) ToolPage.Box("To delete meshes, use the avatar in the scene, not a prefab from the Project window.", MessageType.Warning);
            else ToolPage.Box("Nothing is deleted until you press the button. It only changes this avatar in the scene, not your mesh and material files, and Ctrl+Z brings everything back.", MessageType.Info);
            using (new EditorGUI.DisabledScope(inProject || Application.isPlaying || plan.Items.Count == 0 && !plan.Groups.Any(g => g.Chosen)))
                if (GUILayout.Button(plan.Items.Count > 0 ? "Delete " + Count(plan.Items.Count, "mesh", "meshes") : "Delete the ticked objects", GUILayout.Height(28))) EditorApplication.delayCall += DeleteCuts;

            scroll = EditorGUILayout.BeginScrollView(scroll);
            var deleted = plan.Items.Where(i => i.Kept == null).ToList();
            if (deleted.Count > 0) Heading("Deleted from the Hierarchy (" + deleted.Count + ")");
            foreach (var item in deleted) DrawChange(item.Object, item.Path, item.Inside.Length > 0 ? "together with " + item.Inside : "");

            var stripped = plan.Items.Where(i => i.Kept != null).ToList();
            if (stripped.Count > 0) Heading("Mesh removed, object stays (" + stripped.Count + ")");
            foreach (var item in stripped) DrawChange(item.Object, item.Path, "stays because " + item.Kept);

            DrawGroups(plan.Groups.Where(g => !g.Leftover).ToList(), "Objects left without a mesh",
                       "Tick the ones to delete as well, with everything in them. If one has more than meshes in it, it starts unticked so you can decide.", "also has ", "nothing else in it");
            DrawGroups(plan.Groups.Where(g => g.Leftover).ToList(), "Other objects without a mesh",
                       "No mesh or bone needs these. They are often left over from a VRChat effect, or from a tool that only works in VRChat. Tick the ones you don't need.", "has ", "empty");

            if (plan.Users.Count > 0)
            {
                Heading("Still used by other parts (" + plan.Users.Count + ")");
                EditorGUILayout.LabelField("These settings lose what they point to. Check that you don't need them.", EditorStyles.wordWrappedLabel);
                foreach (string user in plan.Users) EditorGUILayout.LabelField(user, EditorStyles.wordWrappedLabel);
            }
            if (plan.Options.Count > 0)
            {
                Heading("Toggle options that will show nothing (" + plan.Options.Count + ")");
                EditorGUILayout.LabelField(string.Join(", ", plan.Options), EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField("Your animator is not changed. Leave these options out when you build the menu in step 7.", EditorStyles.wordWrappedLabel);
            }
            if (plan.LooseBones > 0)
            {
                Heading("Bones");
                EditorGUILayout.LabelField(Count(plan.LooseBones, "bone", "bones") + " will no longer be used by any mesh. They stay, unless they are in something listed above.", EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.EndScrollView();
        }

        static void DrawGroups(List<CutPlan.Group> groups, string title, string help, string has, string empty)
        {
            if (groups.Count == 0) return;
            Heading(title + " (" + groups.Count + ")");
            EditorGUILayout.LabelField(help, EditorStyles.wordWrappedLabel);
            foreach (var group in groups)
                using (new EditorGUILayout.HorizontalScope())
                {
                    group.Chosen = EditorGUILayout.Toggle(group.Chosen, GUILayout.Width(20));
                    DrawChange(group.Object, group.Path, group.Inside.Length > 0 ? has + group.Inside : empty);
                }
        }

        static void Heading(string text)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(text, EditorStyles.boldLabel);
        }

        static void DrawChange(GameObject item, string path, string note)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent(item != null ? item.name : path, path), EditorStyles.linkLabel, GUILayout.Width(260))) Reveal(item);
                GUILayout.Label(new GUIContent(note, note), EditorStyles.wordWrappedLabel);
            }
        }

        static string Count(int number, string one, string many)
        {
            return number + " " + (number == 1 ? one : many);
        }

        void DeleteCuts()
        {
            if (avatar == null || plan == null || plan.IsStale || Application.isPlaying) return;
            Totals before = Sum(rows);
            int groups = plan.Groups.Count(g => g.Chosen);
            int count = plan.Delete();
            Scan();
            Totals after = Sum(rows);
            result = "Deleted " + Count(count, "mesh", "meshes") + (groups > 0 ? " and " + Count(groups, "other object", "other objects") : "") + ". Triangles " + before.Triangles.ToString("N0") + " to " + after.Triangles.ToString("N0") +
                     ", meshes " + before.Meshes + " to " + after.Meshes + ", skinned meshes " + before.Skinned + " to " + after.Skinned +
                     ", material slots " + before.Slots + " to " + after.Slots + ". Save the scene to keep this, or press Ctrl+Z to undo it.";
            Repaint();
        }

        static void Reveal(UnityEngine.Object target)
        {
            if (target == null) return; // deleted since the last scan
            Selection.activeObject = target;
            EditorGUIUtility.PingObject(target);
        }

        // ---------- Export ----------

        string BuildText()
        {
            Totals all = Sum(rows);
            Totals shown = Sum(rows.Where(r => r.Shown));
            Totals kept = Sum(rows.Where(r => !r.Cut));
            var text = new StringBuilder();
            text.AppendLine("Avatar mesh report: " + avatar.name);
            text.AppendLine("Totals: triangles | meshes | skinned | material slots | different materials");
            text.AppendLine("Everything: " + Line(all));
            text.AppendLine("Shown now: " + Line(shown));
            text.AppendLine("After cuts: " + Line(kept));
            text.AppendLine();
            text.AppendLine("Cut | Path | Triangles | Type | State | Blendshapes | Advice | Materials");
            foreach (Row r in rows)
                text.AppendLine(string.Join(" | ", new[]
                {
                    r.Cut ? "cut" : "keep", r.Path, r.Triangles.ToString(), r.Skinned ? "Skinned" : "Static",
                    r.State, r.BlendShapes.ToString(), r.Advice.Label.Length > 0 ? r.Advice.Label : "-", r.MaterialNames
                }));
            if (rows.Any(r => r.Cut))
            {
                // The plan on screen has the groups the user ticked.
                var cuts = tab == CutTab && plan != null && !plan.IsStale ? plan : CutPlan.Make(avatar, controller, rows.Where(r => r.Cut).Select(r => r.Object));
                text.AppendLine();
                text.Append(cuts.Report());
            }
            text.AppendLine();
            text.AppendLine("Material | Shader | Slots | Used by");
            foreach (MaterialRow m in materialRows)
                text.AppendLine(string.Join(" | ", new[] { m.Name, m.Shader, m.Slots.ToString(), m.UserNames }));
            return text.ToString();
        }

        static string Line(Totals t)
        {
            return t.Triangles + " | " + t.Meshes + " | " + t.Skinned + " | " + t.Slots + " | " + t.UniqueMaterials;
        }

        void SaveCsv()
        {
            string path = EditorUtility.SaveFilePanel("Save mesh report", "", "avatar-mesh-report", "csv");
            if (string.IsNullOrEmpty(path)) return;

            var csv = new StringBuilder();
            csv.AppendLine("Cut,Mesh,Path,Triangles,Type,State,Material slots,Shares material with,Blendshapes,Advice,Materials");
            foreach (Row r in rows)
                csv.AppendLine(string.Join(",", new[]
                {
                    r.Cut ? "yes" : "", Quote(r.Name), Quote(r.Path), r.Triangles.ToString(),
                    r.Skinned ? "Skinned" : "Static", r.State, r.Materials.Length.ToString(),
                    r.SharesWith.ToString(), r.BlendShapes.ToString(), r.Advice.Label, Quote(r.MaterialNames)
                }));
            try
            {
                File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
                ShowNotification(new GUIContent("CSV saved"));
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog("Could not save the CSV", e.Message, "OK");
            }
        }

        static string Quote(string value)
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
