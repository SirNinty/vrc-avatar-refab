// Part of step 9 of VRC Avatar Refab: makes single pictures larger or smaller.
//
// Somnium's converter can shrink pictures to fit the memory limit. Fine bumps, such as leather grain or fabric weave,
// are the first thing to disappear. This makes single pictures larger again and shows what each one costs. An avatar that is
// over the limit can save memory the same way, by making pictures smaller that nobody sees up close.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    [Serializable]
    class PictureSizes
    {
        class Picture
        {
            public string Path, Kind, Materials;
            public int Order, Now, Next, Full;
            public double Size; // MB now. One size up is four times as much, one size down a quarter.
            public double Area; // square metres of the avatar that it covers
            public bool Fixed; // can't be resized here, such as a cubemap
            public bool Worn;
            public bool Behind; // a normal map that is smaller than the color picture of the same material
        }

        // A picture that was made larger here, and the size it had before.
        [Serializable]
        class Change
        {
            public string Path = "";
            public int Before;
        }

        [SerializeField] bool open;
        [SerializeField] int mode; // 0 sharpen, 1 save memory
        [SerializeField] List<Change> changes = new List<Change>();
        [NonSerialized] List<Picture> pictures; // null means not read yet
        [NonSerialized] Dictionary<Picture, int> plan; // suggested smaller sizes, null means no suggestion
        const double Spare = 5; // MB to stay under the limit, because Somnium counts slightly differently
        GameObject seen;
        double worn;
        string problem = "";
        Vector2 scroll;

        public void Draw(GameObject avatar, AnimatorController controller, string limit)
        {
            open = EditorGUILayout.Foldout(open, "Picture sizes (to sharpen a picture, or if the texture memory is over the limit)", true, EditorStyles.foldoutHeader);
            if (!open) return;
            if (seen != avatar) pictures = null;
            mode = GUILayout.Toolbar(mode, new[] { "Sharpen pictures", "Save memory" });
            if (mode == 1) ToolPage.Box("Lists the avatar's pictures, the biggest first. Making one a step smaller saves three quarters of its memory. Start with small things, such as straps, cards and props, and keep the face and body sharp. Normal maps hold the fine bumps, so shrink those last.", MessageType.Info);
            else ToolPage.Box("Lists the pictures that are smaller here than in their file, for example because Somnium's converter shrank them. " +
                                    "If leather, fabric or metal looks too smooth, enlarge its normal map first: that is the picture with the fine bumps, and it often makes more difference than the color. Every step up takes four times the memory, so only do it for what people see up close.", MessageType.Info);
            using (new EditorGUI.DisabledScope(avatar == null || Application.isPlaying))
                if (GUILayout.Button(pictures == null ? "List the pictures" : "Refresh the list", GUILayout.Height(24)))
                    EditorApplication.delayCall += () => Read(avatar, controller);
            if (Application.isPlaying) ToolPage.Box("Leave Play mode first.", MessageType.Warning);
            else if (avatar == null) ToolPage.GrayedOut("pick your avatar at the top of the window.");
            if (problem.Length > 0) ToolPage.Box(problem, MessageType.Warning);
            if (pictures == null) { EditorGUILayout.Space(); return; }

            double most;
            if (double.TryParse(limit, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out most))
                (worn > most ? ToolPage.Verdict.Yellow("The pictures use more memory than Somnium allows. Make some smaller under Save memory.")
                    : ToolPage.Verdict.Green("OK to skip: the pictures fit in the texture memory.")).Draw();
            EditorGUILayout.LabelField("Texture memory now: about " + worn.ToString("0.0") + " MB of " + (limit.Length > 0 ? limit : "?") +
                                       ". Somnium's own check has the final say.", ToolPage.TitleStyle);
            DrawCosts(most);
            if (mode == 1 && most > 0) DrawPlan(avatar, controller, most);
            var shown = mode == 1 ? pictures.Where(p => p.Worn || changes.Any(c => c.Path == p.Path)).OrderByDescending(p => p.Size).ThenBy(p => p.Path).ToList()
                : pictures.Where(p => !p.Fixed && (p.Next > p.Now || changes.Any(c => c.Path == p.Path))).ToList();
            if (shown.Count == 0) EditorGUILayout.LabelField(mode == 1 ? "No pictures found." : "Every picture already has its full size.");
            scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(Mathf.Min(300, 26 + shown.Count * 32)));
            foreach (var picture in shown)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(picture.Kind, GUILayout.Width(60));
                    if (GUILayout.Button(new GUIContent(Path.GetFileNameWithoutExtension(picture.Path), picture.Path), EditorStyles.linkLabel, GUILayout.Width(200)))
                        EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(picture.Path));
                    GUILayout.Label(new GUIContent(picture.Materials, picture.Materials), EditorStyles.wordWrappedMiniLabel, GUILayout.Width(130));
                    GUILayout.Label(new GUIContent(Short(picture.Now) + " of " + Short(picture.Full), picture.Now + " of " + picture.Full + " pixels"), GUILayout.Width(80));
                    using (new EditorGUI.DisabledScope(Application.isPlaying))
                    {
                        if (picture.Fixed) GUILayout.Label(picture.Size.ToString("0.0") + " MB, can't be resized here", GUILayout.Width(190));
                        else
                        {
                            var sizes = Sizes(picture, mode == 1);
                            int at = sizes.IndexOf(picture.Now);
                            int picked = EditorGUILayout.Popup(at, sizes.Select(s => new GUIContent(Short(s) + ": " + Cost(picture, s).ToString("0.0") + " MB" + (s == picture.Now ? ", now" : ""))).ToArray(), GUILayout.Width(190));
                            if (picked != at) EditorApplication.delayCall += () => Resize(picture, sizes[picked], avatar, controller);
                        }
                        if (mode == 0) GUILayout.Label(!picture.Worn ? "Only used after a color change" : picture.Behind ? "Try this first: smaller than its color picture" : "", EditorStyles.wordWrappedMiniLabel, GUILayout.Width(150));
                        var change = changes.FirstOrDefault(c => c.Path == picture.Path);
                        if (change != null && GUILayout.Button("Back to " + change.Before, GUILayout.Width(110))) EditorApplication.delayCall += () => Resize(picture, change.Before, avatar, controller);
                    }
                    GUILayout.FlexibleSpace();
                }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.Space();
        }

        // Somebody chose to make this one sharper, so a suggestion must not undo that.
        bool Enlarged(Picture picture)
        {
            return changes.Any(c => c.Path == picture.Path && c.Before < picture.Now);
        }

        void DrawPlan(GameObject avatar, AnimatorController controller, double most)
        {
            if (plan == null)
            {
                if (worn <= most) return;
                using (new EditorGUI.DisabledScope(Application.isPlaying))
                    if (GUILayout.Button(new GUIContent("Suggest what to make smaller", "Picks pictures on small parts first, and shine, shadow and mask pictures before colors and normal maps."), GUILayout.Height(24)))
                        plan = Suggest(pictures.Where(p => !Enlarged(p)).ToList(), worn, most - Spare);
                return;
            }
            double after = worn - plan.Sum(p => p.Key.Size - Cost(p.Key, p.Value));
            ToolPage.Box("Suggestion, nothing is changed yet. Texture memory after this: about " + after.ToString("0.0") + " MB.\n" +
                         string.Join("\n", plan.OrderBy(p => p.Key.Materials).Select(p => "  " + Path.GetFileNameWithoutExtension(p.Key.Path) + " (" + p.Key.Materials + "): " + Short(p.Key.Now) + " > " + Short(p.Value))) +
                         (pictures.Any(Enlarged) ? "\nLeft alone, because you enlarged them here: " + string.Join(", ", pictures.Where(Enlarged).Select(p => Path.GetFileNameWithoutExtension(p.Path))) + "." : ""), MessageType.Info);
            if (after > most) ToolPage.Box("This alone is not enough. Making more pictures smaller would show on the avatar, so choose the rest yourself in the list below.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(Application.isPlaying || plan.Count == 0))
                    if (GUILayout.Button("Make these smaller", GUILayout.Height(24)))
                    {
                        var chosen = plan;
                        EditorApplication.delayCall += () => ResizeAll(chosen, avatar, controller);
                    }
                if (GUILayout.Button("Cancel", GUILayout.Height(24), GUILayout.Width(90))) plan = null;
            }
        }

        // Takes the picture with the most pixels for the space it covers, makes it a step smaller, and repeats until everything fits.
        static Dictionary<Picture, int> Suggest(List<Picture> pictures, double total, double goal)
        {
            var sizes = new Dictionary<Picture, int>();
            Func<Picture, int> size = p => { int s; return sizes.TryGetValue(p, out s) ? s : p.Now; };
            var open = pictures.Where(p => p.Worn && !p.Fixed && p.Area > 0).ToList();
            while (total > goal)
            {
                // Shine, shadow and mask pictures can lose detail before anyone sees it. Below 256 everything gets blurry.
                Picture next = open.Where(p => size(p) > (p.Order == 3 || p.Order == 2 ? 256 : 512) && Cost(p, size(p)) > 0.3)
                    .OrderByDescending(p => (double)size(p) * size(p) / Math.Max(p.Area, 0.0001) * (p.Order >= 2 ? 6 : 1)).FirstOrDefault();
                if (next == null) break;
                int smaller = size(next) / 2;
                total -= Cost(next, size(next)) - Cost(next, smaller);
                sizes[next] = smaller;
            }
            return sizes;
        }

        void ResizeAll(Dictionary<Picture, int> sizes, GameObject avatar, AnimatorController controller)
        {
            if (Application.isPlaying) return;
            var problems = new List<string>();
            int done = 0;
            try
            {
                foreach (var item in sizes)
                {
                    EditorUtility.DisplayProgressBar("Making pictures smaller", Path.GetFileName(item.Key.Path), (float)done++ / sizes.Count);
                    SetSize(item.Key, item.Value);
                    if (problem.Length > 0) problems.Add(problem);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            problem = string.Join("\n", problems);
            Read(avatar, controller);
            if (EditorWindow.HasOpenInstances<ToolkitWindow>()) EditorWindow.GetWindow<ToolkitWindow>().Repaint();
        }

        // For Quick setup. Returns null when the pictures already fit.
        internal ToolPage.Outcome Auto(GameObject avatar, AnimatorController controller, double most)
        {
            Read(avatar, controller);
            if (worn <= most) return null;
            double before = worn;
            var smaller = Suggest(pictures.Where(p => !Enlarged(p)).ToList(), worn, most - Spare);
            string list = string.Join("\n", smaller.OrderBy(p => p.Key.Materials).Select(p => Path.GetFileNameWithoutExtension(p.Key.Path) + " (" + p.Key.Materials + "): " + Short(p.Key.Now) + " > " + Short(p.Value)));
            if (smaller.Count > 0) ResizeAll(smaller, avatar, controller);
            string text = "Made " + smaller.Count + (smaller.Count == 1 ? " picture" : " pictures") + " smaller, from " + before.ToString("0") + " to " + worn.ToString("0") + " MB of texture memory.";
            if (problem.Length > 0) list += "\n" + problem;
            return worn <= most && problem.Length == 0 ? ToolPage.Outcome.Done(text, list)
                : ToolPage.Outcome.Check(text + (worn > most ? " That is still over the limit of " + most + ". Making more of them smaller would show, so choose the rest yourself in step 9, under Picture sizes." : " Some kept their size."), list);
        }

        // How much of the avatar each material covers.
        static Dictionary<Material, double> Areas(GameObject avatar)
        {
            var areas = new Dictionary<Material, double>();
            var baked = new Mesh();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var skinned = renderer as SkinnedMeshRenderer;
                var filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = skinned != null ? skinned.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                if (skinned != null) skinned.BakeMesh(baked, true);
                else if (!mesh.isReadable) continue;
                Matrix4x4 matrix = renderer.transform.localToWorldMatrix;
                Vector3[] points = (skinned != null ? baked.vertices : mesh.vertices).Select(v => matrix.MultiplyPoint3x4(v)).ToArray();
                Material[] materials = renderer.sharedMaterials;
                for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
                {
                    if (materials[sub] == null || mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    int[] triangles = (skinned != null ? baked : mesh).GetTriangles(sub, true);
                    double area = 0;
                    for (int i = 0; i < triangles.Length; i += 3)
                        area += Vector3.Cross(points[triangles[i + 1]] - points[triangles[i]], points[triangles[i + 2]] - points[triangles[i]]).magnitude / 2;
                    double known;
                    areas.TryGetValue(materials[sub], out known);
                    areas[materials[sub]] = known + area;
                }
            }
            UnityEngine.Object.DestroyImmediate(baked);
            return areas;
        }

        // The usual names: 1K is 1024 pixels, 2K is 2048 and 4K is 4096.
        static string Short(int size)
        {
            return size >= 1024 && size % 1024 == 0 ? size / 1024 + "K" : size.ToString();
        }

        static double Cost(Picture picture, int size)
        {
            double steps = (double)size / picture.Now;
            return picture.Size * steps * steps;
        }

        // From large to small, with the size it has now.
        static List<int> Sizes(Picture picture, bool smaller)
        {
            var sizes = new List<int>();
            for (int size = smaller ? picture.Now : picture.Full; size >= (smaller ? Mathf.Min(64, picture.Now) : picture.Now); size /= 2) sizes.Add(size);
            return sizes;
        }

        // What pictures cost in general. Unity uses 1 byte per pixel, or half when a picture has no transparency, and a third more for the smaller copies it shows from a distance.
        void DrawCosts(double most)
        {
            double left = most - worn;
            EditorGUILayout.Space();
            Row("Size", "Normal map, or with transparency", "Color without transparency", most > 0 ? "Room left for" : "", EditorStyles.boldLabel);
            foreach (int size in new[] { 1024, 2048, 4096 })
            {
                double cost = size / 1024.0 * size / 1024.0 * 4 / 3;
                Row(Short(size) + " (" + size + ")", "about " + cost.ToString("0.0") + " MB each", "about " + (cost / 2).ToString("0.0") + " MB each",
                    most <= 0 ? "" : left < cost / 2 ? "none" : Mathf.FloorToInt((float)(left / cost)) + " to " + Mathf.FloorToInt((float)(left / cost * 2)) + " more", EditorStyles.label);
            }
            EditorGUILayout.LabelField("2K is enough for most things, such as the face, body and main clothes. 1K or less does for small items. Use 4K only for something big that people see up close.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();
        }

        static void Row(string size, string clear, string solid, string room, GUIStyle style)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(size, style, GUILayout.Width(80));
                GUILayout.Label(clear, style, GUILayout.Width(210));
                GUILayout.Label(solid, style, GUILayout.Width(180));
                GUILayout.Label(room, style, GUILayout.Width(110));
                GUILayout.FlexibleSpace();
            }
        }

        void Read(GameObject avatar, AnimatorController controller)
        {
            if (avatar == null) return;
            seen = avatar;
            plan = null;
            var areas = Areas(avatar);
            var now = new HashSet<Material>(avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null));
            var all = new HashSet<Material>(now);
            if (controller != null)
                foreach (var clip in controller.animationClips.Distinct())
                    foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                        all.UnionWith(AnimationUtility.GetObjectReferenceCurve(clip, binding).Select(k => k.value as Material).Where(m => m != null));

            var found = new Dictionary<string, Picture>();
            var counted = new HashSet<Texture>();
            foreach (var material in all)
                foreach (string property in material.GetTexturePropertyNames())
                {
                    var texture = material.GetTexture(property);
                    if (texture == null) continue;
                    if (now.Contains(material)) counted.Add(texture);
                    string path = AssetDatabase.GetAssetPath(texture);
                    // The shader's own pictures, such as ramps, are not part of the avatar's look.
                    if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.IndexOf("poiyomi", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    Picture picture;
                    if (!found.TryGetValue(path, out picture))
                    {
                        picture = Measure(path, texture);
                        if (picture == null) continue;
                        found.Add(path, picture);
                    }
                    if (now.Contains(material)) picture.Worn = true;
                    double area;
                    if (areas.TryGetValue(material, out area) && (picture.Materials == null || !picture.Materials.Split(new[] { ", " }, StringSplitOptions.None).Contains(material.name))) picture.Area += area;
                    int order = property == "_BumpMap" ? 0 : property == "_MainTex" ? 1 : 2;
                    if (order < picture.Order) picture.Order = order;
                    if (picture.Materials == null) picture.Materials = material.name;
                    else if (!picture.Materials.Split(new[] { ", " }, StringSplitOptions.None).Contains(material.name)) picture.Materials += ", " + material.name;
                }
            foreach (var material in all)
            {
                Picture normal = Of(found, material, "_BumpMap"), color = Of(found, material, "_MainTex");
                if (normal != null && color != null && normal != color && !normal.Fixed && normal.Now < color.Now && normal.Next > normal.Now) normal.Behind = true;
            }
            foreach (var picture in found.Values) picture.Kind = picture.Order == 0 ? "Normal" : picture.Order == 1 ? "Color" : "Other";
            pictures = found.Values.OrderBy(p => p.Order).ThenByDescending(p => p.Worn).ThenByDescending(p => p.Behind).ThenBy(p => p.Path).ToList();
            worn = counted.Sum(t => ValidatePage.TextureBytes(t)) / (1024.0 * 1024.0);
        }

        static Picture Of(Dictionary<string, Picture> found, Material material, string property)
        {
            var texture = material.HasProperty(property) ? material.GetTexture(property) : null;
            Picture picture;
            return texture != null && found.TryGetValue(AssetDatabase.GetAssetPath(texture), out picture) ? picture : null;
        }

        // The size of the picture in its file, rounded to a power of two. Gives 0 if Unity can't tell.
        internal static int FileSize(TextureImporter importer)
        {
            // Unity gave this method another name in some versions.
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var measure = typeof(TextureImporter).GetMethod("GetSourceTextureWidthAndHeight", any) ?? typeof(TextureImporter).GetMethod("GetWidthAndHeight", any);
            if (measure == null) return 0;
            var sides = new object[] { 0, 0 };
            measure.Invoke(importer, sides);
            return Mathf.Min(Mathf.ClosestPowerOfTwo(Mathf.Max((int)sides[0], (int)sides[1])), 8192);
        }

        static Picture Measure(string path, Texture texture)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            double megabytes = ValidatePage.TextureBytes(texture) / (1024.0 * 1024.0);
            var unchangeable = new Picture { Path = path, Order = 3, Now = texture.width, Next = texture.width, Full = texture.width, Size = megabytes, Fixed = true };
            if (importer == null || importer.textureShape != TextureImporterShape.Texture2D) return unchangeable;
            int size = Mathf.Max(texture.width, texture.height), full = FileSize(importer);
            if (full == 0) return unchangeable;
            // Somnium's textures are powers of two. Anything else is left alone.
            if (!Mathf.IsPowerOfTwo(size)) return unchangeable;
            int next = size < full ? size * 2 : size;
            return new Picture { Path = path, Order = importer.textureType == TextureImporterType.NormalMap ? 0 : 3, Now = size, Next = next, Full = Mathf.Max(full, size), Size = megabytes };
        }

        void Resize(Picture picture, int size, GameObject avatar, AnimatorController controller)
        {
            if (Application.isPlaying) return;
            SetSize(picture, size);
            Read(avatar, controller);
            if (EditorWindow.HasOpenInstances<ToolkitWindow>()) EditorWindow.GetWindow<ToolkitWindow>().Repaint();
        }

        void SetSize(Picture picture, int size)
        {
            problem = "";
            var importer = AssetImporter.GetAtPath(picture.Path) as TextureImporter;
            if (importer == null) return;
            importer.maxTextureSize = size;
            var desktop = importer.GetPlatformTextureSettings("Standalone");
            if (desktop.overridden)
            {
                desktop.maxTextureSize = size;
                importer.SetPlatformTextureSettings(desktop);
            }
            importer.SaveAndReimport();

            var texture = AssetDatabase.LoadAssetAtPath<Texture>(picture.Path);
            int result = texture == null ? 0 : Mathf.Max(texture.width, texture.height);
            problem = result == size ? "" : Path.GetFileName(picture.Path) + " stayed at " + result + ". Something in this project sets its size again when it's imported.";
            var change = changes.FirstOrDefault(c => c.Path == picture.Path);
            if (change == null && result != picture.Now) changes.Add(new Change { Path = picture.Path, Before = picture.Now });
            else if (change != null && change.Before == result) changes.Remove(change);
        }
    }
}
