// Part of the first page of VRC Avatar Refab: connects a VRChat animator to an avatar from Somnium's Avatar Converter.
//
// PhysBone Exporter saves the animator in the VRChat project. Its clips still point at the VRChat materials, so this points them at
// the converted ones. The avatar's helper object wears every animated material in a known order, which shows what became of each one.
//
// The imported files stay as they are. The avatar gets a connected copy in Assets/Connected Animators, so importing the package again can't undo anything.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal static class AnimatorConnect
    {
        // PhysBone Exporter has the same name and classes in AnimatorExport.cs. Keep them alike.
        internal const string HelperName = "Toolkit_Materials";

        // A copy of the connected list, next to Toggles.json. The package doesn't have this file, so it survives when the toggles are imported again.
        // Only used by avatars that were connected before version 51, which changed the imported files themselves.
        const string MemoryName = "Connected.json";
        const string CopyParent = "Assets/Connected Animators";

#pragma warning disable 0649 // filled in by JsonUtility
        [Serializable]
        class MaterialId
        {
            public string Guid, Name;
            public long Id;
        }

        // A cubemap or matcap in a material. Somnium's converter leaves cubemaps behind, which turns shiny metal plain white.
        // Matcaps go along to be safe.
        [Serializable]
        class Slot
        {
            public string Material, Property, Texture;
        }

        // What a material looked like in the VRChat project, to find out what the converter lost.
        [Serializable]
        class Look
        {
            public string Material, Shader;
            public List<string> Pictures = new List<string>(); // the slots that had a picture
            public List<string> ProEffects = new List<string>(); // effects that only Poiyomi Pro has
        }

        [Serializable]
        class Manifest
        {
            public string Format, Avatar, Controller;
            public string Source; // in a connected copy: the imported animator that it was made from
            public int Version;
            public bool ProChecked; // the export has ProEffects
            public bool Connected; // set by this page, so a fresh import can be told apart
            public List<MaterialId> Materials = new List<MaterialId>();
            public List<Slot> Shines = new List<Slot>();
            public List<Look> Looks = new List<Look>();
            public List<MaterialId> Kept = new List<MaterialId>(); // these travel unchanged, with their own shader
            public List<Fade> Fades = new List<Fade>();
            public Drivers Drivers = new Drivers(); // added by this page, because Unity may drop them from the animator when it saves it
        }

        // A material setting that a slider moves, with Poiyomi's mark for it: 1 is animated, 2 is animated and renamed.
        [Serializable]
        class Fade
        {
            public string Material, Setting, Value, Suffix;
        }
#pragma warning restore 0649

        static readonly Regex Reference = new Regex(@"\{fileID:\s*(-?\d+),\s*guid:\s*([0-9a-f]{32}),\s*type:\s*\d\}");

        // The animators in this project that PhysBone Exporter saved.
        public static List<string> Find()
        {
            return AssetDatabase.FindAssets("Toggles t:TextAsset").Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => Path.GetFileName(p).StartsWith("Toggles", StringComparison.Ordinal) && p.EndsWith(".json", StringComparison.Ordinal) && Read(p) != null).Distinct().ToList();
        }

        // The ones that can be connected, without the copies that this page made.
        public static List<string> Exports()
        {
            return Find().Where(p => string.IsNullOrEmpty(Read(p).Source)).ToList();
        }

        // The name of the avatar that an export was made from.
        internal static string AvatarOf(string path)
        {
            var data = Read(path);
            return data != null && data.Avatar != null ? data.Avatar : "";
        }

        // The animator in an export, before it is connected.
        internal static AnimatorController AnimatorOf(string path)
        {
            var data = Read(path);
            return data == null ? null : AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(data.Controller));
        }

        static Manifest Read(string path)
        {
            try
            {
                var data = JsonUtility.FromJson<Manifest>(File.ReadAllText(path));
                return data != null && data.Format == "VRChatAnimator" ? data : null;
            }
            catch (ArgumentException)
            {
                return null; // some other .json file
            }
        }

        // The toggles that switch each other off in this animator, or in the VRChat animator that it was made from.
        internal static Drivers DriversOf(AnimatorController controller)
        {
            string path = AssetDatabase.GetAssetPath(controller);
            var best = File.Exists(path) ? Drivers.Read(File.ReadAllText(path)) : new Drivers();
            if (best.Links.Count > 0) return best;
            var known = new HashSet<string>(controller.parameters.Select(p => p.name));
            int most = 0;
            foreach (var data in Find().Select(Read))
            {
                var drivers = data.Drivers;
                string source = AssetDatabase.GUIDToAssetPath(data.Controller);
                if (drivers.Links.Count == 0 && File.Exists(source)) drivers = Drivers.Read(File.ReadAllText(source));
                int count = drivers.Links.Count(l => known.Contains(l.From) && known.Contains(l.To));
                // Cutting meshes and cleaning up can remove most toggles, so go by where the ones that are left come from.
                var origin = AssetDatabase.LoadAssetAtPath<AnimatorController>(source);
                bool same = origin != null ? origin.parameters.Count(p => known.Contains(p.name)) * 2 > known.Count : count * 2 > drivers.Links.Count;
                if (!same || count <= most) continue; // another avatar's
                most = count;
                best = drivers;
            }
            return best;
        }

        // Why these toggles should not be connected to this avatar yet, or null. "blocks" is false when it is only a remark, and "done" is true when there is nothing left to connect.
        public static string Problem(GameObject avatar, string manifestPath, out bool blocks, out bool done)
        {
            blocks = done = false;
            var data = Read(manifestPath);
            if (data == null) return null;
            var current = ToolkitWindow.FindController(avatar);
            string used = current != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(current)) : "";
            var helper = FindHelper(avatar);
            if (helper == null && current != null && Find().Any(p => Read(p).Source == data.Controller && Uses(current, Path.GetDirectoryName(p))))
            {
                done = true;
                return "These toggles are already connected to this avatar, so there is nothing to do here. Importing the package again doesn't change that. If you changed the toggles in VRChat, convert the new avatar file too, and connect that avatar.";
            }
            if (helper == null && used == data.Controller && Unconnected(current) == 0)
            {
                done = true;
                return "These toggles are already connected to this avatar.";
            }
            if (helper == null && used == data.Controller) return "Some of these toggles still switch to VRChat materials, which look pink here. Press \"Connect the toggles\" again to fix them.";
            if (helper == null && current != null && Uses(current, Path.GetDirectoryName(manifestPath)))
            {
                done = true;
                return "These toggles are already connected to this avatar. A later step gave it its own animator, and connecting again would replace that one.";
            }
            if (data.Materials.Count == 0) return null;
            var renderer = helper != null ? helper.GetComponent<Renderer>() : null;
            if (renderer != null && renderer.sharedMaterials.Length == data.Materials.Count) return null;
            blocks = true;
            return (renderer == null
                ? "Don't connect yet. This avatar came over without the " + data.Materials.Count + " materials its toggles switch to, so most colors would not change. It was probably exported before the toggles were."
                : "Don't connect yet. The toggles and this avatar come from two different exports.") +
                "\n\n1. In the VRChat project, open PhysBone Exporter and do step 1, then step 3.\n2. Here, import the new animator package, and convert the new avatar file.\n3. Pick the new avatar at the top of this window.";
        }

        // Whether an animator comes from this folder, or uses animations from it.
        static bool Uses(AnimatorController controller, string folder)
        {
            string start = folder.Replace('\\', '/').TrimEnd('/') + "/";
            return AssetDatabase.GetAssetPath(controller).StartsWith(start, StringComparison.Ordinal) ||
                controller.animationClips.Any(c => c != null && AssetDatabase.GetAssetPath(c).StartsWith(start, StringComparison.Ordinal));
        }

        static Transform FindHelper(GameObject avatar)
        {
            return avatar.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == HelperName);
        }

        // Returns a report, and the animator when it worked.
        public static string Run(GameObject avatar, string manifestPath, out AnimatorController controller)
        {
            controller = null;
            var data = Read(manifestPath);
            if (data == null) return "Nothing was changed. " + manifestPath + " can't be read.";
            if (data.Version != 1) return "Nothing was changed. The file comes from a newer PhysBone Exporter, so get the matching version of this toolkit.";
            controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(data.Controller));
            if (controller == null) return "Nothing was changed. The animator is not in this project. Open the package from PhysBone Exporter again, and import everything in it.";

            var drivers = Drivers.Read(File.ReadAllText(AssetDatabase.GetAssetPath(controller)));
            if (drivers.Links.Count > 0) data.Drivers = drivers;
            var helper = FindHelper(avatar);
            var lost = new List<string>();
            var byName = new Dictionary<string, string>();
            string folder = Path.GetDirectoryName(manifestPath);
            var map = Materials(avatar, helper, data, Remembered(data, folder), lost, byName);
            bool complete = helper != null || lost.Count == 0; // the helper is deleted further down
            int files = 0;
            // An export that an older version connected in place stays that way.
            string copy = data.Connected || File.Exists(MemoryPath(manifestPath)) ? null : Copy(folder, map, byName, data, out files);
            if (copy == null)
            {
                files = PointFiles(folder, map, byName);
                Remember(data, manifestPath);
            }
            AssetDatabase.Refresh();
            controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(data.Controller));

            Undo.SetCurrentGroupName("Connect the VRChat animator");
            var log = new StringBuilder("CONNECT TOGGLES: " + avatar.name + "\n");
            if (copy != null) log.AppendLine("Saved in: " + copy + ". Importing the toggles package again won't change these files.");
            log.AppendLine("Animator: " + controller.name + ", " + controller.layers.Length + " layers, " + controller.parameters.Length + " parameters");
            var main = ToolkitWindow.FindMainAnimator(avatar);
            if (main != null)
            {
                main.objectReferenceValue = controller;
                main.serializedObject.ApplyModifiedProperties();
            }
            else log.AppendLine("Somnium's avatar component was not found, so the animator is only on the avatar's Animator.");
            var animator = avatar.GetComponent<Animator>();
            if (animator != null)
            {
                Undo.RecordObject(animator, "Connect the VRChat animator");
                animator.runtimeAnimatorController = controller;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            }
            if (helper != null) Undo.DestroyObjectImmediate(helper.gameObject);
            EditorSceneManager.MarkSceneDirty(avatar.scene);

            if (data.Materials.Count > 0 && !complete) log.AppendLine("This avatar was exported without the materials of the toggles, so only the ones it wears could be connected.");
            log.AppendLine("Animated materials connected: " + (data.Materials.Count - lost.Count) + " of " + data.Materials.Count + ", in " + files + " files");
            SetStartingLook(controller, folder, log);
            var known = new HashSet<string>(controller.parameters.Select(p => p.name));
            int sets = data.Drivers.Sets(known.Contains).Count;
            if (sets > 0) log.AppendLine("Groups of toggles that switched each other off in VRChat: " + sets + ". Step 7 can make a set of each, so only one can be on.");
            WearOriginals(avatar, data, log);
            PutShinesBack(avatar, controller, data, log);
            PutFadesBack(avatar, controller, data, log);
            int wrong = Unconnected(controller);
            if (wrong > 0) log.AppendLine("Still pointing at VRChat materials: " + wrong + ". These turn pink, so please report this.");
            if (lost.Count > 0)
                log.AppendLine().AppendLine("Not converted, so toggles that switch to these stay as they are: " + Short(lost) +
                    ". To bring them too, do steps 1 and 3 of PhysBone Exporter again in the VRChat project, then convert the new file.");
            var gone = MissingObjects(avatar, controller);
            if (gone.Count > 0)
                log.AppendLine().AppendLine("The animations also use " + gone.Count + " objects that are not on this avatar: " + Short(gone) +
                    ". That is normal for things Somnium's converter leaves behind, or that you deleted.");
            log.AppendLine().AppendLine("Try the toggles in Play mode with step 7, then save the scene.");
            return log.ToString();
        }

        // Points the animator and its clips at the converted materials. Returns how many files changed.
        static int PointFiles(string folder, Dictionary<string, string> map, Dictionary<string, string> byName)
        {
            int files = 0;
            foreach (string file in Directory.GetFiles(folder).Where(f => !f.EndsWith(".meta", StringComparison.Ordinal) && !f.EndsWith(".json", StringComparison.Ordinal)))
            {
                string text = File.ReadAllText(file);
                if (!text.StartsWith("%YAML", StringComparison.Ordinal)) continue;
                string changed = Point(text, map, AssetDatabase.AssetPathToGUID(file.Replace('\\', '/')), byName);
                if (changed == text) continue;
                File.WriteAllText(file, changed, new UTF8Encoding(false));
                files++;
            }
            return files;
        }

        // ---------- The connected copy ----------

        internal class Part
        {
            public string Path, Guid, Text;
        }

        static readonly Regex GuidText = new Regex(@"\bguid: ([0-9a-f]{32})");

        // The animators and animations, and whatever else points at those, such as a blend tree in a file of its own.
        // Pictures, materials and VRChat's menu files are shared with the import. Null when Unity did not save an animator as text.
        internal static List<Part> Movable(List<Part> all)
        {
            Func<Part, bool> animation = p => p.Path.EndsWith(".controller", StringComparison.OrdinalIgnoreCase) || p.Path.EndsWith(".overrideController", StringComparison.OrdinalIgnoreCase) ||
                                              p.Path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase);
            if (all.Any(p => animation(p) && !p.Text.StartsWith("%YAML", StringComparison.Ordinal))) return null;
            var picked = all.Where(animation).ToList();
            var rest = all.Except(picked).Where(p => p.Text.StartsWith("%YAML", StringComparison.Ordinal) && !SomniumMenuModel.IsVrc(p.Text.Replace("\r", ""))).ToList();
            var ids = new HashSet<string>(picked.Select(p => p.Guid));
            while (true)
            {
                var more = rest.Where(p => GuidText.Matches(p.Text).Cast<Match>().Any(m => ids.Contains(m.Groups[1].Value))).ToList();
                if (more.Count == 0) return picked;
                picked.AddRange(more);
                rest.RemoveAll(more.Contains);
                ids.UnionWith(more.Select(p => p.Guid));
            }
        }

        // Swaps old file ids for new ones, so the copies point at each other.
        internal static string Renumber(string text, Dictionary<string, string> ids)
        {
            return GuidText.Replace(text, found =>
            {
                string id;
                return ids.TryGetValue(found.Groups[1].Value, out id) ? "guid: " + id : found.Value;
            });
        }

        // Copies the animator with its clips, connected to the converted materials. Returns the new folder, or null if a copy can't be made.
        static string Copy(string folder, Dictionary<string, string> map, Dictionary<string, string> byName, Manifest data, out int files)
        {
            files = 0;
            var parts = Movable(Directory.GetFiles(folder).Where(f => !f.EndsWith(".meta", StringComparison.Ordinal) && !f.EndsWith(".json", StringComparison.Ordinal) && File.Exists(f + ".meta"))
                .Select(f => new Part { Path = f, Guid = AssetDatabase.AssetPathToGUID(f.Replace('\\', '/')), Text = File.ReadAllText(f) }).ToList());
            if (parts == null || parts.All(p => p.Guid != data.Controller)) return null;
            if (!AssetDatabase.IsValidFolder(CopyParent)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(CopyParent));
            string target = AssetDatabase.GenerateUniqueAssetPath(CopyParent + "/" + Path.GetFileName(folder));
            AssetDatabase.CreateFolder(CopyParent, Path.GetFileName(target));

            var ids = parts.ToDictionary(p => p.Guid, p => Guid.NewGuid().ToString("N"));
            foreach (var part in parts)
            {
                string changed = Point(part.Text, map, part.Guid, byName), path = target + "/" + Path.GetFileName(part.Path);
                if (changed != part.Text) files++;
                File.WriteAllText(path, Renumber(changed, ids), new UTF8Encoding(false));
                File.WriteAllText(path + ".meta", Renumber(File.ReadAllText(part.Path + ".meta"), ids), new UTF8Encoding(false));
            }
            data.Source = data.Controller;
            data.Controller = ids[data.Controller];
            data.Connected = true;
            File.WriteAllText(target + "/Toggles.json", JsonUtility.ToJson(data, true));
            return target;
        }

        // ---------- When the toggles package is imported again, for avatars connected before version 51 ----------

        // The files now point at the converted materials, so remember those. Then a later import of the avatar can be connected too.
        static void Remember(Manifest data, string manifestPath)
        {
            data.Connected = true;
            string text = JsonUtility.ToJson(data, true);
            File.WriteAllText(manifestPath, text);
            File.WriteAllText(MemoryPath(manifestPath), text);
        }

        static string MemoryPath(string manifestPath)
        {
            return Path.GetDirectoryName(manifestPath).Replace('\\', '/') + "/" + MemoryName;
        }

        // The converted materials from an earlier connection, in the order of the new list. Null where there is none, or no telling which.
        static Material[] Remembered(Manifest data, string folder)
        {
            string path = folder.Replace('\\', '/') + "/" + MemoryName;
            var saved = !data.Connected && File.Exists(path) ? Read(path) : null;
            if (saved == null) return null;
            bool same = saved.Materials.Select(m => m.Name).SequenceEqual(data.Materials.Select(m => m.Name));
            var byName = saved.Materials.ToLookup(m => m.Name);
            return data.Materials.Select((m, i) => same ? saved.Materials[i] : byName[m.Name].Count() == 1 ? byName[m.Name].First() : null).Select(Load).ToArray();
        }

        static Material Load(MaterialId id)
        {
            if (id == null) return null;
            string path = AssetDatabase.GUIDToAssetPath(id.Guid);
            return path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) ? AssetDatabase.LoadAssetAtPath<Material>(path) : null;
        }

        // The export that this avatar was connected to, when the package was imported again and put the unconnected files back. Otherwise null.
        public static string Undone(GameObject avatar, AnimatorController controller)
        {
            if (avatar == null || controller == null || FindHelper(avatar) != null) return null;
            foreach (string path in Find())
            {
                var data = Read(path);
                if (data.Connected) continue;
                bool known = File.Exists(MemoryPath(path));
                // Older versions of the toolkit didn't keep the copy. Make it now if this export is still connected.
                var old = data.Materials.Where(m => !data.Kept.Any(k => k.Guid == m.Guid && k.Id == m.Id)).ToList();
                bool connected = !known && old.Count(m => Load(m) != null) * 2 > old.Count;
                if (!known && !connected || !Uses(controller, Path.GetDirectoryName(path))) continue;
                if (known) return path;
                Remember(data, path);
            }
            return null;
        }

        // Connects the files again. The avatar and its animator stay as they are, so this also works after the later steps.
        public static string Repair(GameObject avatar, AnimatorController controller, string manifestPath)
        {
            var data = Read(manifestPath);
            if (data == null || data.Version != 1) return "Nothing was changed. " + manifestPath + " can't be read.";
            string folder = Path.GetDirectoryName(manifestPath);
            var source = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(data.Controller));
            if (source == null) return "Nothing was changed. The animator is not in this project. Import the toggles package again, with everything ticked.";
            var drivers = Drivers.Read(File.ReadAllText(AssetDatabase.GetAssetPath(source)));
            if (drivers.Links.Count > 0) data.Drivers = drivers;
            var lost = new List<string>();
            var byName = new Dictionary<string, string>();
            var map = Materials(avatar, null, data, Remembered(data, folder), lost, byName);
            int files = PointFiles(folder, map, byName);
            Remember(data, manifestPath);
            AssetDatabase.Refresh();
            source = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(data.Controller));

            var log = new StringBuilder("The toggles are connected again.\n");
            log.AppendLine("Animated materials connected: " + (data.Materials.Count - lost.Count) + " of " + data.Materials.Count + ", in " + files + " files");
            SetStartingLook(source, folder, log);
            if (lost.Count > 0)
                log.AppendLine().AppendLine("Not found: " + Short(lost) + ". If you added these in VRChat, export and convert the avatar again too.");
            var again = new List<string>();
            if (avatar.GetComponentsInChildren<Transform>(true).Any(t => t.name.StartsWith("MC_While_", StringComparison.Ordinal) || t.name.StartsWith("DB_While_", StringComparison.Ordinal)))
                again.Add("Step 5: add the physics again, so it still switches with the tails, ears or hair.");
            if (MeshBoxes.EndlessClips(avatar, controller).Count > 0) again.Add("Step 9: open \"Mesh boxes and animations\" and shorten the endless animations.");
            if (again.Count > 0) log.AppendLine().AppendLine("The import also undid these, so do them again:").AppendLine(string.Join("\n", again));
            return log.ToString();
        }

        // The converter replaces spaces and other signs in material names with _, or drops them at the start, as in "!Metal".
        static string Key(string name)
        {
            string key = Regex.Replace(name, "[^0-9A-Za-z]+", "_"), inner = key.Trim('_');
            return inner.Length > 0 ? inner : key;
        }

        // Marks the settings that sliders move as animated again, so they keep moving once the materials are locked.
        static void PutFadesBack(GameObject avatar, AnimatorController controller, Manifest data, StringBuilder log)
        {
            var clips = controller.animationClips.Where(c => c != null).Distinct().ToList();
            var done = Mark(avatar, clips, data);
            done.UnionWith(Fades.Repair(avatar, clips, Unlock, new List<string>())); // also covers an animator from an older exporter
            if (done.Count == 0) return;
            AssetDatabase.SaveAssets();
            log.AppendLine("Materials with sliders that fade a setting: " + Short(done.Select(m => m.name).Distinct().ToList()) +
                ". Those sliders only move after step 8 has locked the materials, so they look dead in Play mode until then.");
        }

        // Marks what was marked in VRChat, and returns the materials that changed.
        // A locked material still lists its settings, but one without a mark is baked in, so only the mark counts.
        static HashSet<Material> Mark(GameObject avatar, List<AnimationClip> clips, Manifest data, bool apply = true)
        {
            var materials = MaterialsOf(avatar, clips);
            var missing = data.Fades.SelectMany(f => materials[Key(f.Material)].Select(m => new { Fade = f, Material = m }))
                .Where(f => f.Material.GetTag(f.Fade.Setting + "Animated", false, "") != f.Fade.Value).ToList();
            if (!apply) return new HashSet<Material>(missing.Where(f => IsLocked(f.Material) || f.Material.HasProperty(f.Fade.Setting)).Select(f => f.Material));
            Unlock(missing.Select(f => f.Material).Where(IsLocked).Distinct().ToArray());
            var done = new HashSet<Material>();
            foreach (var fade in missing.Where(f => !IsLocked(f.Material) && f.Material.HasProperty(f.Fade.Setting)))
            {
                Fades.Mark(fade.Material, fade.Fade.Setting, fade.Fade.Value, fade.Fade.Suffix);
                done.Add(fade.Material);
            }
            return done;
        }

        static ILookup<string, Material> MaterialsOf(GameObject avatar, List<AnimationClip> clips)
        {
            return avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Concat(clips.SelectMany(c => AnimationUtility.GetObjectReferenceCurveBindings(c).SelectMany(b => AnimationUtility.GetObjectReferenceCurve(c, b))).Select(k => k.value as Material))
                .Where(m => m != null).Distinct().ToLookup(m => Key(m.name));
        }

        // The same for step 8, which doesn't know the export. It takes the one whose materials this avatar has.
        internal static ICollection<Material> MarkFromExport(GameObject avatar, List<AnimationClip> clips, bool apply = true)
        {
            var materials = MaterialsOf(avatar, clips);
            Manifest best = null;
            float most = 0.5f;
            foreach (var data in Find().Select(Read))
            {
                var names = data.Fades.Select(f => Key(f.Material)).Distinct().ToList();
                float share = names.Count == 0 ? 0f : names.Count(materials.Contains) / (float)names.Count;
                if (share < most || share == most && best != null) continue;
                most = share;
                best = data;
            }
            return best != null ? Mark(avatar, clips, best, apply) : new HashSet<Material>();
        }

        // VRChat keeps the starting value of each toggle in its own parameter file, and the animator's values are often all off.
        static void SetStartingLook(AnimatorController controller, string folder, StringBuilder log)
        {
            var vrc = new SomniumMenuModel.VrcMenu();
            foreach (string file in SomniumMenuModel.VrcFiles(folder, SearchOption.TopDirectoryOnly).Where(f => new FileInfo(f).Length < 2000000))
            {
                string text = File.ReadAllText(file).Replace("\r", "");
                if (SomniumMenuModel.IsVrc(text)) SomniumMenuModel.ReadVrc(text, vrc);
            }
            if (vrc.Defaults.Count == 0)
                log.AppendLine("VRChat's menu and starting values are not in this package, so clothes may all start switched off. Export the toggles again with the newest PhysBone Exporter.");
            int changed = SetDefaults(controller, vrc.Defaults);
            if (changed > 0) log.AppendLine("Starting values taken from VRChat, so the avatar starts in its default look: " + changed);
        }

        // Returns how many starting values were different.
        internal static int SetDefaults(AnimatorController controller, Dictionary<string, float> values)
        {
            int changed = 0;
            var parameters = controller.parameters;
            foreach (var parameter in parameters)
            {
                float value;
                if (!values.TryGetValue(parameter.name, out value)) continue;
                float before = parameter.type == AnimatorControllerParameterType.Float ? parameter.defaultFloat
                    : parameter.type == AnimatorControllerParameterType.Int ? parameter.defaultInt : parameter.defaultBool ? 1f : 0f;
                parameter.defaultBool = value > 0.5f;
                parameter.defaultInt = Mathf.RoundToInt(value);
                parameter.defaultFloat = value;
                float after = parameter.type == AnimatorControllerParameterType.Float ? value
                    : parameter.type == AnimatorControllerParameterType.Int ? parameter.defaultInt : parameter.defaultBool ? 1f : 0f;
                if (before != after) changed++;
            }
            if (changed == 0) return 0;
            controller.parameters = parameters;
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return changed;
        }

        // Fills the empty cubemap and matcap slots of the converted materials, both the worn ones and the ones that the toggles switch to.
        static void PutShinesBack(GameObject avatar, AnimatorController controller, Manifest data, StringBuilder log)
        {
            var animated = controller.animationClips.Where(c => c != null).Distinct().SelectMany(c => AnimationUtility.GetObjectReferenceCurveBindings(c)
                .SelectMany(b => AnimationUtility.GetObjectReferenceCurve(c, b))).Select(k => k.value as Material);
            var materials = avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Concat(animated)
                .Where(m => m != null).Distinct().ToLookup(m => Key(m.name));
            // The converter locks Poiyomi materials, and a locked one ignores a slot that was empty when it was locked.
            Unlock(data.Shines.SelectMany(s => materials[Key(s.Material)].Where(m => IsLocked(m) && (!m.HasProperty(s.Property) || m.GetTexture(s.Property) == null))).Distinct().ToArray());
            if (data.Shines.Count == 0)
            {
                Compare(data, materials, log);
                return;
            }
            var filled = new HashSet<Material>();
            var failed = new List<string>();
            foreach (var slot in data.Shines.GroupBy(s => new { Material = Key(s.Material), s.Property }))
            {
                // Two different materials can share a name. Then there is no telling which picture is right.
                var choices = slot.Select(s => s.Texture).Distinct().ToList();
                var texture = choices.Count == 1 ? AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(choices[0])) : null;
                bool done = false;
                foreach (var material in materials[slot.Key.Material].Where(m => m.HasProperty(slot.Key.Property)))
                {
                    if (material.GetTexture(slot.Key.Property) == null)
                    {
                        if (texture == null) continue;
                        Undo.RecordObject(material, "Put cubemaps and matcaps back");
                        material.SetTexture(slot.Key.Property, texture);
                        EditorUtility.SetDirty(material);
                        filled.Add(material);
                    }
                    done = true;
                }
                if (done || failed.Any(f => f.StartsWith(slot.Key.Material + " (", StringComparison.Ordinal))) continue;
                failed.Add(slot.Key.Material + " (" + (!materials.Contains(slot.Key.Material) ? "no material with this name here"
                    : choices.Count > 1 ? "materials with this name use different pictures"
                    : texture == null ? "its picture is not in this project"
                    : "its shader here has no place for it") + ")");
            }
            AssetDatabase.SaveAssets();
            log.AppendLine("Missing cubemaps and matcaps put back: " + filled.Count + (filled.Count == 1 ? " material" : " materials"));
            var locked = filled.Where(IsLocked).Select(m => m.name).ToList();
            if (locked.Count > 0) log.AppendLine("These are still locked, so they only show it after you unlock them with Poiyomi: " + Short(locked));
            if (failed.Count > 0) log.AppendLine("Materials whose cubemap or matcap could not be put back, so check how they look: " + Short(failed));
            Compare(data, materials, log);
        }

        // The untouched material from the VRChat project, when it came along and its shader works here. Otherwise null.
        static Material Original(MaterialId old, Manifest data)
        {
            if (!data.Kept.Any(k => k.Guid == old.Guid && k.Id == old.Id)) return null;
            var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(old.Guid));
            return material != null && material.shader != null && material.shader.isSupported && !ShaderUtil.ShaderHasError(material.shader) ? material : null;
        }

        // Puts materials with a special shader back on the avatar, in place of the plain ones that the converter made.
        static void WearOriginals(GameObject avatar, Manifest data, StringBuilder log)
        {
            var originals = new Dictionary<string, Material>();
            foreach (var same in data.Kept.GroupBy(k => Key(k.Name)))
            {
                var original = same.Count() == 1 && data.Looks.Count(l => Key(l.Material) == same.Key) == 1 ? Original(same.First(), data) : null;
                if (original != null) originals.Add(same.Key, original);
            }
            if (originals.Count == 0) return;
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material original;
                    if (materials[i] == null || !originals.TryGetValue(Key(materials[i].name), out original) || original == materials[i]) continue;
                    materials[i] = original;
                    changed = true;
                }
                if (!changed) continue;
                Undo.RecordObject(renderer, "Put original materials back");
                renderer.sharedMaterials = materials;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            log.AppendLine("Kept with their own shader: " + string.Join(", ", originals.Keys.OrderBy(n => n)) + ". Check these in the game with a headset too, because some older shaders only draw on one of the headset's two screens.");
        }

        // Shaders that the converter knows how to translate. PhysBone Exporter has the same list in AnimatorExport.cs.
        static readonly Regex Known = new Regex("poiyomi|liltoon|^Standard|^VRChat/|^Universal Render Pipeline/", RegexOptions.IgnoreCase);

        // Lists the materials that probably look different now, so they are found before the upload.
        static void Compare(Manifest data, ILookup<string, Material> materials, StringBuilder log)
        {
            var special = data.Looks.Where(l => materials[Key(l.Material)].Any(m => m.shader.name != l.Shader) && !Known.IsMatch(l.Shader)).Select(l => l.Material + " (" + l.Shader + ")").Distinct().OrderBy(l => l).ToList();
            if (special.Count > 0)
                log.AppendLine().AppendLine("Special shaders, " + special.Count + ". Somnium's converter can't copy these, so the materials may turn plain or white. Compare them with the VRChat avatar and rebuild them with Poiyomi or lilToon:")
                    .AppendLine("  " + string.Join("\n  ", special));
            var made = data.Looks.Where(l => l.Shader.IndexOf("poiyomi pro", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            // An older export doesn't say which effects a material uses.
            var pro = (!data.ProChecked ? made.Select(l => l.Material) : made.Where(l => l.ProEffects.Count > 0).Select(l => l.Material + " (" + string.Join(", ", l.ProEffects) + ")")).Distinct().OrderBy(n => n).ToList();
            if (data.ProChecked && made.Count > 0)
                log.AppendLine().AppendLine("Made with Poiyomi Pro: " + made.Count + ". Somnium's converter turns these into the free Poiyomi Toon. " +
                    (pro.Count == 0 ? "None of them uses an effect that we know only Pro has, so they should look the same." : "Only these use an effect that the free version doesn't have, so compare them with the VRChat avatar:"));
            if (data.ProChecked && pro.Count > 0) log.AppendLine("  " + string.Join("\n  ", pro));
            else if (pro.Count > 0)
                log.AppendLine().AppendLine("Made with Poiyomi Pro, " + pro.Count + ". Somnium's converter turns these into the free Poiyomi Toon, so effects that only Pro has, such as fur or refraction, can be missing. Compare them with the VRChat avatar:")
                    .AppendLine("  " + string.Join("\n  ", pro));
            var lost = new List<string>();
            foreach (var name in data.Looks.Where(l => Known.IsMatch(l.Shader)).GroupBy(l => Key(l.Material)))
            {
                if (name.Count() > 1) continue; // two materials share the name, so there is no telling which is which
                var empty = name.First().Pictures.Where(p => materials[name.Key].Any(m => m.shader.name.IndexOf("poiyomi", StringComparison.OrdinalIgnoreCase) >= 0 && m.HasProperty(p) && m.GetTexture(p) == null)).ToList();
                if (empty.Count > 0) lost.Add(name.Key + ": " + string.Join(", ", empty));
            }
            if (lost.Count > 0)
                log.AppendLine().AppendLine("Pictures that didn't come over, in " + lost.Count + " materials. Slots that the material doesn't use are harmless, so check how these look:")
                    .AppendLine("  " + string.Join("\n  ", lost.OrderBy(l => l)));
        }

        static bool IsLocked(Material material)
        {
            return material.shader != null && material.shader.name.StartsWith("Hidden/Locked/", StringComparison.Ordinal);
        }

        // Uses Poiyomi's own command, which works on the selection. Step 8 locks everything again.
        internal static void Unlock(Material[] materials)
        {
            if (materials.Length == 0) return;
            var before = Selection.objects;
            Selection.objects = materials;
            if (!EditorApplication.ExecuteMenuItem("Assets/Poiyomi/Materials/Unlock Materials")) EditorApplication.ExecuteMenuItem("Assets/Thry/Materials/Unlock All");
            Selection.objects = before;
        }

        // From an old material, as "file id|object id", to the text that points at its converted copy.
        static Dictionary<string, string> Materials(GameObject avatar, Transform helper, Manifest data, Material[] remembered, List<string> lost, Dictionary<string, string> byName)
        {
            var renderer = helper != null ? helper.GetComponent<Renderer>() : null;
            var known = renderer != null && renderer.sharedMaterials.Length == data.Materials.Count ? renderer.sharedMaterials : null;
            // Without the helper object, only the materials the avatar wears can be found, by name.
            var worn = avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToLookup(m => Key(m.name));
            var map = new Dictionary<string, string>();
            for (int i = 0; i < data.Materials.Count; i++)
            {
                var old = data.Materials[i];
                // Pressed again, the list already has the converted materials.
                string path = AssetDatabase.GUIDToAssetPath(old.Guid);
                var material = Original(old, data) ?? (known != null ? known[i] : remembered != null && remembered[i] != null ? remembered[i] : path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) ? AssetDatabase.LoadAssetAtPath<Material>(path)
                    : worn[Key(old.Name)].Count() == 1 ? worn[Key(old.Name)].First() : null);
                string guid;
                long id;
                if (material == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out guid, out id))
                {
                    lost.Add(old.Name);
                    continue;
                }
                string target = "{fileID: " + id + ", guid: " + guid + ", type: 2}";
                map[old.Guid + "|" + old.Id] = target;
                byName[old.Name] = byName.ContainsKey(old.Name) ? null : target; // null when two share a name
                old.Guid = guid;
                old.Id = id;
            }
            return map;
        }

        // VRCFury keeps copies of some materials inside the animator file itself. Those are referred to by object id alone.
        static readonly Regex Inside = new Regex(@"^--- !u!21 &(-?\d+)[^\n]*\n(?:(?!---)[^\n]*\n)*?\s*m_Name: ([^\r\n]*)", RegexOptions.Multiline);
        static readonly Regex Local = new Regex(@"\{fileID:\s*(-?\d+)\}");

        // "file" is the id of the file that the text comes from.
        internal static string Point(string text, Dictionary<string, string> map, string file, Dictionary<string, string> byName)
        {
            text = Reference.Replace(text, found =>
            {
                string target;
                return map.TryGetValue(found.Groups[2].Value + "|" + found.Groups[1].Value, out target) ? target : found.Value;
            });
            var inside = new Dictionary<string, string>();
            foreach (Match found in Inside.Matches(text))
            {
                string id = found.Groups[1].Value, target;
                if (map.TryGetValue(file + "|" + id, out target) || byName.TryGetValue(found.Groups[2].Value.Trim().Trim('\'', '"'), out target) && target != null) inside[id] = target;
            }
            if (inside.Count == 0) return text;
            return Local.Replace(text, found =>
            {
                string target;
                return inside.TryGetValue(found.Groups[1].Value, out target) ? target : found.Value;
            });
        }

        // Counts the materials in the clips that are missing, or that are VRCFury's own copies inside the animator file.
        static int Unconnected(AnimatorController controller)
        {
            string home = AssetDatabase.GetAssetPath(controller);
            int copies = 0, missing = 0;
            var seen = new HashSet<Material>();
            foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip).Where(b => b.propertyName.StartsWith("m_Materials", StringComparison.Ordinal)))
                    foreach (var key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                    {
                        var material = key.value as Material;
                        if (material == null) missing++;
                        else if (AssetDatabase.GetAssetPath(material) == home && seen.Add(material)) copies++;
                    }
            return copies + missing;
        }

        static List<string> MissingObjects(GameObject avatar, AnimatorController controller)
        {
            var paths = new HashSet<string>();
            foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
                paths.UnionWith(AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)).Select(b => b.path));
            return paths.Where(p => p.Length > 0 && avatar.transform.Find(p) == null).OrderBy(p => p).ToList();
        }

        static string Short(List<string> names)
        {
            return string.Join(", ", names.Take(10)) + (names.Count > 10 ? " and " + (names.Count - 10) + " more" : "");
        }
    }
}
