// Step 5 of VRC Avatar Refab: rebuild PhysBones. Needs MagicaCloth 2 or Dynamic Bone.
//
// Rebuilds an avatar's VRChat PhysBones from the file that PhysBone Exporter saved in your VRChat project.
// This file finds the bones and sorts them into groups. MagicaPhysics.cs and DynamicBonePhysics.cs turn the settings into components.
// PhysBones with the same settings share one component, because Somnium limits how many an avatar can have.
// Bones, angle limits, sizes and colliders carry over. Both systems work out springiness differently, so that part is a close match.
//
// Everything it adds is named MC_... (MagicaCloth 2) or DB_... (Dynamic Bone). Running it again replaces both, including any
// tuning you did, so two systems never move the same bones.
// It can also remove missing scripts, which is what PhysBones become without VRChat's SDK. Unity can't tell what a missing
// script used to be, so every missing script on the avatar goes, not only PhysBones.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class PhysicsPage : ToolPage
    {
        // The exporter has the same classes. Keep them alike.
#pragma warning disable 0649 // JsonUtility fills these in
        [Serializable]
        internal class Bone
        {
            public string Object, Root;
            public string[] Ignore;
            public int[] Colliders;
            public Vector3 End;
            public int MultiChild, Limit;
            public int ImmobileKind; // 1 every movement, 2 only walking around, 0 unknown (PhysBone Exporter 16 and older)
            public float Pull, Spring, Stiffness, Gravity, GravityFalloff, Immobile, Radius, AngleX, AngleZ;
            public AnimationCurve RadiusCurve, AngleCurve;
            public bool Collision, Animated;
        }

        [Serializable]
        internal class Shape
        {
            public string Root;
            public int Kind; // 0 sphere, 1 capsule, 2 plane
            public bool Inside;
            public float Radius, Height;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        [Serializable]
        class Export
        {
            public string Format = "", Avatar = "";
            public int Version;
            public List<Bone> Bones = new List<Bone>();
            public List<Shape> Shapes = new List<Shape>();
        }
#pragma warning restore 0649

        internal class Group
        {
            public string Name;
            public Transform Start, Parent; // the first PhysBone's bone, and where the physics goes
            public Bone Settings;
            public float Radius;
            public AnimationCurve Thickness; // replaces the PhysBone's radius curve, so nothing is pushed further than it may bend
            public List<Transform> Starts = new List<Transform>();
            public HashSet<Transform> Ignore = new HashSet<Transform>();
            public int Count;
        }

        // Raise this when a change makes physics from before it worth adding again. An empty object on the avatar remembers it,
        // which moves along when the avatar is copied and is left out of the upload.
        const int Rules = 1;
        const string RulesName = "Physics_Rules_";

        [SerializeField] int system;
        [SerializeField] string file = "";
        [SerializeField] bool handsTouch;
        [SerializeField] bool removeMissing = true;
        [SerializeField] string result = "";
        Vector2 scroll;

        protected override void OnTargetChanged()
        {
            OnOpened();
        }

        // "Export everything" puts the file in the toggles package, so it can be in the project already.
        protected override void OnOpened()
        {
            bool none;
            if (avatar != null && (file.Length == 0 || !File.Exists(file))) file = QuickPlan.FindPhysics(avatar, null, out none);
        }

        protected override void Draw()
        {
            var systems = Systems();
            if (systems.Count == 0)
            {
                ToolPage.Box("This step needs MagicaCloth 2 or Dynamic Bone. Import one of them from the Asset Store, and this page switches on by itself. All the other steps work without them.", MessageType.Info);
                return;
            }
            ToolPage.Box("Rebuilds the avatar's old PhysBones. First run PhysBone Exporter in your VRChat project to get the file. This replaces physics that this step added before.", MessageType.Info);
            if (avatar != null && !Application.isPlaying) State().Draw();
            system = EditorGUILayout.Popup(new GUIContent("Physics system", "Lists the ones in your project."), Mathf.Clamp(system, 0, systems.Count - 1), systems.Select(s => new GUIContent(s.Name)).ToArray());
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("PhysBone file", file.Length == 0 ? "None" : Path.GetFileName(file));
                if (GUILayout.Button("Choose...", GUILayout.Width(80))) EditorApplication.delayCall += Choose;
            }
            handsTouch = Option("Hands can touch", "Adds a collider to each hand, for PhysBones that allowed touching in VRChat.", handsTouch);
            removeMissing = Option("Remove missing scripts", "Removes the broken VRC PhysBone scripts, and any other missing scripts on the avatar.", removeMissing);

            string problem = Problem() ?? (file.Length == 0 || !File.Exists(file) ? "Choose the file that PhysBone Exporter saved." : null);
            bool wrong = false;
            string other = problem == null ? OtherAvatar(out wrong) : null;
            if (wrong) problem = other;
            else if (other != null) ToolPage.Box(other, MessageType.Warning);
            if (problem != null) ToolPage.Box(problem, MessageType.Warning);
            else if (!avatar.activeInHierarchy) ToolPage.Box("This avatar is switched off in the scene. Check that you picked the right copy. Its physics only move when it's switched on.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(problem != null))
                if (GUILayout.Button("Add " + systems[system].Name + " physics", GUILayout.Height(28)))
                {
                    var chosen = systems[system];
                    EditorApplication.delayCall += () => Run(chosen);
                }
            bool any = avatar != null && avatar.GetComponentsInChildren<Transform>(true).Any(t => IsOurs(t.name));
            using (new EditorGUI.DisabledScope(Problem() != null || !any))
                if (GUILayout.Button(new GUIContent("Remove the physics", "Takes away everything this step added. Physics that you added yourself stay."))) EditorApplication.delayCall += Remove;
            if (Problem() == null && !any) GrayedOut("\"Remove the physics\" has nothing to remove, because this step hasn't added any.");
            using (new EditorGUI.DisabledScope(Problem() != null))
                if (GUILayout.Button("Only remove missing scripts (keeps your physics)")) EditorApplication.delayCall += Clean;

            if (result.Length == 0) return;
            Verdict.Show(result);
            if (CopyButton("Copy result")) EditorGUIUtility.systemCopyBuffer = result;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.TextArea(result, ReportStyle, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        // Whether the avatar has physics already. The scripts are found by name, because either system can be missing from the project.
        Verdict State()
        {
            var scripts = avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(s => s != null).ToList();
            var cloths = scripts.Where(s => s.GetType().FullName == "MagicaCloth2.MagicaCloth").ToList();
            var bones = scripts.Where(s => s.GetType().Name == "DynamicBone").ToList();
            if (cloths.Count + bones.Count == 0) return Verdict.Yellow("No physics yet. Add it below, or skip this step if nothing on the avatar has to swing.");
            if (cloths.Count > 0 && bones.Count > 0)
                return Verdict.Yellow("The avatar has both MagicaCloth 2 and Dynamic Bone. If they move the same bones, they will fight. Keep one, unless you did this on purpose.");

            var found = cloths.Count > 0 ? cloths : bones;
            string count = (cloths.Count > 0 ? "MagicaCloth 2" : "Dynamic Bone") + ", " + found.Count + (found.Count == 1 ? " component" : " components");
            if (!found.Any(s => IsOurs(s.name))) return Verdict.Green("OK to skip: the avatar already has physics that this step didn't add (" + count + "). Adding physics here doesn't remove that, so delete it first if you want to replace it.");
            var mark = avatar.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name.Contains(RulesName));
            int rules;
            if (mark != null && int.TryParse(mark.name.Substring(mark.name.IndexOf(RulesName, StringComparison.Ordinal) + RulesName.Length), out rules) && rules < Rules)
                return Verdict.Yellow("The physics were added by an older version of this step (" + count + "). Add them again to get the improvements. That replaces any tuning you did.");
            return Verdict.Green("Done: the physics have been added (" + count + "). You only need to add them again to switch systems or start over, and Remove the physics takes them away.");
        }

        // A tick box with its explanation next to it.
        static bool Option(string label, string note, bool value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                value = EditorGUILayout.Toggle(label, value, GUILayout.Width(EditorGUIUtility.labelWidth + 20));
                GUILayout.Label(note, EditorStyles.wordWrappedMiniLabel);
            }
            return value;
        }

        // For Quick setup, which has removed the missing scripts already.
        internal static string[] SystemNames { get { return Systems().Select(s => s.Name).ToArray(); } }

        internal Outcome Auto(string from, int with, bool hands)
        {
            file = from;
            system = with;
            handsTouch = hands;
            removeMissing = false;
            string problem = Problem() ?? (File.Exists(file) ? null : "The PhysBone file is gone: " + file);
            if (problem != null) return Outcome.Stop(problem);
            bool wrong;
            string other = OtherAvatar(out wrong);
            if (wrong) return Outcome.Stop(other.Replace("Press Choose... and pick the file of this avatar.", "Start over and choose the file of this avatar."));
            var chosen = Systems()[system];
            Run(chosen);
            if (!result.StartsWith("ADD PHYSICS", StringComparison.Ordinal)) return Outcome.Stop("The physics could not be added. " + result.Split('\n')[0], result);
            string look = Outcome.ToCheck(result);
            return look.Length > 0 ? Outcome.Check("Added " + chosen.Name + " physics. Watch these in Play mode:\n" + look, result) : Outcome.Done("Added " + chosen.Name + " physics.", result);
        }

        static List<PhysicsSystem> Systems()
        {
            var found = new List<PhysicsSystem>();
#if SOMNIUM_TOOLKIT_MAGICACLOTH
            found.Add(new MagicaPhysics());
#endif
            if (DynamicBonePhysics.Available) found.Add(new DynamicBonePhysics());
            return found;
        }

        [NonSerialized] string compared = "", difference;
        [NonSerialized] bool unusable;

        // Unity remembers the chosen file, also when another avatar or project is opened. Says when it belongs to a different avatar.
        string OtherAvatar(out bool wrong)
        {
            string key = avatar.GetInstanceID() + "|" + avatar.name + "|" + file + "|" + File.GetLastWriteTimeUtc(file).Ticks;
            if (key != compared)
            {
                compared = key;
                difference = null;
                unusable = false;
                try
                {
                    var data = JsonUtility.FromJson<Export>(File.ReadAllText(file));
                    if (data != null && data.Format == "PhysBoneExport" && data.Bones.Count > 0)
                    {
                        var byName = avatar.GetComponentsInChildren<Transform>(true).GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.ToList());
                        int known = data.Bones.Count(b => Find(avatar.transform, b.Root, byName) != null);
                        bool sameName = data.Avatar.Length == 0 || avatar.name.IndexOf(data.Avatar, StringComparison.OrdinalIgnoreCase) >= 0;
                        unusable = !sameName && known * 2 < data.Bones.Count;
                        string from = "This PhysBone file was saved from \"" + data.Avatar + "\"";
                        if (unusable) difference = from + ", which is another avatar: only " + known + " of its " + data.Bones.Count + " PhysBones fit this one. Press Choose... and pick the file of this avatar.";
                        else if (!sameName) difference = from + ". If that is another avatar, press Choose... and pick the right file first. If you only renamed the avatar, you can go on.";
                    }
                }
                catch (Exception) { } // Run reports a file that can't be read
            }
            wrong = unusable;
            return difference;
        }

        void Choose()
        {
            string picked = EditorUtility.OpenFilePanel("PhysBone settings", file.Length == 0 ? "" : Path.GetDirectoryName(file), "json");
            if (!string.IsNullOrEmpty(picked)) file = picked;
            Repaint();
        }

        string Problem()
        {
            if (avatar == null) return "Pick your avatar at the top of the window.";
            if (EditorUtility.IsPersistent(avatar)) return "Use the avatar in the scene, not a prefab from the Project window.";
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Leave Play mode first.";
            if (PrefabUtility.IsPartOfPrefabInstance(avatar)) return "This is a prefab instance. Right-click it in the Hierarchy and choose Prefab > Unpack Completely first.";
            return null;
        }

        void Run(PhysicsSystem with)
        {
            if (Problem() != null) return;
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Add " + with.Name + " physics");
            try
            {
                var data = JsonUtility.FromJson<Export>(File.ReadAllText(file));
                if (data == null || data.Format != "PhysBoneExport") result = "Nothing was changed. That file was not made by PhysBone Exporter.";
                else if (data.Version != 1) result = "Nothing was changed. The file comes from a newer PhysBone Exporter, so get the matching version of this toolkit.";
                else
                {
                    result = Build(data, with);
                    EditorSceneManager.MarkSceneDirty(avatar.scene);
                }
            }
            catch (Exception e)
            {
                Undo.RevertAllDownToGroup(undo);
                Debug.LogException(e);
                result = "Stopped, and the avatar was put back as it was.\n" + e.Message;
            }
            Repaint();
        }

        // Leaves alone what only happens to have a name like ours: meshes, and bones that a mesh uses.
        static int DeleteOurs(Transform root)
        {
            var used = UsedBones(root);
            int deleted = 0;
            foreach (var old in root.GetComponentsInChildren<Transform>(true).Where(t => IsOurs(t.name)).ToList())
            {
                if (old == null || old.GetComponentsInChildren<Renderer>(true).Length > 0 || old.GetComponentsInChildren<Transform>(true).Any(used.Contains)) continue;
                deleted += old.GetComponentsInChildren<MonoBehaviour>(true).Length;
                Undo.DestroyObjectImmediate(old.gameObject);
            }
            return deleted;
        }

        void Remove()
        {
            if (Problem() != null) return;
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Remove the physics");
            try
            {
                int parts = DeleteOurs(avatar.transform);
                int animations = new HiddenPhysics(avatar.transform, MeshBoxes.Controllers(avatar, controller).SelectMany(c => c.animationClips)).Clear();
                result = "REMOVE PHYSICS: " + avatar.name + "\nComponents and colliders removed: " + parts +
                         (animations > 0 ? "\nAnimations that no longer switch them: " + animations : "") +
                         "\n\nThe bones, meshes and toggles were not changed. Ctrl+Z brings the physics back. To add them again later, you need the file from PhysBone Exporter.";
                EditorSceneManager.MarkSceneDirty(avatar.scene);
            }
            catch (Exception e)
            {
                Undo.RevertAllDownToGroup(undo);
                Debug.LogException(e);
                result = "Stopped, and the avatar was put back as it was.\n" + e.Message;
            }
            Repaint();
        }

        void Clean()
        {
            if (Problem() != null) return;
            result = "Missing scripts for " + avatar.name + "\n" + RemoveMissing();
            EditorSceneManager.MarkSceneDirty(avatar.scene);
            Repaint();
        }

        string RemoveMissing()
        {
            // Once they are gone, nothing can tell what they were.
            string tools = BuildToolCheck.Warning(Window.CheckParts());
            var broken = avatar.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject).Where(o => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(o) > 0).ToList();
            int removed = PartsPage.RemoveMissing(broken);
            Window.CheckParts();
            return "Missing scripts removed: " + removed + " from " + broken.Count + " objects" + (tools.Length > 0 ? "\n\nThe removed scripts included these. " + tools : "");
        }

        string Build(Export data, PhysicsSystem with)
        {
            var root = avatar.transform;
            var warnings = new List<string>();
            DeleteOurs(root);
            var hidden = new HiddenPhysics(root, MeshBoxes.Controllers(avatar, controller).SelectMany(c => c.animationClips));
            hidden.Clear();

            var byName = root.GetComponentsInChildren<Transform>(true).GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.ToList());
            var used = UsedBones(root);
            var groups = new Dictionary<string, Group>();
            var notFound = new List<string>();
            int unused = 0, still = 0;
            foreach (var bone in data.Bones)
            {
                var start = Find(root, bone.Root, byName);
                if (start == null) { notFound.Add(bone.Root.Split('/').Last()); continue; }
                var ignore = new HashSet<Transform>((bone.Ignore ?? new string[0]).Select(p => Find(root, p, byName)).Where(t => t != null));
                var chains = new List<Transform>();
                AddChains(start, bone.MultiChild == 0, ignore, chains);
                if (!chains.SelectMany(c => c.GetComponentsInChildren<Transform>(true)).Any(used.Contains)) { unused++; continue; }
                if (bone.End == Vector3.zero) chains.RemoveAll(c => c.childCount == 0);
                if (chains.Count == 0) { still++; continue; } // one bone with nothing after it can't swing, in VRChat either
                if (!with.CanIgnore && chains.Any(c => c.GetComponentsInChildren<Transform>(true).Any(ignore.Contains)))
                    warnings.Add(start.name + ": the PhysBone skipped some bones further down. " + with.Name + " moves them too.");
                if (bone.Limit > 1) warnings.Add(start.name + ": a hinge or polar limit became a round one of " + Mathf.Max(bone.AngleX, bone.Limit == 3 ? bone.AngleZ : 0f).ToString("0") + " degrees.");
                hidden.Unhide(start);
                if (bone.End != Vector3.zero) foreach (var chain in chains) AddEnds(chain, bone.End, with.Prefix, ignore);

                // The physics goes under the object that had the PhysBone, so clothes that start switched off also keep their physics off.
                var holder = Find(root, bone.Object, byName) ?? start;
                var parent = SwitchedBy(holder, root);
                float radius = bone.Radius * Size(start) / Size(root);
                string key = parent.GetInstanceID() + "|" + hidden.Key(start) + Key(bone, radius);
                Group group;
                if (!groups.TryGetValue(key, out group)) groups[key] = group = new Group { Name = start.name, Start = start, Parent = parent, Settings = bone, Radius = radius };
                // Two PhysBones on the same bone would fight over it.
                group.Starts.AddRange(chains.Where(c => !groups.Values.Any(g => g.Starts.Contains(c))).ToList());
                group.Ignore.UnionWith(ignore);
                group.Count++;
            }

            var log = new StringBuilder("ADD PHYSICS (" + with.Name + "): " + avatar.name + "\n");
            string holderName = with.Prefix + "Physics";
            var colliders = new Dictionary<int, Component>();
            var hands = handsTouch ? Hands(root, with, warnings) : new List<Component>();
            var shapes = new Dictionary<Component, CollisionBudget.Shape>();
            foreach (var hand in hands) shapes[hand] = new CollisionBudget.Shape { Hand = true };
            var active = groups.Values.Where(g => g.Starts.Count > 0).ToList();
            var touches = new Dictionary<Group, List<Component>>();
            foreach (var group in active)
            {
                var touching = new List<Component>();
                foreach (int index in group.Settings.Colliders ?? new int[0])
                {
                    if (index < 0 || index >= data.Shapes.Count) continue;
                    Component collider;
                    if (!colliders.TryGetValue(index, out collider)) colliders[index] = collider = AddCollider(root, data.Shapes[index], with, byName, warnings);
                    if (collider == null) continue;
                    touching.Add(collider);
                    var shape = data.Shapes[index];
                    float size = Size(Find(root, shape.Root, byName));
                    shapes[collider] = new CollisionBudget.Shape
                    {
                        Position = collider.transform.position, Up = collider.transform.up, Kind = shape.Kind == 1 && shape.Height <= shape.Radius * 2f ? 0 : shape.Kind,
                        Radius = shape.Radius * size, Height = shape.Height * size, Inside = shape.Inside
                    };
                }
                if (group.Settings.Collision) touching.AddRange(hands);
                touches[group] = touching;
            }
            string saved;
            int buried;
            var kept = KeepColliders(active, touches, shapes, with, root, out saved, out buried);
            // Chains of the same component also share its curves, and those only fit chains with the same number of bones.
            Func<Group, Transform, bool, string> share = (g, s, apart) => string.Join(",", kept[s].Select(c => c.GetInstanceID())) +
                (apart && with.PushesAtRest && g.Settings.Limit != 0 && g.Settings.AngleCurve != null && g.Settings.AngleCurve.length > 1 ? "|" + Depth(s, g.Ignore) : "");
            bool byDepth = with.ComponentLimit > 0 && active.Sum(g => g.Starts.Select(s => share(g, s, true)).Distinct().Count()) <= with.ComponentLimit;
            foreach (var group in active)
            {
                var holder = group.Parent.Cast<Transform>().FirstOrDefault(t => t.name == holderName) ?? NewObject(holderName, group.Parent);
                holder = hidden.SwitchFor(group.Start, holder, NewObject, with.Prefix);
                // Chains that keep the same colliders share a component.
                var parts = group.Starts.GroupBy(s => share(group, s, byDepth)).ToList();
                foreach (var part in parts)
                {
                    var starts = part.ToList();
                    var piece = parts.Count == 1 ? group : new Group { Name = starts[0].name, Start = group.Start, Parent = group.Parent, Settings = group.Settings, Radius = group.Radius, Starts = starts, Ignore = group.Ignore, Count = group.Count };
                    // Before the new object is there: it must not count as a bone.
                    piece.Thickness = with.PushesAtRest ? Thickness(piece, kept[starts[0]].Select(c => shapes[c]).ToList(), Size(root)) : null;
                    with.AddPhysics(NewObject(with.Prefix + piece.Name, holder).gameObject, piece, kept[starts[0]], Size(root));
                }
                int fewest = parts.Min(p => kept[p.First()].Count), most = parts.Max(p => kept[p.First()].Count);
                log.AppendLine(group.Name + ": " + group.Count + (group.Count == 1 ? " PhysBone, " : " PhysBones, ") + group.Starts.Count + (group.Starts.Count == 1 ? " chain, " : " chains, ")
                               + (fewest == most ? "" : fewest + " to ") + most + " colliders" + (parts.Count > 1 ? ", in " + parts.Count + " components" : ""));
            }
            if (saved != null || buried > 0)
            {
                var needed = new HashSet<Component>(kept.Values.SelectMany(k => k));
                foreach (var spare in shapes.Keys.Where(c => !needed.Contains(c)).ToList()) Undo.DestroyObjectImmediate(spare.gameObject);
                if (saved != null) log.AppendLine().AppendLine(saved);
                if (buried > 0) log.AppendLine().AppendLine("Chains that ignore a collider, because it would push them further than they may bend: " + buried);
            }

            NewObject(with.Prefix + RulesName + Rules, root).gameObject.tag = "EditorOnly";

            log.AppendLine();
            with.Report(root, log, warnings);
            hidden.Connect(log, warnings);
            if (unused > 0) log.AppendLine("Skipped, because no mesh uses their bones: " + unused);
            if (still > 0) log.AppendLine("Skipped, because they had one bone and no endpoint: " + still);
            if (notFound.Count > 0) log.AppendLine("Skipped, because their bones are not on this avatar: " + notFound.Count + " (" + string.Join(", ", notFound.Distinct()) + ")");
            if (removeMissing) log.AppendLine(RemoveMissing());
            if (warnings.Count > 0)
            {
                log.AppendLine();
                log.AppendLine("Check these:");
                foreach (string warning in warnings.Distinct()) log.AppendLine("- " + warning);
            }
            log.AppendLine();
            if (!avatar.activeInHierarchy) log.AppendLine("This avatar is switched off, so its physics don't move yet. Switch it on, and any other copy off.");
            log.AppendLine("Try the avatar in Play mode, then save the scene.");
            return log.ToString();
        }

        // The colliders of each chain. Leaves some out if the physics system would go over Somnium's limit on collision checks.
        static Dictionary<Transform, List<Component>> KeepColliders(List<Group> groups, Dictionary<Group, List<Component>> touches, Dictionary<Component, CollisionBudget.Shape> shapes,
            PhysicsSystem with, Transform root, out string saved, out int buried)
        {
            saved = null;
            buried = 0;
            var kept = groups.SelectMany(g => g.Starts.Select(s => new { Start = s, Colliders = touches[g] })).ToDictionary(c => c.Start, c => c.Colliders);
            if (with.CheckLimit == 0) return kept;
            int before = groups.Sum(g => g.Starts.Sum(s => with.CountChain(s, g.Ignore)) * touches[g].Count);
            if (with.PushesAtRest)
            {
                foreach (bool split in new[] { true, false })
                {
                    buried = 0;
                    foreach (var group in groups)
                        foreach (var starts in split ? group.Starts.Select(s => new List<Transform> { s }) : new[] { group.Starts }.AsEnumerable())
                        {
                            var unit = NewUnit(starts, group, root);
                            var free = touches[group].Where(c => !CollisionBudget.Buried(unit, shapes[c])).ToList();
                            if (free.Count < touches[group].Count) buried += starts.Count;
                            foreach (var start in starts) kept[start] = free;
                        }
                    if (Components(groups, kept) <= with.ComponentLimit) break;
                }
            }
            if (groups.Sum(g => g.Starts.Sum(s => with.CountChain(s, g.Ignore) * kept[s].Count)) <= with.CheckLimit) return kept;

            var wanted = new Dictionary<Transform, List<Component>>(kept);
            var all = shapes.Keys.ToList();
            var list = all.Select(c => shapes[c]).ToList();
            int after = 0;
            // First every chain on its own. If that takes too many components, the chains of a group keep the same colliders.
            foreach (bool split in new[] { true, false })
            {
                var units = new List<KeyValuePair<List<Transform>, CollisionBudget.Unit>>();
                foreach (var group in groups)
                    foreach (var starts in split ? group.Starts.Select(s => new List<Transform> { s }) : new[] { group.Starts }.AsEnumerable())
                    {
                        var unit = NewUnit(starts, group, root);
                        unit.Wanted = touches[group].Where(c => starts.All(s => wanted[s].Contains(c))).Select(c => all.IndexOf(c)).ToList();
                        unit.Cost = starts.Sum(s => with.CountChain(s, group.Ignore));
                        units.Add(new KeyValuePair<List<Transform>, CollisionBudget.Unit>(starts, unit));
                    }
                after = CollisionBudget.Choose(units.Select(u => u.Value).ToList(), list, with.CheckLimit);
                foreach (var unit in units) foreach (var start in unit.Key) kept[start] = unit.Value.Kept.Select(i => all[i]).ToList();
                if (Components(groups, kept) <= with.ComponentLimit) break;
            }
            saved = "Somnium allows " + with.CheckLimit + " collision checks, which is every moving bone times its colliders. All the colliders from VRChat would need " + before +
                    ", so each part keeps the ones it is most likely to touch: " + after + " checks. In Play mode, look for hair or clothes that go through the body.";
            return kept;
        }

        // Chains of a group that keep the same colliders share a component.
        static int Components(List<Group> groups, Dictionary<Transform, List<Component>> kept)
        {
            return groups.Sum(g => g.Starts.Select(s => string.Join(",", kept[s].Select(c => c.GetInstanceID()))).Distinct().Count());
        }

        internal static int Depth(Transform bone, HashSet<Transform> ignore)
        {
            return 1 + bone.Cast<Transform>().Where(c => !ignore.Contains(c)).Select(c => Depth(c, ignore)).DefaultIfEmpty(0).Max();
        }

        static CollisionBudget.Unit NewUnit(List<Transform> starts, Group group, Transform root)
        {
            var unit = new CollisionBudget.Unit
            {
                Radius = group.Radius * Size(root),
                Angle = Angle(group.Settings)
            };
            foreach (var start in starts) AddLengths(start, group, unit);
            return unit;
        }

        // How thick each bone may be, from the start of a chain (0) to its end (1), as a part of the radius. Null if the PhysBone's own radius fits.
        static AnimationCurve Thickness(Group group, List<CollisionBudget.Shape> shapes, float size)
        {
            float radius = group.Radius * size;
            if (radius <= 0f) return null;
            var curve = group.Settings.RadiusCurve;
            bool curved = curve != null && curve.length > 1, less = false;
            var keys = new SortedDictionary<int, float>();
            foreach (var start in group.Starts)
            {
                var chain = new CollisionBudget.Unit();
                AddLengths(start, group, chain);
                float longest = chain.Lengths.Count == 0 ? 0f : chain.Lengths.Max();
                if (longest <= 0f) continue;
                for (int i = 0; i < chain.Bones.Count; i++)
                {
                    float at = chain.Lengths[i] / longest, own = radius * (curved ? Mathf.Max(0f, curve.Evaluate(at)) : 1f), room = CollisionBudget.Room(chain.Bones[i], chain.Give[i], own, shapes);
                    if (room < own) less = true;
                    int place = Mathf.RoundToInt(at * 1000f);
                    float other;
                    keys[place] = keys.TryGetValue(place, out other) ? Mathf.Min(other, room / radius) : room / radius;
                }
            }
            if (!less) return null;
            if (!keys.ContainsKey(0)) keys[0] = curved ? Mathf.Max(0f, curve.Evaluate(0f)) : 1f; // the first bone of a chain never collides
            return new AnimationCurve(keys.Select(k => new Keyframe(k.Key / 1000f, k.Value)).ToArray());
        }

        static void AddLengths(Transform start, Group group, CollisionBudget.Unit unit)
        {
            float longest = Longest(start, group.Ignore);
            if (longest > 0f) AddLengths(start, 0f, 0f, 0f, longest, group, unit);
        }

        // "Before" is how far the bones above may already bend together, and "give" how far that moves this bone.
        static void AddLengths(Transform bone, float length, float before, float give, float longest, Group group, CollisionBudget.Unit unit)
        {
            foreach (var child in bone.Cast<Transform>().Where(c => !group.Ignore.Contains(c)))
            {
                float own = Vector3.Distance(bone.position, child.position), end = length + own, together;
                float bend = Bend(group.Settings, before, length / longest, end / longest, out together), moved = give + own * 2f * Mathf.Sin(Mathf.Min(bend, 180f) * 0.5f * Mathf.Deg2Rad);
                unit.Bones.Add(child.position);
                unit.Lengths.Add(end);
                unit.Give.Add(moved);
                AddLengths(child, end, together, moved, longest, group, unit);
            }
        }

        internal static float Longest(Transform bone, HashSet<Transform> ignore)
        {
            return bone.Cast<Transform>().Where(c => !ignore.Contains(c)).Select(c => Vector3.Distance(bone.position, c.position) + Longest(c, ignore)).DefaultIfEmpty(0f).Max();
        }

        // How far a bone may turn. 180 is no limit.
        internal static float Angle(Bone bone)
        {
            return bone.Limit == 0 ? 180f : bone.Limit == 3 ? Mathf.Max(bone.AngleX, bone.AngleZ) : bone.AngleX;
        }

        // How far a bone from "start" to "end" (0 to 1 along its chain) may lean from its resting pose. A PhysBone's curve is about the bone that turns,
        // and each bone adds to the ones above it.
        internal static float Bend(Bone bone, float before, float start, float end, out float together)
        {
            float angle = Angle(bone);
            bool curved = bone.Limit != 0 && bone.AngleCurve != null && bone.AngleCurve.length > 1;
            together = before + angle * (curved ? Mathf.Max(0f, bone.AngleCurve.Evaluate(start)) : 1f);
            return Mathf.Min(together, angle * (curved ? Mathf.Max(0f, bone.AngleCurve.Evaluate(end)) : 1f));
        }

        // The same place in the hierarchy, or else the only object with that name.
        static Transform Find(Transform root, string path, Dictionary<string, List<Transform>> byName)
        {
            if (path == null) return null;
            if (path == "") return root;
            var found = root.Find(path);
            if (found != null) return found;
            List<Transform> same;
            return byName.TryGetValue(path.Split('/').Last(), out same) && same.Count == 1 && same[0] != null ? same[0] : null;
        }

        // The closest parent that starts switched off, or else the avatar itself. PhysBones that start switched on share components.
        static Transform SwitchedBy(Transform holder, Transform root)
        {
            for (var t = holder; t != null && t != root; t = t.parent) if (!t.gameObject.activeSelf) return t;
            return root;
        }

        static bool IsOurs(string name)
        {
            return name.StartsWith("MC_") || name.StartsWith("DB_");
        }

        internal static float Size(Transform bone)
        {
            var scale = bone.lossyScale;
            return Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        static string Key(Bone bone, float radius)
        {
            var numbers = new[] { bone.Pull, bone.Spring, bone.Stiffness, bone.Gravity, bone.GravityFalloff, bone.Immobile, bone.ImmobileKind, radius * 100f, bone.Limit, bone.AngleX, bone.AngleZ };
            return "|" + string.Join("|", numbers.Select(n => n.ToString("0.00"))) + "|" + bone.Collision + bone.Animated + "|" + string.Join(",", (bone.Colliders ?? new int[0]).OrderBy(i => i)) +
                   "|" + CurveKey(bone.RadiusCurve) + "|" + CurveKey(bone.AngleCurve);
        }

        static string CurveKey(AnimationCurve curve)
        {
            return curve == null ? "" : string.Join(",", curve.keys.Select(k => k.time.ToString("0.00") + ":" + k.value.ToString("0.00")));
        }

        // PhysBones in "Ignore" mode don't move a bone that splits into several, so each branch is its own chain.
        static void AddChains(Transform bone, bool splitHere, HashSet<Transform> ignore, List<Transform> chains)
        {
            if (ignore.Contains(bone)) return;
            var children = bone.Cast<Transform>().Where(c => !ignore.Contains(c)).ToList();
            if (splitHere && children.Count > 1) foreach (var child in children) AddChains(child, true, ignore, chains);
            else chains.Add(bone);
        }

        // An endpoint is a last, invisible bone. It lets the real last bone swing.
        static void AddEnds(Transform bone, Vector3 end, string prefix, HashSet<Transform> ignore)
        {
            foreach (var leaf in bone.GetComponentsInChildren<Transform>(true).Where(t => t.childCount == 0 && !IsOurs(t.name) && !ignore.Contains(t)).ToList())
                NewObject(prefix + leaf.name + "_End", leaf).localPosition = end;
        }

        static Component AddCollider(Transform root, Shape source, PhysicsSystem with, Dictionary<string, List<Transform>> byName, List<string> warnings)
        {
            var bone = Find(root, source.Root, byName);
            if (bone == null || source.Inside && !with.CanKeepInside)
            {
                warnings.Add("The collider on " + source.Root + " was not made: " + (bone == null ? "its bone is not on this avatar." : with.Name + " has no colliders that keep bones inside."));
                return null;
            }
            var item = NewObject(with.Prefix + "Collider_" + bone.name, bone);
            item.position = bone.TransformPoint(source.Position);
            item.rotation = bone.rotation * (source.Rotation == new Quaternion(0, 0, 0, 0) ? Quaternion.identity : source.Rotation);
            // A sheet at the feet can only be meant as a floor. Some avatars have theirs upright, which pushes hair and tails to one side.
            if (source.Kind == 2 && Mathf.Abs(Vector3.Dot(item.up, root.up)) < 0.7f && Mathf.Abs(root.InverseTransformPoint(item.position).y) < 0.1f)
            {
                item.rotation = root.rotation;
                warnings.Add("The floor collider " + bone.name + " stood upright like a wall, so it was laid flat.");
            }
            float size = MatchScale(item, bone, root);
            int kind = source.Kind == 1 && source.Height <= source.Radius * 2f ? 0 : source.Kind;
            return with.AddCollider(item.gameObject, kind, source.Radius * size, source.Height * size, source.Inside);
        }

        // Gives a collider the avatar's own scale, so its size is in metres. Returns how much bigger the bone's units are.
        static float MatchScale(Transform item, Transform bone, Transform root)
        {
            var outer = bone.lossyScale;
            float scale = Size(root);
            item.localScale = new Vector3(scale / outer.x, scale / outer.y, scale / outer.z);
            return Size(bone) / scale;
        }

        static List<Component> Hands(Transform root, PhysicsSystem with, List<string> warnings)
        {
            var made = new List<Component>();
            var animator = root.GetComponent<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
            {
                warnings.Add("The hands got no colliders, because the avatar's Animator is not set up as a humanoid.");
                return made;
            }
            foreach (bool left in new[] { true, false })
            {
                var hand = animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                var finger = animator.GetBoneTransform(left ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
                if (hand == null) continue;
                var item = NewObject(with.Prefix + "Collider_" + hand.name, hand);
                MatchScale(item, hand, root);
                if (finger != null) item.position = (hand.position + finger.position) / 2f;
                made.Add(with.AddCollider(item.gameObject, 0, finger != null ? Vector3.Distance(hand.position, finger.position) / Size(root) * 0.6f : 0.05f, 0f, false));
            }
            return made;
        }

        static Transform NewObject(string name, Transform parent)
        {
            var item = new GameObject(name);
            item.transform.SetParent(parent, false);
            Undo.RegisterCreatedObjectUndo(item, name);
            return item.transform;
        }

        // Bones that at least one mesh really moves with.
        static HashSet<Transform> UsedBones(Transform root)
        {
            var used = new HashSet<Transform>();
            // Objects that simply hang from a bone, such as an earring with its own mesh, count too.
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true)) used.Add(renderer.transform);
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.sharedMesh == null) continue;
                var bones = renderer.bones;
                var weights = renderer.sharedMesh.GetAllBoneWeights();
                for (int i = 0; i < weights.Length; i++)
                    if (weights[i].weight > 0.001f && weights[i].boneIndex < bones.Length && bones[weights[i].boneIndex] != null) used.Add(bones[weights[i].boneIndex]);
            }
            return used;
        }
    }

    // Turns PhysBone settings into the components of one physics system.
    internal abstract class PhysicsSystem
    {
        public abstract string Name { get; }
        public abstract string Prefix { get; } // starts the name of every object it adds
        public abstract bool CanIgnore { get; } // can leave out bones in the middle of a chain
        public abstract bool CanKeepInside { get; } // has colliders that keep bones inside
        public virtual bool PushesAtRest { get { return false; } } // colliders also push bones that touch them in the resting pose
        public virtual int CheckLimit { get { return 0; } } // the most collision checks Somnium allows, or 0 without a limit
        public virtual int ComponentLimit { get { return int.MaxValue; } }
        public virtual int CountChain(Transform start, HashSet<Transform> ignore) { return 0; } // moving bones, as Somnium counts them

        // "size" is the avatar's scale. The group's radius is measured in the avatar's own units.
        public abstract void AddPhysics(GameObject on, PhysicsPage.Group group, List<Component> colliders, float size);

        // Kind: 0 sphere, 1 capsule standing along Y, 2 plane facing Y. "on" has the avatar's scale.
        public abstract Component AddCollider(GameObject on, int kind, float radius, float height, bool inside);

        // Writes the totals against Somnium's limits.
        public abstract void Report(Transform root, StringBuilder log, List<string> warnings);

        protected static void Total(string what, int count, int limit, StringBuilder log, List<string> warnings)
        {
            log.AppendLine(what + ": " + count + " of " + limit);
            if (count > limit) warnings.Add(what + ": Somnium allows " + limit + ". Remove the ones you need least.");
        }
    }
}
