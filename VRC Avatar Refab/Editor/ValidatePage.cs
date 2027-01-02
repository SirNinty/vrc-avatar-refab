// Step 9 of VRC Avatar Refab: check the avatar against the limits.
//
// It only reads the avatar and never changes it. Every limit can be edited in the window and is
// remembered on this computer. Leave a limit blank if you do not know it: the row shows the count only.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Profiling;

namespace SomniumAvatarToolkit
{
    public class ValidatePage : ToolPage
    {
        class Check
        {
            public string Name;
            public string DefaultLimit;
            public string Limit;
            public string Note = "";
            public double Value;
            public bool Counted;
            public string Key { get { return "SomniumValidator.Limit." + Name; } }
        }

        class Finding
        {
            public bool Problem;
            public string Text;
            public UnityEngine.Object Target;
            public UnityEngine.Object[] All; // when there is more than one to show
        }

        // From the avatar table in Somnium's documentation (Getting Started > Validation System) and its
        // Animations > Limits page, December 2026. The documentation lists 5 spring joints, but the SDK 3.2.2
        // window shows 10 joints, so that row uses the window's number.
        readonly List<Check> checks = new List<Check>
        {
            new Check { Name = "Triangles", DefaultLimit = "500000" },
            new Check { Name = "Meshes", DefaultLimit = "30" },
            new Check { Name = "Skinned meshes", DefaultLimit = "20" },
            new Check { Name = "Material slots", DefaultLimit = "40" },
            new Check { Name = "Texture memory (MB)", DefaultLimit = "160", Note = "Estimate. Only textures on the materials worn now." },
            new Check { Name = "Bones", DefaultLimit = "500", Note = "Different bones used by skinned meshes." },
            new Check { Name = "Trail renderers", DefaultLimit = "10" },
            new Check { Name = "Line renderers", DefaultLimit = "10" },
            new Check { Name = "Physics colliders", DefaultLimit = "8" },
            new Check { Name = "Rigidbodies", DefaultLimit = "8" },
            new Check { Name = "Joints", DefaultLimit = "10" },
            new Check { Name = "Animators", DefaultLimit = "32" },
            new Check { Name = "Lights", DefaultLimit = "1" },
            new Check { Name = "Audio sources", DefaultLimit = "8" },
            new Check { Name = "Particle systems", DefaultLimit = "16" },
            new Check { Name = "Max particles, all systems", DefaultLimit = "3000" },
            new Check { Name = "Mesh particle triangles", DefaultLimit = "6000", Note = "Max particles times the mesh's triangles." },
            new Check { Name = "Particle trails", DefaultLimit = "1" },
            new Check { Name = "Particle collision", DefaultLimit = "1" },
            new Check { Name = "Unity Cloth", DefaultLimit = "1" },
            new Check { Name = "Unity Cloth vertices", DefaultLimit = "250" },
            new Check { Name = "MagicaCloth cloths", DefaultLimit = "50" },
            new Check { Name = "MagicaCloth colliders", DefaultLimit = "64" },
            new Check { Name = "Dynamic Bones", DefaultLimit = "50" },
            new Check { Name = "Dynamic Bone moving bones", DefaultLimit = "256", Note = "All bones under the roots, added up. Over this, Somnium switches off the longest ones in game, although its upload check allows 320." },
            new Check { Name = "Dynamic Bone colliders", DefaultLimit = "64" },
            new Check { Name = "Dynamic Bone collision checks", DefaultLimit = "320", Note = "Moving bones times colliders, for each component." },
            new Check { Name = "Somnium parameters", DefaultLimit = "100" },
            new Check { Name = "Synced parameters", DefaultLimit = "32", Note = "Somnium allows 256 points and each costs 8." },
            new Check { Name = "Menu buttons on one parameter", DefaultLimit = "10", Note = "The parameter with the most buttons." },
            // Not in Somnium's documentation. Seen in four test uploads, December 2026.
            new Check { Name = "Menu buttons in total", DefaultLimit = "21", Note = "With more, Somnium shows the last page of the menu empty." },
        };

