// Step 4 of VRC Avatar Refab: combine materials.
// Works on the meshes made in step 3, to lower the number of material slots.
// Materials that a color toggle swaps, and see-through materials, are left alone.
// Works on new copies: original meshes, materials, textures and clips are not edited. The animator is backed up first.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Collections;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace SomniumAvatarToolkit
{
    public class MaterialPage : ToolPage
    {
        const int MaxSlots = 40;
        const double MaxMemory = 160; // MB of textures
        const int CellSize = 1024, BigCellSize = 2048; // what each material gets in the combined picture
        const int MaxPicture = 4096;
        const int Padding = 8;
        const int PlainBlock = 32;
        const int MaxRepeats = 4;
        const string OutputParent = "Assets/MaterialCombiner";
        static readonly string[] Maps = { "_MainTex", "_BumpMap", "_LightingAOMaps", "_CubeMapMask", "_MatcapMask", "_AlphaMask", MaterialExtras.MetalMap };

        // One material slot that goes into the combined material.
        class Item
        {
            public int Slot;
            public Material Material;
            public int[] Triangles;
            public bool Plain;                 // no textures, so a small block of color is enough
            public int RepeatX = 1, RepeatY = 1;
            public Dictionary<int, Vector2> Uvs; // vertex > UV, moved into the 0-1 square
            public RectInt Rect;               // where it goes in the texture, without padding
            public List<string> Sliders = new List<string>(); // lighting settings that sliders move, the same for the whole mesh
        }

        class Plan
        {
            public SkinnedMeshRenderer Renderer;
            public string Path;
            public List<Item> Items = new List<Item>();
            public int Cell = CellSize;
            public List<List<int>> Same = new List<List<int>>(); // slots whose materials are exactly alike, so they can share the first one's slot
            public List<ColorSet> Colors = new List<ColorSet>();
            public List<string> Notes = new List<string>();
            public int Saved { get { return Math.Max(0, Items.Count - 1) + Colors.Sum(c => c.Items.Count - 1) + Same.Sum(s => s.Count - 1); } }
        }

        // Slots that one toggle or slider recolors together. They become one slot, with a combined material for each color.
        class ColorSet
        {
            public string Name; // of the toggle
            public List<Item> Items = new List<Item>();
            public List<Look> Looks = new List<Look>(); // the first one is what the mesh wears now
            public Dictionary<AnimationClip, List<KeyValuePair<float, Look>>> Steps = new Dictionary<AnimationClip, List<KeyValuePair<float, Look>>>();
            public Vector2Int Size;
        }

        class Look
        {
            public Material[] Materials; // one for each item
            public Material Combined;
        }

        // A material that the preview would combine, or that was left out by hand.
        [Serializable]
        class Choice
        {
            public Material Material;
            public string Change = ""; // how its shine would change
            public int Weight;         // 0 no change, 1 other shine, 2 other color, 3 a special effect is lost
        }

        // How sharp the combined picture of one mesh gets.
        [Serializable]
        class Sharpness
        {
            public string Path = "", Name = "", Gains = "", Why = ""; // Gains: materials that get sharper with 2K. Why: the reason 2K is not on offer
            public double Small, Large; // MB with 1K and with 2K for each material
            public bool Big;
            public double Cost { get { return Big ? Large : Small; } }
        }

        [SerializeField] List<Sharpness> sharpness = new List<Sharpness>();
        [SerializeField] double otherMemory; // MB of everything that is not combined
        string result = "";
        Vector2 scroll, choiceScroll;
        List<string> colored = new List<string>(); // toggles whose clothes get a combined material for each color
        int expected = -1; // material slots after combining, from the last preview
        [SerializeField] List<Choice> choices = new List<Choice>();
        [SerializeField] List<Material> leftOut = new List<Material>();

        protected override void OnTargetChanged()
        {
            choices.Clear();
            leftOut.Clear();
            sharpness.Clear();
            expected = -1;
            result = "";
        }

        // Counted while the page is open, so an avatar that fits needs no Preview.
        Verdict SlotVerdict()
        {
            int slots = Slots();
            string now = slots + " material slots, and Somnium allows " + MaxSlots + ".";
            if (slots <= MaxSlots) return Verdict.Green("OK to skip: the avatar has " + now);
            if (expected < 0) return Verdict.Yellow("The avatar has " + now + " Press Preview to see how many this step can save.");
            return Verdict.Yellow("The avatar has " + now + (expected <= MaxSlots ? " Combining brings that to " + expected + ", which fits. Check the preview below, then press Combine materials."
                : expected < slots ? " Combining only brings that to " + expected + ". Merge more parts in step 3, or cut a part in step 2."
                : " There is nothing to combine here. Merge more parts in step 3, or cut a part in step 2."));
        }

        protected override void Draw()
        {
            ToolPage.Box("Lowers the number of material slots on the merged meshes from step 3. Materials that are exactly the same share one slot, which changes nothing you can see. Others are combined into one, and that can change their shine. Press Preview first to see what would happen.", MessageType.Info);

            if (avatar != null && !Application.isPlaying) SlotVerdict().Draw();
            string problem = Problem();
            var locked = problem == LockedProblem ? LockedMaterials() : null;
            // Locked materials only matter when there is something to combine.
            if (locked != null && Slots() <= MaxSlots)
                ToolPage.Box("The materials are locked, which is right for an avatar that is ready to upload. You only need to unlock them if you want to combine more.", MessageType.Info);
            else if (problem != null) ToolPage.Box(problem, MessageType.Warning);
            if (locked != null && GUILayout.Button("Unlock the materials (" + locked.Length + ")")) EditorApplication.delayCall += UnlockThem;
            using (new EditorGUI.DisabledScope(problem != null))
            {
                if (GUILayout.Button("Preview")) EditorApplication.delayCall += () => Run(false);
                if (GUILayout.Button("Combine materials", GUILayout.Height(28))) EditorApplication.delayCall += () => Run(true);
            }

            GrayedOut(locked != null ? "the materials on the merged meshes are locked." : null);

            if (problem == null && choices.Count > 0) DrawChoices();
            if (problem == null && sharpness.Count > 0) DrawSharpness();

            if (result.Length == 0) return;
            if (result.Contains("STOPPED:")) Verdict.Show(result);
            if (CopyButton("Copy result")) EditorGUIUtility.systemCopyBuffer = result;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.TextArea(result, ReportStyle, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        void DrawChoices()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Materials to combine", EditorStyles.boldLabel);
            ToolPage.Box("Combined materials share one cubemap and one matcap. Untick a material to keep its own look, such as gold, gems or latex. "
                + "Each one that you leave out normally uses one more material slot.", MessageType.None);
            choiceScroll = EditorGUILayout.BeginScrollView(choiceScroll, GUILayout.Height(Mathf.Min(choices.Count * 20 + 8, 180)));
            foreach (Choice choice in choices)
            {
                if (choice.Material == null) continue;
                bool combine = !leftOut.Contains(choice.Material);
                string label = choice.Material.name + (!combine ? "  (left out)" : choice.Change.Length > 0 ? "  (" + choice.Change + ")" : "");
                Texture icon = combine && choice.Weight >= 2 ? EditorGUIUtility.IconContent("console.warnicon.sml").image : null;
                if (EditorGUILayout.ToggleLeft(new GUIContent(label, icon, label), combine) == combine) continue;
                if (combine) leftOut.Add(choice.Material);
                else leftOut.Remove(choice.Material);
                EditorApplication.delayCall += () => Run(false);
            }
            EditorGUILayout.EndScrollView();
        }

        void DrawSharpness()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Sharpness of the combined pictures", EditorStyles.boldLabel);
            ToolPage.Box("Combining makes new pictures, so making the old ones larger afterwards doesn't sharpen them. Choose here instead. " +
                "This step reads the original files for it, also when Somnium's converter made the pictures smaller.", MessageType.None);
            foreach (Sharpness mesh in sharpness)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent(mesh.Name, mesh.Name), GUILayout.Width(180));
                    if (mesh.Why.Length > 0) GUILayout.Label("1K for each material: " + mesh.Small.ToString("0.0") + " MB", GUILayout.Width(230));
                    else mesh.Big = EditorGUILayout.Popup(mesh.Big ? 1 : 0, new[] { "1K for each material: " + mesh.Small.ToString("0.0") + " MB", "2K for each material: " + mesh.Large.ToString("0.0") + " MB" }, GUILayout.Width(230)) == 1;
                    GUILayout.Label(mesh.Why.Length > 0 ? mesh.Why : "Sharper with 2K: " + mesh.Gains, EditorStyles.wordWrappedMiniLabel);
                }
            }
            double total = otherMemory + sharpness.Sum(s => s.Cost);
            string now = "Texture memory after combining: about " + total.ToString("0") + " of " + MaxMemory + " MB.";
            // A few MB are kept free, because Somnium may count slightly differently.
            List<Sharpness> room = sharpness.Where(s => s.Why.Length == 0 && !s.Big && total - s.Small + s.Large <= MaxMemory - 5).ToList();
            if (total > MaxMemory) Verdict.Yellow(now + (sharpness.Any(s => s.Big) ? " Choose 1K for some, or" : " You can still combine, and then") + " make other pictures smaller in step 9, under Picture sizes.").Draw();
            else if (room.Count > 0) Verdict.Green(now + " There is room for 2K on " + (room.Count > 1 ? "any one of these: " : "") + string.Join(", ", room.Select(s => s.Name)) + ".").Draw();
            else Verdict.Green(now + " It fits.").Draw();
        }

        // Works out what the combined pictures cost, and which materials have more detail in their files than 1K can show.
        void ListSharpness(List<Plan> plans, StringBuilder log)
        {
            var before = new HashSet<Texture>();
            var after = new HashSet<Texture>();
            foreach (Renderer renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                Plan plan = plans.Find(p => p.Renderer == renderer);
                Material[] materials = renderer.sharedMaterials;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    if (materials[slot] == null) continue;
                    List<Texture> own = materials[slot].GetTexturePropertyNames().Select(n => materials[slot].GetTexture(n)).Where(t => t != null).ToList();
                    before.UnionWith(own);
                    if (plan == null || plan.Items.All(i => i.Slot != slot)) after.UnionWith(own);
                }
            }
            var old = sharpness;
            sharpness = new List<Sharpness>();
            foreach (Plan plan in plans.Where(p => p.Items.Count > 0))
            {
                Material cube = CubeSource(plan.Items), matcap = MatcapSource(plan.Items);
                // The combined material starts as a copy of this one, and keeps its other pictures.
                Material start = StartOf(plan.Items);
                after.UnionWith(start.GetTexturePropertyNames().Where(n => !Maps.Contains(n) && !n.StartsWith("_Detail") && !MaterialExtras.FollowsUvs(start, n)).Select(n => start.GetTexture(n)).Where(t => t != null));
                if (matcap != null) after.Add(Map(matcap, "_Matcap"));

                Vector2Int small = Layout(plan.Items, CellSize), large = Layout(plan.Items, BigCellSize);
                Func<Vector2Int, double> cost = s => s.x / 1024.0 * s.y / 1024.0 * 4 / 3 * (2 + 0.25 * (1 + (cube != null ? 1 : 0) + (matcap != null ? 1 : 0) + (plan.Items.Any(i => MaterialExtras.HasMetal(i.Material)) ? 1 : 0)));
                List<string> gains = plan.Items.Where(i => new[] { "_MainTex", "_BumpMap" }.Any(m => Largest(Map(i.Material, m)) > CellSize)).Select(i => i.Material.name).Distinct().ToList();
                Sharpness known = old.Find(s => s.Path == plan.Path);
                var mesh = new Sharpness { Path = plan.Path, Name = plan.Renderer.name, Small = cost(small), Large = cost(large), Gains = string.Join(", ", gains) };
                if (gains.Count == 0) mesh.Why = "2K wouldn't help, because the files aren't larger than 1K.";
                else if (Mathf.Max(large.x, large.y) > MaxPicture) mesh.Why = "Too many materials for 2K. Leave some out above to get it for the rest.";
                mesh.Big = known != null && known.Big && mesh.Why.Length == 0;
                sharpness.Add(mesh);
            }
            otherMemory = after.Sum(t => ValidatePage.TextureBytes(t)) / (1024.0 * 1024.0);
            if (sharpness.Count > 0)
                log.AppendLine("\nTexture memory on the whole avatar: about " + (before.Sum(t => ValidatePage.TextureBytes(t)) / (1024.0 * 1024.0)).ToString("0") + " > " +
                               (otherMemory + sharpness.Sum(s => s.Cost)).ToString("0") + " MB. Somnium's limit is " + MaxMemory + ".");
        }

        // The size a picture has in its file, or here if that isn't known.
        static int Largest(Texture texture)
        {
            if (texture == null) return 0;
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;
            return Mathf.Max(importer != null ? PictureSizes.FileSize(importer) : 0, texture.width, texture.height);
        }

        // Every material that can be combined, with the ones whose shine changes first. The order stays the same while ticking.
        void ListChoices(List<Plan> plans, StringBuilder log)
        {
            var changes = new Dictionary<Material, Choice>();
            foreach (Plan plan in plans)
            {
                Material cube = CubeSource(plan.Items), matcap = MatcapSource(plan.Items);
                foreach (Item item in plan.Items)
                {
                    Choice change = Compare(item.Material, cube, matcap, plan.Items), known;
                    if (!changes.TryGetValue(item.Material, out known) || known.Weight < change.Weight) changes[item.Material] = change;
                }
            }
            choices.RemoveAll(c => c.Material == null || !changes.ContainsKey(c.Material) && !leftOut.Contains(c.Material));
            foreach (Choice choice in choices)
            {
                Choice change;
                bool found = changes.TryGetValue(choice.Material, out change);
                choice.Change = found ? change.Change : "";
                choice.Weight = found ? change.Weight : 0;
            }
            choices.AddRange(changes.Values.Where(c => choices.All(o => o.Material != c.Material)).OrderByDescending(c => c.Weight).ToList());

            List<Choice> visible = changes.Values.Where(c => c.Weight >= 2).OrderByDescending(c => c.Weight).ToList();
            if (visible.Count == 0) return;
            log.AppendLine("\nThe color or effect of these may visibly change. Untick them above to keep their look:");
            foreach (Choice choice in visible) log.AppendLine("  " + choice.Material.name + ": " + choice.Change);
        }

        // What combining does to a material's shine.
        static Choice Compare(Material m, Material cube, Material matcap, List<Item> items)
        {
            var choice = new Choice { Material = m };
            if (LosesMatcap(m, matcap))
            {
                Shine own = Shine.OfMatcap(m);
                choice.Weight = own.Special ? 3 : 1;
                choice.Change = own.Special ? "special effect: its matcap " + own.Text + ", and becomes one flat color" : "its matcap shine becomes a flat color";
            }
            else if (MaterialExtras.OtherMatcapSettings(m, matcap))
            {
                choice.Weight = 1;
                choice.Change = "its matcap shine gets the settings of " + matcap.name;
            }
            if (ChangesCubemap(m, cube))
            {
                Shine own = Shine.OfCubemap(m), other = Shine.OfCubemap(cube);
                int weight = own.Text == other.Text ? 1 : own.Special || other.Special ? 3 : 2;
                if (weight > choice.Weight)
                {
                    choice.Weight = weight;
                    choice.Change = weight == 1 ? "will use the reflection from " + cube.name
                        : (weight == 3 ? "special effect: " : "") + "its reflection " + own.Text + ", but the one from " + cube.name + " " + other.Text;
                }
            }
            if (HasDetail(m))
            {
                choice.Change += (choice.Change == "" ? "" : ". Also ") + "loses its fine detail texture, such as leather grain or fabric weave";
                choice.Weight = Mathf.Max(choice.Weight, 2);
            }
            string light = MaterialExtras.OtherLight(m, StartOf(items));
            if (light != "")
            {
                choice.Change += (choice.Change == "" ? "" : ". Also ") + light;
                choice.Weight = Mathf.Max(choice.Weight, 2);
            }
            string lost = MaterialExtras.Lost(m, items.Select(i => i.Material));
            if (lost != "")
            {
                choice.Change += (choice.Change == "" ? "" : ". Also ") + "loses " + lost;
                choice.Weight = Mathf.Max(choice.Weight, 2);
            }
            return choice;
        }

        // Poiyomi's detail pictures repeat many times across the surface, so they don't fit in a combined texture.
        static bool HasDetail(Material m)
        {
            return On(m, "_DetailEnabled") && (Map(m, "_DetailTex") != null || Map(m, "_DetailNormalMap") != null);
        }

        // One material can only have one cubemap and one matcap. The largest part that has one decides. The settings of the matcap
        // come from the material that shows it most, and a picture makes it weaker on the others.
        static Material CubeSource(List<Item> items)
        {
            return items.OrderByDescending(i => i.Triangles.Length).Select(i => i.Material).FirstOrDefault(m => On(m, "_CubeMapEnabled") && Map(m, "_CubeMap") != null);
        }

        static Material StartOf(List<Item> items)
        {
            return CubeSource(items) ?? items.OrderByDescending(i => i.Triangles.Length).First().Material;
        }

        static Material MatcapSource(List<Item> items)
        {
            List<Material> shiny = items.OrderByDescending(i => i.Triangles.Length).Select(i => i.Material).Where(m => MaterialExtras.MatcapStrength(m) > 0 && Map(m, "_Matcap") != null).ToList();
            return shiny.Where(m => Map(m, "_Matcap") == Map(shiny[0], "_Matcap")).OrderByDescending(m => MaterialExtras.MatcapStrength(m)).FirstOrDefault();
        }

        static bool ChangesCubemap(Material m, Material source)
        {
            return source != null && On(m, "_CubeMapEnabled") && Number(m, "_CubeMapBlendAmount", 1) > 0 && Map(m, "_CubeMap") != Map(source, "_CubeMap");
        }

        static bool LosesMatcap(Material m, Material source)
        {
            return MaterialExtras.MatcapStrength(m) > 0 && Map(m, "_Matcap") != (source != null ? Map(source, "_Matcap") : null);
        }

        string Problem()
        {
            if (Application.isPlaying) return "Leave Play mode first.";
            if (avatar == null) return "Pick the (merged) avatar at the top of the window.";
            if (EditorUtility.IsPersistent(avatar)) return "Use the avatar in the Hierarchy, not the prefab file.";
            if (controller == null) return "Pick the animator with (merged) in its name at the top of the window. It is in Assets/AvatarPartMerger.";
            if (!controller.name.Contains("(merged)")) return "Pick the animator with (merged) in its name at the top of the window, not the original one.";
            List<SkinnedMeshRenderer> merged = MergedRenderers();
            if (merged.Count == 0) return "This avatar has no meshes ending in _Merged. Merge the parts in step 3 first.";
            return LockedMaterials().Length > 0 ? LockedProblem : null;
        }

        const string LockedProblem = "The materials on the merged meshes are locked, and locked materials can't be combined. Press Unlock the materials. Step 8 locks them again before the upload.";

        Material[] LockedMaterials()
        {
            return MergedRenderers().SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.shader != null && m.shader.name.StartsWith("Hidden/Locked", StringComparison.Ordinal)).Distinct().ToArray();
        }

        void UnlockThem()
        {
            if (avatar == null || Application.isPlaying) return;
            AnimatorConnect.Unlock(LockedMaterials());
            AssetDatabase.SaveAssets();
            int left = LockedMaterials().Length;
            result = left == 0 ? "" : "STOPPED: " + left + (left == 1 ? " material is" : " materials are") +
                " still locked, because Poiyomi's unlock command didn't work. Select a merged mesh, open its material in the Inspector and unlock it there.";
            Repaint();
        }

        // For Quick setup. Combines only when it has to, and leaves the most special-looking materials out as long as it still fits.
        // "menu" has the parameters that the Somnium menu will work, and "defaults" how the avatar starts.
        internal Outcome Auto(ICollection<string> menu, Dictionary<string, float> defaults)
        {
            int before = Slots();
            if (before <= MaxSlots) return Outcome.Skip("The avatar has " + before + " material slots, and Somnium allows " + MaxSlots + ".");
            if (Problem() == LockedProblem) UnlockThem();
            string problem = Problem();
            if (problem != null) return Outcome.Stop("The avatar has " + before + " material slots, and Somnium allows " + MaxSlots + ". " + problem);
            foreach (Sharpness mesh in sharpness) mesh.Big = false;
            leftOut.Clear();
            Run(false);
            if (result.Contains("STOPPED:")) return Outcome.Stop("The materials could not be combined.", result);
            var settled = new List<string>();
            if (expected > MaxSlots && menu != null)
            {
                // Color toggles without a button keep these materials apart, and nobody can use them.
                settled = MenuUse.Settle(avatar, controller, MergedRenderers(), menu, defaults);
                if (LockedMaterials().Length > 0) UnlockThem(); // the starting color can be another material
                if (settled.Count > 0) Run(false);
                if (result.Contains("STOPPED:")) return Outcome.Stop("The materials could not be combined.", result);
            }
            string colors = settled.Count == 0 ? "" : "\nThese color toggles have no place in the menu, so their starting color is fixed now to save slots: " + string.Join(", ", settled) + ".";
            if (expected < MaxSlots)
            {
                leftOut.AddRange(choices.Where(c => c.Weight >= 2).OrderByDescending(c => c.Weight).Take(MaxSlots - expected).Select(c => c.Material));
                // One that is left out can take more than one slot with it.
                while (leftOut.Count > 0)
                {
                    Run(false);
                    if (expected <= MaxSlots) break;
                    leftOut.RemoveAt(leftOut.Count - 1);
                    if (leftOut.Count == 0) Run(false);
                }
            }
            if (result.Contains("STOPPED:")) return Outcome.Stop("The materials could not be combined.", result);
            if (colored.Count > 0) colors += "\nThese still change color, and the clothes that change together share one material now. Try every color: " + string.Join(", ", colored) + ".";
            string changed = string.Join("\n", choices.Where(c => c.Material != null && c.Weight >= 2 && !leftOut.Contains(c.Material)).Select(c => "- " + c.Material.name + ": " + c.Change));
            Run(true);
            if (result.Contains("STOPPED:")) return Outcome.Stop("The materials could not be combined.", result);
            int after = Slots();
            string text = "Brought " + before + " material slots down to " + after + ".";
            if (after > MaxSlots) return Outcome.Check(text + " Somnium allows " + MaxSlots + ", so cut another mesh, or merge more parts in step 3." + colors, result);
            return changed.Length > 0 || colors.Length > 0 ? Outcome.Check(text + (changed.Length > 0 ? " These can look a little different, so compare them with the original:\n" + changed : "") + colors, result) : Outcome.Done(text, result);
        }

        List<SkinnedMeshRenderer> MergedRenderers()
        {
            return avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name.EndsWith("_Merged") && r.sharedMesh != null).ToList();
        }

        void Run(bool apply)
        {
            string problem = Problem();
            if (problem != null) { result = problem; Repaint(); return; }
            var log = new StringBuilder(apply ? "Combine materials, result\n" : "Combine materials, preview (nothing changed)\n");
            try
            {
                swapCache.Clear();
                var clips = new HashSet<AnimationClip>();
                foreach (AnimatorState state in AllStates(controller)) CollectClips(state.motion, clips);
                List<Plan> plans = MergedRenderers().Select(r => MakePlan(r, clips)).ToList();
                int before = Slots();
                colored = plans.SelectMany(p => p.Colors).Select(c => c.Name + " (" + c.Looks.Count + " colors)").Distinct().ToList();
                foreach (Plan plan in plans)
                {
                    log.AppendLine("\n" + plan.Renderer.name + ": " + plan.Renderer.sharedMaterials.Length + " slots > "
                        + (plan.Renderer.sharedMaterials.Length - plan.Saved));
                    foreach (List<int> same in plan.Same)
                        log.AppendLine("  Exactly the same, so they share one slot and look no different: " + string.Join(", ", same.Select(s => plan.Renderer.sharedMaterials[s].name)));
                    if (plan.Items.Count > 0) log.AppendLine("  Combined: " + string.Join(", ", plan.Items.Select(i => i.Material.name)));
                    foreach (ColorSet set in plan.Colors) log.AppendLine("  Combined, with " + set.Looks.Count + " colors for " + set.Name + ": " + string.Join(", ", set.Items.Select(i => i.Material.name)));
                    foreach (string note in plan.Notes) log.AppendLine("  " + note);
                }
                if (!apply) ListChoices(plans, log);
                if (!apply) ListSharpness(plans, log);
                foreach (Plan plan in plans) if (sharpness.Any(s => s.Big && s.Path == plan.Path)) plan.Cell = BigCellSize;
                if (apply) Apply(plans.Where(p => p.Saved > 0).ToList(), log);
                if (apply)
                {
                    choices.Clear();
                    leftOut.Clear();
                    sharpness.Clear();
                }
                int after = apply ? Slots() : before - plans.Sum(p => p.Saved);
                expected = after;
                log.AppendLine("\nMaterial slots on the whole avatar: " + before + " > " + after + (after > MaxSlots ? ". Somnium's limit is " + MaxSlots + "." : ". That is within Somnium's limit of " + MaxSlots + "."));
            }
            catch (Exception e)
            {
                log.AppendLine("STOPPED: " + e.Message);
                Debug.LogException(e);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            result = log.ToString();
            Repaint();
        }

        int Slots()
        {
            return avatar.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).Sum(r => r.sharedMaterials.Length);
        }

        // ---------- Choosing what to combine ----------

        Plan MakePlan(SkinnedMeshRenderer renderer, HashSet<AnimationClip> clips)
        {
            var plan = new Plan { Renderer = renderer, Path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform) };
            Mesh mesh = renderer.sharedMesh;
            Material[] materials = renderer.sharedMaterials;
            if (materials.Length != mesh.subMeshCount)
            {
                plan.Notes.Add("Left alone: it has a different number of materials and submeshes.");
                return plan;
            }
            var swapped = new HashSet<int>();
            foreach (AnimationClip clip in clips)
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    if (binding.path == plan.Path && SlotOf(binding.propertyName) >= 0) swapped.Add(SlotOf(binding.propertyName));

            var uv = new List<Vector2>();
            mesh.GetUVs(0, uv);
            var candidates = new List<Item>();
            List<Fades.Use> uses = Fades.Uses(clips).Where(u => u.Path == plan.Path).ToList();
            for (int slot = 0; slot < materials.Length; slot++)
            {
                Material material = materials[slot];
                if (material == null) { plan.Notes.Add("Slot " + slot + " has no material."); continue; }
                // Combining works with Poiyomi's settings. lilToon has other ones, such as its shadow colors, which would get lost.
                if (Shaders.IsLilToon(material)) { plan.Notes.Add("Kept because it uses lilToon, which this step can't combine yet: " + material.name); continue; }
                if (swapped.Contains(slot)) { plan.Notes.Add("Kept for its color toggle: " + material.name); continue; }
                var own = new List<string>();
                List<string> sliders = Fades.Sliders(material, plan.Path, uses, own);
                own.AddRange(sliders.Where(s => !Fades.IsLighting(s)));
                if (own.Count > 0) { plan.Notes.Add("Kept because a slider changes its " + string.Join(", ", own.Distinct().Take(3)) + ": " + material.name); continue; }
                if (Number(material, "_Mode", 0) >= 2) { plan.Notes.Add("Kept because it is see-through: " + material.name); continue; }
                if (Maps.Any(m => material.HasProperty(m) && material.GetTexture(m) != null
                    && (material.GetTextureScale(m) != Vector2.one || material.GetTextureOffset(m) != Vector2.zero)))
                {
                    plan.Notes.Add("Kept because its textures are scaled or moved: " + material.name);
                    continue;
                }
                var item = new Item { Slot = slot, Material = material, Triangles = mesh.GetTriangles(slot, true), Sliders = sliders };
                item.Plain = Maps.All(m => Map(material, m) == null);
                if (!item.Plain && uv.Count != mesh.vertexCount) { plan.Notes.Add("Kept because it has no UVs: " + material.name); continue; }
                if (!item.Plain && !FitUvs(item, uv))
                {
                    plan.Notes.Add("Kept because its texture repeats too often: " + material.name);
                    continue;
                }
                if (leftOut.Contains(material)) { plan.Notes.Add("Left out by you: " + material.name); continue; }
                candidates.Add(item);
            }
            var groups = candidates.GroupBy(i => i.Material.shader.name + "|" + Number(i.Material, "_Mode", 0) + "|" + Number(i.Material, "_Cull", 2))
                .OrderByDescending(g => g.Count()).ToList();
            if (groups.Count > 0 && groups[0].Count() > 1) plan.Items = groups[0].ToList();
            foreach (Item left in candidates.Except(plan.Items)) plan.Notes.Add("Kept, nothing to combine it with: " + left.Material.name);
            FindColors(plan, mesh, materials, uses, uv);
            FindSame(plan, materials, swapped);
            return plan;
        }

        const int MostLooks = 12; // each color needs pictures of its own

        // Finds the slots that change color together, and what they look like with each color.
        void FindColors(Plan plan, Mesh mesh, Material[] materials, List<Fades.Use> uses, List<Vector2> uv)
        {
            AnimatorControllerLayer[] layers = controller.layers;
            var states = layers.Select(l => l.stateMachine == null ? new List<AnimatorState>() : AllStates(l.stateMachine)).ToList();
            var byLayer = new Dictionary<int, List<int>>(); // layer > slots
            for (int slot = 0; slot < materials.Length; slot++)
            {
                if (materials[slot] == null) continue;
                var touching = Enumerable.Range(0, layers.Length).Where(l => states[l].Any(s => ClipsIn(s.motion).Any(c => SwapOf(c, plan.Path, slot) != null))).ToList();
                // With two toggles on one slot, every mix would need a picture.
                if (touching.Count != 1 || states[touching[0]].Any(s => s.motion is BlendTree && ClipsIn(s.motion).Any(c => SwapOf(c, plan.Path, slot) != null))) continue;
                if (!byLayer.ContainsKey(touching[0])) byLayer.Add(touching[0], new List<int>());
                byLayer[touching[0]].Add(slot);
            }
            foreach (var layer in byLayer.Where(l => l.Value.Count > 1))
            {
                var using_ = states[layer.Key].Where(s => s.motion is AnimationClip && layer.Value.Any(slot => SwapOf((AnimationClip)s.motion, plan.Path, slot) != null)).ToList();
                var items = new List<Item>();
                foreach (int slot in layer.Value)
                {
                    // Every material that this slot can wear has to fit in.
                    var all = new List<Material> { materials[slot] };
                    bool fits = true;
                    foreach (AnimatorState state in using_)
                    {
                        ObjectReferenceKeyframe[] keys = SwapOf((AnimationClip)state.motion, plan.Path, slot);
                        if (keys != null) all.AddRange(keys.Select(k => k.value as Material));
                        else if (!state.writeDefaultValues) fits = false; // it would keep the color from before
                    }
                    var moved = new List<string>();
                    if (!fits || all.Any(m => m == null || Shaders.IsLilToon(m) || Fades.IsLocked(m) || Number(m, "_Mode", 0) >= 2 || Kind(m) != Kind(all[0]) || leftOut.Contains(m) ||
                        Maps.Any(p => Map(m, p) != null && (m.GetTextureScale(p) != Vector2.one || m.GetTextureOffset(p) != Vector2.zero)))) continue;
                    var item = new Item { Slot = slot, Material = materials[slot], Triangles = mesh.GetTriangles(slot, true) };
                    item.Sliders = all.Distinct().SelectMany(m => Fades.Sliders(m, plan.Path, uses, moved)).Distinct().ToList();
                    if (moved.Count > 0 || item.Sliders.Any(s => !Fades.IsLighting(s))) continue;
                    item.Plain = all.All(m => Maps.All(p => Map(m, p) == null));
                    if (!item.Plain && (uv.Count != mesh.vertexCount || !FitUvs(item, uv))) continue;
                    items.Add(item);
                }
                var group = items.GroupBy(i => Kind(i.Material)).OrderByDescending(g => g.Count()).FirstOrDefault();
                if (group == null || group.Count() < 2) continue;

                var set = new ColorSet { Name = Regex.Replace(layers[layer.Key].name, @"^\[VF\d+\]\s*", ""), Items = group.ToList() };
                set.Looks.Add(new Look { Materials = set.Items.Select(i => i.Material).ToArray() });
                foreach (AnimationClip clip in using_.Select(s => (AnimationClip)s.motion).Distinct())
                {
                    List<ObjectReferenceKeyframe[]> keys = set.Items.Select(i => SwapOf(clip, plan.Path, i.Slot)).ToList();
                    if (keys.All(k => k == null)) continue;
                    var steps = new List<KeyValuePair<float, Look>>();
                    foreach (float time in keys.Where(k => k != null).SelectMany(k => k).Select(k => k.time).Distinct().OrderBy(t => t))
                    {
                        Material[] worn = set.Items.Select((item, i) => keys[i] != null ? (Material)MenuUse.At(keys[i], time) : item.Material).ToArray();
                        Look look = set.Looks.Find(l => l.Materials.SequenceEqual(worn));
                        if (look == null) set.Looks.Add(look = new Look { Materials = worn });
                        steps.Add(new KeyValuePair<float, Look>(time, look));
                    }
                    set.Steps.Add(clip, steps);
                }
                if (set.Looks.Count > MostLooks) { plan.Notes.Add("Kept, because " + set.Name + " has more than " + MostLooks + " colors."); continue; }
                plan.Colors.Add(set);
                foreach (Item item in set.Items) plan.Notes.Remove("Kept for its color toggle: " + item.Material.name);
            }
        }

        // Only materials of the same kind can become one.
        static string Kind(Material material)
        {
            return material.shader.name + "|" + Number(material, "_Mode", 0) + "|" + Number(material, "_Cull", 2);
        }

        static IEnumerable<AnimationClip> ClipsIn(Motion motion)
        {
            var found = new HashSet<AnimationClip>();
            CollectClips(motion, found);
            return found;
        }

        readonly Dictionary<AnimationClip, Dictionary<string, ObjectReferenceKeyframe[]>> swapCache = new Dictionary<AnimationClip, Dictionary<string, ObjectReferenceKeyframe[]>>();

        // How a clip changes the material in a slot, or null.
        ObjectReferenceKeyframe[] SwapOf(AnimationClip clip, string path, int slot)
        {
            Dictionary<string, ObjectReferenceKeyframe[]> swaps;
            if (!swapCache.TryGetValue(clip, out swaps))
            {
                swapCache.Add(clip, swaps = new Dictionary<string, ObjectReferenceKeyframe[]>());
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    if (SlotOf(binding.propertyName) >= 0) swaps[binding.path + "|" + SlotOf(binding.propertyName)] = AnimationUtility.GetObjectReferenceCurve(clip, binding);
            }
            ObjectReferenceKeyframe[] keys;
            return swaps.TryGetValue(path + "|" + slot, out keys) && keys.Length > 0 ? keys : null;
        }

        // Creators often save the same material under several names, one for each piece of metal. One slot is enough for those,
        // also when a slider moves them, because a slider moves every material of the mesh.
        static void FindSame(Plan plan, Material[] materials, HashSet<int> swapped)
        {
            var open = Enumerable.Range(0, materials.Length).Where(s => materials[s] != null && !swapped.Contains(s) && plan.Items.All(i => i.Slot != s)).ToList();
            while (open.Count > 0)
            {
                Material first = materials[open[0]];
                List<int> same = open.Where(s => s == open[0] || AreSame(first, materials[s])).ToList();
                open = open.Except(same).ToList();
                if (same.Count < 2) continue;
                plan.Same.Add(same);
                foreach (int slot in same) plan.Notes.RemoveAll(n => n.EndsWith(": " + materials[slot].name, StringComparison.Ordinal));
            }
        }

        static bool AreSame(Material a, Material b)
        {
            if (a == b) return true;
            if (a.shader != b.shader || a.renderQueue != b.renderQueue) return false;
            if (a.renderQueue >= (int)RenderQueue.Transparent) return false; // see-through parts are drawn in the order of their slots
            if (!new HashSet<string>(a.shaderKeywords).SetEquals(b.shaderKeywords)) return false;
            Dictionary<string, string> tags = Tags(a), others = Tags(b);
            if (tags.Count != others.Count || tags.Any(t => !others.ContainsKey(t.Key) || others[t.Key] != t.Value)) return false;
            // A slider with the material's name in it moves only that one.
            if (tags.Any(t => t.Key.EndsWith("Animated", StringComparison.Ordinal) && t.Value == "2")) return false;

            Shader shader = a.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (name.StartsWith("m_", StringComparison.Ordinal) || name.StartsWith("s_", StringComparison.Ordinal)) continue; // which menus are open in Poiyomi's window
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Texture:
                        if (a.GetTexture(name) != b.GetTexture(name) || a.GetTextureScale(name) != b.GetTextureScale(name) || a.GetTextureOffset(name) != b.GetTextureOffset(name)) return false;
                        break;
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                        if (a.GetVector(name) != b.GetVector(name)) return false;
                        break;
                    case ShaderPropertyType.Int:
                        if (a.GetInteger(name) != b.GetInteger(name)) return false;
                        break;
                    default:
                        if (!Mathf.Approximately(a.GetFloat(name), b.GetFloat(name))) return false;
                        break;
                }
            }
            return true;
        }

        static Dictionary<string, string> Tags(Material material)
        {
            var tags = new Dictionary<string, string>();
            SerializedProperty map = new SerializedObject(material).FindProperty("stringTagMap");
            for (int i = 0; map != null && i < map.arraySize; i++)
            {
                SerializedProperty tag = map.GetArrayElementAtIndex(i);
                tags[tag.FindPropertyRelative("first").stringValue] = tag.FindPropertyRelative("second").stringValue;
            }
            return tags;
        }

        // Moves each connected piece of the UV map into the 0-1 square. Pieces larger than that need the texture repeated.
        static bool FitUvs(Item item, List<Vector2> uv)
        {
            const float slack = 0.002f;
            var parent = new Dictionary<int, int>();
            foreach (int v in item.Triangles) parent[v] = v;
            Func<int, int> find = v =>
            {
                while (parent[v] != v) { parent[v] = parent[parent[v]]; v = parent[v]; }
                return v;
            };
            for (int i = 0; i < item.Triangles.Length; i += 3)
            {
                int a = find(item.Triangles[i]);
                parent[find(item.Triangles[i + 1])] = a;
                parent[find(item.Triangles[i + 2])] = find(a);
            }
            var min = new Dictionary<int, Vector2>();
            List<int> vertices = parent.Keys.ToList();
            foreach (int v in vertices)
            {
                int root = find(v);
                Vector2 low;
                min[root] = min.TryGetValue(root, out low) ? Vector2.Min(low, uv[v]) : uv[v];
            }
            item.Uvs = new Dictionary<int, Vector2>();
            Vector2 max = Vector2.one;
            foreach (int v in vertices)
            {
                Vector2 low = min[find(v)];
                Vector2 moved = uv[v] - new Vector2(Mathf.Floor(low.x + slack), Mathf.Floor(low.y + slack));
                item.Uvs[v] = moved;
                max = Vector2.Max(max, moved);
            }
            item.RepeatX = Mathf.CeilToInt(max.x - slack);
            item.RepeatY = Mathf.CeilToInt(max.y - slack);
            return item.RepeatX <= MaxRepeats && item.RepeatY <= MaxRepeats;
        }

        // ---------- Doing it ----------

        void Apply(List<Plan> plans, StringBuilder log)
        {
            if (plans.Count == 0) return;
            string folder = MakeFolder(avatar.name);
            AssetDatabase.SaveAssets();
            string backup = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + controller.name + " backup.controller");
            if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(controller), backup))
                throw new IOException("Couldn't back up the animator, so nothing was changed.");
            log.AppendLine("\nFiles: " + folder);

            // Build every new file before touching the avatar or the animator.
            var meshes = new List<Mesh>();
            var materials = new List<Material[]>();
            var slotMaps = new Dictionary<string, int[]>();
            recolor.Clear();
            for (int p = 0; p < plans.Count; p++)
            {
                Plan plan = plans[p];
                EditorUtility.DisplayProgressBar("Combining materials", plan.Renderer.name, (p + 0.5f) / plans.Count);
                Vector2Int size = Layout(plan.Items, plan.Cell);
                Material combined = null;
                if (plan.Items.Count > 0)
                {
                    var sizes = new List<ImportSize>();
                    try
                    {
                        Enlarge(plan.Items, plan.Cell, sizes);
                        combined = BuildMaterial(plan.Items, plan.Renderer.name.Replace("_Merged", "") + "_Combined", size, folder, log, null);
                    }
                    finally
                    {
                        foreach (ImportSize back in sizes) back.Apply();
                    }
                }

                foreach (ColorSet set in plan.Colors)
                {
                    set.Size = Layout(set.Items, CellSize);
                    var made = new Dictionary<string, Texture2D>();
                    for (int l = 0; l < set.Looks.Count; l++)
                    {
                        EditorUtility.DisplayProgressBar("Combining materials", set.Name + ", color " + (l + 1) + " of " + set.Looks.Count, (p + (l + 0.5f) / set.Looks.Count) / plans.Count);
                        Look look = set.Looks[l];
                        List<Item> worn = set.Items.Select((item, i) => new Item { Slot = item.Slot, Material = look.Materials[i], Triangles = item.Triangles, Plain = item.Plain,
                            RepeatX = item.RepeatX, RepeatY = item.RepeatY, Uvs = item.Uvs, Rect = item.Rect, Sliders = item.Sliders }).ToList();
                        var sizes = new List<ImportSize>();
                        try
                        {
                            Enlarge(worn, CellSize, sizes);
                            string file = string.Join("_", set.Name.Split(Path.GetInvalidFileNameChars()));
                            look.Combined = BuildMaterial(worn, plan.Renderer.name.Replace("_Merged", "") + "_" + file + "_" + (l + 1), set.Size, folder, log, made);
                            // For the comparison in step 9, which goes by the names.
                            look.Combined.SetOverrideTag(SourcesTag, string.Join("|", look.Materials.Select(m => m.name)));
                            EditorUtility.SetDirty(look.Combined);
                        }
                        finally
                        {
                            foreach (ImportSize back in sizes) back.Apply();
                        }
                    }
                }

                Material[] old = plan.Renderer.sharedMaterials;
                var map = new int[old.Length];
                var kept = new List<Material>();
                for (int slot = 0; slot < old.Length; slot++)
                {
                    if (plan.Items.Any(i => i.Slot == slot)) { map[slot] = -1; continue; }
                    ColorSet recolored = plan.Colors.Find(c => c.Items.Any(i => i.Slot == slot));
                    if (recolored != null && recolored.Items[0].Slot != slot) { map[slot] = map[recolored.Items[0].Slot]; continue; }
                    List<int> same = plan.Same.Find(s => s.Contains(slot));
                    if (same != null && same[0] != slot) { map[slot] = map[same[0]]; continue; } // the first one has the lowest number, so it is done already
                    map[slot] = kept.Count;
                    kept.Add(recolored != null ? recolored.Looks[0].Combined : old[slot]);
                }
                for (int slot = 0; slot < old.Length; slot++) if (map[slot] < 0) map[slot] = kept.Count;
                if (combined != null) kept.Add(combined);

                Mesh mesh = BuildMesh(plan, size, map, kept.Count);
                AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + plan.Renderer.name + ".asset"));
                meshes.Add(mesh);
                materials.Add(kept.ToArray());
                slotMaps.Add(plan.Path, map);
                foreach (ColorSet set in plan.Colors) recolor.Add(new Recolor { Path = plan.Path, Slots = new HashSet<int>(set.Items.Select(i => i.Slot)), To = map[set.Items[0].Slot], Set = set });
            }

            // Color toggles name the slot number, so move them to the new numbers.
            var done = new Dictionary<AnimationClip, AnimationClip>();
            foreach (AnimatorState state in AllStates(controller))
            {
                Motion motion = ConvertMotion(state.motion, slotMaps, folder, done);
                if (motion == state.motion) continue;
                state.motion = motion;
                EditorUtility.SetDirty(state);
            }
            EditorUtility.SetDirty(controller);
            List<string> changed = done.Where(d => d.Key != d.Value).Select(d => d.Value.name).ToList();
            log.AppendLine("Color clips updated: " + (changed.Count > 0 ? string.Join(", ", changed) : "none needed"));

            Undo.SetCurrentGroupName("Combine materials");
            for (int p = 0; p < plans.Count; p++)
            {
                SkinnedMeshRenderer renderer = plans[p].Renderer;
                Undo.RecordObject(renderer, "Combine materials");
                Bounds bounds = renderer.localBounds;
                float[] weights = Enumerable.Range(0, renderer.sharedMesh.blendShapeCount).Select(i => renderer.GetBlendShapeWeight(i)).ToArray();
                renderer.sharedMesh = meshes[p];
                renderer.sharedMaterials = materials[p];
                renderer.localBounds = bounds;
                for (int i = 0; i < weights.Length; i++) renderer.SetBlendShapeWeight(i, weights[i]);
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            EditorSceneManager.MarkSceneDirty(avatar.scene);
            AssetDatabase.SaveAssets();
        }

        // The size a picture is imported with, so it can be put back.
        class ImportSize
        {
            public string Path;
            public int Default, Desktop; // Desktop is 0 when it has no size of its own

            public void Apply()
            {
                var importer = AssetImporter.GetAtPath(Path) as TextureImporter;
                if (importer == null) return;
                importer.maxTextureSize = Default;
                if (Desktop > 0)
                {
                    TextureImporterPlatformSettings desktop = importer.GetPlatformTextureSettings("Standalone");
                    desktop.maxTextureSize = Desktop;
                    importer.SetPlatformTextureSettings(desktop);
                }
                importer.SaveAndReimport();
            }
        }

        // Somnium's converter lowers the import size of many pictures, but their files keep all the detail. This brings back what fits in the combined picture.
        static void Enlarge(List<Item> items, int cell, List<ImportSize> before)
        {
            foreach (Texture texture in items.SelectMany(i => Maps.Select(m => Map(i.Material, m))).Where(t => t != null).Distinct().ToList())
            {
                string path = AssetDatabase.GetAssetPath(texture);
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null || before.Any(b => b.Path == path)) continue;
                int now = Mathf.Max(texture.width, texture.height), wanted = Mathf.Min(cell, PictureSizes.FileSize(importer));
                if (now >= wanted) continue;
                TextureImporterPlatformSettings desktop = importer.GetPlatformTextureSettings("Standalone");
                before.Add(new ImportSize { Path = path, Default = importer.maxTextureSize, Desktop = desktop.overridden ? desktop.maxTextureSize : 0 });
                new ImportSize { Path = path, Default = wanted, Desktop = desktop.overridden ? wanted : 0 }.Apply();
            }
        }

        // Gives each textured material its own cell. All plain materials share one cell.
        static Vector2Int Layout(List<Item> items, int cell)
        {
            List<Item> textured = items.Where(i => !i.Plain).ToList();
            List<Item> plain = items.Where(i => i.Plain).ToList();
            int cells = Math.Max(1, textured.Count + (plain.Count > 0 ? 1 : 0));
            int columns = 1, rows = 1;
            while (columns * rows < cells)
            {
                if (columns > rows) rows *= 2;
                else columns *= 2;
            }
            for (int i = 0; i < textured.Count; i++)
                textured[i].Rect = new RectInt(i % columns * cell + Padding, i / columns * cell + Padding, cell - 2 * Padding, cell - 2 * Padding);
            int perRow = cell / PlainBlock;
            for (int i = 0; i < plain.Count; i++)
                plain[i].Rect = new RectInt(textured.Count % columns * cell + i % perRow * PlainBlock + Padding,
                    textured.Count / columns * cell + i / perRow * PlainBlock + Padding, PlainBlock - 2 * Padding, PlainBlock - 2 * Padding);
            return new Vector2Int(columns * cell, rows * cell);
        }

        static Mesh BuildMesh(Plan plan, Vector2Int size, int[] slotMap, int slotCount)
        {
            Mesh source = plan.Renderer.sharedMesh;
            int count = source.vertexCount;
            var triangles = new List<int>[slotCount];
            for (int i = 0; i < slotCount; i++) triangles[i] = new List<int>();

            // A vertex can be used by two materials. It then needs a second copy, because each copy gets its own UV.
            var owner = Enumerable.Repeat(-1, count).ToArray();
            for (int slot = 0; slot < slotMap.Length; slot++)
            {
                if (plan.Items.Any(i => i.Slot == slot) || plan.Colors.Any(c => c.Items.Any(i => i.Slot == slot))) continue;
                int[] own = source.GetTriangles(slot, true);
                foreach (int v in own) owner[v] = slot;
                triangles[slotMap[slot]].AddRange(own);
            }
            var copies = new List<int>(); // the old vertex behind each added one
            var uvs = new List<Vector2>();
            source.GetUVs(0, uvs);
            if (uvs.Count != count) uvs = Enumerable.Repeat(Vector2.zero, count).ToList();
            Vector2[] original = uvs.ToArray();
            foreach (var part in plan.Items.Select(i => new { Item = i, Size = size }).Concat(plan.Colors.SelectMany(c => c.Items.Select(i => new { Item = i, Size = c.Size }))))
            {
                Item item = part.Item;
                var moved = new Dictionary<int, int>();
                foreach (int v in item.Triangles)
                {
                    int target;
                    if (!moved.TryGetValue(v, out target))
                    {
                        target = v;
                        if (owner[v] >= 0)
                        {
                            target = count + copies.Count;
                            copies.Add(v);
                            uvs.Add(original[v]);
                        }
                        else owner[v] = item.Slot;
                        Vector2 inside = item.Plain ? new Vector2(0.5f, 0.5f)
                            : new Vector2(item.Uvs[v].x / item.RepeatX, item.Uvs[v].y / item.RepeatY);
                        uvs[target] = new Vector2((item.Rect.x + inside.x * item.Rect.width) / part.Size.x, (item.Rect.y + inside.y * item.Rect.height) / part.Size.y);
                        moved.Add(v, target);
                    }
                    triangles[slotMap[item.Slot]].Add(target);
                }
            }

            Mesh mesh = copies.Count > 0 ? WithCopies(source, copies) : Instantiate(source);
            mesh.name = source.name;
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = slotCount;
            for (int i = 0; i < slotCount; i++) mesh.SetTriangles(triangles[i], i, false);
            mesh.bounds = source.bounds;
            return mesh;
        }

        static Mesh WithCopies(Mesh source, List<int> copies)
        {
            int[] from = Enumerable.Range(0, source.vertexCount).Concat(copies).ToArray();
            var mesh = new Mesh { indexFormat = from.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(Pick(source.vertices, from));
            if (source.normals.Length > 0) mesh.SetNormals(Pick(source.normals, from));
            if (source.tangents.Length > 0) mesh.SetTangents(Pick(source.tangents, from));
            if (source.colors.Length > 0) mesh.SetColors(Pick(source.colors, from));
            for (int channel = 1; channel < 8; channel++)
            {
                var uv = new List<Vector4>();
                source.GetUVs(channel, uv);
                if (uv.Count == 0) continue;
                Vector4[] picked = Pick(uv.ToArray(), from);
                if (source.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + channel) <= 2)
                    mesh.SetUVs(channel, picked.Select(v => new Vector2(v.x, v.y)).ToList());
                else mesh.SetUVs(channel, picked.ToList());
            }

            byte[] perVertex = source.GetBonesPerVertex().ToArray();
            BoneWeight1[] weights = source.GetAllBoneWeights().ToArray();
            if (perVertex.Length > 0)
            {
                var starts = new int[perVertex.Length];
                for (int i = 1; i < starts.Length; i++) starts[i] = starts[i - 1] + perVertex[i - 1];
                var newWeights = new List<BoneWeight1>();
                foreach (int v in from) for (int i = 0; i < perVertex[v]; i++) newWeights.Add(weights[starts[v] + i]);
                using (var a = new NativeArray<byte>(Pick(perVertex, from), Allocator.Temp))
                using (var b = new NativeArray<BoneWeight1>(newWeights.ToArray(), Allocator.Temp))
                    mesh.SetBoneWeights(a, b);
                mesh.bindposes = source.bindposes;
            }

            var dv = new Vector3[source.vertexCount];
            var dn = new Vector3[source.vertexCount];
            var dt = new Vector3[source.vertexCount];
            for (int shape = 0; shape < source.blendShapeCount; shape++)
                for (int frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
                {
                    source.GetBlendShapeFrameVertices(shape, frame, dv, dn, dt);
                    mesh.AddBlendShapeFrame(source.GetBlendShapeName(shape), source.GetBlendShapeFrameWeight(shape, frame), Pick(dv, from), Pick(dn, from), Pick(dt, from));
                }
            return mesh;
        }

        static T[] Pick<T>(T[] values, int[] from)
        {
            var picked = new T[from.Length];
            for (int i = 0; i < from.Length; i++) picked[i] = values[from[i]];
            return picked;
        }

        // ---------- Textures and material ----------

        static Material BuildMaterial(List<Item> items, string name, Vector2Int size, string folder, StringBuilder log, Dictionary<string, Texture2D> made)
        {
            Material cube = CubeSource(items), matcap = MatcapSource(items);
            Texture matcapTexture = matcap != null ? Map(matcap, "_Matcap") : null;

            int pixels = size.x * size.y;
            var color = new Color32[pixels];
            var normal = Enumerable.Repeat(new Color32(128, 128, 255, 255), pixels).ToArray();
            var shade = Enumerable.Repeat(new Color32(255, 255, 255, 255), pixels).ToArray();
            var cubeMask = Enumerable.Repeat(new Color32(0, 0, 0, 255), pixels).ToArray();
            var matcapMask = Enumerable.Repeat(new Color32(0, 0, 0, 255), pixels).ToArray();
            // The largest metal part gives the settings that can't be put in a picture, such as the tint of the reflection.
            Material metal = items.OrderByDescending(i => i.Triangles.Length).Select(i => i.Material).FirstOrDefault(MaterialExtras.HasMetal);
            float brightest = items.Max(i => MaterialExtras.Highlight(i.Material));
            Color32[] metals = metal != null ? new Color32[pixels] : null;

            foreach (Item item in items)
            {
                Material m = item.Material;
                int w = item.Rect.width, h = item.Rect.height;
                Color32[] main = Read(Map(m, "_MainTex"), item, true, Color.white);
                Color32[] bump = Read(Map(m, "_BumpMap"), item, false, new Color(0.5f, 0.5f, 1f, 1f));
                Color32[] ao = Read(Map(m, "_LightingAOMaps"), item, false, Color.white);
                Color32[] cubes = Read(Map(m, "_CubeMapMask"), item, false, Color.white);
                Color32[] caps = Read(Map(m, "_MatcapMask"), item, false, Color.white);
                Color32[] alpha = Read(Map(m, "_AlphaMask"), item, false, Color.white);
                Color32[] shine = metal != null ? Read(Map(m, MaterialExtras.MetalMap), item, false, Color.white) : null;
                var metalSettings = new MaterialExtras.Settings(m);
                bool hasBump = Map(m, "_BumpMap") != null;
                float bumpScale = Number(m, "_BumpScale", 1); // goes into the picture, because the combined material has one strength for all
                if (HasDetail(m)) log.AppendLine("  " + m.name + ": loses its fine detail texture.");
                string lost = MaterialExtras.Lost(m, items.Select(i => i.Material));
                if (lost != "") log.AppendLine("  " + m.name + ": loses " + lost + ".");
                bool hasAlpha = Map(m, "_AlphaMask") != null && Number(m, "_MainAlphaMaskMode", 0) > 0;
                Color tint = m.HasProperty("_Color") ? m.GetColor("_Color").linear : Color.white;
                float cubeAmount = On(m, "_CubeMapEnabled") ? Number(m, "_CubeMapBlendAmount", 1) : 0;
                float capAmount = matcap != null ? MaterialExtras.MatcapStrength(m) / MaterialExtras.MatcapStrength(matcap) : 0;
                var cubeMaskOf = new MaterialExtras.Mask(m, "_CubeMapMask");
                var capMaskOf = new MaterialExtras.Mask(m, "_MatcapMask");

                // One material can only have one matcap, so a different one is replaced by its average color.
                bool otherCap = LosesMatcap(m, matcap);
                MaterialExtras.FlatMatcap flat = otherCap ? new MaterialExtras.FlatMatcap(m, AverageMatcap(Map(m, "_Matcap"))) : null;
                if (otherCap) log.AppendLine("  " + m.name + ": its matcap shine is now a flat color.");
                if (ChangesCubemap(m, cube))
                    log.AppendLine("  " + m.name + ": now uses the reflection from " + cube.name + ".");

                for (int y = -Padding; y < h + Padding; y++)
                    for (int x = -Padding; x < w + Padding; x++)
                    {
                        int from = Mathf.Clamp(y, 0, h - 1) * w + Mathf.Clamp(x, 0, w - 1);
                        int to = (item.Rect.y + y) * size.x + item.Rect.x + x;
                        float cap = capMaskOf.Of(caps[from]);
                        Color c = ((Color)main[from]).linear * tint;
                        if (otherCap) c = flat.Over(c, cap);
                        c = c.gamma;
                        c.a = main[from].a / 255f * (m.HasProperty("_Color") ? m.GetColor("_Color").a : 1f) * (hasAlpha ? alpha[from].r / 255f : 1f);
                        color[to] = c;
                        if (hasBump) normal[to] = Unpack(bump[from], bumpScale);
                        shade[to] = ao[from];
                        if (metals != null) metals[to] = MaterialExtras.Metal(metalSettings, shine[from], brightest);
                        cubeMask[to] = Grey(cubeAmount * cubeMaskOf.Of(cubes[from]));
                        matcapMask[to] = Grey(otherCap ? 0 : capAmount * cap);
                    }
            }

            Material start = StartOf(items);
            var material = new Material(start) { name = name };
            MaterialExtras.Clean(material, items.Select(i => i.Material), Maps);
            // Keeps the lighting sliders moving once it is locked.
            foreach (string setting in items.SelectMany(i => i.Sliders).Distinct())
                if (material.HasProperty(setting)) material.SetOverrideTag(setting + "Animated", "1");
            material.SetColor("_Color", Color.white);
            material.SetTexture("_MainTex", Save(made, color, size, 1, folder, name + "_Color", true, false));
            material.SetTexture("_BumpMap", Save(made, normal, size, 1, folder, name + "_Normal", false, true));
            if (material.HasProperty("_BumpScale")) material.SetFloat("_BumpScale", 1f);
            // Or every part would get the fine detail of the material that this one started from.
            foreach (string property in new[] { "_DetailTex", "_DetailNormalMap", "_DetailMask" })
                if (material.HasProperty(property)) material.SetTexture(property, null);
            if (material.HasProperty("_DetailEnabled")) material.SetFloat("_DetailEnabled", 0f);
            material.SetTexture("_LightingAOMaps", Save(made, shade, size, 2, folder, name + "_AO", false, false));
            material.EnableKeyword("PROP_LIGHTINGAOMAPS");
            if (material.HasProperty("_AlphaMask")) material.SetTexture("_AlphaMask", null);
            if (cube != null)
            {
                MaterialExtras.SetMask(material, "_CubeMapMask", Save(made, cubeMask, size, 2, folder, name + "_CubeMask", false, false));
                material.SetFloat("_CubeMapBlendAmount", 1f);
            }
            if (metal != null) MaterialExtras.SetMetal(material, metal, Save(made, metals, size, 2, folder, name + "_Metal", false, false), brightest);
            if (matcap != null)
            {
                MaterialExtras.CopyMatcap(matcap, material);
                material.SetTexture("_Matcap", matcapTexture);
                MaterialExtras.SetMask(material, "_MatcapMask", Save(made, matcapMask, size, 2, folder, name + "_MatcapMask", false, false));
                material.SetFloat("_MatcapEnable", 1f);
                material.EnableKeyword("POI_MATCAP0");
            }
            AssetDatabase.CreateAsset(material, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + name + ".mat"));
            log.AppendLine("  " + name + ": " + size.x + " x " + size.y);
            return material;
        }

        static Color32 Grey(float value)
        {
            var b = (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255f);
            return new Color32(b, b, b, 255);
        }

        // Unity stores normal maps in different layouts. X is in red x alpha and Y is in green in all of them.
        static Color32 Unpack(Color32 raw, float strength)
        {
            float x = (raw.r / 255f * (raw.a / 255f) * 2f - 1f) * strength;
            float y = (raw.g / 255f * 2f - 1f) * strength;
            float length = Mathf.Sqrt(x * x + y * y);
            if (length > 0.99f) { x *= 0.99f / length; y *= 0.99f / length; }
            float z = Mathf.Sqrt(Mathf.Clamp01(1f - x * x - y * y));
            return new Color(x * 0.5f + 0.5f, y * 0.5f + 0.5f, z * 0.5f + 0.5f, 1f);
        }

        static Color AverageMatcap(Texture texture)
        {
            if (texture == null) return Color.white;
            const int s = 32;
            Color32[] pixels = Read(texture, s, s, 1, 1, true);
            Color sum = Color.clear;
            int count = 0;
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    if (new Vector2(x - s / 2f + 0.5f, y - s / 2f + 0.5f).magnitude > s * 0.45f) continue; // a matcap is a circle
                    sum += ((Color)pixels[y * s + x]).linear;
                    count++;
                }
            return sum / count;
        }

        static Color32[] Read(Texture texture, Item item, bool srgb, Color fallback)
        {
            if (texture == null) return Enumerable.Repeat((Color32)fallback, item.Rect.width * item.Rect.height).ToArray();
            return Read(texture, item.Rect.width, item.Rect.height, item.RepeatX, item.RepeatY, srgb);
        }

        // Goes through the graphics card, so it also works for textures that aren't marked as readable.
        internal static Color32[] Read(Texture texture, int width, int height, int repeatX, int repeatY, bool srgb)
        {
            RenderTextureReadWrite space = srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;
            RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, space);
            RenderTexture active = RenderTexture.active;
            bool write = GL.sRGBWrite;
            TextureWrapMode wrap = texture.wrapMode;
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false, !srgb);
            try
            {
                if (repeatX > 1 || repeatY > 1) texture.wrapMode = TextureWrapMode.Repeat;
                GL.sRGBWrite = srgb;
                Graphics.Blit(texture, target, new Vector2(repeatX, repeatY), Vector2.zero);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                return copy.GetPixels32();
            }
            finally
            {
                if (texture.wrapMode != wrap) texture.wrapMode = wrap;
                GL.sRGBWrite = write;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(target);
                DestroyImmediate(copy);
            }
        }

        // "made" has the pictures of the colors before this one, because most colors share everything but the color itself.
        static Texture2D Save(Dictionary<string, Texture2D> made, Color32[] pixels, Vector2Int size, int shrink, string folder, string name, bool srgb, bool normal)
        {
            string key = made == null ? "" : Hash128.Compute(pixels) + "|" + shrink + srgb + normal;
            Texture2D known;
            if (made != null && made.TryGetValue(key, out known)) return known;
            known = Save(pixels, size, shrink, folder, name, srgb, normal);
            if (made != null) made.Add(key, known);
            return known;
        }

        static Texture2D Save(Color32[] pixels, Vector2Int size, int shrink, string folder, string name, bool srgb, bool normal)
        {
            var texture = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false, !srgb);
            texture.SetPixels32(pixels);
            byte[] png = texture.EncodeToPNG();
            DestroyImmediate(texture);
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + name + ".png");
            File.WriteAllBytes(path, png);
            AssetDatabase.ImportAsset(path);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.sRGBTexture = srgb;
            importer.maxTextureSize = Math.Max(size.x, size.y) / shrink;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.streamingMipmaps = true;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Texture Map(Material material, string property)
        {
            return material.HasProperty(property) ? material.GetTexture(property) : null;
        }

        static float Number(Material material, string property, float fallback)
        {
            return material.HasProperty(property) ? material.GetFloat(property) : fallback;
        }

        static bool On(Material material, string property)
        {
            return Number(material, property, 0) > 0.5f;
        }

        // ---------- Animations ----------

        static int SlotOf(string property)
        {
            Match match = Regex.Match(property, @"^'?m_Materials\.Array\.data\[(\d+)\]'?$");
            return match.Success ? int.Parse(match.Groups[1].Value) : -1;
        }

        Motion ConvertMotion(Motion motion, Dictionary<string, int[]> slotMaps, string folder, Dictionary<AnimationClip, AnimationClip> done)
        {
            var clip = motion as AnimationClip;
            if (clip != null) return ConvertClip(clip, slotMaps, folder, done);
            var tree = motion as BlendTree;
            if (tree == null) return motion;

            ChildMotion[] children = tree.children;
            bool any = false;
            for (int i = 0; i < children.Length; i++)
            {
                Motion converted = ConvertMotion(children[i].motion, slotMaps, folder, done);
                if (converted == children[i].motion) continue;
                children[i].motion = converted;
                any = true;
            }
            if (!any) return tree;
            string controllerPath = AssetDatabase.GetAssetPath(controller);
            if (AssetDatabase.GetAssetPath(tree) != controllerPath)
            {
                string name = tree.name;
                tree = Instantiate(tree); // saved outside this animator, so don't edit the shared one
                tree.name = name;
                tree.hideFlags = HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(tree, controllerPath);
            }
            tree.children = children;
            EditorUtility.SetDirty(tree);
            return tree;
        }

        internal const string SourcesTag = "CombinedFrom"; // the names of the materials that went into a combined one

        // Slots that became one slot with a combined material for each color.
        class Recolor
        {
            public string Path;
            public HashSet<int> Slots;
            public int To;
            public ColorSet Set;
        }
        readonly List<Recolor> recolor = new List<Recolor>();

        AnimationClip ConvertClip(AnimationClip clip, Dictionary<string, int[]> slotMaps, string folder, Dictionary<AnimationClip, AnimationClip> done)
        {
            AnimationClip result;
            if (done.TryGetValue(clip, out result)) return result;
            result = clip;
            List<EditorCurveBinding> moving = AnimationUtility.GetObjectReferenceCurveBindings(clip).Where(b =>
            {
                int[] map;
                int slot = SlotOf(b.propertyName);
                return slot >= 0 && slotMaps.TryGetValue(b.path, out map) && slot < map.Length && (map[slot] != slot || recolor.Any(r => r.Path == b.path && r.Slots.Contains(slot)));
            }).ToList();
            if (moving.Count > 0)
            {
                result = Instantiate(clip);
                result.name = clip.name;
                // Clear all the old slots before writing, because one's new number can be another's old number.
                foreach (EditorCurveBinding binding in moving) AnimationUtility.SetObjectReferenceCurve(result, binding, null);
                foreach (EditorCurveBinding binding in moving)
                {
                    int slot = SlotOf(binding.propertyName);
                    EditorCurveBinding moved = binding;
                    if (recolor.Any(r => r.Path == binding.path && r.Slots.Contains(slot))) continue;
                    moved.propertyName = binding.propertyName.Replace("[" + slot + "]", "[" + slotMaps[binding.path][slot] + "]");
                    AnimationUtility.SetObjectReferenceCurve(result, moved, AnimationUtility.GetObjectReferenceCurve(clip, binding));
                }
                foreach (Recolor change in recolor.Where(r => r.Set.Steps.ContainsKey(clip)))
                    AnimationUtility.SetObjectReferenceCurve(result, EditorCurveBinding.PPtrCurve(change.Path, typeof(SkinnedMeshRenderer), "m_Materials.Array.data[" + change.To + "]"),
                        change.Set.Steps[clip].Select(s => new ObjectReferenceKeyframe { time = s.Key, value = s.Value.Combined }).ToArray());
                string file = string.Join("_", clip.name.Split(Path.GetInvalidFileNameChars()));
                AssetDatabase.CreateAsset(result, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + file + ".anim"));
            }
            done.Add(clip, result);
            return result;
        }

        static List<AnimatorState> AllStates(AnimatorController animator)
        {
            return animator.layers.Where(l => l.stateMachine != null).SelectMany(l => AllStates(l.stateMachine)).ToList();
        }

        static List<AnimatorState> AllStates(AnimatorStateMachine machine)
        {
            List<AnimatorState> states = machine.states.Select(s => s.state).Where(s => s != null).ToList();
            foreach (ChildAnimatorStateMachine child in machine.stateMachines) states.AddRange(AllStates(child.stateMachine));
            return states;
        }

        static void CollectClips(Motion motion, HashSet<AnimationClip> found)
        {
            var clip = motion as AnimationClip;
            if (clip != null) found.Add(clip);
            var tree = motion as BlendTree;
            if (tree != null) foreach (ChildMotion child in tree.children) CollectClips(child.motion, found);
        }

        // ---------- Finding things ----------

        static string MakeFolder(string avatarName)
        {
            if (!AssetDatabase.IsValidFolder(OutputParent)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(OutputParent));
            string name = string.Join("_", avatarName.Split(Path.GetInvalidFileNameChars()));
            string path = AssetDatabase.GenerateUniqueAssetPath(OutputParent + "/" + name);
            AssetDatabase.CreateFolder(OutputParent, Path.GetFileName(path));
            return path;
        }
    }
}
