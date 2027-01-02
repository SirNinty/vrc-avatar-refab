// Part of PhysBone Exporter: saves the avatar's FX animator for Somnium.
//
// Somnium's own exporter leaves the animator behind. This writes a .unitypackage with the animator, its animation clips and masks,
// and the VRChat menu with its starting values. The files keep their Unity ids but get one tidy folder, because VRCFury and Modular
// Avatar keep theirs in temporary places. The original files are only read.
//
// Clips can also swap materials, such as for colors. Those have to go through Somnium's converter, which only takes materials the
// avatar wears. So a small invisible helper object wears them all. VRC Avatar Refab uses it to connect the clips to the
// converted materials, and then deletes it.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarTools
{
    internal static class AnimatorExport
    {
        // VRC Avatar Refab has the same name and classes in AnimatorConnect.cs. Keep them alike.
        internal const string HelperName = "Toolkit_Materials";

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
            public string Format = "VRChatAnimator", Avatar, Controller;
            public int Version = 1;
            public bool ProChecked = true; // ProEffects is filled in
            public List<MaterialId> Materials = new List<MaterialId>();
            public List<Slot> Shines = new List<Slot>();
            public List<Look> Looks = new List<Look>();
            public List<MaterialId> Kept = new List<MaterialId>(); // these travel unchanged, with their own shader
            public List<Fade> Fades = new List<Fade>();
        }

        // A material setting that a slider moves, with Poiyomi's mark for it: 1 is animated, 2 is animated and renamed.
        [Serializable]
        class Fade
        {
            public string Material, Setting, Value, Suffix;
        }

        internal struct Entry
        {
            public string Guid, Path;
            public byte[] Asset, Meta;
        }

        // Returns a message for the user, or "" when they cancelled. "physBones" is the text of the PhysBone file, which goes along in the package, or null.
        public static string Run(GameObject avatar, AnimatorController controller, string physBones = null)
        {
            if (EditorUtility.IsPersistent(avatar)) return "Pick the avatar in the scene, not a prefab from the Project window.";
            string source = AssetDatabase.GetAssetPath(controller);
            if (string.IsNullOrEmpty(source)) return "Save the animator controller in the project first.";

            string folder = "Assets/VRChat Animators/" + string.Join("_", avatar.name.Split(Path.GetInvalidFileNameChars()));
            var manifest = new Manifest { Avatar = avatar.name, Controller = AssetDatabase.AssetPathToGUID(source) };
            var materials = AnimatedMaterials(controller);
            foreach (var material in materials)
            {
                string guid;
                long id;
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out guid, out id);
                manifest.Materials.Add(new MaterialId { Guid = guid ?? "", Id = id, Name = material.name });
            }

            manifest.Looks = Looks(avatar, materials);
            var kept = Kept(avatar, materials, manifest.Kept);
            var shines = Shines(AllMaterials(avatar, controller), manifest.Shines);

            manifest.Fades = Fades(AllMaterials(avatar, controller), controller);

            var entries = new List<Entry>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skipped = new List<string>();
            bool binary = false;
            foreach (string path in Files(avatar, controller, source).Concat(shines))
            {
                string file = Path.GetFullPath(path);
                if (!File.Exists(file) || !File.Exists(file + ".meta") || IsModel(path))
                {
                    skipped.Add(Path.GetFileName(path));
                    continue;
                }
                var bytes = File.ReadAllBytes(file);
                if (bytes.Length < 5 || Encoding.ASCII.GetString(bytes, 0, 5) != "%YAML" && !shines.Contains(path)) binary = true; // pictures always are
                entries.Add(new Entry { Guid = AssetDatabase.AssetPathToGUID(path), Path = folder + "/" + Unique(Path.GetFileName(path), names), Asset = bytes, Meta = File.ReadAllBytes(file + ".meta") });
            }
            if (binary) return "Nothing was saved. This project stores its files as binary. Set Edit > Project Settings > Editor > Asset Serialization to Force Text, then try again.";

            // These stay in their own folders, because shaders find their include files by path.
            foreach (string path in kept.Where(p => !entries.Any(e => e.Guid == AssetDatabase.AssetPathToGUID(p))))
                entries.Add(new Entry { Guid = AssetDatabase.AssetPathToGUID(path), Path = path, Asset = File.ReadAllBytes(path), Meta = File.ReadAllBytes(path + ".meta") });

            int buttons, values;
            string menu = Menu(avatar, out buttons, out values);
            if (menu != null)
            {
                string menuPath = folder + "/" + Unique("VRChat menu.txt", names), menuGuid = Hash(menuPath);
                entries.Add(new Entry { Guid = menuGuid, Path = menuPath, Asset = Encoding.UTF8.GetBytes(menu), Meta = TextMeta(menuGuid) });
            }

            if (physBones != null)
            {
                // VRC Avatar Refab looks for a file with this name beside Toggles.json.
                string physPath = folder + "/" + Unique("PhysBones.json", names), physGuid = Hash(physPath);
                entries.Add(new Entry { Guid = physGuid, Path = physPath, Asset = Encoding.UTF8.GetBytes(physBones), Meta = TextMeta(physGuid) });
            }

            string manifestPath = folder + "/" + Unique("Toggles.json", names);
            string manifestGuid = Hash(manifestPath);
            entries.Add(new Entry
            {
                Guid = manifestGuid, Path = manifestPath, Asset = Encoding.UTF8.GetBytes(JsonUtility.ToJson(manifest, true)),
                Meta = TextMeta(manifestGuid)
            });

            string target = EditorUtility.SaveFilePanel("Save the animator for Somnium", "", avatar.name + " Animator", "unitypackage");
            if (string.IsNullOrEmpty(target)) return "";
            using (var stream = File.Create(target)) Write(stream, entries);
            AddHelper(avatar, materials);

            string text = "Saved the animator " + controller.name + " with " + (entries.Count - (physBones != null ? 3 : 2)) + " other files to\n" + target + "\n\n";
            if (materials.Count > 0)
                text += "Its animations use " + materials.Count + " materials, so " + avatar.name + " now has a small invisible object called " + HelperName +
                        " that wears them. Leave it there and do step 3 now, also if you exported the avatar before. You can delete the object after that.\n\n";
            text += menu != null ? "From VRChat's menu: " + buttons + " buttons and " + values + " starting values.\n\n"
                : "No VRChat menu or starting values were found on this avatar, so its clothes may start switched off in Somnium. If it does have a menu, export from the finished copy.\n\n";
            if (shines.Count > 0)
                text += "The package also has the cubemaps and matcaps of the avatar's shiny materials (" + shines.Count + "). The toolkit puts back any that are missing when you connect the toggles.\n\n";
            if (manifest.Kept.Count > 0)
                text += "These materials use a special shader that Somnium's converter can't copy, so the package has the originals: " + string.Join(", ", manifest.Kept.Select(m => m.Name)) + ".\n\n";
            text += "In your Somnium project, import the avatar with the Avatar Converter, open the saved package, then open VRC Avatar Refab and use Quick setup.";
            if (skipped.Count > 0) text += "\n\nLeft out, because they are inside a model or are not normal files: " + string.Join(", ", skipped.Take(10)) + (skipped.Count > 10 ? " and " + (skipped.Count - 10) + " more" : "") + ".";
            return text;
        }

        static List<Material> AnimatedMaterials(AnimatorController controller)
        {
            var found = new List<Material>();
            foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    foreach (var key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                    {
                        var material = key.value as Material;
                        if (material != null && !found.Contains(material)) found.Add(material);
                    }
            return found;
        }

        // Shaders that the converter knows how to translate. The toolkit has the same list in AnimatorConnect.cs.
        static readonly System.Text.RegularExpressions.Regex Known =
            new System.Text.RegularExpressions.Regex("poiyomi|liltoon|^Standard|^VRChat/|^Universal Render Pipeline/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly System.Text.RegularExpressions.Regex Include = new System.Text.RegularExpressions.Regex("^[ \\t]*#include(?:_with_pragmas)?[ \\t]+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.Multiline);

        // Lists the materials with a special shader that also draws in URP, and returns the files they need.
        static List<string> Kept(GameObject avatar, List<Material> animated, List<MaterialId> kept)
        {
            var files = new List<string>();
            foreach (var material in avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Concat(animated).Where(m => m != null && m.shader != null).Distinct())
            {
                var needed = IsKnown(material) ? null : FilesOf(material);
                if (needed == null) continue;
                string guid;
                long id;
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out guid, out id)) continue;
                kept.Add(new MaterialId { Guid = guid, Id = id, Name = material.name });
                files.AddRange(needed.Where(p => !files.Contains(p)));
            }
            return files;
        }

        internal static bool IsKnown(Material material)
        {
            return Known.IsMatch(material.shader.name);
        }

        // The files that a material with a special shader needs, or null when it can't go along.
        internal static List<string> FilesOf(Material material)
        {
            string path = AssetDatabase.GetAssetPath(material), shader = AssetDatabase.GetAssetPath(material.shader);
            if (!DrawsInUrp(material.shader) || !path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) || !shader.StartsWith("Assets/", StringComparison.Ordinal)) return null;
            var needed = AssetDatabase.GetDependencies(path, true).Where(p => !p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
            AddIncludes(shader, needed);
            // Files that are part of a package can't travel alone.
            return needed.All(p => p.StartsWith("Assets/", StringComparison.Ordinal) && File.Exists(p) && File.Exists(p + ".meta")) ? needed : null;
        }

        // Every material the avatar wears or can switch to.
        internal static List<Material> AllMaterials(GameObject avatar, AnimatorController controller)
        {
            return avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Concat(controller != null ? AnimatedMaterials(controller) : new List<Material>())
                .Where(m => m != null && m.shader != null).Distinct().ToList();
        }

        internal static bool HasShine(Material material)
        {
            return Shines(new[] { material }, new List<Slot>()).Count > 0;
        }

        // URP draws passes without a light mode, which most unlit effect shaders use. It skips the ones made for Unity's older lighting.
        static bool DrawsInUrp(Shader shader)
        {
            var tag = new UnityEngine.Rendering.ShaderTagId("LightMode");
            for (int i = 0; i < shader.passCount; i++)
            {
                string mode = shader.FindPassTagValue(i, tag).name;
                if (string.IsNullOrEmpty(mode) || mode == "SRPDefaultUnlit" || mode.StartsWith("UniversalForward", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static void AddIncludes(string path, List<string> files)
        {
            if (!File.Exists(path)) return;
            foreach (System.Text.RegularExpressions.Match match in Include.Matches(File.ReadAllText(path)))
            {
                string name = match.Groups[1].Value;
                string file = name.StartsWith("Assets/", StringComparison.Ordinal) ? name : Normal(Path.GetDirectoryName(path) + "/" + name);
                if (!File.Exists(file) || files.Contains(file)) continue; // Unity's own, such as UnityCG.cginc
                files.Add(file);
                AddIncludes(file, files);
            }
        }

        // "Assets/A/../B.cginc" to "Assets/B.cginc".
        static string Normal(string path)
        {
            var parts = new List<string>();
            foreach (string part in path.Replace('\\', '/').Split('/'))
            {
                if (part == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                else if (part != "." && part.Length > 0) parts.Add(part);
            }
            return string.Join("/", parts);
        }

        static List<Look> Looks(GameObject avatar, List<Material> animated)
        {
            return avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Concat(animated).Where(m => m != null && m.shader != null).Distinct()
                .Select(m => new Look { Material = m.name, Shader = m.shader.name, Pictures = m.GetTexturePropertyNames().Where(p => m.GetTexture(p) != null).ToList(), ProEffects = ProEffects(m) }).ToList();
        }

        // Poiyomi's switches that the Pro shader has and the free one doesn't. Compared for versions 9.3, 10 and 11.
        static readonly Dictionary<string, string> ProSwitches = new Dictionary<string, string>
        {
            { "_SSAOEnabled", "ambient occlusion" }, { "_ContactShadowsEnabled", "contact shadows" }, { "_GT7ToneMapping", "GT7 tone mapping" },
            { "_ConstellationEnable", "constellation" }, { "_EnableSquish", "squish" }
        };

        // Kinds of the Pro shader that the free one doesn't come in.
        static readonly System.Text.RegularExpressions.Regex ProKind = new System.Text.RegularExpressions.Regex(
            @"Poiyomi Pro[^/]*?(Fur|Geometric Dissolve|Geom|ShatterWave|Tessellated|Wireframe|Particle|Projection|Triple Outline)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static List<string> ProEffects(Material material)
        {
            var effects = new List<string>();
            string shader = material.shader.name; // a locked shader still has the original name in its own
            if (shader.IndexOf("poiyomi pro", StringComparison.OrdinalIgnoreCase) < 0) return effects;
            var kind = ProKind.Match(shader);
            if (kind.Success) effects.Add(kind.Groups[1].Value);
            effects.AddRange(ProSwitches.Where(s => material.HasProperty(s.Key) && material.GetFloat(s.Key) > 0.5f).Select(s => s.Value));
            if (effects.Count == 0 && System.Text.RegularExpressions.Regex.IsMatch(shader, @"[ /][78]\.\d")) effects.Add("old Pro version, so not checked");
            return effects;
        }

        // Poiyomi's marks for the settings that the animations move. Somnium's converter drops them.
        static List<Fade> Fades(IEnumerable<Material> materials, AnimatorController controller)
        {
            var moved = controller.animationClips.Where(c => c != null).Distinct().SelectMany(c => AnimationUtility.GetCurveBindings(c)).Select(b => b.propertyName)
                .Where(p => p.StartsWith("material.", StringComparison.Ordinal))
                .Select(p => System.Text.RegularExpressions.Regex.Replace(p.Substring("material.".Length), @"\.[rgbaxyzw]$", "")).Distinct().ToList();
            var fades = new List<Fade>();
            foreach (var material in materials)
            {
                string suffix = Suffix(material.GetTag("thry_rename_suffix", false, material.name));
                foreach (string property in moved)
                {
                    if (material.GetTag(property + "Animated", false, "") == "1")
                        fades.Add(new Fade { Material = material.name, Setting = property, Value = "1", Suffix = "" });
                    if (!property.EndsWith("_" + suffix, StringComparison.Ordinal)) continue;
                    string setting = property.Substring(0, property.Length - suffix.Length - 1);
                    if (material.GetTag(setting + "Animated", false, "") == "2")
                        fades.Add(new Fade { Material = material.name, Setting = setting, Value = "2", Suffix = suffix });
                }
            }
            return fades;
        }

        // Poiyomi writes a material's name this way behind a renamed setting.
        static string Suffix(string name)
        {
            return string.Concat(Encoding.UTF8.GetBytes(name.Trim().Replace(" ", "")).Select(b =>
                b >= 48 && b <= 57 || b >= 65 && b <= 90 || b >= 97 && b <= 122 || b == 95 ? ((char)b).ToString() : b.ToString("X2")));
        }

        // The matcap pictures themselves. Their masks and normal maps are ordinary textures.
        static readonly System.Text.RegularExpressions.Regex Matcap = new System.Text.RegularExpressions.Regex("^_Matcap[2-4]?$");

        // Lists every material slot that holds a cubemap or matcap, and returns the files.
        static List<string> Shines(IEnumerable<Material> materials, List<Slot> slots)
        {
            var paths = new List<string>();
            foreach (var material in materials)
                foreach (string property in material.GetTexturePropertyNames())
                {
                    var texture = material.GetTexture(property);
                    bool matcap = Matcap.IsMatch(property);
                    if (!matcap && !(texture is Cubemap) && !(texture is Texture2DArray)) continue; // an array holds the pictures of a flipbook
                    string toggle = matcap ? property + "Enable" : property + "Enabled"; // Poiyomi's switch for this part
                    if (material.HasProperty(toggle) && material.GetFloat(toggle) < 0.5f) continue;
                    string path = texture != null ? AssetDatabase.GetAssetPath(texture) : "";
                    if (path.Length == 0 || !File.Exists(Path.GetFullPath(path) + ".meta")) continue; // Unity's own, or made by a script
                    slots.Add(new Slot { Material = material.name, Property = property, Texture = AssetDatabase.AssetPathToGUID(path) });
                    if (!paths.Contains(path)) paths.Add(path);
                }
            return paths;
        }

        // The animator and everything it needs, except materials and scripts, plus VRChat's menus and parameters.
        static List<string> Files(GameObject avatar, AnimatorController controller, string source)
        {
            var roots = new List<string> { source };
            var descriptor = avatar.GetComponentsInChildren<MonoBehaviour>(true).FirstOrDefault(s => s != null && s.GetType().Name == "VRCAvatarDescriptor");
            if (descriptor != null)
            {
                var from = new SerializedObject(descriptor);
                foreach (string field in new[] { "expressionsMenu", "expressionParameters" })
                {
                    var property = from.FindProperty(field);
                    if (property != null && property.objectReferenceValue != null) roots.Add(AssetDatabase.GetAssetPath(property.objectReferenceValue));
                }
            }
            var clips = new HashSet<string>(controller.animationClips.Where(c => c != null).Select(AssetDatabase.GetAssetPath));
            return AssetDatabase.GetDependencies(roots.ToArray(), true).Where(p => p == source || clips.Contains(p) || IsWanted(AssetDatabase.GetMainAssetTypeAtPath(p)))
                .Distinct().OrderBy(p => p == source ? 0 : 1).ThenBy(p => p).ToList();
        }

        static byte[] TextMeta(string guid)
        {
            return Encoding.UTF8.GetBytes("fileFormatVersion: 2\nguid: " + guid + "\nTextScriptImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
        }

        // The avatar's menu buttons and starting values as text, or null when it has none. Tools such as VRCFury can keep these in files
        // that only open with their own scripts, so the values are read through Unity. The layout is that of VRChat's files, which the toolkit reads too.
        static string Menu(GameObject avatar, out int buttons, out int values)
        {
            buttons = values = 0;
            var descriptor = avatar.GetComponentsInChildren<MonoBehaviour>(true).FirstOrDefault(s => s != null && s.GetType().Name == "VRCAvatarDescriptor");
            if (descriptor == null) return null;
            var from = new SerializedObject(descriptor);
            var menu = from.FindProperty("expressionsMenu");
            var list = from.FindProperty("expressionParameters");
            var text = new StringBuilder("VRChat menu and starting values, for VRC Avatar Refab\n  controls:\n");
            var open = new Queue<UnityEngine.Object>();
            var seen = new HashSet<UnityEngine.Object>();
            if (menu != null && menu.objectReferenceValue != null) open.Enqueue(menu.objectReferenceValue);
            while (open.Count > 0)
            {
                var page = open.Dequeue();
                if (!seen.Add(page)) continue; // menus can lead back to each other
                var controls = new SerializedObject(page).FindProperty("controls");
                for (int i = 0; controls != null && i < controls.arraySize; i++)
                {
                    var control = controls.GetArrayElementAtIndex(i);
                    var sub = control.FindPropertyRelative("subMenu");
                    if (sub != null && sub.objectReferenceValue != null) open.Enqueue(sub.objectReferenceValue);
                    text.Append("  - name: " + Quote(control.FindPropertyRelative("name")) + "\n    type: " + control.FindPropertyRelative("type").intValue +
                                "\n    parameter:\n      name: " + Quote(control.FindPropertyRelative("parameter.name")) + "\n    value: " + Number(control.FindPropertyRelative("value")) + "\n    subParameters:\n");
                    var others = control.FindPropertyRelative("subParameters");
                    for (int j = 0; others != null && j < others.arraySize; j++) text.Append("    - name: " + Quote(others.GetArrayElementAtIndex(j).FindPropertyRelative("name")) + "\n");
                    buttons++;
                }
            }
            text.Append("  parameters:\n");
            var parameters = list != null && list.objectReferenceValue != null ? new SerializedObject(list.objectReferenceValue).FindProperty("parameters") : null;
            for (int i = 0; parameters != null && i < parameters.arraySize; i++)
            {
                var parameter = parameters.GetArrayElementAtIndex(i);
                text.Append("  - name: " + Quote(parameter.FindPropertyRelative("name")) + "\n    valueType: " + parameter.FindPropertyRelative("valueType").intValue +
                            "\n    defaultValue: " + Number(parameter.FindPropertyRelative("defaultValue")) + "\n");
                values++;
            }
            return buttons + values > 0 ? text.ToString() : null;
        }

        static string Quote(SerializedProperty name)
        {
            string text = name != null ? name.stringValue : "";
            return "'" + text.Replace("\r", "").Replace("\n", " ").Replace("'", "''") + "'";
        }

        static string Number(SerializedProperty number)
        {
            return (number != null ? number.floatValue : 0f).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }

        static bool IsWanted(Type type)
        {
            if (type == null) return false;
            return type == typeof(AnimatorController) || type == typeof(AnimationClip) || type == typeof(BlendTree) || type == typeof(AvatarMask) ||
                   type.Name == "VRCExpressionsMenu" || type.Name == "VRCExpressionParameters";
        }

        static bool IsModel(string path)
        {
            return AssetImporter.GetAtPath(path) is ModelImporter;
        }

        static void AddHelper(GameObject avatar, List<Material> materials)
        {
            foreach (var old in avatar.transform.Cast<Transform>().Where(t => t.name == HelperName).ToList()) Undo.DestroyObjectImmediate(old.gameObject);
            if (materials.Count == 0) return;
            // One triangle without a size for each material, so nothing can be seen.
            var mesh = new Mesh { name = HelperName, vertices = new Vector3[3], normals = new[] { Vector3.up, Vector3.up, Vector3.up }, uv = new Vector2[3], subMeshCount = materials.Count };
            for (int i = 0; i < materials.Count; i++) mesh.SetTriangles(new[] { 0, 1, 2 }, i);
            var helper = new GameObject(HelperName, typeof(MeshFilter), typeof(MeshRenderer));
            Undo.RegisterCreatedObjectUndo(helper, "Add " + HelperName);
            helper.transform.SetParent(avatar.transform, false);
            helper.GetComponent<MeshFilter>().sharedMesh = mesh;
            helper.GetComponent<MeshRenderer>().sharedMaterials = materials.ToArray();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(avatar.scene);
        }

        static string Unique(string name, HashSet<string> used)
        {
            string result = name;
            for (int i = 2; !used.Add(result); i++) result = Path.GetFileNameWithoutExtension(name) + " " + i + Path.GetExtension(name);
            return result;
        }

        static string Hash(string text)
        {
            using (var md5 = MD5.Create()) return string.Concat(md5.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2")));
        }

        // A .unitypackage is a zipped tar file with one folder per asset, named after the asset's id.
        internal static void Write(Stream target, List<Entry> entries)
        {
            using (var zip = new GZipStream(target, System.IO.Compression.CompressionLevel.Optimal, true))
            {
                foreach (var entry in entries)
                {
                    WriteRecord(zip, entry.Guid, null);
                    WriteRecord(zip, entry.Guid + "/asset", entry.Asset);
                    WriteRecord(zip, entry.Guid + "/asset.meta", entry.Meta);
                    WriteRecord(zip, entry.Guid + "/pathname", Encoding.UTF8.GetBytes(entry.Path));
                }
                zip.Write(new byte[1024], 0, 1024);
            }
        }

        // Pass null as data for a folder.
        static void WriteRecord(Stream target, string name, byte[] data)
        {
            var header = new byte[512];
            Action<string, int> put = (text, at) => Encoding.ASCII.GetBytes(text, 0, text.Length, header, at);
            put(name, 0);
            put("0000777\0", 100);
            put("0000000\0", 108);
            put("0000000\0", 116);
            put(Convert.ToString(data == null ? 0 : data.Length, 8).PadLeft(11, '0') + "\0", 124);
            put(Convert.ToString(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 8).PadLeft(11, '0') + "\0", 136);
            put("        ", 148);
            put(data == null ? "5" : "0", 156);
            put("ustar\0" + "00", 257);
            put(Convert.ToString(header.Sum(b => (int)b), 8).PadLeft(6, '0') + "\0 ", 148);
            target.Write(header, 0, 512);
            if (data == null) return;
            target.Write(data, 0, data.Length);
            int rest = data.Length % 512;
            if (rest > 0) target.Write(new byte[512 - rest], 0, 512 - rest);
        }
    }
}