        readonly List<Finding> findings = new List<Finding>();
        GameObject checkedAvatar;
        Vector2 scroll;
        string stamp = "";
        [SerializeField] GameObject original;
        [SerializeField] PictureSizes pictures = new PictureSizes();
        [SerializeField] MeshBoxes boxes = new MeshBoxes();
        string compared = "";
        Verdict match;
        int overruled;
        Vector2 compareScroll;

        protected override void OnTargetChanged()
        {
            compared = "";
            match = null;
            overruled = 0;
            // The merge names its copy after the avatar it came from.
            int end = avatar != null ? avatar.name.IndexOf(" (merged)", StringComparison.Ordinal) : -1;
            if (end > 0) original = avatar.scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject)
                .FirstOrDefault(g => g.name == avatar.name.Substring(0, end));
        }

        void DrawCompare()
        {
            EditorGUILayout.LabelField("Compare the toggles", EditorStyles.boldLabel);
            ToolPage.Box("Goes through every toggle on this avatar and on the one from before the merge, and lists the ones that don't look the same. It changes nothing.", MessageType.Info);
            original = (GameObject)EditorGUILayout.ObjectField("Avatar before the merge", original, typeof(GameObject), true);
            var before = original != null ? ToolkitWindow.FindController(original) : null;
            string problem = avatar == null || controller == null ? "Pick the finished avatar and its animator at the top of the window."
                : original == null ? "Pick the avatar from before the merge. It is normally still in the scene, switched off."
                : original == avatar ? "Pick the avatar from before the merge, not the finished one."
                : EditorUtility.IsPersistent(original) || EditorUtility.IsPersistent(avatar) ? "Use avatars from the scene, not from the Project window."
                : before == null ? "No animator found on " + original.name + "."
                : before == controller ? "Both avatars use the same animator, so there is nothing to compare." : null;
            if (problem != null) ToolPage.Box(problem, MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(problem != null || Application.isPlaying))
                    if (GUILayout.Button("Compare the toggles", GUILayout.Height(26))) EditorApplication.delayCall += () => Compare(before);
                using (new EditorGUI.DisabledScope(compared.Length == 0))
                    if (CopyButton("Copy result", GUILayout.Height(26), GUILayout.Width(110))) EditorGUIUtility.systemCopyBuffer = compared;
            }
            if (match != null) match.Draw();
            if (overruled > 0 && problem == null)
                using (new EditorGUI.DisabledScope(Application.isPlaying))
                    if (GUILayout.Button("Repair the overruled toggles", GUILayout.Height(26))) EditorApplication.delayCall += () => Repair(before);
            if (compared.Length > 0)
            {
                compareScroll = EditorGUILayout.BeginScrollView(compareScroll, GUILayout.Height(170));
                EditorGUILayout.TextArea(compared, ReportStyle);
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.Space();
        }

