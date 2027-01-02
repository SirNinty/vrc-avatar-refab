// Step 3 of VRC Avatar Refab: merge parts.
//
// Merges toggle parts into a few skinned meshes and gives each part its own Poiyomi or lilToon
// "UV Tile Discard" tile. It then makes a copy of the avatar's animator in which the existing
// toggle clips drive those tiles, keeping blendshape changes, color swaps and existing tiles.
//
// It works on a new copy of the avatar in the scene. The original avatar, its meshes, materials,
// clips and animator are not edited (the original is only switched off so the two don't overlap).
// New files go in Assets/AvatarPartMerger/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Collections;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering;

namespace SomniumAvatarToolkit
{
    public class MergePage : ToolPage
    {
        const int MaxTiles = 16, MaxSkinned = 20, MaxSlots = 40, MaxMeshes = 30;
        static readonly Color[] GroupColors =
        {
            new Color(0.13f, 0.59f, 0.95f), new Color(1f, 0.60f, 0f), new Color(0.30f, 0.69f, 0.31f), new Color(0.91f, 0.12f, 0.39f), new Color(0.61f, 0.35f, 0.85f),
            new Color(0f, 0.74f, 0.83f), new Color(0.95f, 0.85f, 0.15f), new Color(0.60f, 0.45f, 0.35f), new Color(0.75f, 0.75f, 0.75f)
        };

        static readonly string[] Groups =
        {
            "Don't merge", "Hair", "Tops", "Pants", "Shoes", "HeadAccessories", "Accessories", "Extra1", "Extra2", "Clothes"
        };
        static readonly string[] ChannelNames = { "Automatic", "UV1", "UV2", "UV3" };

        [Serializable]
        class Part
        {
            public SkinnedMeshRenderer Renderer;
            public int Group;
            public int Suggested; // the group from MergeIdeas, and why
            public string Why = "";
        }

        class MergeResult
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Mesh;
        }

        [SerializeField] List<Part> parts = new List<Part>();
        [SerializeField] int channelChoice;
        List<Material> swapMaterials = new List<Material>(); // materials that clips swap in
        [SerializeField] string report = "";
        [SerializeField] AnimatorController mergedController;
        [SerializeField] bool keepReport; // the result of a merge stays when the window moves on to the merged copy
        Vector2 scroll;
        Vector2 reportScroll;

        protected override void OnTargetChanged()
        {
            if (!keepReport) report = "";
            keepReport = false;
            Scan();
        }

        protected override void OnOpened()
        {
            FindSwapMaterials();
        }

