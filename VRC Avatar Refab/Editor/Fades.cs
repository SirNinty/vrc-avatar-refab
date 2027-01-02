using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    // Sliders that fade a setting of a Poiyomi material, such as the darkness of sunglasses.
    // Locking a material bakes every setting that isn't marked as animated. A setting marked "renamed" also gets the
    // material's name behind it, like _Color_Glasses, and that name only exists while the material is locked.
    // Somnium's converter drops the marks, so without this the sliders do nothing.
    static class Fades
    {
        const string SuffixTag = "thry_rename_suffix"; // Poiyomi's own tag for a name other than the material's

        // A setting that a clip moves, without "material." and the color channel.
        internal struct Use
        {
            public string Path, Property;
        }

        public static bool IsLocked(Material material)
        {
            return material.shader != null && material.shader.name.StartsWith("Hidden/Locked/", StringComparison.Ordinal);
        }

        static bool CanLock(Material material)
        {
            return material != null && material.shader != null && material.HasProperty("_ShaderOptimizerEnabled");
        }

        // Leaves out the tiles, which the merge handles, and the _SPS_ settings, which VRCFury only uses in VRChat.
        // _ST is the position of a texture, and shares the texture's mark.
        public static IEnumerable<Use> Uses(IEnumerable<AnimationClip> clips)
        {
            return clips.SelectMany(c => AnimationUtility.GetCurveBindings(c)).Where(b => b.propertyName.StartsWith("material.", StringComparison.Ordinal))
                .Select(b => new Use { Path = b.path, Property = Regex.Replace(b.propertyName.Substring("material.".Length), @"(_ST)?\.[rgbaxyzw]$", "") })
                .Where(u => !u.Property.StartsWith("_UDIMDiscard", StringComparison.Ordinal) && !u.Property.StartsWith("_SPS_", StringComparison.Ordinal)).Distinct();
        }

        static string Letters(string name)
        {
            return Regex.Replace(name, "[^0-9A-Za-z]", "");
        }

        // Has its own mark, or the name of a setting that is marked as renamed in front.
        static bool IsMarked(Material material, string property)
        {
            if (material.GetTag(property + "Animated", false, "") != "") return true;
            for (int i = property.IndexOf('_', 1); i > 0; i = property.IndexOf('_', i + 1))
                if (material.GetTag(property.Substring(0, i) + "Animated", false, "") == "2") return true;
            return false;
        }

        // Splits _Color_Glasses into the setting _Color and the name Glasses, if that is this material's name.
        static bool Split(Material material, string property, out string setting, out string suffix)
        {
            string custom = material.GetTag(SuffixTag, false, "");
            for (int i = property.IndexOf('_', 1); i > 0; i = property.IndexOf('_', i + 1))
            {
                setting = property.Substring(0, i);
                suffix = property.Substring(i + 1);
                if (suffix.Length == 0) continue;
                // The converter changes "Len 1" to "Len_1", so only letters and numbers count.
                if (Letters(suffix) != Letters(custom.Length > 0 ? custom : material.name)) continue;
                if (IsLocked(material) || material.HasProperty(setting)) return true;
            }
            setting = suffix = null;
            return false;
        }

        // Whether this setting has the material's name behind it, so that it only moves this one.
        internal static bool IsNamed(Material material, string property)
        {
            string setting, suffix;
            return CanLock(material) && Split(material, property, out setting, out suffix);
        }

        static readonly Regex Lighting = new Regex(@"^_(Lighting\w*|PP\w+Multiplier)$");

        // How bright the avatar looks in the world's light. Such a slider moves every material of a mesh in the same way.
        public static bool IsLighting(string property)
        {
            return Lighting.IsMatch(property);
        }

        // The settings of this material that sliders move on this mesh. "own" gets the ones that only move this material.
        public static List<string> Sliders(Material material, string path, IEnumerable<Use> uses, List<string> own)
        {
            var shared = new List<string>();
            if (!CanLock(material)) return shared;
            foreach (Use use in uses.Where(u => u.Path == path))
            {
                string setting, suffix;
                if (Split(material, use.Property, out setting, out suffix)) own.Add(setting);
                else if (material.HasProperty(use.Property) && material.GetTag(use.Property + "Animated", false, "") == "1") shared.Add(use.Property);
            }
            return shared.Distinct().ToList();
        }

        // Puts missing marks back, and returns the materials that changed. Without "apply" it only returns the ones that would change. "unlock" gets called first with the locked ones that need it.
        // "unsure" gets the settings that a clip moves without a mark, which stop moving when the material is locked.
        public static List<Material> Repair(GameObject avatar, ICollection<AnimationClip> clips, Action<Material[]> unlock, List<string> unsure, bool apply = true)
        {
            var onPath = new Dictionary<string, HashSet<Material>>();
            foreach (AnimationClip clip in clips)
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    foreach (Material material in AnimationUtility.GetObjectReferenceCurve(clip, binding).Select(k => k.value).OfType<Material>())
                    {
                        if (!onPath.ContainsKey(binding.path)) onPath.Add(binding.path, new HashSet<Material>());
                        onPath[binding.path].Add(material);
                    }

            var marks = new List<KeyValuePair<Material, string[]>>(); // setting, name
            var renamed = new List<KeyValuePair<Material, string[]>>();
            foreach (Use use in Uses(clips))
            {
                Transform target = avatar.transform.Find(use.Path);
                Renderer renderer = target != null ? target.GetComponent<Renderer>() : null;
                if (renderer == null) continue;
                HashSet<Material> swapped;
                var materials = renderer.sharedMaterials.Concat(onPath.TryGetValue(use.Path, out swapped) ? swapped : new HashSet<Material>()).Where(CanLock).Distinct().ToList();
                bool plain = false, marked = false;
                foreach (Material material in materials)
                {
                    string setting, suffix;
                    if (IsLocked(material) && material.HasProperty(use.Property))
                    {
                        // A locked material lists settings that are baked in too. Only the mark tells that it still moves.
                        if (IsMarked(material, use.Property)) marked = true;
                        else plain = true;
                    }
                    else if (Split(material, use.Property, out setting, out suffix))
                    {
                        marked = true;
                        if (IsLocked(material) || material.GetTag(setting + "Animated", false, "") != "2" || material.GetTag(SuffixTag, false, material.name) != suffix)
                            marks.Add(new KeyValuePair<Material, string[]>(material, new[] { setting, suffix }));
                    }
                    else if (material.HasProperty(use.Property))
                    {
                        plain = true;
                        if (material.GetTag(use.Property + "Animated", false, "") != "") marked = true;
                    }
                }
                if (!plain && !marked && materials.Count == 1)
                {
                    // The material got another name on the way. It is the only one on this mesh, so it must be the one that is meant.
                    Material only = materials[0];
                    for (int i = use.Property.LastIndexOf('_'); i > 0; i = use.Property.LastIndexOf('_', i - 1))
                    {
                        string setting = use.Property.Substring(0, i), suffix = use.Property.Substring(i + 1);
                        if (suffix.Length == 0 || !only.HasProperty(setting)) continue;
                        renamed.Add(new KeyValuePair<Material, string[]>(only, new[] { setting, suffix }));
                        break;
                    }
                }
                if (plain && !marked) unsure.Add(use.Property + " on " + target.name);
            }

            // More than one name means that it's a combined material, which can't fade for just one of its parts.
            foreach (var material in renamed.GroupBy(m => m.Key))
                if (material.Concat(marks.Where(m => m.Key == material.Key)).Select(m => m.Value[1]).Distinct().Count() == 1) marks.AddRange(material);

            if (!apply) return marks.Where(m => IsLocked(m.Key) || m.Key.HasProperty(m.Value[0])).Select(m => m.Key).Distinct().ToList();
            Material[] locked = marks.Select(m => m.Key).Where(IsLocked).Distinct().ToArray();
            if (locked.Length > 0) unlock(locked);
            foreach (var mark in marks)
                if (!IsLocked(mark.Key) && mark.Key.HasProperty(mark.Value[0])) Mark(mark.Key, mark.Value[0], "2", mark.Value[1]);
            return marks.Select(m => m.Key).Where(m => !IsLocked(m)).Distinct().ToList();
        }

        public static void Mark(Material material, string setting, string value, string suffix)
        {
            Undo.RecordObject(material, "Mark animated settings");
            material.SetOverrideTag(setting + "Animated", value);
            if (value == "2") material.SetOverrideTag(SuffixTag, suffix);
            EditorUtility.SetDirty(material);
        }
    }
}
