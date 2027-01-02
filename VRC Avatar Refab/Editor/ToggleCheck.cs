using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    // Compares every toggle of the finished avatar with the same toggle on the avatar from before the merge,
    // so nobody has to try them all by hand. It only reads.
    // Parts are recognised by the position of their triangles, which merging doesn't change.
    class ToggleCheck
    {
        // Triangles that are always shown and hidden together: a mesh, or one UV tile of it.
        class Group
        {
            public string Path;
            public int Tile = -1; // -1 when the material doesn't hide tiles
            public bool TileHidden; // in the material
            public List<Vector3> Centers = new List<Vector3>();
            public List<Group> Twins; // the finished groups with the same triangles
        }

        class Body
        {
            public Transform Root;
            public List<Group> Groups = new List<Group>();
        }

        class Step
        {
            public string Toggle;
            public AnimationClip Clip;
            public int Layer;
            public string LayerName, State; // the state can hold a blend tree with several clips
        }

        // A clip that also decides about a part which its toggle has nothing to do with, so that part's own toggle has no effect.
        class Overrule
        {
            public string Layer, Part;
            public AnimationClip Clip;
            public EditorCurveBinding Tile;
        }

        const float Cell = 0.002f, Near = 0.0005f; // metres
        const int Samples = 40;

        readonly Dictionary<AnimationClip, Dictionary<string, AnimationCurve>> curves = new Dictionary<AnimationClip, Dictionary<string, AnimationCurve>>();

        public static string Run(GameObject original, AnimatorController before, GameObject finished, AnimatorController after, out int different, out int faded, out int overruled)
        {
            return new ToggleCheck().Compare(original, before, finished, after, out different, out faded, out overruled);
        }

        // Up to version 73, step 3 wrote "visible" or "hidden" for these parts into every layer. It belongs in the first layer only.
        // The menu is made from another animator, which has to stay the same as the finished one.
        public static void Repair(GameObject original, AnimatorController before, GameObject finished, AnimatorController after)
        {
            var job = new ToggleCheck();
            Body old = Read(original), now = Read(finished);
            Match(old, now);
            var animators = new[] { after, MenuPage.SavedSource(finished) }.Where(a => a != null && a != before).Distinct().ToList();
            var values = new Dictionary<EditorCurveBinding, float>();
            var found = animators.SelectMany(a => job.Overrules(old, now, before, a)).ToList();
            foreach (Overrule item in found)
            {
                AnimationCurve curve = AnimationUtility.GetEditorCurve(item.Clip, item.Tile);
                if (curve == null) continue; // the same clip in another state
                values[item.Tile] = At(curve, 0);
                AnimationUtility.SetEditorCurve(item.Clip, item.Tile, null);
                EditorUtility.SetDirty(item.Clip);
            }
            if (values.Count == 0) return;
            string path = AssetDatabase.GetAssetPath(found[0].Clip);
            foreach (AnimatorController animator in animators) RestingTiles.Put(animator, values, path.Substring(0, path.LastIndexOf('/')));
            AssetDatabase.SaveAssets();
        }

        List<Overrule> Overrules(Body old, Body now, AnimatorController before, AnimatorController after)
        {
            var found = new List<Overrule>();
            // The toggles of the original, including the states without an animation.
            var known = new HashSet<string>();
            foreach (var layer in before.layers.Where(l => l.stateMachine != null)) Names(layer.stateMachine, layer.name, known);
            List<Step> oldSteps = Steps(before);
            var protect = new HashSet<AnimationClip>(before.animationClips);
            var owners = new Dictionary<string, List<Group>>();
            foreach (Group group in old.Groups)
                foreach (Group twin in group.Twins.Where(t => t.Tile >= 0))
                {
                    List<Group> list;
                    string key = twin.Path + "|" + TileProperty(twin.Tile);
                    if (!owners.TryGetValue(key, out list)) owners.Add(key, list = new List<Group>());
                    list.Add(group);
                }
            foreach (Step step in Steps(after).Where(s => s.Layer > 0 && !protect.Contains(s.Clip) && known.Contains(s.State)))
            {
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(step.Clip))
                {
                    Match tile = Regex.Match(binding.propertyName, "^material\\.(_UDIMDiscardRow[0-3]_[0-3])");
                    List<Group> parts;
                    if (!tile.Success || !owners.TryGetValue(binding.path + "|" + tile.Groups[1].Value, out parts)) continue;
                    if (oldSteps.Any(s => s.State == step.State && parts.Any(p => Touches(s.Clip, p)))) continue;
                    if (!oldSteps.Any(s => s.LayerName != step.LayerName && parts.Any(p => Touches(s.Clip, p)))) continue;
                    found.Add(new Overrule { Layer = step.LayerName, Part = parts.OrderByDescending(p => p.Centers.Count).First().Path, // a small part can lie inside a bigger one
                        Clip = step.Clip, Tile = binding });
                }
            }
            return found;
        }

        static void Names(AnimatorStateMachine machine, string name, HashSet<string> names)
        {
            foreach (var child in machine.states) names.Add(name + " > " + child.state.name);
            foreach (var child in machine.stateMachines) Names(child.stateMachine, name + " > " + child.stateMachine.name, names);
        }

        string Compare(GameObject original, AnimatorController before, GameObject finished, AnimatorController after, out int different, out int faded, out int overruled)
        {
            Body old = Read(original), now = Read(finished);
            Match(old, now);
            var absent = old.Groups.GroupBy(g => g.Path).Where(p => p.All(g => g.Twins.Count == 0)).Select(p => p.Key).OrderBy(p => p).ToList();
            var byPath = old.Groups.Where(g => g.Twins.Count > 0).ToLookup(g => g.Path);

            var oldSteps = Steps(before);
            var newSteps = Steps(after).ToLookup(s => s.Toggle);
            var wrong = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            int compared = 0;
            // Color toggles that the menu doesn't work can be fixed on their starting color.
            HashSet<string> menu = MenuPage.InMenu(finished);
            var live = menu == null ? null : new HashSet<string>(MenuUse.Live(after, menu).Select(i => after.layers[i].name));
            var idle = new SortedSet<string>();
            foreach (Step step in oldSteps)
            {
                var problems = new List<string>();
                List<Group> touched = byPath.SelectMany(g => g).Where(g => Touches(step.Clip, g)).ToList();
                List<EditorCurveBinding> swaps = AnimationUtility.GetObjectReferenceCurveBindings(step.Clip)
                    .Where(b => b.propertyName.StartsWith("m_Materials", StringComparison.Ordinal) && byPath.Contains(b.path)).ToList();
                if (live != null && swaps.Count > 0 && !live.Contains(step.LayerName))
                {
                    swaps.Clear();
                    idle.Add(step.LayerName);
                }
                if (touched.Count + swaps.Count == 0) continue;
                compared++;

                // Unity puts a number behind the name when a saved copy's name was taken.
                string name = Name(step.Clip);
                List<Step> same = newSteps[step.Toggle].Where(s => Regex.IsMatch(Name(s.Clip), "^" + name + "(_\\d+)?$")).ToList();
                if (same.Count == 0)
                {
                    wrong.Add(step.Toggle + ": this toggle is gone, but its parts are still on the avatar (" + Short(touched.Select(g => g.Path).Concat(swaps.Select(b => b.path))) + ").");
                    continue;
                }
                // Copies of a clip in one state do the same, so one good match is enough.
                foreach (Step twin in same)
                {
                    problems = Problems(step.Clip, twin.Clip, touched, swaps, original.transform, finished.transform);
                    if (problems.Count == 0) break;
                }
                foreach (string problem in problems) wrong.Add(step.Toggle + ": " + problem);
            }
            var unused = new List<string>();
            List<string> dead = DeadSliders(after, finished, unused);
            different = wrong.Count;
            faded = dead.Count;
            var overrules = Overrules(old, now, before, after).GroupBy(o => o.Part).OrderBy(p => p.Key)
                .Select(p => Short(new[] { p.Key }) + ": overruled by " + string.Join(", ", p.Select(o => o.Layer).Distinct())).ToList();
            overruled = overrules.Count;

            var log = new StringBuilder("COMPARE TOGGLES: " + finished.name + "\nWith: " + original.name + "\n");
            log.AppendLine("Toggle animations compared: " + compared);
            log.AppendLine(wrong.Count + dead.Count + overruled == 0 ? "Everything matches." : "Toggles that look different: " + wrong.Count + ". Toggles with settings that no longer fade: " + dead.Count + ". Parts whose own toggle is overruled: " + overruled);
            if (wrong.Count > 0) log.AppendLine().AppendLine("Toggles that look different:").AppendLine("  " + string.Join("\n  ", wrong.Take(60)) + (wrong.Count > 60 ? "\n  and " + (wrong.Count - 60) + " more" : ""));
            if (overruled > 0) log.AppendLine().AppendLine("Parts whose own toggle can't work, because another toggle always decides about them. Press Repair the overruled toggles to fix this:").AppendLine("  " + string.Join("\n  ", overrules));
            if (dead.Count > 0) log.AppendLine().AppendLine("Toggles or sliders that fade a material setting which is gone. Run step 8 first, because fading only works while the materials are locked. "
                + "Materials that you combined in step 4 can't fade on their own any more:").AppendLine("  " + string.Join("\n  ", dead.Take(40)));
            if (unused.Count > 0) log.AppendLine().AppendLine("Nothing to do: these fade a material setting that is gone too, but they are not in the avatar's Somnium menu, so nobody can use them:").AppendLine("  " + string.Join("\n  ", unused.Take(40)));
            if (idle.Count > 0) log.AppendLine().AppendLine("Colors not compared, because these toggles are not in the avatar's Somnium menu: " + string.Join(", ", idle));
            if (absent.Count > 0) log.AppendLine().AppendLine("Not found on the finished avatar, so not compared. That is fine for parts you deleted or rebuilt:").AppendLine("  " + string.Join("\n  ", absent));
            log.AppendLine().AppendLine("This compares what is visible and which materials are used. It doesn't notice skin poking through, or a slightly different shine.");
            return log.ToString();
        }

        static string Name(AnimationClip clip)
        {
            return Regex.Replace(clip.name, "[^0-9A-Za-z]", "_");
        }

        static string Short(IEnumerable<string> paths)
        {
            var names = paths.Select(p => p.Substring(p.LastIndexOf('/') + 1)).Distinct().ToList();
            return string.Join(", ", names.Take(4)) + (names.Count > 4 ? " and " + (names.Count - 4) + " more" : "");
        }

        // ---------- The meshes ----------

        static Body Read(GameObject avatar)
        {
            var body = new Body { Root = avatar.transform };
            var baked = new Mesh();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var skinned = renderer as SkinnedMeshRenderer;
                var filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = skinned != null ? skinned.sharedMesh : renderer is MeshRenderer && filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                if (skinned != null) skinned.BakeMesh(baked, true);
                Vector3[] vertices = skinned != null ? baked.vertices : mesh.vertices;
                Matrix4x4 matrix = avatar.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                // Measured in the scene's metres, so a scaled avatar gives the same distances.
                Vector3 scale = avatar.transform.lossyScale;
                string path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
                Material[] materials = renderer.sharedMaterials;
                var groups = new Dictionary<int, Group>();
                for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
                {
                    Material material = materials[sub];
                    var uv = new List<Vector2>();
                    if (Shaders.HidesTiles(material))
                        mesh.GetUVs(Mathf.RoundToInt(material.GetFloat("_UDIMDiscardUV")), uv);
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    int[] triangles = mesh.GetTriangles(sub, true);
                    for (int i = 0; i < triangles.Length; i += 3)
                    {
                        int tile = -1;
                        if (uv.Count == vertices.Length)
                        {
                            int x = Mathf.FloorToInt(uv[triangles[i]].x), y = Mathf.FloorToInt(uv[triangles[i]].y);
                            if (x >= 0 && x < 4 && y >= 0 && y < 4) tile = y * 4 + x;
                        }
                        Group group;
                        if (!groups.TryGetValue(tile, out group))
                        {
                            string property = TileProperty(tile);
                            groups.Add(tile, group = new Group { Path = path, Tile = tile, TileHidden = tile >= 0 && material.HasProperty(property) && material.GetFloat(property) > 0.5f });
                        }
                        Vector3 center = (vertices[triangles[i]] + vertices[triangles[i + 1]] + vertices[triangles[i + 2]]) / 3f;
                        group.Centers.Add(Vector3.Scale(matrix.MultiplyPoint3x4(center), scale));
                    }
                }
                body.Groups.AddRange(groups.Values);
            }
            UnityEngine.Object.DestroyImmediate(baked);
            return body;
        }

        static string TileProperty(int tile)
        {
            return "_UDIMDiscardRow" + tile / 4 + "_" + tile % 4;
        }

        static Vector3Int CellOf(Vector3 point)
        {
            return Vector3Int.FloorToInt(point / Cell);
        }

        // Finds each old group's triangles on the finished avatar. Identical copies of a part can give more than one answer.
        static void Match(Body old, Body now)
        {
            var grid = new Dictionary<Vector3Int, List<KeyValuePair<Vector3, Group>>>();
            foreach (Group group in now.Groups)
                foreach (Vector3 center in group.Centers)
                {
                    List<KeyValuePair<Vector3, Group>> cell;
                    if (!grid.TryGetValue(CellOf(center), out cell)) grid.Add(CellOf(center), cell = new List<KeyValuePair<Vector3, Group>>());
                    cell.Add(new KeyValuePair<Vector3, Group>(center, group));
                }
            foreach (Group group in old.Groups)
            {
                var votes = new Dictionary<Group, int>();
                int step = Mathf.Max(1, group.Centers.Count / Samples), asked = 0;
                for (int i = 0; i < group.Centers.Count; i += step)
                {
                    asked++;
                    var found = new HashSet<Group>();
                    Vector3 center = group.Centers[i];
                    Vector3Int low = CellOf(center - Vector3.one * Near), high = CellOf(center + Vector3.one * Near);
                    for (int x = low.x; x <= high.x; x++)
                        for (int y = low.y; y <= high.y; y++)
                            for (int z = low.z; z <= high.z; z++)
                            {
                                List<KeyValuePair<Vector3, Group>> cell;
                                if (!grid.TryGetValue(new Vector3Int(x, y, z), out cell)) continue;
                                foreach (var entry in cell) if ((entry.Key - center).sqrMagnitude < Near * Near) found.Add(entry.Value);
                            }
                    foreach (Group hit in found) votes[hit] = votes.TryGetValue(hit, out int count) ? count + 1 : 1;
                }
                group.Twins = votes.Where(v => v.Value >= asked * 0.9f).Select(v => v.Key).ToList();
            }
        }

        // ---------- The toggles ----------

        static List<Step> Steps(AnimatorController controller)
        {
            var steps = new List<Step>();
            var layers = controller.layers;
            for (int i = 0; i < layers.Length; i++)
            {
                int first = steps.Count;
                if (layers[i].stateMachine != null) Collect(layers[i].stateMachine, layers[i].name, steps);
                foreach (Step step in steps.Skip(first))
                {
                    step.Layer = i;
                    step.LayerName = layers[i].name;
                }
            }
            return steps;
        }

        static void Collect(AnimatorStateMachine machine, string name, List<Step> steps)
        {
            foreach (var child in machine.states)
            {
                int first = steps.Count;
                Collect(child.state.motion, name + " > " + child.state.name, steps);
                foreach (Step step in steps.Skip(first)) step.State = name + " > " + child.state.name;
            }
            foreach (var child in machine.stateMachines) Collect(child.stateMachine, name + " > " + child.stateMachine.name, steps);
        }

        static void Collect(Motion motion, string name, List<Step> steps)
        {
            var clip = motion as AnimationClip;
            if (clip != null) steps.Add(new Step { Toggle = name, Clip = clip });
            var tree = motion as BlendTree;
            if (tree == null) return;
            foreach (var child in tree.children)
                Collect(child.motion, child.motion is BlendTree && child.motion.name.Length > 0 && child.motion.name != "BlendTree" ? name + " > " + child.motion.name : name, steps);
        }

        Dictionary<string, AnimationCurve> Curves(AnimationClip clip)
        {
            Dictionary<string, AnimationCurve> found;
            if (curves.TryGetValue(clip, out found)) return found;
            curves.Add(clip, found = new Dictionary<string, AnimationCurve>());
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                string property = binding.propertyName;
                // A renamed tile keeps its number: material._UDIMDiscardRow0_1_Body
                Match tile = Regex.Match(property, "^material\\.(_UDIMDiscardRow[0-3]_[0-3])");
                if (tile.Success) property = tile.Groups[1].Value;
                else if (property != "m_IsActive" && (property != "m_Enabled" || !typeof(Renderer).IsAssignableFrom(binding.type))) continue;
                found[binding.path + "|" + property] = AnimationUtility.GetEditorCurve(clip, binding);
            }
            return found;
        }

        static bool IsOn(Transform part, Transform root)
        {
            for (; part != null && part != root; part = part.parent) if (!part.gameObject.activeSelf) return false;
            return true;
        }

        bool Touches(AnimationClip clip, Group group)
        {
            return Keys(group).Any(Curves(clip).ContainsKey);
        }

        // Everything that decides whether a group is visible.
        static IEnumerable<string> Keys(Group group)
        {
            for (string path = group.Path; ; path = path.Substring(0, path.LastIndexOf('/')))
            {
                yield return path + "|m_IsActive";
                if (path.IndexOf('/') < 0) break;
            }
            yield return group.Path + "|m_Enabled";
            if (group.Tile >= 0) yield return group.Path + "|" + TileProperty(group.Tile);
        }

        bool Visible(Transform root, Group group, AnimationClip clip, float time)
        {
            var found = Curves(clip);
            AnimationCurve curve;
            for (string path = group.Path; ; path = path.Substring(0, path.LastIndexOf('/')))
            {
                Transform part = root.Find(path);
                if (found.TryGetValue(path + "|m_IsActive", out curve) ? At(curve, time) < 0.5f : part != null && !part.gameObject.activeSelf) return false;
                if (path.IndexOf('/') < 0) break;
            }
            Transform owner = root.Find(group.Path);
            Renderer renderer = owner != null ? owner.GetComponent<Renderer>() : null;
            if (found.TryGetValue(group.Path + "|m_Enabled", out curve) ? At(curve, time) < 0.5f : renderer != null && !renderer.enabled) return false;
            if (group.Tile < 0) return true;
            return !(found.TryGetValue(group.Path + "|" + TileProperty(group.Tile), out curve) ? At(curve, time) > 0.5f : group.TileHidden);
        }

        // Switches have steps, whatever the curve between the keys looks like.
        static float At(AnimationCurve curve, float time)
        {
            var keys = curve.keys;
            if (keys.Length == 0) return 0;
            float value = keys[0].value;
            foreach (var key in keys) if (key.time <= time + 0.0001f) value = key.value;
            return value;
        }

        List<string> Problems(AnimationClip before, AnimationClip after, List<Group> touched, List<EditorCurveBinding> swaps, Transform oldRoot, Transform newRoot)
        {
            var problems = new List<string>();
            var shown = new HashSet<string>();
            var hidden = new HashSet<string>();
            var lost = new HashSet<string>();
            foreach (Group group in touched)
            {
                var found = Curves(before);
                // A clip can set a detail of a part that another toggle switches. Then that toggle decides, so there is nothing to compare here.
                bool switches = found.ContainsKey(group.Path + "|m_IsActive");
                Transform part = oldRoot.Find(group.Path);
                if (!switches && (part == null || !IsOn(part, oldRoot))) continue;
                // Merged parts are hidden by their tile. Without a curve for it, this clip leaves the part as another toggle set it.
                List<Group> twins = group.Twins.Where(t => t.Path == group.Path || t.Tile >= 0 && Curves(after).ContainsKey(t.Path + "|" + TileProperty(t.Tile))).ToList();
                if (twins.Count == 0)
                {
                    if (switches) lost.Add(group.Path);
                    continue;
                }
                foreach (float time in Keys(group).Where(found.ContainsKey).SelectMany(k => found[k].keys).Select(k => k.time).Distinct())
                {
                    bool old = Visible(oldRoot, group, before, time);
                    if (twins.Any(t => Visible(newRoot, t, after, time) == old)) continue;
                    (old ? hidden : shown).Add(group.Path);
                }
            }
            if (hidden.Count > 0) problems.Add("doesn't show " + Short(hidden));
            if (shown.Count > 0) problems.Add("still shows " + Short(shown));
            if (lost.Count > 0) problems.Add("no longer switches " + Short(lost));

            if (swaps.Count == 0) return problems;
            var used = new HashSet<string>(MaterialsIn(after, AnimationUtility.GetObjectReferenceCurveBindings(after)));
            // Step 4 made one material for each color, which remembers what went into it.
            used.UnionWith(AnimationUtility.GetObjectReferenceCurveBindings(after).SelectMany(b => AnimationUtility.GetObjectReferenceCurve(after, b)).Select(k => k.value).OfType<Material>()
                .SelectMany(m => m.GetTag(MaterialPage.SourcesTag, false, "").Split('|')).Select(n => Regex.Replace(n, "[^0-9A-Za-z]", "_")));
            var missing = MaterialsIn(before, swaps).Where(m => !used.Any(u => u.StartsWith(m, StringComparison.Ordinal))).Distinct().ToList();
            if (missing.Count > 0) problems.Add("doesn't switch to the material " + Short(missing));
            return problems;
        }

        static IEnumerable<string> MaterialsIn(AnimationClip clip, IEnumerable<EditorCurveBinding> bindings)
        {
            return bindings.SelectMany(b => AnimationUtility.GetObjectReferenceCurve(clip, b)).Select(k => k.value).OfType<Material>().Select(m => Regex.Replace(m.name, "[^0-9A-Za-z]", "_"));
        }

        // ---------- Sliders ----------

        // A hand sign often works together with a toggle. It is of no use when that toggle is not in the menu.
        static bool IsGesture(string parameter)
        {
            return parameter == "GestureLeft" || parameter == "GestureRight";
        }

        // Material settings that a clip moves on a mesh where no material has them, for each toggle.
        // "unused" gets the ones that the avatar's menu doesn't work.
        static List<string> DeadSliders(AnimatorController after, GameObject finished, List<string> unused)
        {
            HashSet<string> menu = MenuPage.InMenu(finished);
            var separator = new[] { " > " };
            var listens = after.layers.Where(l => l.stateMachine != null).ToLookup(l => l.name.Split(separator, StringSplitOptions.None)[0], l => MenuPage.ParametersOf(l.stateMachine));
            var steps = Steps(after);
            var swapped = steps.Select(s => s.Clip).Distinct().SelectMany(c => AnimationUtility.GetObjectReferenceCurveBindings(c).SelectMany(b => AnimationUtility.GetObjectReferenceCurve(c, b)
                .Select(k => k.value).OfType<Material>().Select(m => new KeyValuePair<string, Material>(b.path, m)))).ToLookup(p => p.Key, p => p.Value);
            var dead = new List<string>();
            // One line for each layer, because a toggle can have many steps.
            foreach (var toggle in steps.GroupBy(s => s.Toggle.Split(separator, StringSplitOptions.None)[0]))
            {
                var settings = new SortedSet<string>();
                foreach (Fades.Use use in Fades.Uses(toggle.Select(s => s.Clip).Distinct()))
                {
                    Transform part = finished.transform.Find(use.Path);
                    Renderer renderer = part != null ? part.GetComponent<Renderer>() : null;
                    if (renderer == null || renderer.sharedMaterials.Concat(swapped[use.Path]).Any(m => m != null && m.HasProperty(use.Property))) continue;
                    settings.Add(use.Property + " on " + part.name);
                }
                bool works = menu == null || !listens.Contains(toggle.Key) || listens[toggle.Key].Any(p => p.Any(n => menu.Contains(n) && !IsGesture(n)) || p.Count > 0 && p.All(n => menu.Contains(n) && IsGesture(n)));
                if (settings.Count > 0) (works ? dead : unused).Add(toggle.Key + " (" + settings.Count + "): " + string.Join(", ", settings.Take(4)) + (settings.Count > 4 ? " and more" : ""));
            }
            return dead;
        }
    }
}