        void Scan()
        {
            parts.Clear();
            FindSwapMaterials();
            if (avatar == null) return;
            foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).OrderBy(r => r.name))
            {
                if (renderer.sharedMesh == null) continue;
                if (renderer.GetComponent<Cloth>() != null) continue; // cloth needs its own mesh
                parts.Add(new Part { Renderer = renderer });
            }
            var ideas = parts.Select(p => new MergeIdea
            {
                Name = p.Renderer.name,
                Materials = p.Renderer.sharedMaterials.Where(m => m != null).Select(m => m.name + "|" + m.GetInstanceID()).ToArray(),
                // A face or body has many blendshapes, and the lip sync looks for it.
                Fixed = p.Renderer.name.EndsWith("_Merged") || p.Renderer.sharedMesh.blendShapeCount > 40
            }).ToList();
            MergeIdeas.Suggest(ideas);
            for (int i = 0; i < parts.Count; i++)
            {
                parts[i].Group = parts[i].Suggested = ideas[i].Group;
                parts[i].Why = ideas[i].Why;
            }
            SortParts();
        }

        void FindSwapMaterials()
        {
            swapMaterials.Clear();
            if (controller == null) return;
            foreach (AnimationClip clip in controller.animationClips.Where(c => c != null).Distinct())
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    foreach (ObjectReferenceKeyframe key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                    {
                        var material = key.value as Material;
                        if (material != null && !swapMaterials.Contains(material)) swapMaterials.Add(material);
                    }
        }

        static GUIStyle reason;
        static GUIStyle ReasonStyle { get { return reason ?? (reason = new GUIStyle(EditorStyles.label) { fontSize = EditorStyles.miniLabel.fontSize, alignment = TextAnchor.MiddleLeft }); } }

        // Parts of one group together, and the ones that stay separate at the end.
        void SortParts()
        {
            parts = parts.OrderBy(p => p.Group == 0 ? int.MaxValue : p.Group).ThenBy(p => p.Renderer != null ? p.Renderer.name : "").ToList();
        }

        // ---------- Window ----------

        protected override void Draw()
        {
            EditorGUILayout.Space();
            if (avatar == null)
            {
                ToolPage.Box("Pick your avatar at the top of the window.", MessageType.Info);
                return;
            }

            ToolPage.Box("Each color is a suggested group, and each group becomes one mesh. Somnium allows " + MaxSkinned + " skinned meshes, so merging makes room while every toggle keeps working. " +
                                    "Parts that share a material are best kept together, because they then use one material slot instead of two. You can change any group in the list.", MessageType.Info);
            NeedVerdict().Draw();
            channelChoice = EditorGUILayout.Popup(
                new GUIContent("Store tiles in", "Automatic picks a UV channel that none of the parts use."),
                channelChoice, ChannelNames);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset list"))
            {
                report = "";
                Scan();
                Redraw();
            }
            if (GUILayout.Button("Set all to Don't merge"))
                foreach (Part part in parts) part.Group = 0;
            if (GUILayout.Button("Sort by group"))
            {
                SortParts();
                Redraw();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("Part", GUILayout.Width(260));
            GUILayout.Label(new GUIContent("Merge into", "Parts with the same name here become one mesh. The names are only labels."), GUILayout.Width(150));
            GUILayout.Label("Suggested because of");
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (Part part in parts)
            {
                Rect row = EditorGUILayout.BeginHorizontal();
                if (part.Group > 0 && Event.current.type == EventType.Repaint)
                {
                    Color color = GroupColors[(part.Group - 1) % GroupColors.Length];
                    EditorGUI.DrawRect(new Rect(row.x, row.y, 4, row.height), color);
                    color.a = 0.22f;
                    EditorGUI.DrawRect(row, color);
                }
                GUILayout.Space(6);
                string label = part.Renderer != null ? part.Renderer.name : "(deleted)";
                if (GUILayout.Button(label, EditorStyles.linkLabel, GUILayout.Width(260)) && part.Renderer != null)
                    EditorGUIUtility.PingObject(part.Renderer);
                part.Group = EditorGUILayout.Popup(part.Group, Groups, GUILayout.Width(150));
                GUILayout.Label(part.Group > 0 && part.Group == part.Suggested ? part.Why : "", ReasonStyle);
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            DrawForecast();

            string problem = FindProblem();
            ToolPage.Box(
                problem ?? "Ready. This makes a merged copy and switches the original off. All the merged parts will then show at once in the scene. That is normal: the animator hides the unused ones in Play mode and in game.",
                problem != null ? MessageType.Warning : MessageType.Info);

            List<string> stuck = CantHide();
            if (stuck.Count > 0)
                ToolPage.Box("These materials use a shader that can't hide parts of a merged mesh. If the part has a toggle, set it to Don't merge, or change the material to Poiyomi Toon or the normal lilToon (not Lite) first:\n" +
                                        string.Join("\n", stuck.Take(8)) + (stuck.Count > 8 ? "\nand " + (stuck.Count - 8) + " more" : ""), MessageType.Warning);

            List<Material> locked = LockedMaterials();
            EditorGUI.BeginDisabledGroup(locked.Count == 0);
            if (GUILayout.Button("Select locked materials (" + locked.Count + ")")) Selection.objects = locked.ToArray();
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(problem != null);
            // Delayed so that mesh data is read outside the window's drawing code.
            if (GUILayout.Button("Create merged copy", GUILayout.Height(28))) EditorApplication.delayCall += Run;
            EditorGUI.EndDisabledGroup();

            bool hasReport = !string.IsNullOrEmpty(report);
            if (hasReport) Verdict.Show(report);
            reportScroll = EditorGUILayout.BeginScrollView(reportScroll, GUILayout.Height(150));
            EditorGUILayout.TextArea(hasReport ? report : "The result will appear here.", ReportStyle, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
            EditorGUI.BeginDisabledGroup(!hasReport);
            if (CopyButton("Copy result")) EditorGUIUtility.systemCopyBuffer = report;
            EditorGUI.EndDisabledGroup();
        }

        // Whether the avatar needs merging at all.
        Verdict NeedVerdict()
        {
            var renderers = avatar.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToList();
            int skinned = renderers.Count(r => r is SkinnedMeshRenderer), slots = renderers.Sum(r => r.sharedMaterials.Length);
            string now = renderers.Count + " of " + MaxMeshes + " meshes, " + skinned + " of " + MaxSkinned + " skinned meshes and " + slots + " of " + MaxSlots + " material slots.";
            if (skinned <= MaxSkinned && renderers.Count <= MaxMeshes && slots <= MaxSlots) return Verdict.Green("OK to skip: the avatar has " + now);
            if (skinned <= MaxSkinned && renderers.Count <= MaxMeshes)
                return Verdict.Yellow("The avatar has " + now + (renderers.Any(r => r.name.EndsWith("_Merged")) ? " Continue with step 4, which lowers the material slots." : " Merge parts that share materials, because step 4 lowers the slots of merged meshes only."));
            return Verdict.Yellow("The avatar has " + now + " Merge parts below to make it fit.");
        }

        // How many meshes and material slots the chosen groups leave. An estimate, because clips that swap materials can need extra slots.
        void DrawForecast()
        {
            var renderers = avatar.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToList();
            int skinned = renderers.Count(r => r is SkinnedMeshRenderer), slots = renderers.Sum(r => r.sharedMaterials.Length);
            int newSkinned = skinned, newSlots = slots;
            foreach (List<Part> group in ActiveGroups().Where(g => g.Count > 1))
            {
                var worn = group.SelectMany(p => p.Renderer.sharedMaterials).ToList();
                newSkinned -= group.Count - 1;
                newSlots -= worn.Count - worn.Distinct().Count();
            }
            ToolPage.Box("After merging, about " + newSkinned + " skinned meshes (now " + skinned + ", limit " + MaxSkinned + ") and " + newSlots + " material slots (now " + slots + ", limit " + MaxSlots + ")." +
                (newSkinned > MaxSkinned ? " That is still too many meshes, so merge more parts." : "") + (newSlots > MaxSlots ? " Step 4 can lower the material slots further." : ""),
                newSkinned > MaxSkinned ? MessageType.Warning : MessageType.Info);
        }

        // Merged parts are hidden by their UV tile, which only Poiyomi and the full lilToon can do.
        List<string> CantHide()
        {
            return parts.Where(p => p.Group > 0 && p.Renderer != null)
                .SelectMany(p => p.Renderer.sharedMaterials.Where(m => m != null && m.shader != null && !m.shader.name.StartsWith("Hidden/Locked/") && !Shaders.CanHideTiles(m))
                    .Select(m => p.Renderer.name + ": " + m.name + " (" + m.shader.name + ")"))
                .Distinct().ToList();
        }

        void Redraw()
        {
            Repaint();
            GUIUtility.ExitGUI();
        }

        List<List<Part>> ActiveGroups()
        {
            return parts.Where(p => p.Group > 0 && p.Renderer != null)
                .GroupBy(p => p.Group)
                .OrderBy(g => g.Key)
                .Select(g => g.ToList())
                .ToList();
        }

        string FindProblem()
        {
            if (EditorUtility.IsPersistent(avatar)) return "Use the avatar in the scene, not the prefab in the Project window.";
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Leave Play mode first.";
            if (parts.Any(p => p.Group > 0 && p.Renderer == null)) return "Some parts were deleted. Press Reset list.";

            if (controller == null) return "Pick the animator with the avatar's toggles at the top of the window.";

            List<List<Part>> groups = ActiveGroups();
            if (groups.Count == 0) return "Choose at least two parts to merge.";
            foreach (List<Part> group in groups)
            {
                string name = Groups[group[0].Group];
                if (group.Count < 2) return name + " has only one part. Add another or set it to Don't merge.";
                if (group.Count > MaxTiles) return name + " has " + group.Count + " parts. The most is " + MaxTiles + ".";
                foreach (Part part in group)
                {
                    Mesh mesh = part.Renderer.sharedMesh;
                    for (int i = 0; i < mesh.subMeshCount; i++)
                        if (mesh.GetTopology(i) != MeshTopology.Triangles)
                            return part.Renderer.name + " isn't made only of triangles, so it can't be merged.";
                }
            }

            int locked = LockedMaterials().Count;
            if (locked > 0)
                return locked + " materials are locked. Press Select locked materials, then use the top menu: Assets > Poiyomi > Materials > Unlock Materials.";

            if (PickChannel(groups) < 0) return "Every extra UV channel is used by some part. Choose which one to overwrite above.";
            return null;
        }

        // Materials on the parts to merge, plus the ones their clips may swap in.
        List<Material> LockedMaterials()
        {
            return parts.Where(p => p.Group > 0 && p.Renderer != null)
                .SelectMany(p => p.Renderer.sharedMaterials)
                .Concat(swapMaterials)
                .Where(m => m != null && m.shader != null && m.shader.name.StartsWith("Hidden/Locked/"))
                .Distinct()
                .ToList();
        }

        int PickChannel(List<List<Part>> groups)
        {
            if (channelChoice > 0) return channelChoice;
            for (int channel = 3; channel >= 1; channel--)
            {
                VertexAttribute attribute = VertexAttribute.TexCoord0 + channel;
                if (!groups.SelectMany(g => g).Any(p => p.Renderer.sharedMesh.HasVertexAttribute(attribute))) return channel;
            }
            return -1;
        }

        // ---------- Merging ----------

        void Run()
        {
            if (avatar == null || FindProblem() != null) return;
            GameObject copy = null;
            try
            {
                copy = Instantiate(avatar, avatar.transform.parent);
                copy.name = avatar.name + " (merged)";
                copy.SetActive(true);
                report = Merge(copy);
                Undo.RegisterCreatedObjectUndo(copy, "Create merged avatar");
                Undo.RecordObject(avatar, "Create merged avatar");
                avatar.SetActive(false);
                Selection.activeGameObject = copy;
                keepReport = true;
                Window.SetTarget(copy, mergedController);
            }
            catch (Exception e)
            {
                if (copy != null) DestroyImmediate(copy);
                Debug.LogException(e);
                report = "Stopped, and the original avatar was not changed.\n" + e;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                Repaint();
            }
        }

        // For Quick setup. Uses the suggested groups, and merges more when those are not enough.
        internal Outcome Auto()
        {
            var need = NeedVerdict();
            if (need.Skip) return Outcome.Skip(need.Text.Replace("OK to skip: the", "The"));
            if (controller == null) return Outcome.Stop("This avatar is over Somnium's limits, and merging needs an animator with its toggles. Pick one at the top of the window.");
            channelChoice = 0;
            SuggestEnough();
            var locked = LockedMaterials();
            if (locked.Count > 0)
            {
                AnimatorConnect.Unlock(locked.ToArray());
                AssetDatabase.SaveAssets();
            }
            FreeChannel();
            string problem = FindProblem();
            if (problem != null) return Outcome.Stop(problem);
            int before = Skinned();
            var merged = ActiveGroups().SelectMany(g => g).ToList();
            string faded = string.Join(", ", merged.Where(p => instant.Contains(PathOf(p))).Select(p => p.Renderer.name)),
                kept = string.Join("\n", merged.Where(p => dissolving.ContainsKey(PathOf(p))).Select(p => "- " + p.Renderer.name + ": " + string.Join(", ", dissolving[PathOf(p)].Take(4))));
            try { Run(); }
            finally { instant.Clear(); } // merging by hand keeps the effect
            if (faded.Length > 0) report += "\nThese appear and disappear at once now, without their dissolve effect, because that would dissolve everything they are merged with: " + faded + ".\n";
            if (kept.Length > 0) report += "\nThese kept their dissolve effect, because these animations hide them with it:\n" + kept + "\n";
            if (report.StartsWith("Stopped", StringComparison.Ordinal)) return Outcome.Stop("The parts could not be merged.", report);
            int after = Skinned(), meshes = avatar.GetComponentsInChildren<Renderer>(true).Count(r => r is SkinnedMeshRenderer || r is MeshRenderer);
            string text = "Merged " + before + " skinned meshes into " + after + "." + (faded.Length > 0 ? " Merged clothes switch at once now, instead of dissolving." : ""), look = Outcome.ToCheck(report.Split(new[] { "\nThese " }, StringSplitOptions.None)[0]);
            if (after > MaxSkinned || meshes > MaxMeshes)
                return Outcome.Check(text + " That is still over Somnium's limit of " + MaxSkinned + " skinned meshes and " + MaxMeshes + " meshes in all, so cut some that you don't need.", report);
            return look.Length > 0 ? Outcome.Check(text + " Have a look at these:\n" + look, report) : Outcome.Done(text, report);
        }

        int Skinned()
        {
            return avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length;
        }

        void SuggestEnough()
        {
            Scan();
            var clips = ReadClips(controller);
            var cantHide = new HashSet<Material>(parts.SelectMany(p => p.Renderer.sharedMaterials).Concat(swapMaterials)
                .Where(m => m != null && m.shader != null && !m.shader.name.StartsWith("Hidden/Locked/") && !Shaders.CanHideTiles(m)));
            var ideas = parts.Select(p =>
            {
                string path = AnimationUtility.CalculateTransformPath(p.Renderer.transform, avatar.transform);
                var mesh = p.Renderer.sharedMesh;
                return new MergeIdea
                {
                    Name = p.Renderer.name, Group = p.Group, Why = p.Why,
                    Materials = p.Renderer.sharedMaterials.Where(m => m != null).Select(m => m.name + "|" + m.GetInstanceID()).ToArray(),
                    Fixed = p.Renderer.name.EndsWith("_Merged") || mesh.blendShapeCount > 40,
                    // Without tiles a part can't be hidden, and it would always show.
                    Loose = p.Renderer.sharedMaterials.Any(m => m != null && cantHide.Contains(m)) ||
                            clips.SelectMany(c => c.Objects).Any(o => o.Binding.path == path && o.Keys.Any(k => k.value is Material && cantHide.Contains((Material)k.value))) ||
                            Enumerable.Range(0, mesh.subMeshCount).Any(i => mesh.GetTopology(i) != MeshTopology.Triangles),
                    Tiles = 1 + clips.SelectMany(c => c.Floats).Where(f => f.Binding.path == path).Select(f => TileLogic.OldTile(f.Binding.propertyName)).Where(t => t >= 0).Distinct().Count()
                };
            }).ToList();
            int all = avatar.GetComponentsInChildren<Renderer>(true).Count(r => r is SkinnedMeshRenderer || r is MeshRenderer);
            int slots = avatar.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).Sum(r => r.sharedMaterials.Length);
            // Step 4 can only lower the slots of merged meshes, so too many slots ask for more merging too.
            MergeIdeas.Fit(ideas, Mathf.Max(Skinned() - MaxSkinned, all - MaxMeshes, slots - MaxSlots));
            for (int i = 0; i < parts.Count; i++) parts[i].Group = ideas[i].Group;
            KeepApart(clips, all, slots);
        }

        [NonSerialized] readonly HashSet<string> instant = new HashSet<string>(); // parts that lose their dissolve effect in the merge
        [NonSerialized] readonly Dictionary<string, List<string>> dissolving = new Dictionary<string, List<string>>(); // parts that need it, and the animations that hide them with it

        string PathOf(Part part)
        {
            return AnimationUtility.CalculateTransformPath(part.Renderer.transform, avatar.transform);
        }

        static bool IsDissolve(string property)
        {
            return property.StartsWith("material._Dissolve", StringComparison.Ordinal) || property.StartsWith("material._EnableDissolve", StringComparison.Ordinal);
        }

        // Clothes often dissolve while a toggle also switches them off. Then the effect is only for show, and can go.
        void FindDissolving(List<ClipData> clips)
        {
            instant.Clear();
            dissolving.Clear();
            // An animation that plays once on the way to another state isn't how a part ends up.
            var states = controller.layers.Where(l => l.stateMachine != null).SelectMany(l => AllStates(l.stateMachine)).ToList();
            var stays = new HashSet<AnimationClip>();
            foreach (var state in states.Where(s => !s.transitions.Any(t => t.hasExitTime && t.conditions.Length == 0))) CollectClips(state.motion, stays);
            foreach (Part part in parts)
            {
                string path = PathOf(part);
                var hiding = new List<string>();
                bool any = false;
                foreach (var clip in clips)
                {
                    var own = clip.Floats.Where(f => f.Binding.path == path && f.Curve.length > 0).ToList();
                    if (!own.Any(f => IsDissolve(f.Binding.propertyName))) continue;
                    any = true;
                    if (!stays.Contains(clip.Clip) || !own.Any(f => f.Binding.propertyName.StartsWith("material._DissolveAlpha") && Last(f) > 0.5f)) continue; // 1 is invisible
                    if (!own.Any(f => (f.Binding.propertyName == "m_IsActive" || f.Binding.propertyName == "m_Enabled") && Last(f) < 0.5f)) hiding.Add(clip.Clip.name);
                }
                if (hiding.Count > 0) dissolving[path] = hiding;
                else if (any) instant.Add(path);
            }
        }

        static float Last(FloatCurve curve)
        {
            return curve.Curve.keys[curve.Curve.length - 1].value;
        }

        // Some toggles can't work quite the same on a merged part. Those parts stay out, as long as there is room for more meshes.
        void KeepApart(List<ClipData> clips, int all, int slots)
        {
            FindDissolving(clips);
            Func<Part, string> pathOf = PathOf;
            var curves = clips.Select(c => c.Floats.ToLookup(f => f.Binding.path)).ToList();
            // One toggle hides a piece of another part, such as straps that lie under a jacket. After a merge, two toggles would fight over that piece.
            var hides = parts.ToDictionary(p => p, p =>
            {
                string path = pathOf(p);
                return (dissolving.ContainsKey(path) ? dissolving[path].Count : 0) + curves.Count(c => c[path].All(f => f.Binding.propertyName != "m_IsActive") && c[path].Any(f =>
                    TileLogic.OldTile(f.Binding.propertyName) >= 0 && f.Curve.keys.Any(k => k.value > 0.5f) ||
                    f.Binding.propertyName == "m_Enabled" && typeof(Renderer).IsAssignableFrom(f.Binding.type) && f.Curve.keys.Any(k => k.value < 0.5f)));
            });
            // A material setting, such as the one that makes hair dissolve, moves every part of a mesh. For each part: clip and setting > values.
            var settings = parts.ToDictionary(p => p, p =>
            {
                string path = pathOf(p);
                var found = new Dictionary<string, string>();
                for (int i = 0; i < curves.Count; i++)
                    foreach (var f in curves[i][path].Where(f => !(instant.Contains(path) && IsDissolve(f.Binding.propertyName)) && f.Binding.propertyName.StartsWith("material.") && TileLogic.OldTile(f.Binding.propertyName) < 0 && !Fades.IsLighting(f.Binding.propertyName.Substring("material.".Length))))
                        found[i + "|" + f.Binding.propertyName] = string.Join(",", f.Curve.keys.Select(k => k.value.ToString("R")));
                return found;
            });
            Func<Part, Part, int> clashes = (a, b) => settings[a].Count(s => settings[b].ContainsKey(s.Key) && settings[b][s.Key] != s.Value);

            int saved = ActiveGroups().Sum(g => g.Count - 1), room = Mathf.Min(MaxSkinned - (Skinned() - saved), MaxMeshes - (all - saved));
            // Step 4 can't lower the slots of a part that stays out, and needs about two for every merged mesh.
            Func<int> loose = () => slots - ActiveGroups().Sum(g => g.Sum(p => p.Renderer.sharedMaterials.Length)) + 2 * ActiveGroups().Count;
            while (room > 0)
            {
                var worst = ActiveGroups().SelectMany(g => g.Select(p => new { Part = p, Size = g.Count, Count = hides[p] + g.Where(o => o != p).Sum(o => clashes(p, o)) }))
                    .Where(p => p.Count > 0).OrderByDescending(p => p.Count).FirstOrDefault();
                if (worst == null) return;
                // A group of two stops being a group, which costs one mesh as well.
                var leave = worst.Size == 2 ? ActiveGroups().First(g => g.Contains(worst.Part)) : new List<Part> { worst.Part };
                int group = worst.Part.Group;
                foreach (Part part in leave) part.Group = 0;
                if (loose() > MaxSlots)
                {
                    foreach (Part part in leave) part.Group = group;
                    return;
                }
                room--;
            }
        }

        // The tiles need a UV channel that no part uses. When there is none, the few parts that use the emptiest one stay out.
        void FreeChannel()
        {
            var groups = ActiveGroups();
            if (groups.Count == 0 || PickChannel(groups) >= 0) return;
            var active = groups.SelectMany(g => g).ToList();
            var users = Enumerable.Range(1, 3).Select(c => active.Where(p => p.Renderer.sharedMesh.HasVertexAttribute(VertexAttribute.TexCoord0 + c)).ToList()).OrderBy(u => u.Count).First();
            if (users.Count * 4 > active.Count) return;
            foreach (Part part in users) part.Group = 0;
            foreach (var alone in ActiveGroups().Where(g => g.Count == 1)) alone[0].Group = 0;
        }

        string Merge(GameObject copy)
        {
            var log = new StringBuilder();
            var warnings = new List<string>();
            List<List<Part>> groups = ActiveGroups();
            int channel = PickChannel(groups);
            string folder = MakeFolder(avatar.name);

            // The copy has the same hierarchy, so parts match up by position in this list.
            SkinnedMeshRenderer[] originals = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            SkinnedMeshRenderer[] copies = copy.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var match = new Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer>();
            for (int i = 0; i < originals.Length; i++) match[originals[i]] = copies[i];

            log.AppendLine("Merged copy: " + copy.name);
            log.AppendLine("Skinned meshes before: " + copies.Length);
            log.AppendLine("Files: " + folder);
            log.AppendLine("Tiles stored in: UV" + channel);

            // Read the clips from the copy. An animator can hold clips inside its own file, as VRCFury's does,
            // and copying the animator copies those too.
            AnimatorController newController = CopyController(controller, folder);
            List<ClipData> clips = ReadClips(newController);
            var plans = new List<List<PartPlan>>();
            foreach (List<Part> group in groups)
            {
                List<PartPlan> planned = PlanGroup(copy.transform, group.Select(p => match[p.Renderer]).ToList(), clips, warnings);
                if (planned.Count >= 2) plans.Add(planned);
                else warnings.Add(Groups[group[0].Group] + " was not merged, because fewer than two of its parts can be.");
                foreach (PartPlan plan in planned) plan.GroupName = Groups[group[0].Group];
            }
            if (plans.Count == 0) throw new InvalidOperationException("None of the chosen parts could be merged.\n" + string.Join("\n", warnings));

            Dictionary<Material, Material> replacements = SwapMaterials(copy, plans, clips, channel, folder, warnings);
            // These are the copies, so the avatar that this started from keeps the effect.
            Func<PartPlan, IEnumerable<Material>> wears = p => p.Source.sharedMaterials.Concat(clips.SelectMany(c => c.Objects).Where(o => o.Binding.path == p.Path).SelectMany(o => o.Keys).Select(k => k.value as Material)
                .Select(m => m != null && replacements.ContainsKey(m) ? replacements[m] : m)).Where(m => m != null);
            var still = new HashSet<Material>(plans.SelectMany(p => p).Where(p => !instant.Contains(p.Path)).SelectMany(wears));
            foreach (Material material in plans.SelectMany(p => p).Where(p => instant.Contains(p.Path)).SelectMany(wears).Distinct().Where(m => !still.Contains(m) && m.HasProperty("_EnableDissolve")).ToList())
            {
                material.SetFloat("_EnableDissolve", 0f);
                material.DisableKeyword("DISTORT");
                EditorUtility.SetDirty(material);
            }

            var removed = new HashSet<UnityEngine.Object>();
            for (int g = 0; g < plans.Count; g++)
            {
                List<PartPlan> plan = plans[g];
                EditorUtility.DisplayProgressBar("Merging parts", "Merging " + plan[0].GroupName, (float)g / plans.Count);

                List<SkinnedMeshRenderer> sources = plan.Select(p => p.Source).ToList();
                string objectName = UniqueChildName(copy.transform, plan[0].GroupName + "_Merged");
                foreach (PartPlan part in plan) part.MergedPath = objectName;
                MergeResult result = MergeGroup(copy.transform, objectName, plan, clips, channel, warnings);
                AssetDatabase.CreateAsset(result.Mesh, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + objectName + ".asset"));

                float error = LargestDifference(sources, result.Renderer);
                log.AppendLine();
                log.AppendLine(objectName + ": " + plan.Count + " parts, " + result.Renderer.sharedMaterials.Length + " materials, "
                    + result.Mesh.blendShapeCount + " blendshapes, " + plan.Sum(p => p.TileCount) + " of " + MaxTiles + " tiles");
                log.AppendLine("  Position check: largest difference " + (error * 1000f).ToString("0.###") + " mm");
                if (error > 0.001f) warnings.Add(objectName + " doesn't line up exactly with the original parts. Compare them before using it.");
                foreach (PartPlan part in plan)
                    log.AppendLine("  " + part.Path + ": tile " + part.MainTile + (part.SubTiles.Count > 0
                        ? ", plus " + string.Join(", ", part.SubTiles.Select(t => t.Value + " (was " + TileProperty(t.Key) + ")")) : ""));
                foreach (SkinnedMeshRenderer source in sources) removed.Add(source);
            }

            EditorUtility.DisplayProgressBar("Merging parts", "Converting toggles", 1);
            int converted;
            ConvertController(newController, clips, plans.SelectMany(p => p).ToList(), replacements, instant, folder, warnings, out converted);
            log.AppendLine();
            log.AppendLine("Animator: " + AssetDatabase.GetAssetPath(newController) + " (" + converted + " clips converted)");

            UpdateReferences(copy, controller, newController, removed, warnings);
            var animator = copy.GetComponent<Animator>();
            if (animator != null && animator.runtimeAnimatorController == null) animator.runtimeAnimatorController = newController; // so Play mode can test the toggles
            mergedController = newController;
            foreach (UnityEngine.Object source in removed)
            {
                string name = source.name;
                DestroyImmediate(source);
                if (source != null) warnings.Add("Couldn't remove the old mesh from " + name + ". Another component on it needs it.");
            }

            AssetDatabase.SaveAssets();
            log.AppendLine();
            log.AppendLine("Skinned meshes after: " + copy.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length);
            if (warnings.Count > 0)
            {
                log.AppendLine();
                log.AppendLine("Check these:");
                foreach (string warning in warnings.Distinct()) log.AppendLine("- " + warning);
            }
            return log.ToString();
        }

        static string MakeFolder(string avatarName)
        {
            const string parent = "Assets/AvatarPartMerger";
            if (!AssetDatabase.IsValidFolder(parent)) AssetDatabase.CreateFolder("Assets", "AvatarPartMerger");
            string path = AssetDatabase.GenerateUniqueAssetPath(parent + "/" + SafeName(avatarName));
            string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
            string created = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(created)) throw new IOException("Couldn't create a folder in " + parent);
            return created;
        }

        static string SafeName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }))
                name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.');
            return name.Length > 0 ? name : "Unnamed";
        }

        static string UniqueChildName(Transform parent, string name)
        {
            string candidate = name;
            for (int i = 2; parent.Find(candidate) != null; i++) candidate = name + i;
            return candidate;
        }

        // Each material used by a merged part is copied once and replaced everywhere on the merged
        // avatar, so the original materials stay as they were and the material count doesn't grow.
        static Dictionary<Material, Material> SwapMaterials(GameObject copy, List<List<PartPlan>> plans, List<ClipData> clips,
            int channel, string folder, List<string> warnings)
        {
            var paths = new HashSet<string>(plans.SelectMany(p => p).Select(p => p.Path));
            IEnumerable<Material> swapped = clips.SelectMany(c => c.Objects)
                .Where(o => paths.Contains(o.Binding.path))
                .SelectMany(o => o.Keys)
                .Select(k => k.value as Material);

            var replacements = new Dictionary<Material, Material>();
            foreach (Material source in plans.SelectMany(p => p).SelectMany(p => p.Source.sharedMaterials).Concat(swapped).ToList())
            {
                if (source == null || replacements.ContainsKey(source)) continue;
                Material material = Instantiate(source);
                material.name = source.name;
                if (Shaders.CanHideTiles(material))
                {
                    Shaders.TurnOnTiles(material);
                    material.SetFloat("_UDIMDiscardMode", 0); // vertex mode
                    material.SetFloat("_UDIMDiscardUV", channel);
                    for (int tile = 0; tile < MaxTiles; tile++)
                    {
                        material.SetFloat(TileProperty(tile), 0);
                        material.SetOverrideTag(TileProperty(tile) + "Animated", "1"); // stays animatable once locked
                    }
                }
                else
                {
                    warnings.Add("Material " + source.name + " uses " + source.shader.name + ", which can't hide parts of a merged mesh, so toggles can't hide it.");
                }
                AssetDatabase.CreateAsset(material, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafeName(source.name) + ".mat"));
                replacements.Add(source, material);
            }

            foreach (Renderer renderer in copy.GetComponentsInChildren<Renderer>(true))
            {
                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material replacement;
                    if (materials[i] == null || !replacements.TryGetValue(materials[i], out replacement)) continue;
                    materials[i] = replacement;
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = materials;
            }
            return replacements;
        }

        static string TileProperty(int tile)
        {
            return "_UDIMDiscardRow" + tile / 4 + "_" + tile % 4;
        }

        static MergeResult MergeGroup(Transform avatarRoot, string objectName, List<PartPlan> plan, List<ClipData> clips,
            int channel, List<string> warnings)
        {
            List<SkinnedMeshRenderer> sources = plan.Select(p => p.Source).ToList();
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var tangents = new List<Vector4>();
            var colors = new List<Color>();
            var uvs = new List<Vector4>[8];
            var uvSize = new int[8];
            bool hasColors = false;

            var bones = new List<Transform>();
            var bindposes = new List<Matrix4x4>();
            var bonesPerVertex = new List<byte>();
            var weights = new List<BoneWeight1>();

            var materials = new List<Material>();
            var slotKeys = new List<string>();
            var triangles = new List<List<int>>();
            var starts = new int[sources.Count];

            for (int ch = 0; ch < 8; ch++)
            {
                uvs[ch] = new List<Vector4>();
                foreach (SkinnedMeshRenderer source in sources)
                    uvSize[ch] = Mathf.Max(uvSize[ch], source.sharedMesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + ch));
            }
            uvSize[channel] = 2;

            for (int s = 0; s < sources.Count; s++)
            {
                SkinnedMeshRenderer source = sources[s];
                Mesh mesh = source.sharedMesh;
                int count = mesh.vertexCount;
                int start = vertices.Count;
                starts[s] = start;

                vertices.AddRange(mesh.vertices);
                if (vertices.Count != start + count) throw new InvalidOperationException("Couldn't read the mesh of " + source.name);

                Vector3[] partNormals = mesh.normals;
                Vector4[] partTangents = mesh.tangents;
                if (partNormals.Length != count || partTangents.Length != count)
                {
                    Mesh temporary = Instantiate(mesh);
                    if (partNormals.Length != count) temporary.RecalculateNormals();
                    temporary.RecalculateTangents();
                    partNormals = temporary.normals;
                    partTangents = temporary.tangents;
                    DestroyImmediate(temporary);
                }
                normals.AddRange(partNormals);
                tangents.AddRange(partTangents.Length == count ? partTangents : Enumerable.Repeat(new Vector4(1, 0, 0, 1), count));

                Color[] partColors = mesh.colors;
                hasColors |= partColors.Length == count;
                colors.AddRange(partColors.Length == count ? partColors : Enumerable.Repeat(Color.white, count));

                for (int ch = 0; ch < 8; ch++)
                {
                    if (uvSize[ch] == 0) continue;
                    if (ch == channel)
                    {
                        // The middle of each vertex's tile.
                        uvs[ch].AddRange(plan[s].VertexTiles.Select(t => new Vector4(t % 4 + 0.5f, t / 4 + 0.5f, 0, 0)));
                        continue;
                    }
                    var partUvs = new List<Vector4>();
                    mesh.GetUVs(ch, partUvs);
                    uvs[ch].AddRange(partUvs.Count == count ? partUvs : Enumerable.Repeat(Vector4.zero, count));
                }

                AddWeights(source, mesh, bones, bindposes, bonesPerVertex, weights, warnings);

                // Unity draws the last submesh again for each extra material.
                Material[] partMaterials = source.sharedMaterials;
                if (partMaterials.Length < mesh.subMeshCount)
                    warnings.Add(source.name + " has submeshes without a material. They were invisible, so they were left out.");
                plan[s].SlotMap = new int[partMaterials.Length];
                for (int m = 0; m < partMaterials.Length; m++)
                {
                    // Parts share a slot only if they use the same material and clips always swap it the same way.
                    string key = (partMaterials[m] != null ? partMaterials[m].GetInstanceID() : 0) + SwapSignature(clips, plan[s].Path, m);
                    int slot = slotKeys.IndexOf(key);
                    if (slot < 0)
                    {
                        slot = materials.Count;
                        slotKeys.Add(key);
                        materials.Add(partMaterials[m]);
                        triangles.Add(new List<int>());
                    }
                    plan[s].SlotMap[m] = slot;
                    int submesh = Mathf.Min(m, mesh.subMeshCount - 1);
                    foreach (int index in mesh.GetIndices(submesh, true)) triangles[slot].Add(index + start);
                }
            }

            var merged = new Mesh { name = objectName };
            merged.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            merged.SetVertices(vertices);
            merged.SetNormals(normals);
            merged.SetTangents(tangents);
            if (hasColors) merged.SetColors(colors);
            for (int ch = 0; ch < 8; ch++)
            {
                if (uvSize[ch] == 0) continue;
                if (uvSize[ch] <= 2) merged.SetUVs(ch, uvs[ch].Select(v => new Vector2(v.x, v.y)).ToList());
                else merged.SetUVs(ch, uvs[ch]);
            }
            merged.subMeshCount = triangles.Count;
            for (int i = 0; i < triangles.Count; i++) merged.SetTriangles(triangles[i], i, false);

            var perVertexArray = new NativeArray<byte>(bonesPerVertex.ToArray(), Allocator.Temp);
            var weightArray = new NativeArray<BoneWeight1>(weights.ToArray(), Allocator.Temp);
            merged.SetBoneWeights(perVertexArray, weightArray);
            perVertexArray.Dispose();
            weightArray.Dispose();
            merged.bindposes = bindposes.ToArray();

            List<float> shapeWeights = AddBlendShapes(merged, plan, clips, starts);
            merged.RecalculateBounds();

            SkinnedMeshRenderer first = sources[0];
            var holder = new GameObject(objectName);
            holder.layer = first.gameObject.layer;
            holder.transform.SetParent(avatarRoot, false);
            var renderer = holder.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = merged;
            renderer.bones = bones.ToArray();
            renderer.sharedMaterials = materials.ToArray();
            renderer.rootBone = sources.Select(r => r.rootBone).FirstOrDefault(b => b != null);
            renderer.localBounds = CombinedBounds(sources, renderer.rootBone != null ? renderer.rootBone : holder.transform);
            FitBounds(sources, renderer);
            renderer.quality = first.quality;
            renderer.updateWhenOffscreen = sources.Any(r => r.updateWhenOffscreen);
            renderer.shadowCastingMode = first.shadowCastingMode;
            renderer.receiveShadows = first.receiveShadows;
            renderer.lightProbeUsage = first.lightProbeUsage;
            renderer.reflectionProbeUsage = first.reflectionProbeUsage;
            renderer.probeAnchor = first.probeAnchor;
            for (int i = 0; i < shapeWeights.Count; i++) renderer.SetBlendShapeWeight(i, shapeWeights[i]);

            return new MergeResult { Renderer = renderer, Mesh = merged };
        }

        // The same bone is only shared between parts when its bind pose matches too. Otherwise it is
        // listed twice, which keeps every part exactly where it was.
        static void AddWeights(SkinnedMeshRenderer source, Mesh mesh, List<Transform> bones, List<Matrix4x4> bindposes,
            List<byte> bonesPerVertex, List<BoneWeight1> weights, List<string> warnings)
        {
            Transform[] partBones = source.bones;
            Matrix4x4[] partBindposes = mesh.bindposes;
            NativeArray<byte> partPerVertex = mesh.GetBonesPerVertex();

            if (partBones.Length == 0 || partBindposes.Length == 0 || partPerVertex.Length != mesh.vertexCount)
            {
                Transform follow = source.rootBone != null ? source.rootBone : source.transform;
                int bone = FindOrAddBone(follow, Matrix4x4.identity, bones, bindposes);
                for (int i = 0; i < mesh.vertexCount; i++)
                {
                    bonesPerVertex.Add(1);
                    weights.Add(new BoneWeight1 { boneIndex = bone, weight = 1 });
                }
                warnings.Add(source.name + " had no bone weights, so it now follows " + follow.name + ". Check that it moves correctly.");
                return;
            }

            var map = new int[partBindposes.Length];
            for (int i = 0; i < map.Length; i++)
            {
                Transform bone = i < partBones.Length ? partBones[i] : null;
                if (bone == null) warnings.Add(source.name + " has a missing bone.");
                map[i] = FindOrAddBone(bone, partBindposes[i], bones, bindposes);
            }

            bonesPerVertex.AddRange(partPerVertex);
            foreach (BoneWeight1 weight in mesh.GetAllBoneWeights())
            {
                BoneWeight1 moved = weight;
                moved.boneIndex = map[Mathf.Clamp(weight.boneIndex, 0, map.Length - 1)];
                weights.Add(moved);
            }
        }

        static int FindOrAddBone(Transform bone, Matrix4x4 bindpose, List<Transform> bones, List<Matrix4x4> bindposes)
        {
            for (int i = 0; i < bones.Count; i++)
                if (bones[i] == bone && Same(bindposes[i], bindpose)) return i;
            bones.Add(bone);
            bindposes.Add(bindpose);
            return bones.Count - 1;
        }

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > 0.00001f * Mathf.Max(1f, Mathf.Abs(a[i]))) return false;
            return true;
        }

        class Shape
        {
            public string Name;
            public string Original;
            public float Weight;
            public float[] Frames;
            public string Signature;
            public List<KeyValuePair<int, int>> Users = new List<KeyValuePair<int, int>>(); // source, shape index
        }

        // Shapes with the same name become one shape if they have the same value now and every clip moves
        // them the same way. Otherwise the later one gets the part's name added.
        static List<float> AddBlendShapes(Mesh merged, List<PartPlan> plan, List<ClipData> clips, int[] starts)
        {
            List<SkinnedMeshRenderer> sources = plan.Select(p => p.Source).ToList();
            var shapes = new List<Shape>();
            for (int s = 0; s < sources.Count; s++)
            {
                Mesh mesh = sources[s].sharedMesh;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = mesh.GetBlendShapeName(i);
                    string original = name;
                    float weight = sources[s].GetBlendShapeWeight(i);
                    var frames = new float[mesh.GetBlendShapeFrameCount(i)];
                    for (int f = 0; f < frames.Length; f++) frames[f] = mesh.GetBlendShapeFrameWeight(i, f);
                    string signature = weight.ToString("R") + CurveSignature(clips, plan[s].Path, "blendShape." + original);

                    Shape shape = shapes.Find(x => x.Original == original
                        && x.Signature == signature && x.Frames.SequenceEqual(frames));
                    if (shape == null)
                    {
                        if (shapes.Any(x => x.Name == name)) name = original + " (" + sources[s].name + ")";
                        for (int n = 2; shapes.Any(x => x.Name == name); n++) name = original + " (" + sources[s].name + " " + n + ")";
                        shape = new Shape { Name = name, Original = original, Weight = weight, Frames = frames, Signature = signature };
                        shapes.Add(shape);
                    }
                    plan[s].ShapeMap[original] = shape.Name;
                    shape.Users.Add(new KeyValuePair<int, int>(s, i));
                }
            }

            int total = merged.vertexCount;
            foreach (Shape shape in shapes)
            {
                for (int f = 0; f < shape.Frames.Length; f++)
                {
                    var allVertices = new Vector3[total];
                    var allNormals = new Vector3[total];
                    var allTangents = new Vector3[total];
                    foreach (KeyValuePair<int, int> user in shape.Users)
                    {
                        Mesh mesh = sources[user.Key].sharedMesh;
                        var v = new Vector3[mesh.vertexCount];
                        var n = new Vector3[mesh.vertexCount];
                        var t = new Vector3[mesh.vertexCount];
                        mesh.GetBlendShapeFrameVertices(user.Value, f, v, n, t);
                        v.CopyTo(allVertices, starts[user.Key]);
                        n.CopyTo(allNormals, starts[user.Key]);
                        t.CopyTo(allTangents, starts[user.Key]);
                    }
                    merged.AddBlendShapeFrame(shape.Name, shape.Frames[f], allVertices, allNormals, allTangents);
                }
            }
            return shapes.Select(x => x.Weight).ToList();
        }

        static Bounds CombinedBounds(List<SkinnedMeshRenderer> sources, Transform target)
        {
            var bounds = new Bounds();
            bool started = false;
            foreach (SkinnedMeshRenderer source in sources)
            {
                Transform space = source.rootBone != null ? source.rootBone : source.transform;
                Bounds local = source.localBounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    var sign = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                    Vector3 point = target.InverseTransformPoint(space.TransformPoint(local.center + Vector3.Scale(local.extents, sign)));
                    if (started) bounds.Encapsulate(point);
                    else bounds = new Bounds(point, Vector3.zero);
                    started = true;
                }
            }
            return bounds;
        }

        // Boxes around boxes grow with every turn between two bones, and Somnium refuses an avatar whose
        // boxes are too big. If that happened, measure the parts themselves and leave some room to move.
        static void FitBounds(List<SkinnedMeshRenderer> sources, SkinnedMeshRenderer renderer)
        {
            Transform space = renderer.rootBone != null ? renderer.rootBone : renderer.transform;
            if (ValidatePage.BoxFits(ValidatePage.WorldBox(space, renderer.localBounds).size)) return;

            var measured = new Bounds();
            bool started = false;
            var baked = new Mesh();
            foreach (SkinnedMeshRenderer source in sources)
            {
                source.BakeMesh(baked, true);
                Matrix4x4 toSpace = space.worldToLocalMatrix * source.transform.localToWorldMatrix;
                foreach (Vector3 vertex in baked.vertices)
                {
                    Vector3 point = toSpace.MultiplyPoint3x4(vertex);
                    if (started) measured.Encapsulate(point);
                    else measured = new Bounds(point, Vector3.zero);
                    started = true;
                }
            }
            DestroyImmediate(baked);
            if (!started) return;

            foreach (float room in new[] { 1.5f, 1.3f, 1.15f, 1f })
            {
                renderer.localBounds = new Bounds(measured.center, measured.size * room);
                if (ValidatePage.BoxFits(ValidatePage.WorldBox(space, renderer.localBounds).size)) return;
            }
        }

        // Poses the old and new meshes and returns the largest distance between matching vertices, in metres.
        static float LargestDifference(List<SkinnedMeshRenderer> sources, SkinnedMeshRenderer merged)
        {
            var baked = new Mesh();
            merged.BakeMesh(baked, true);
            Vector3[] after = baked.vertices;
            Matrix4x4 afterToWorld = merged.transform.localToWorldMatrix;
            float largest = 0;
            int offset = 0;
            foreach (SkinnedMeshRenderer source in sources)
            {
                source.BakeMesh(baked, true);
                Vector3[] before = baked.vertices;
                Matrix4x4 beforeToWorld = source.transform.localToWorldMatrix;
                for (int i = 0; i < before.Length; i++)
                {
                    float distance = Vector3.Distance(beforeToWorld.MultiplyPoint3x4(before[i]), afterToWorld.MultiplyPoint3x4(after[offset + i]));
                    largest = Mathf.Max(largest, distance);
                }
                offset += before.Length;
            }
            DestroyImmediate(baked);
            return largest;
        }

        // ---------- Reading the toggles ----------

        class FloatCurve
        {
            public EditorCurveBinding Binding;
            public AnimationCurve Curve;
        }

        class ObjectCurve
        {
            public EditorCurveBinding Binding;
            public ObjectReferenceKeyframe[] Keys;
        }

        class ClipData
        {
            public AnimationClip Clip;
            public List<FloatCurve> Floats;
            public List<ObjectCurve> Objects;
        }

        class PartPlan
        {
            public SkinnedMeshRenderer Source;
            public string GroupName;
            public string Path;        // from the avatar root, as clips see it
            public string MergedPath;
            public bool ShownByDefault;
            public int MainTile;
            public Dictionary<int, int> SubTiles = new Dictionary<int, int>(); // tile it already used -> new tile
            public int[] VertexTiles;
            public int[] SlotMap;
            public Dictionary<string, string> ShapeMap = new Dictionary<string, string>();
            public int TileCount { get { return 1 + SubTiles.Count; } }
        }

        static List<ClipData> ReadClips(AnimatorController controller)
        {
            return controller.animationClips.Where(c => c != null).Distinct().Select(clip => new ClipData
            {
                Clip = clip,
                Floats = AnimationUtility.GetCurveBindings(clip)
                    .Select(b => new FloatCurve { Binding = b, Curve = AnimationUtility.GetEditorCurve(clip, b) }).ToList(),
                Objects = AnimationUtility.GetObjectReferenceCurveBindings(clip)
                    .Select(b => new ObjectCurve { Binding = b, Keys = AnimationUtility.GetObjectReferenceCurve(clip, b) }).ToList()
            }).ToList();
        }

        // Two properties with the same signature are animated identically by every clip.
        static string CurveSignature(List<ClipData> clips, string path, string property)
        {
            var text = new StringBuilder();
            for (int c = 0; c < clips.Count; c++)
                foreach (FloatCurve curve in clips[c].Floats)
                    if (curve.Binding.path == path && curve.Binding.propertyName == property)
                        text.Append("|" + c + ":" + string.Join(",", curve.Curve.keys.Select(k => k.time.ToString("R") + "=" + k.value.ToString("R"))));
            return text.ToString();
        }

        static string SwapSignature(List<ClipData> clips, string path, int slot)
        {
            var text = new StringBuilder();
            for (int c = 0; c < clips.Count; c++)
                foreach (ObjectCurve curve in clips[c].Objects)
                    if (curve.Binding.path == path && curve.Binding.propertyName == SlotProperty(slot))
                        text.Append("|" + c + ":" + string.Join(",", curve.Keys.Select(k => k.time.ToString("R") + "=" + (k.value != null ? k.value.GetInstanceID() : 0))));
            return text.ToString();
        }

        static string SlotProperty(int slot)
        {
            return "m_Materials.Array.data[" + slot + "]";
        }

        // Gives every part a tile. A part that already hides pieces of itself with tiles (such as
        // sleeves under a jacket) gets one more tile for each piece that a clip hides.
        static List<PartPlan> PlanGroup(Transform root, List<SkinnedMeshRenderer> sources, List<ClipData> clips, List<string> warnings)
        {
            var plans = new List<PartPlan>();
            int next = 0;
            foreach (SkinnedMeshRenderer source in sources)
            {
                var plan = new PartPlan
                {
                    Source = source,
                    Path = AnimationUtility.CalculateTransformPath(source.transform, root),
                    ShownByDefault = source.enabled && IsOn(root, source.transform)
                };
                bool toggled = clips.Any(c => c.Floats.Any(f => f.Binding.path == plan.Path && f.Binding.propertyName == "m_IsActive"));
                if (!toggled && !plan.ShownByDefault)
                {
                    warnings.Add(plan.Path + " is hidden and no clip in this animator shows it, so it was not merged. Delete it if you don't need it.");
                    continue;
                }

                var animated = new HashSet<int>();
                foreach (FloatCurve curve in clips.SelectMany(c => c.Floats).Where(f => f.Binding.path == plan.Path))
                {
                    int tile = TileLogic.OldTile(curve.Binding.propertyName);
                    if (tile >= 0) animated.Add(tile);
                }

                int[] oldTiles = OldVertexTiles(source);
                plan.MainTile = next++;
                foreach (int tile in animated.OrderBy(t => t))
                    if (oldTiles.Contains(tile)) plan.SubTiles.Add(tile, next++);
                plan.VertexTiles = oldTiles.Select(t =>
                {
                    int tile;
                    return plan.SubTiles.TryGetValue(t, out tile) ? tile : plan.MainTile;
                }).ToArray();
                plans.Add(plan);
            }
            if (next > MaxTiles)
                throw new InvalidOperationException("These parts need " + next + " tiles, and one merged mesh has only " + MaxTiles
                    + ". Move some of them to another group: " + string.Join(", ", sources.Select(s => s.name)));
            return plans;
        }

        static bool IsOn(Transform root, Transform t)
        {
            for (; t != null && t != root; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        // The tile each vertex already uses, or -1 where its material doesn't use tile discard.
        static int[] OldVertexTiles(SkinnedMeshRenderer source)
        {
            Mesh mesh = source.sharedMesh;
            int[] tiles = Enumerable.Repeat(-1, mesh.vertexCount).ToArray();
            Material[] materials = source.sharedMaterials;
            for (int m = 0; m < materials.Length && m < mesh.subMeshCount; m++)
            {
                Material material = materials[m];
                if (!Shaders.HidesTiles(material)) continue;
                var uvs = new List<Vector2>();
                mesh.GetUVs(Mathf.RoundToInt(material.GetFloat("_UDIMDiscardUV")), uvs);
                if (uvs.Count != tiles.Length) continue;
                foreach (int index in mesh.GetIndices(m, true))
                {
                    int column = Mathf.FloorToInt(uvs[index].x);
                    int row = Mathf.FloorToInt(uvs[index].y);
                    if (column >= 0 && column < 4 && row >= 0 && row < 4) tiles[index] = row * 4 + column;
                }
            }
            return tiles;
        }

        // ---------- Converting the toggles ----------

        class Conversion
        {
            public List<ClipData> Clips;
            public List<PartPlan> Parts;
            public Dictionary<Material, Material> Replacements;
            public HashSet<string> Instant; // parts that lose their dissolve effect
            public string Folder;
            public List<string> Warnings;
            public Dictionary<AnimationClip, AnimationClip> Done = new Dictionary<AnimationClip, AnimationClip>();
        }

        static AnimatorController CopyController(AnimatorController original, string folder)
        {
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafeName(original.name) + " (merged).controller");
            if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(original), path))
                throw new IOException("Couldn't copy the animator " + original.name);
            AssetDatabase.ImportAsset(path);
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }

        static void ConvertController(AnimatorController controller, List<ClipData> clips, List<PartPlan> parts,
            Dictionary<Material, Material> replacements, HashSet<string> instant, string folder, List<string> warnings, out int converted)
        {
            string path = AssetDatabase.GetAssetPath(controller);
            AssetDatabase.CreateFolder(folder, "Clips");

            var job = new Conversion
            {
                Clips = clips, Parts = parts, Replacements = replacements, Instant = instant, Folder = folder + "/Clips", Warnings = warnings
            };
            var resting = new HashSet<PartPlan>();
            foreach (AnimatorControllerLayer layer in controller.layers)
            {
                if (layer.syncedLayerIndex >= 0) warnings.Add("Layer " + layer.name + " is synced to another layer, so check its toggles.");
                if (layer.stateMachine == null) continue;
                List<AnimatorState> states = AllStates(layer.stateMachine);

                // The parts that this layer switches on and off.
                var used = new HashSet<AnimationClip>();
                foreach (AnimatorState state in states) CollectClips(state.motion, used);
                // With Write Defaults on, a clip that leaves a part out puts it back to how it is in the scene, unless another
                // toggle switches it. The tiles' own default is "shown", so how the parts are in the scene has to be written somewhere.
                if (states.Any(s => s.writeDefaultValues))
                    resting.UnionWith(parts.Where(p => clips.Any(c => used.Contains(c.Clip)
                        && c.Floats.Any(f => f.Binding.path == p.Path && f.Binding.propertyName == "m_IsActive"))));

                foreach (AnimatorState state in states)
                {
                    if (state.motion == null) continue;
                    state.motion = ConvertMotion(state.motion, path, job);
                    EditorUtility.SetDirty(state);
                }
            }
            var values = new Dictionary<EditorCurveBinding, float>();
            foreach (PartPlan part in resting)
                foreach (var tile in TileLogic.Convert(null, null, new Dictionary<int, TileLogic.Steps>(), part.ShownByDefault, part.MainTile, part.SubTiles))
                    values[EditorCurveBinding.FloatCurve(part.MergedPath, typeof(SkinnedMeshRenderer), "material." + TileProperty(tile.Key))] = tile.Value.Values[0];
            RestingTiles.Put(controller, values, job.Folder);
            EditorUtility.SetDirty(controller);
            converted = job.Done.Values.Count(c => !clips.Any(d => d.Clip == c));

            // Everything that moved a merged part should now point at the merged mesh.
            var paths = new HashSet<string>(parts.Select(p => p.Path));
            var left = ReadClips(controller).Where(c => c.Objects.Any(o => paths.Contains(o.Binding.path))
                || c.Floats.Any(f => paths.Contains(f.Binding.path) && typeof(Renderer).IsAssignableFrom(f.Binding.type))).Select(c => c.Clip.name).ToList();
            if (left.Count > 0) warnings.Add(left.Count + " clips still change the old parts, so those toggles won't work: " + string.Join(", ", left.Take(8)) + ". Please report this.");
        }

        static List<AnimatorState> AllStates(AnimatorStateMachine machine)
        {
            var states = machine.states.Select(s => s.state).Where(s => s != null).ToList();
            foreach (ChildAnimatorStateMachine child in machine.stateMachines) states.AddRange(AllStates(child.stateMachine));
            return states;
        }

        static void CollectClips(Motion motion, HashSet<AnimationClip> found)
        {
            var clip = motion as AnimationClip;
            if (clip != null) found.Add(clip);
            var tree = motion as BlendTree;
            if (tree == null) return;
            foreach (ChildMotion child in tree.children) CollectClips(child.motion, found);
        }

        static Motion ConvertMotion(Motion motion, string controllerPath, Conversion job)
        {
            var tree = motion as BlendTree;
            if (tree == null) return ConvertClip((AnimationClip)motion, job);

            if (AssetDatabase.GetAssetPath(tree) != controllerPath)
            {
                tree = Instantiate(tree); // saved outside the animator, so don't edit the shared one
                tree.name = motion.name;
                tree.hideFlags = HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(tree, controllerPath);
            }
            ChildMotion[] children = tree.children;
            for (int i = 0; i < children.Length; i++)
                if (children[i].motion != null) children[i].motion = ConvertMotion(children[i].motion, controllerPath, job);
            tree.children = children;
            EditorUtility.SetDirty(tree);
            return tree;
        }

        static AnimationClip ConvertClip(AnimationClip clip, Conversion job)
        {
            AnimationClip done;
            if (job.Done.TryGetValue(clip, out done)) return done;

            ClipData data = job.Clips.Find(c => c.Clip == clip);
            var floats = data != null ? data.Floats : new List<FloatCurve>();
            var objects = data != null ? data.Objects : new List<ObjectCurve>();
            string label = clip.name;

            var oldFloats = new List<EditorCurveBinding>();
            var newFloats = new Dictionary<string, AnimationCurve>();
            var newBindings = new Dictionary<string, EditorCurveBinding>();
            Action<PartPlan, string, AnimationCurve> add = (part, property, curve) =>
            {
                string id = part.MergedPath + "|" + property;
                AnimationCurve existing;
                if (newFloats.TryGetValue(id, out existing))
                {
                    if (!existing.keys.Select(k => k.value).SequenceEqual(curve.keys.Select(k => k.value)))
                        job.Warnings.Add("Clip " + label + " gives " + property + " different values on parts that are now merged. The first one was kept.");
                    return;
                }
                newFloats.Add(id, curve);
                newBindings.Add(id, EditorCurveBinding.FloatCurve(part.MergedPath, typeof(SkinnedMeshRenderer), property));
            };

            foreach (PartPlan part in job.Parts)
            {
                List<FloatCurve> own = floats.Where(f => f.Binding.path == part.Path).ToList();
                TileLogic.Steps active = null, enabled = null;
                var hidden = new Dictionary<int, TileLogic.Steps>();
                foreach (FloatCurve curve in own)
                {
                    string property = curve.Binding.propertyName;
                    int oldTile = TileLogic.OldTile(property);
                    if (property == "m_IsActive")
                    {
                        // Also kept on the old object, since it may hold other components.
                        active = ToSteps(curve.Curve);
                    }
                    else if (property == "m_Enabled" && typeof(Renderer).IsAssignableFrom(curve.Binding.type))
                    {
                        enabled = ToSteps(curve.Curve);
                        oldFloats.Add(curve.Binding);
                    }
                    else if (oldTile >= 0)
                    {
                        if (!hidden.ContainsKey(oldTile)) hidden.Add(oldTile, ToSteps(curve.Curve));
                        oldFloats.Add(curve.Binding);
                    }
                    else if (property.StartsWith("blendShape."))
                    {
                        string shape;
                        if (part.ShapeMap.TryGetValue(property.Substring("blendShape.".Length), out shape)) add(part, "blendShape." + shape, curve.Curve);
                        oldFloats.Add(curve.Binding);
                    }
                    else if (property.StartsWith("material."))
                    {
                        if (!(job.Instant.Contains(part.Path) && IsDissolve(property))) add(part, property, curve.Curve);
                        oldFloats.Add(curve.Binding);
                    }
                }

                if (active == null && (enabled != null && enabled.Values.Any(v => v < 0.5f) || hidden.Values.Any(h => h.Values.Any(v => v > 0.5f))))
                    job.Warnings.Add("Clip " + label + " hides some of " + part.Path + " without switching it on or off. That hiding was left out.");

                if (active == null) continue;
                foreach (KeyValuePair<int, TileLogic.Steps> tile in TileLogic.Convert(active, enabled, hidden,
                    part.ShownByDefault, part.MainTile, part.SubTiles))
                    add(part, "material." + TileProperty(tile.Key), FromSteps(tile.Value));
            }

            var oldObjects = new List<EditorCurveBinding>();
            var newObjects = new Dictionary<string, KeyValuePair<EditorCurveBinding, ObjectReferenceKeyframe[]>>();
            foreach (ObjectCurve curve in objects)
            {
                EditorCurveBinding binding = curve.Binding;
                PartPlan part = job.Parts.Find(p => p.Path == binding.path);
                bool usesCopies = curve.Keys.Any(k => k.value is Material && job.Replacements.ContainsKey((Material)k.value));
                if (part == null && !usesCopies) continue;
                oldObjects.Add(binding);
                if (part != null)
                {
                    int slot = Enumerable.Range(0, part.SlotMap.Length).Where(i => SlotProperty(i) == binding.propertyName).DefaultIfEmpty(-1).First();
                    if (slot < 0) continue;
                    binding = EditorCurveBinding.PPtrCurve(part.MergedPath, typeof(SkinnedMeshRenderer), SlotProperty(part.SlotMap[slot]));
                }
                ObjectReferenceKeyframe[] keys = curve.Keys.Select(k =>
                {
                    Material replacement;
                    var material = k.value as Material;
                    if (material != null && job.Replacements.TryGetValue(material, out replacement)) k.value = replacement;
                    return k;
                }).ToArray();
                newObjects[binding.path + "|" + binding.propertyName] = new KeyValuePair<EditorCurveBinding, ObjectReferenceKeyframe[]>(binding, keys);
            }

            if (oldFloats.Count + newFloats.Count + oldObjects.Count == 0)
            {
                job.Done.Add(clip, clip); // nothing to change
                return clip;
            }

            AnimationClip result = Instantiate(clip);
            result.name = SafeName(label);
            foreach (EditorCurveBinding binding in oldFloats) AnimationUtility.SetEditorCurve(result, binding, null);
            foreach (EditorCurveBinding binding in oldObjects) AnimationUtility.SetObjectReferenceCurve(result, binding, null);
            foreach (string id in newFloats.Keys) AnimationUtility.SetEditorCurve(result, newBindings[id], newFloats[id]);
            foreach (var pair in newObjects.Values) AnimationUtility.SetObjectReferenceCurve(result, pair.Key, pair.Value);
            AssetDatabase.CreateAsset(result, AssetDatabase.GenerateUniqueAssetPath(job.Folder + "/" + result.name + ".anim"));
            job.Done.Add(clip, result);
            return result;
        }

        static TileLogic.Steps ToSteps(AnimationCurve curve)
        {
            return new TileLogic.Steps(curve.keys.Select(k => k.time).ToArray(), curve.keys.Select(k => k.value).ToArray());
        }

        static AnimationCurve FromSteps(TileLogic.Steps steps)
        {
            return new AnimationCurve(steps.Times
                .Select((t, i) => new Keyframe(t, steps.Values[i], float.PositiveInfinity, float.PositiveInfinity)).ToArray());
        }

        // ---------- References ----------

        // Points the copy's components at the new animator, and reports any that used a removed mesh.
        static void UpdateReferences(GameObject copy, AnimatorController oldController, AnimatorController newController,
            HashSet<UnityEngine.Object> removed, List<string> warnings)
        {
            bool found = false;
            foreach (Component component in copy.GetComponentsInChildren<Component>(true))
            {
                if (component == null || component is Transform || component is Renderer) continue;
                var serialized = new SerializedObject(component);
                SerializedProperty property = serialized.GetIterator();
                bool changed = false;
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    UnityEngine.Object value = property.objectReferenceValue;
                    if (value == null) continue;
                    if (value == oldController)
                    {
                        property.objectReferenceValue = newController;
                        changed = true;
                    }
                    else if (removed.Contains(value))
                    {
                        warnings.Add(component.GetType().Name + " on " + component.name + " pointed at " + value.name
                            + " (" + property.propertyPath + "). Point it at the merged mesh.");
                    }
                }
                if (changed) serialized.ApplyModifiedPropertiesWithoutUndo();
                found |= changed;
            }
            if (!found) warnings.Add("Nothing on the avatar used the old animator, so set the new one yourself.");
        }
    }

    // How "is this part on" and "is this piece hidden" become tile values (1 = hidden). No Unity calls.
    public static class TileLogic
    {
        public class Steps
        {
            public readonly float[] Times;
            public readonly float[] Values;

            public Steps(float[] times, float[] values)
            {
                Times = times;
                Values = values;
            }

            public float At(float time)
            {
                float value = Values[0];
                for (int i = 0; i < Times.Length && Times[i] <= time + 0.00001f; i++) value = Values[i];
                return value;
            }
        }

        // material._UDIMDiscardRow1_2 or material._UDIMDiscardRow1_2_Body is row 1, column 2, so tile 6.
        public static int OldTile(string property)
        {
            Match match = Regex.Match(property, "^material\\._UDIMDiscardRow([0-3])_([0-3])(_.*)?$");
            return match.Success ? int.Parse(match.Groups[1].Value) * 4 + int.Parse(match.Groups[2].Value) : -1;
        }

        public static Dictionary<int, Steps> Convert(Steps active, Steps enabled, Dictionary<int, Steps> hidden,
            bool shownByDefault, int mainTile, Dictionary<int, int> subTiles)
        {
            var result = new Dictionary<int, Steps>();
            result.Add(mainTile, Combine(active, enabled, null, shownByDefault));
            foreach (KeyValuePair<int, int> tile in subTiles)
            {
                Steps piece;
                hidden.TryGetValue(tile.Key, out piece);
                result.Add(tile.Value, Combine(active, enabled, piece, shownByDefault));
            }
            return result;
        }

        static Steps Combine(Steps active, Steps enabled, Steps hidden, bool shownByDefault)
        {
            float[] times = new[] { active, enabled, hidden }.Where(s => s != null).SelectMany(s => s.Times)
                .Concat(new[] { 0f }).Distinct().OrderBy(t => t).ToArray();
            float[] values = times.Select(t =>
            {
                bool shown = active != null ? active.At(t) > 0.5f : shownByDefault;
                if (enabled != null && enabled.At(t) < 0.5f) shown = false;
                if (hidden != null && hidden.At(t) > 0.5f) shown = false;
                return shown ? 0f : 1f;
            }).ToArray();
            return new Steps(times, values);
        }
    }
}