        void Compare(AnimatorController before)
        {
            try
            {
                EditorUtility.DisplayProgressBar("Comparing the toggles", "This can take a minute", 0.5f);
                int different, faded;
                compared = ToggleCheck.Run(original, before, avatar, controller, out different, out faded, out overruled);
                match = overruled > 0 ? Verdict.Yellow(overruled + (overruled == 1 ? " part has a toggle" : " parts have a toggle") + " that can't work, because another toggle always decides about "
                        + (overruled == 1 ? "it" : "them") + ". An older version of step 3 caused this. Press Repair the overruled toggles; you don't have to do any step again.")
                    : different > 0 ? Verdict.Yellow(different + " differences found. The result below lists them.")
                    : faded > 0 ? Verdict.Yellow(faded + (faded == 1 ? " toggle no longer fades" : " toggles no longer fade") + " a material setting. If you haven't done step 8 yet, do that and compare again.")
                    : Verdict.Green("All good: every toggle that was compared looks the same as before the merge.");
            }
            catch (Exception e)
            {
                compared = "Stopped because of an error: " + e.Message;
                match = Verdict.Red("Stopped because of an error. See the result below.");
                Debug.LogException(e);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Repaint();
        }

        void Repair(AnimatorController before)
        {
            try
            {
                EditorUtility.DisplayProgressBar("Repairing the toggles", "This can take a minute", 0.5f);
                ToggleCheck.Repair(original, before, avatar, controller);
            }
            catch (Exception e)
            {
                compared = "Stopped because of an error: " + e.Message;
                match = Verdict.Red("Stopped because of an error. See the result below.");
                Debug.LogException(e);
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                Repaint();
            }
            Compare(before);
        }

        void OnEnable()
        {
            foreach (var check in checks)
                check.Limit = EditorPrefs.GetString(check.Key, check.DefaultLimit);
        }

        protected override void Draw()
        {
            DrawCompare();
            pictures.Draw(avatar, controller, checks.First(c => c.Name == "Texture memory (MB)").Limit);
            boxes.Draw(avatar, controller);
            ToolPage.Box(
                "Checks an avatar against Somnium's limits before you upload. It never changes the avatar. " +
                "Somnium's own check in Build and Upload always has the final say.", MessageType.Info);


            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(avatar == null))
                    if (GUILayout.Button("Check avatar", GUILayout.Height(26))) Run();
                using (new EditorGUI.DisabledScope(checkedAvatar == null))
                    if (CopyButton("Copy result", GUILayout.Height(26), GUILayout.Width(110)))
                        EditorGUIUtility.systemCopyBuffer = Report();
                if (GUILayout.Button("Reset limits", GUILayout.Height(26), GUILayout.Width(110)))
                    ResetLimits();
            }
            if (avatar == null) GrayedOut("pick your avatar at the top of the window.");

            if (checkedAvatar != null)
                Upload().Draw();
            if (checkedAvatar != null && checkedAvatar != avatar)
                ToolPage.Box("These numbers are for " + checkedAvatar.name + ". Press Check avatar again.", MessageType.Warning);

