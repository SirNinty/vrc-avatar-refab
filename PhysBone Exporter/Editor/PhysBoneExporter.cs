// PhysBone Exporter
// For your VRCHAT project. Put all three files in any folder named "Editor" inside Assets.
// Open it from the menu: Tools > PhysBone Exporter
//
// Saves the settings of an avatar's PhysBones and their colliders to a small text file. In your Somnium project,
// the "Add physics" step of VRC Avatar Refab reads that file and rebuilds the physics with MagicaCloth 2
// or Dynamic Bone. AnimatorExport.cs saves the FX animator with its toggles, and adds one invisible helper object to the
// avatar in the scene. VRChatPartsCheck.cs lists the other parts that only work in VRChat. Nothing else is changed.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarTools
{
    public class PhysBoneExporter : EditorWindow
    {
        // The Add physics step has the same classes. Keep them alike.
        [Serializable]
        class Bone
        {
            public string Object, Root;
            public string[] Ignore;
            public int[] Colliders;
            public Vector3 End;
            public int MultiChild, Limit;
            public int ImmobileKind; // 1 every movement, 2 only walking around, 0 unknown
            public float Pull, Spring, Stiffness, Gravity, GravityFalloff, Immobile, Radius, AngleX, AngleZ;
            public AnimationCurve RadiusCurve, AngleCurve;
            public bool Collision, Animated;
        }

        [Serializable]
        class Shape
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
            public string Format = "PhysBoneExport", Avatar;
            public int Version = 1;
            public List<Bone> Bones = new List<Bone>();
            public List<Shape> Shapes = new List<Shape>();
        }

        [SerializeField] GameObject avatar;
        [SerializeField] AnimatorController controller;
        [SerializeField] GameObject saved; // the avatar whose toggles were exported
        [SerializeField] string result = "";
        [SerializeField] bool skipCopy, separate;
        const string Version = "1.1.0";
        const string SomniumExport = "Tools/Somnium/Export Avatar";
        List<VRChatPartsCheck.Note> parts; // null means not checked yet
        Vector2 scroll;

        [MenuItem("Tools/PhysBone Exporter")]
        static void Open()
        {
            var window = GetWindow<PhysBoneExporter>("PhysBone Exporter");
            window.minSize = new Vector2(460, 420);
            window.SetAvatar(Selection.activeGameObject);
        }

        void OnGUI()
        {
            EditorGUILayout.HelpBox("Run this in your VRChat project. It saves what Somnium's own exporter leaves behind: the toggles and the PhysBones.", MessageType.Info);
            var picked = (GameObject)EditorGUILayout.ObjectField("Avatar", avatar, typeof(GameObject), true);
            if (picked != avatar)
            {
                SetAvatar(picked);
                GUIUtility.ExitGUI();
            }
            controller = (AnimatorController)EditorGUILayout.ObjectField(new GUIContent("FX animator", "The animator with the toggles. Found by itself from the avatar's VRChat settings."), controller, typeof(AnimatorController), false);
            if (avatar != null && controller == null) EditorGUILayout.HelpBox("No FX animator was found on this avatar, so pick it yourself if it has toggles.", MessageType.Warning);
            bool early = controller != null && (avatar == null || saved != avatar);
            if (Event.current.type == EventType.Layout && parts == null) parts = VRChatPartsCheck.Find(avatar);
            var unfinished = parts == null ? null : parts.FirstOrDefault(p => p.Menu != null);
            if (unfinished != null) DrawCopyFirst(unfinished);
            bool wait = unfinished != null && !skipCopy;
            using (new EditorGUI.DisabledScope(avatar == null || controller == null || wait))
                if (GUILayout.Button("Export everything...", GUILayout.Height(38))) EditorApplication.delayCall += RunAll;
            EditorGUILayout.LabelField("Saves the toggles and PhysBones in one package, then opens Somnium's own exporter for the avatar itself.", EditorStyles.wordWrappedMiniLabel);
            separate = EditorGUILayout.Foldout(separate, "Or export them one by one", true);
            if (separate) DrawSeparate(early, wait);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (result.Length > 0) EditorGUILayout.HelpBox(result, MessageType.None);
            if (parts != null && parts.Count > 0)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("What Somnium handles differently", EditorStyles.boldLabel);
                    if (GUILayout.Button("Copy list", GUILayout.Width(80)))
                        EditorGUIUtility.systemCopyBuffer = "VRCHAT PARTS: " + avatar.name + "\n\n" + string.Join("\n\n", parts.Select(p => p.Title + "\n" + p.Text));
                }
                foreach (var part in parts) DrawPart(part);
                EditorGUILayout.LabelField("Nothing has to be removed here, so your VRChat avatar stays as it is. VRC Avatar Refab removes these parts from the Somnium copy.", EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField("Version " + Version, EditorStyles.centeredGreyMiniLabel);
        }

        void DrawSeparate(bool early, bool wait)
        {
            EditorGUILayout.LabelField("Do these in order, so that everything belongs together.", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(avatar == null || controller == null || wait))
                if (GUILayout.Button("1. Export the toggles..." + (early ? "" : controller != null ? "  (done)" : "  (none)"), GUILayout.Height(28))) EditorApplication.delayCall += RunAnimator;
            using (new EditorGUI.DisabledScope(avatar == null || wait))
                if (GUILayout.Button("2. Export the PhysBones...", GUILayout.Height(28))) EditorApplication.delayCall += Run;
            using (new EditorGUI.DisabledScope(avatar == null || early || wait))
                if (GUILayout.Button("3. Export the avatar with Somnium's exporter...", GUILayout.Height(28))) EditorApplication.delayCall += ExportAvatar;
            if (avatar != null && early && !wait)
                EditorGUILayout.HelpBox("Step 1 has to come before step 3. It adds the materials your toggles switch to, and an avatar exported without them can't change those colors in Somnium. " +
                    "If you exported the avatar earlier, export it again after step 1.", MessageType.Warning);
        }

        void RunAll()
        {
            if (avatar == null || controller == null) return;
            int outside;
            string text;
            bool missing;
            Export data;
            try
            {
                data = Collect(out outside);
                // Without VRChat's SDK they can't be read, and that is not the same as having none.
                missing = data.Bones.Count + outside == 0 && MissingScripts();
                // Also when there are none, so Quick setup knows that and doesn't ask for a file.
                text = AnimatorExport.Run(avatar, controller, missing ? null : JsonUtility.ToJson(data, true));
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                result = "Nothing was exported. " + e.Message;
                Repaint();
                return;
            }
            if (text.Length == 0) return; // cancelled
            if (!text.StartsWith("Saved", StringComparison.Ordinal))
            {
                result = text;
                Repaint();
                return;
            }
            saved = avatar;
            ExportAvatar();
            result = result + "\n\n" + text + "\n\nPhysBones in the package: " + data.Bones.Count + (missing ? ". This avatar has missing scripts, so VRChat's SDK is probably not in this project. Export from the avatar's VRChat project to bring its physics." : outside > 0 ? ". Left out " + outside + ", because their bones are outside the avatar." : ".");
            Repaint();
        }

        // Everything has to be exported from the same finished copy, so this comes before the numbered buttons.
        void DrawCopyFirst(VRChatPartsCheck.Note part)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("First: make a finished copy", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("This avatar uses " + part.Title + ", which adds toggles and clothes only during a VRChat upload. The copy has them built in, and your avatar stays as it is. " +
                    "Then export that copy. If you exported anything from this avatar before, export it again from the copy.", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Make a finished copy", GUILayout.Height(28))) EditorApplication.delayCall += () => MakeCopy(part.Menu);
                skipCopy = EditorGUILayout.ToggleLeft("Export this avatar without them anyway", skipCopy);
            }
        }

        void DrawPart(VRChatPartsCheck.Note part)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(part.Warning ? new GUIContent(part.Title, EditorGUIUtility.IconContent("console.warnicon.sml").image) : new GUIContent(part.Title), EditorStyles.boldLabel);
                EditorGUILayout.LabelField(part.Text, EditorStyles.wordWrappedLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (part.Objects.Count > 0 && GUILayout.Button("Select the objects", GUILayout.Width(130))) Selection.objects = part.Objects.Where(o => o != null).ToArray();
                }
            }
        }

        void SetAvatar(GameObject picked)
        {
            avatar = picked;
            controller = avatar != null ? VRChatPartsCheck.FindFx(avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(s => s != null)) : null;
            result = "";
            skipCopy = false;
            parts = null;
            Repaint();
        }

        // Runs VRCFury's or Modular Avatar's own command, which works on a copy and leaves the avatar alone.
        void MakeCopy(string menu)
        {
            if (avatar == null) return;
            if (EditorUtility.IsPersistent(avatar))
            {
                result = "Pick the avatar in the scene, not a prefab from the Project window.";
                Repaint();
                return;
            }
            var before = new HashSet<GameObject>(avatar.scene.GetRootGameObjects());
            Selection.activeGameObject = avatar;
            bool ran = EditorApplication.ExecuteMenuItem(menu);
            var copy = avatar != null ? avatar.scene.GetRootGameObjects().FirstOrDefault(o => !before.Contains(o)) : null;
            string name = menu.Replace("/", " > ");
            if (copy != null)
            {
                SetAvatar(copy);
                result = "Made " + copy.name + " and picked it above. Check it in the scene, then press Export everything.";
            }
            else result = ran ? "If a copy appeared in the Hierarchy, pick it at the top of this window." : "Could not run " + name + ". Your version may have it under another name, so look for it in the Tools menu.";
            Repaint();
        }

        void ExportAvatar()
        {
            if (avatar == null) return;
            Selection.activeGameObject = avatar;
            result = EditorApplication.ExecuteMenuItem(SomniumExport)
                ? "Somnium's exporter is open. Export " + avatar.name + ", and use this new file in your Somnium project, not one from before step 1."
                : "Somnium's exporter is not in this project. Import SomniumAvatarExporter.unitypackage first. The guide has the link.";
            Repaint();
        }

        void RunAnimator()
        {
            if (avatar == null || controller == null) return;
            try
            {
                string text = AnimatorExport.Run(avatar, controller);
                if (text.Length > 0) result = text;
                if (text.StartsWith("Saved", StringComparison.Ordinal)) saved = avatar;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                result = "The toggles could not be saved. " + e.Message;
            }
            Repaint();
        }

        // Reads every PhysBone and collider on the avatar.
        Export Collect(out int outside)
        {
            var data = new Export { Avatar = avatar.name };
            var all = avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(m => m != null).ToList();
            var shapes = all.Where(m => IsType(m, "VRCPhysBoneColliderBase")).ToList();
            var bones = all.Where(m => IsType(m, "VRCPhysBoneBase")).ToList();
            outside = 0;
            foreach (var shape in shapes)
            {
                var from = new SerializedObject(shape);
                data.Shapes.Add(new Shape
                {
                    Root = PathOf(from.FindProperty("rootTransform").objectReferenceValue as Transform ?? shape.transform), Kind = from.FindProperty("shapeType").intValue,
                    Inside = from.FindProperty("insideBounds").boolValue, Radius = from.FindProperty("radius").floatValue, Height = from.FindProperty("height").floatValue,
                    Position = from.FindProperty("position").vector3Value, Rotation = from.FindProperty("rotation").quaternionValue
                });
            }
            foreach (var bone in bones)
            {
                var from = new SerializedObject(bone);
                string root = PathOf(from.FindProperty("rootTransform").objectReferenceValue as Transform ?? bone.transform);
                if (root == null) { outside++; continue; }
                var immobile = from.FindProperty("immobileType"); // 0 every movement, 1 only walking around
                data.Bones.Add(new Bone
                {
                    Object = PathOf(bone.transform), Root = root, ImmobileKind = immobile != null ? immobile.intValue + 1 : 0,
                    Ignore = List(from, "ignoreTransforms").OfType<Transform>().Select(PathOf).Where(p => p != null).ToArray(),
                    Colliders = List(from, "colliders").OfType<MonoBehaviour>().Select(c => shapes.IndexOf(c)).Where(i => i >= 0).ToArray(),
                    End = from.FindProperty("endpointPosition").vector3Value, MultiChild = from.FindProperty("multiChildType").intValue,
                    Limit = from.FindProperty("limitType").intValue, Pull = Number(from, "pull"), Spring = Number(from, "spring"), Stiffness = Number(from, "stiffness"),
                    Gravity = Number(from, "gravity"), GravityFalloff = Number(from, "gravityFalloff"), Immobile = Number(from, "immobile"), Radius = Number(from, "radius"),
                    AngleX = Number(from, "maxAngleX"), AngleZ = Number(from, "maxAngleZ"),
                    RadiusCurve = from.FindProperty("radiusCurve").animationCurveValue, AngleCurve = from.FindProperty("maxAngleXCurve").animationCurveValue,
                    Collision = from.FindProperty("allowCollision").intValue != 0, Animated = from.FindProperty("isAnimated").boolValue
                });
            }

            return data;
        }

        bool MissingScripts()
        {
            return avatar.GetComponentsInChildren<Transform>(true).Any(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) > 0);
        }

        void Run()
        {
            if (avatar == null) return;
            int outside;
            var data = Collect(out outside);
            if (data.Bones.Count + outside == 0)
            {
                result = "No PhysBones were found on " + avatar.name + "." +
                         (MissingScripts() ? " It has missing scripts, so VRChat's SDK is probably not in this project. Run this in the avatar's VRChat project." : "");
                Repaint();
                return;
            }

            string path = EditorUtility.SaveFilePanel("Save the PhysBone settings", "", avatar.name + " PhysBones", "json");
            if (string.IsNullOrEmpty(path)) return;
            File.WriteAllText(path, JsonUtility.ToJson(data, true));
            result = "Saved " + data.Bones.Count + " PhysBones and " + data.Shapes.Count + " colliders to\n" + path + "\n\nOpen this file with the Add physics step of VRC Avatar Refab in your Somnium project." +
                     (outside > 0 ? "\n\nLeft out " + outside + " PhysBones whose bones are outside the avatar." : "");
            Repaint();
        }

        // Compares type names, so this file also compiles when VRChat's SDK is not there.
        static bool IsType(MonoBehaviour script, string name)
        {
            for (var type = script.GetType(); type != null; type = type.BaseType) if (type.Name == name) return true;
            return false;
        }

        static float Number(SerializedObject from, string name)
        {
            return from.FindProperty(name).floatValue;
        }

        static IEnumerable<UnityEngine.Object> List(SerializedObject from, string name)
        {
            var list = from.FindProperty(name);
            return Enumerable.Range(0, list.arraySize).Select(i => list.GetArrayElementAtIndex(i).objectReferenceValue).Where(o => o != null).ToList();
        }

        // The path below the avatar, "" for the avatar itself, or null if it is somewhere else.
        string PathOf(Transform bone)
        {
            if (bone != avatar.transform && !bone.IsChildOf(avatar.transform)) return null;
            return AnimationUtility.CalculateTransformPath(bone, avatar.transform);
        }
    }
}