            scroll = EditorGUILayout.BeginScrollView(scroll);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("Check", GUILayout.Width(210));
                GUILayout.Label("Avatar", GUILayout.Width(80));
                GUILayout.Label("Limit", GUILayout.Width(80));
                GUILayout.Label("Result", GUILayout.Width(80));
                GUILayout.Label("Note");
            }
            foreach (var check in checks) DrawCheck(check);

            if (checkedAvatar != null)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Other findings", EditorStyles.boldLabel);
                if (findings.Count == 0) EditorGUILayout.LabelField("None.");
                foreach (var finding in findings)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        ToolPage.Box(finding.Text, finding.Problem ? MessageType.Error : MessageType.Warning);
                        using (new EditorGUI.DisabledScope(finding.Target == null))
                            if (GUILayout.Button("Show", GUILayout.Width(60), GUILayout.Height(38)))
                            {
                                if (finding.All != null) Selection.objects = finding.All.Where(o => o != null).ToArray();
                                else Selection.activeObject = finding.Target;
                                EditorGUIUtility.PingObject(finding.Target);
                            }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void DrawCheck(Check check)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(check.Name, GUILayout.Width(210));
                GUILayout.Label(check.Counted ? Format(check.Value) : "-", GUILayout.Width(80));
                EditorGUI.BeginChangeCheck();
                check.Limit = EditorGUILayout.TextField(check.Limit, GUILayout.Width(80));
                if (EditorGUI.EndChangeCheck()) EditorPrefs.SetString(check.Key, check.Limit);

                var old = GUI.color;
                var result = Result(check);
                if (result == "OVER") GUI.color = new Color(1f, 0.45f, 0.4f);
                else if (result == "At limit") GUI.color = new Color(1f, 0.85f, 0.3f);
                else if (result == "OK") GUI.color = new Color(0.5f, 0.95f, 0.5f);
                GUILayout.Label(result, GUILayout.Width(80));
                GUI.color = old;
                GUILayout.Label(check.Note, EditorStyles.wordWrappedMiniLabel);
            }
        }

        // ---- For Quick setup ----

        // A sound without a clip does nothing in Somnium. In VRChat, a script could give it one.
        internal Outcome AutoSounds()
        {
            double most;
            var sounds = avatar.GetComponentsInChildren<AudioSource>(true);
            if (!TryLimit(checks.First(c => c.Name == "Audio sources"), out most) || sounds.Length <= most) return Outcome.Skip("The avatar has " + sounds.Length + (sounds.Length == 1 ? " sound" : " sounds") + ", which fits.");
            var given = new HashSet<string>(MeshBoxes.Controllers(avatar, controller).SelectMany(c => c.animationClips).Where(c => c != null).Distinct()
                .SelectMany(c => AnimationUtility.GetObjectReferenceCurveBindings(c)).Where(b => b.type == typeof(AudioSource)).Select(b => b.path));
            var silent = sounds.Where(s => s.clip == null && !given.Contains(AnimationUtility.CalculateTransformPath(s.transform, avatar.transform))).ToList();
            string names = string.Join(", ", silent.Select(s => s.name));
            foreach (var sound in silent) Undo.DestroyObjectImmediate(sound);
            int left = avatar.GetComponentsInChildren<AudioSource>(true).Length;
            string text = silent.Count == 0 ? "" : "Removed " + silent.Count + (silent.Count == 1 ? " empty sound" : " empty sounds") + " that had nothing to play. ";
            return left <= most ? Outcome.Done(text + left + " of " + most + " sounds are left.", names)
                : Outcome.Check(text + "The avatar still has " + left + " sounds, and Somnium allows " + most + ". Delete the ones you don't need. The final check names them.", names);
        }

        internal Outcome AutoPictures()
        {
            double most;
            if (!TryLimit(checks.First(c => c.Name == "Texture memory (MB)"), out most)) return Outcome.Skip("There is no limit for texture memory in step 9.");
            return pictures.Auto(avatar, controller, most) ?? Outcome.Skip("The pictures fit in the texture memory.");
        }

        internal Outcome AutoBoxes()
        {
            return boxes.Auto(avatar, controller);
        }

        internal Outcome AutoCompare(GameObject from)
        {
            original = from;
            var before = original != null ? ToolkitWindow.FindController(original) : null;
            if (controller == null || before == null || before == controller) return Outcome.Skip("Nothing was merged, so there is nothing to compare.");
            Compare(before);
            return match.Failed ? Outcome.Check("The toggles could not be compared with the ones before the merge.", compared)
                : match.Skip ? Outcome.Done("Every toggle that was compared looks the same as before the merge.", compared) : Outcome.Check(match.Text, compared);
        }

        internal Outcome AutoCheck()
        {
            Run();
            var verdict = Upload();
            string over = string.Join("\n", checks.Where(c => Result(c) == "OVER").Select(c => "- " + c.Name + ": " + Format(c.Value) + " of " + c.Limit)
                .Concat(findings.Select(f => "- " + f.Text)));
            return verdict.Skip ? Outcome.Done("Within every limit that step 9 knows.", Report()) : Outcome.Check(verdict.Text + "\n" + over, Report());
        }

        void ResetLimits()
        {
            if (!EditorUtility.DisplayDialog("Reset limits", "Put every limit back to the built-in numbers? Limits you typed in will be lost.", "Reset", "Cancel"))
                return;
            foreach (var check in checks)
            {
                EditorPrefs.DeleteKey(check.Key);
                check.Limit = check.DefaultLimit;
            }
            GUI.FocusControl(null);
        }

        static bool TryLimit(Check check, out double limit)
        {
            var text = (check.Limit ?? "").Replace(",", "").Replace(" ", "");
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out limit);
        }

        static string Result(Check check)
        {
            double limit;
            if (!check.Counted) return "";
            if (!TryLimit(check, out limit)) return "No limit set";
            if (check.Value > limit) return "OVER";
            return check.Value > 0 && check.Value == limit ? "At limit" : "OK";
        }

        static string Format(double value)
        {
            return value.ToString(value == Math.Floor(value) ? "N0" : "N1", CultureInfo.InvariantCulture);
        }

        Verdict Upload()
        {
            bool bad = checks.Any(c => Result(c) == "OVER" || Result(c) == "No limit set") || findings.Any(f => f.Problem);
            return bad ? Verdict.Yellow("Not ready yet: " + Summary() + ".")
                : findings.Count > 0 ? Verdict.Yellow("Within every limit, but there is something to read under Other findings: " + Summary() + ".")
                : Verdict.Green("Ready to upload: within every limit, and no other findings.");
        }

        string Summary()
        {
            int over = checks.Count(c => Result(c) == "OVER");
            int unknown = checks.Count(c => Result(c) == "No limit set");
            int problems = findings.Count(f => f.Problem);
            return over + " over the limit, " + problems + " other problems, " + (findings.Count - problems) +
                   " warnings, " + unknown + " with no limit set";
        }

        string Report()
        {
            var text = new StringBuilder();
            text.AppendLine("FINAL CHECK: " + checkedAvatar.name + "  " + stamp);
            text.AppendLine(Summary());
            foreach (var check in checks)
                text.AppendLine(check.Name + ": " + Format(check.Value) + " / " +
                                (string.IsNullOrEmpty(check.Limit) ? "?" : check.Limit) + "  " + Result(check));
            foreach (var finding in findings)
                text.AppendLine((finding.Problem ? "PROBLEM: " : "Warning: ") + finding.Text);
            return text.ToString();
        }

        void Set(string name, double value)
        {
            var check = checks.First(c => c.Name == name);
            check.Value = value;
            check.Counted = true;
        }

        void Run()
        {
            findings.Clear();
            checkedAvatar = avatar;
            stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            // Objects tagged EditorOnly are left out of builds.
            var transforms = avatar.GetComponentsInChildren<Transform>(true).Where(t => !IsEditorOnly(t)).ToArray();

            CountMeshes(transforms);
            CheckBoxes(transforms);
            CountParticles(transforms);
            CountComponents(transforms);
            CheckAnimatorAndParameters(transforms);
            foreach (var clip in MeshBoxes.EndlessClips(avatar, controller))
                Add(true, clip.name + " is an animation of " + clip.length.ToString("N0", CultureInfo.InvariantCulture) + " seconds. Somnium's check freezes on it. " +
                          "Open Mesh boxes above and press Shorten endless animations.", clip);
            foreach (var each in MeshBoxes.Controllers(avatar, controller))
            {
                string mixed = WriteDefaults.Warning(each);
                if (mixed != null) Add(false, mixed, each);
            }
            Repaint();
        }

        bool IsEditorOnly(Transform transform)
        {
            for (var t = transform; t != null; t = t.parent)
            {
                if (t.gameObject.tag == "EditorOnly") return true;
                if (t == avatar.transform) break;
            }
            return false;
        }

        static T[] All<T>(IEnumerable<Transform> transforms) where T : Component
        {
            return transforms.SelectMany(t => t.GetComponents<T>()).Where(c => c != null).ToArray();
        }

        static double TrianglesOf(Mesh mesh)
        {
            double triangles = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
                if (mesh.GetTopology(i) == MeshTopology.Triangles) triangles += mesh.GetIndexCount(i) / 3;
            return triangles;
        }

        // Somnium's own check (SDK 3.2.2) refuses an avatar whose mesh boxes are larger than this, in metres.
        static readonly Vector3 LargestBox = new Vector3(5, 6, 5);

        public static bool BoxFits(Vector3 size)
        {
            return size.x <= LargestBox.x && size.y <= LargestBox.y && size.z <= LargestBox.z;
        }

        public static Bounds WorldBox(Transform space, Bounds local)
        {
            var box = new Bounds(space.TransformPoint(local.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
                box.Encapsulate(space.TransformPoint(local.center + Vector3.Scale(local.extents,
                    new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1))));
            return box;
        }

        void CheckBoxes(Transform[] transforms)
        {
            var boxes = new List<KeyValuePair<Renderer, Bounds>>();
            foreach (var renderer in All<SkinnedMeshRenderer>(transforms))
                if (renderer.sharedMesh != null)
                    boxes.Add(new KeyValuePair<Renderer, Bounds>(renderer, WorldBox(renderer.rootBone != null ? renderer.rootBone : renderer.transform, renderer.localBounds)));
            foreach (var renderer in All<MeshRenderer>(transforms))
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                    boxes.Add(new KeyValuePair<Renderer, Bounds>(renderer, WorldBox(renderer.transform, filter.sharedMesh.bounds)));
            }
            if (boxes.Count == 0) return;

            const string Advice = " Somnium allows 5 x 6 x 5 m and will refuse the avatar. This is the invisible box that decides when a mesh is drawn, not the mesh itself. " +
                                  "Open Mesh boxes above and press Fit the boxes that are too big.";
            var large = boxes.Where(b => !BoxFits(b.Value.size)).ToList();
            foreach (var box in large)
                Add(true, box.Key.name + " has a mesh box of " + Metres(box.Value.size) + "." + Advice, box.Key.gameObject);
            var whole = boxes[0].Value;
            foreach (var box in boxes) whole.Encapsulate(box.Value);
            if (large.Count == 0 && !BoxFits(whole.size))
                Add(true, "All mesh boxes together measure " + Metres(whole.size) + "." + Advice, avatar);
        }

        static string Metres(Vector3 size)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.##} x {1:0.##} x {2:0.##} m", size.x, size.y, size.z);
        }

        void CountMeshes(Transform[] transforms)
        {
            var skinned = All<SkinnedMeshRenderer>(transforms);
            var plain = All<MeshRenderer>(transforms);
            double triangles = 0;
            var bones = new HashSet<Transform>();

            foreach (var renderer in skinned)
            {
                if (renderer.sharedMesh == null) Add(false, renderer.name + " has no mesh.", renderer.gameObject);
                else triangles += TrianglesOf(renderer.sharedMesh);
                int missing = 0;
                foreach (var bone in renderer.bones)
                {
                    if (bone == null) missing++;
                    else bones.Add(bone);
                }
                if (missing > 0) Add(true, renderer.name + " has " + missing + " missing bones.", renderer.gameObject);
                if (renderer.bones.Any(b => b != null && !b.IsChildOf(avatar.transform)))
                    Add(true, renderer.name + " uses bones from outside this avatar.", renderer.gameObject);
            }
            foreach (var renderer in plain)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) triangles += TrianglesOf(filter.sharedMesh);
            }

            int slots = 0;
            var materials = new HashSet<Material>();
            foreach (var renderer in skinned.Cast<Renderer>().Concat(plain))
            {
                slots += renderer.sharedMaterials.Length;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null) { Add(true, renderer.name + " has an empty material slot.", renderer.gameObject); continue; }
                    materials.Add(material);
                    if (material.shader == null || material.shader.name == "Hidden/InternalErrorShader")
                        Add(true, material.name + " has a broken or missing shader.", material);
                }
            }

            foreach (var renderer in All<ParticleSystemRenderer>(transforms))
                foreach (var material in renderer.sharedMaterials)
                    if (material != null) materials.Add(material);

            var textures = new HashSet<Texture>();
            foreach (var material in materials)
                foreach (var id in material.GetTexturePropertyNameIDs())
                {
                    var texture = material.GetTexture(id);
                    if (texture != null) textures.Add(texture);
                }

            Set("Triangles", triangles);
            Set("Meshes", skinned.Length + plain.Length);
            Set("Skinned meshes", skinned.Length);
            Set("Material slots", slots);
            Set("Bones", bones.Count);
            Set("Texture memory (MB)", Math.Round(textures.Sum(t => TextureBytes(t)) / (1024.0 * 1024.0), 1));
        }

        // In MB, for the materials that the avatar wears now.
        internal static double TextureMemory(GameObject avatar)
        {
            return avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct()
                .SelectMany(m => m.GetTexturePropertyNameIDs().Select(m.GetTexture)).Where(t => t != null).Distinct().Sum(t => TextureBytes(t)) / (1024.0 * 1024.0);
        }

        internal static double TextureBytes(Texture texture)
        {
            // The profiler also counts the copy the Editor keeps, so work the size out from the format where possible.
            var flat = texture as Texture2D;
            if (flat == null) return Profiler.GetRuntimeMemorySizeLong(texture);
            double bytes = 0;
            int width = flat.width, height = flat.height;
            for (int mip = 0; mip < flat.mipmapCount; mip++)
            {
                bytes += UnityEngine.Experimental.Rendering.GraphicsFormatUtility.ComputeMipmapSize(width, height, flat.graphicsFormat);
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
            return bytes;
        }

        void CountParticles(Transform[] transforms)
        {
            var systems = All<ParticleSystem>(transforms);
            double particles = 0, meshTriangles = 0;
            foreach (var system in systems)
            {
                particles += system.main.maxParticles;
                var renderer = system.GetComponent<ParticleSystemRenderer>();
                if (renderer != null && renderer.renderMode == ParticleSystemRenderMode.Mesh && renderer.mesh != null)
                    meshTriangles += system.main.maxParticles * TrianglesOf(renderer.mesh);
            }
            Set("Particle systems", systems.Length);
            Set("Max particles, all systems", particles);
            Set("Mesh particle triangles", meshTriangles);
            Set("Particle trails", systems.Count(s => s.trails.enabled));
            Set("Particle collision", systems.Count(s => s.collision.enabled));
        }

        void CountComponents(Transform[] transforms)
        {
            Set("Trail renderers", All<TrailRenderer>(transforms).Length);
            Set("Line renderers", All<LineRenderer>(transforms).Length);
            Set("Physics colliders", All<Collider>(transforms).Length);
            Set("Rigidbodies", All<Rigidbody>(transforms).Length);
            Set("Joints", All<Joint>(transforms).Length);
            Set("Animators", All<Animator>(transforms).Length);
            Set("Lights", All<Light>(transforms).Length);
            var sounds = All<AudioSource>(transforms);
            Set("Audio sources", sounds.Length);
            double most;
            if (double.TryParse(checks.First(c => c.Name == "Audio sources").Limit, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out most) && sounds.Length > most)
                findings.Add(new Finding
                {
                    Problem = true, Target = sounds[0].gameObject, All = sounds.Select(s => (UnityEngine.Object)s.gameObject).ToArray(),
                    Text = "Too many sounds, " + (sounds.Length - most) + " more than allowed. Press Show to select them all, then delete the ones you don't need: " + string.Join(", ", sounds.Select(s => s.name + " (" + (s.clip != null ? s.clip.name : "no sound") + ")")) + "."
                });
            var cloths = All<Cloth>(transforms);
            Set("Unity Cloth", cloths.Length);
            Set("Unity Cloth vertices", cloths.Sum(c => c.vertices.Length));

            // Read by name, so this file also compiles in projects without these packages.
            var scripts = All<MonoBehaviour>(transforms);
            Set("MagicaCloth cloths", scripts.Count(s => s.GetType().FullName == "MagicaCloth2.MagicaCloth"));
            Set("MagicaCloth colliders", scripts.Count(s => InheritsFrom(s.GetType(), "MagicaCloth2.ColliderComponent")));
            Set("Dynamic Bones", scripts.Count(s => s.GetType().Name == "DynamicBone"));
            Set("Dynamic Bone colliders", scripts.Count(s => InheritsFrom(s.GetType(), "DynamicBoneColliderBase")));
            var dynamicBones = scripts.Where(s => s.GetType().Name == "DynamicBone").ToList();
            Set("Dynamic Bone moving bones", dynamicBones.Sum(b => DynamicBonePhysics.CountAll(b)));
            Set("Dynamic Bone collision checks", dynamicBones.Sum(b => DynamicBonePhysics.CountBones(b) * DynamicBonePhysics.CountColliders(b)));

            foreach (var constraint in All<Component>(transforms).Where(c => c is IConstraint))
                Add(false, constraint.GetType().Name + " on " + PathOf(constraint.transform) +
                          ". Somnium removes constraints on upload.", constraint.gameObject);

            int missing = 0;
            var broken = new List<GameObject>();
            foreach (var t in transforms)
            {
                int count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                if (count == 0) continue;
                missing += count;
                broken.Add(t.gameObject);
            }
            if (missing > 0)
                Add(false, missing + " missing scripts on " + broken.Count + " objects, the first on " + PathOf(broken[0].transform) +
                           ". Somnium removes them on upload." +
                           (avatar.scene.isDirty ? " Save the scene and check again, so this step can tell what they were." : ""), broken[0]);
            string tools = BuildToolCheck.Warning(Window.CheckParts());
            if (tools.Length > 0) Add(false, tools + " See Check VRChat parts at the top left.", avatar);
        }

        static bool InheritsFrom(Type type, string fullName)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (t.FullName == fullName) return true;
            return false;
        }

        void CheckAnimatorAndParameters(Transform[] transforms)
        {
            // Somnium's parameter list is found by its NetworkSynced field, one per parameter.
            int total = 0, synced = 0;
            var buttons = new Dictionary<string, int>();
            var names = new List<string>();
            foreach (var script in All<MonoBehaviour>(transforms))
            {
                var type = script.GetType();
                var origin = type.Namespace + " " + type.Assembly.GetName().Name;
                if (origin.IndexOf("Somnium", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var data = new SerializedObject(script);
                var property = data.GetIterator();
                while (property.Next(true))
                {
                    if (SameField(property.name, "MaxTransitionValue"))
                    {
                        int list = property.propertyPath.LastIndexOf(".Array.data[", StringComparison.Ordinal);
                        string key = PathOf(script.transform) + type.FullName + (list < 0 ? "" : property.propertyPath.Substring(0, list));
                        int count;
                        buttons.TryGetValue(key, out count);
                        buttons[key] = count + 1;
                        continue;
                    }
                    if (property.propertyType != SerializedPropertyType.Boolean || !SameField(property.name, "NetworkSynced")) continue;
                    total++;
                    if (property.boolValue) synced++;
                    var name = NameBeside(data, property.propertyPath);
                    if (name != null) names.Add(name);
                }
            }
            Set("Somnium parameters", total);
            Set("Synced parameters", synced);
            Set("Menu buttons on one parameter", buttons.Count == 0 ? 0 : buttons.Values.Max());
            Set("Menu buttons in total", buttons.Values.Sum());

            foreach (var group in names.GroupBy(n => n).Where(g => g.Count() > 1))
                Add(true, "Somnium parameter " + group.Key + " is listed " + group.Count() + " times.", avatar);

            var animator = All<Animator>(transforms).FirstOrDefault();
            if (animator == null) { Add(true, "The avatar has no Animator.", avatar); return; }
            if (animator.avatar == null || !animator.avatar.isHuman)
                Add(false, "The Animator has no humanoid Avatar.", animator.gameObject);
            var controller = animator.runtimeAnimatorController as AnimatorController;
            if (controller == null || names.Count == 0) return;
            var known = new HashSet<string>(controller.parameters.Select(p => p.name));
            foreach (var name in names.Distinct().Where(n => !known.Contains(n)))
                Add(false, "Somnium parameter " + name + " is not in " + controller.name + ", the controller on the Animator.", controller);
        }

        static bool SameField(string propertyName, string field)
        {
            var clean = propertyName.Replace("k__BackingField", "").Trim('<', '>', '_');
            if (clean.StartsWith("m_")) clean = clean.Substring(2);
            return string.Equals(clean, field, StringComparison.OrdinalIgnoreCase);
        }

        static string NameBeside(SerializedObject data, string path)
        {
            int dot = path.LastIndexOf('.');
            if (dot < 0) return null;
            var parent = data.FindProperty(path.Substring(0, dot));
            if (parent == null) return null;
            var child = parent.Copy();
            var end = parent.GetEndProperty();
            bool enter = true;
            while (child.Next(enter) && !SerializedProperty.EqualContents(child, end))
            {
                enter = false;
                if (child.propertyType == SerializedPropertyType.String && SameField(child.name, "Name")) return child.stringValue;
            }
            return null;
        }

        string PathOf(Transform transform)
        {
            var path = transform.name;
            for (var t = transform.parent; t != null && transform != avatar.transform && t != avatar.transform; t = t.parent)
                path = t.name + "/" + path;
            return path;
        }

        void Add(bool problem, string text, UnityEngine.Object target)
        {
            findings.Add(new Finding { Problem = problem, Text = text, Target = target });
        }
    }
}
