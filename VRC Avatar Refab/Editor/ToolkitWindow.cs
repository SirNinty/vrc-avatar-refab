// VRC Avatar Refab
// Put the whole "VRC Avatar Refab" folder inside Assets, in your Somnium project.
// Open it from the menu: Tools > VRC Avatar Refab
//
// Takes an avatar with many toggles, such as one made for VRChat, through the steps that make it fit Somnium Space.
// Pick the avatar once at the top. The steps are on the left, and each one can also be used on its own.
// PhysBone Exporter is separate, because it runs in the VRChat project.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class ToolkitWindow : EditorWindow
    {
        const int SidebarWidth = 170;

        class Step
        {
            public readonly string Name;
            public readonly Type Page;
            public Step(string name, Type page) { Name = name; Page = page; }
        }

        static readonly Step[] Steps =
        {
            new Step("Check VRChat parts", typeof(PartsPage)), // has no number, so the others stay 1 to 9
            new Step("Add toggles (optional)", typeof(TogglePage)),
            new Step("Check the size", typeof(MeshReportPage)),
            new Step("Merge parts", typeof(MergePage)),
            new Step("Combine materials", typeof(MaterialPage)),
            new Step("Add physics", typeof(PhysicsPage)),
            new Step("Trim leftovers", typeof(BonePage)),
            new Step("Build the menu", typeof(MenuPage)),
            new Step("Lock materials", typeof(LockPage)),
            new Step("Final check", typeof(ValidatePage)),
            new Step("Quick setup", typeof(QuickPage)) // at the end, so the others keep their numbers. It is drawn first.
        };
        const int MenuStep = 7;
        internal const int QuickStep = 10;

        [SerializeField] GameObject avatar;
        [SerializeField] AnimatorController controller;
        [SerializeField] ToolPage[] pages = new ToolPage[0];
        [SerializeField] int step = QuickStep;
        [SerializeField] string buildTools = "";
        [SerializeField] string undone = ""; // the export that has to be connected again
        int openStep = -1;

        internal GameObject Avatar { get { return avatar; } }
        internal AnimatorController Controller { get { return controller; } }

        [MenuItem("Tools/VRC Avatar Refab")]
        static void Open()
        {
            var window = GetWindow<ToolkitWindow>(WindowTitle);
            window.minSize = new Vector2(1060, 680);
            if (window.avatar != null || Selection.activeGameObject == null) return;
            var animator = Selection.activeGameObject.GetComponentInParent<Animator>();
            if (animator != null) window.SetTarget(animator.gameObject, FindController(animator.gameObject));
        }

        static string WindowTitle { get { return "VRC Avatar Refab" + (Edition.Debug ? " (debug)" : ""); } }

        // Also runs when a window that was already open switches between the debug and release versions.
        void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle);
        }

        // The toggles package may have been imported again while the window is open.
        void OnProjectChange()
        {
            CheckImport();
            if (!Application.isPlaying && step < pages.Length && pages[step] != null) Page(step).OnProjectChanged();
            Repaint();
        }

        void CheckImport()
        {
            if (!Application.isPlaying) undone = AnimatorConnect.Undone(avatar, controller) ?? "";
        }

        void PutBack()
        {
            string text;
            try
            {
                text = AnimatorConnect.Repair(avatar, controller, undone);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                text = "The toggles could not be connected again. " + e.Message;
            }
            CheckImport();
            Repaint();
            Debug.Log(text);
            EditorUtility.DisplayDialog("VRC Avatar Refab", text, "OK");
        }

        void OnDestroy()
        {
            foreach (var page in pages) if (page != null) DestroyImmediate(page);
        }

        // Used by the merge step too, so the next steps work on the merged copy.
        internal void SetTarget(GameObject newAvatar, AnimatorController newController)
        {
            bool changed = avatar != newAvatar;
            avatar = newAvatar;
            if (changed) CheckParts();
            controller = newController;
            CheckImport();
            Repaint();
        }

        // Looks for parts that only work in VRChat, and keeps the warning at the top up to date.
        internal List<VRChatPart> CheckParts()
        {
            var parts = BuildToolCheck.Find(avatar);
            buildTools = BuildToolCheck.Warning(parts);
            return parts;
        }

        internal void GoTo(int index)
        {
            step = index;
            GUI.FocusControl(null); // or a text box would keep showing text from the other page
            Repaint();
            GUIUtility.ExitGUI();
        }

        static string Title(int index)
        {
            return (index == 0 || index == QuickStep ? "" : index + ". ") + Steps[index].Name;
        }

        // A step that is up to date with the avatar, for Quick setup.
        internal T Ready<T>() where T : ToolPage
        {
            var page = (T)Page(Array.FindIndex(Steps, s => s.Page == typeof(T)));
            page.Refresh(true);
            return page;
        }

        ToolPage Page(int index)
        {
            if (pages.Length != Steps.Length) Array.Resize(ref pages, Steps.Length);
            if (pages[index] == null)
            {
                pages[index] = (ToolPage)CreateInstance(Steps[index].Page);
                pages[index].hideFlags = HideFlags.HideAndDontSave;
            }
            pages[index].Window = this;
            return pages[index];
        }

        void OnGUI()
        {
            DrawTarget();
            // In Play mode the menu page is a working copy of the in-game menu. The other steps need Edit mode.
            int current = Application.isPlaying ? MenuStep : step;
            var page = Page(current);
            // Only before a layout, so the controls stay the same for the rest of the event.
            if (Event.current.type == EventType.Layout)
            {
                page.Refresh(openStep != current);
                openStep = current;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(SidebarWidth))) DrawSteps(current);
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.LabelField(Title(current), EditorStyles.largeLabel, GUILayout.Height(22));
                    page.DrawPage();
                }
            }
        }

        void DrawTarget()
        {
            EditorGUILayout.Space();
            var newAvatar = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Avatar", "The avatar's top object, from the Hierarchy."), avatar, typeof(GameObject), true);
            var newController = (AnimatorController)EditorGUILayout.ObjectField(
                new GUIContent("Animator with the toggles", "The avatar's FX controller. Found by itself when Somnium's settings or the Animator have one."), controller, typeof(AnimatorController), false);
            if (newAvatar != avatar)
            {
                SetTarget(newAvatar, FindController(newAvatar));
                GUIUtility.ExitGUI();
            }
            if (newController != controller)
            {
                SetTarget(avatar, newController);
                GUIUtility.ExitGUI();
            }
            if (undone.Length > 0 && !Application.isPlaying)
                using (new EditorGUILayout.HorizontalScope())
                {
                    ToolPage.Box("The toggles package was imported again, which put the VRChat animations back. Colors can turn pink and some toggles may stop working until you connect them again. The avatar keeps its menu and later steps.", MessageType.Warning);
                    if (GUILayout.Button("Connect again", GUILayout.Width(100), GUILayout.Height(38))) EditorApplication.delayCall += PutBack;
                }
            if (buildTools.Length > 0 && step != 0 && step != QuickStep)
                using (new EditorGUILayout.HorizontalScope())
                {
                    ToolPage.Box(buildTools, MessageType.Warning);
                    if (GUILayout.Button("What to do", GUILayout.Width(90), GUILayout.Height(38))) GoTo(0);
                }
            EditorGUILayout.Space();
        }

        void DrawSteps(int current)
        {
            DrawStep(QuickStep, current, 40);
            EditorGUILayout.LabelField("Or step by step:", EditorStyles.miniLabel, GUILayout.Width(SidebarWidth - 8));
            for (int i = 0; i < QuickStep; i++) DrawStep(i, current, 28);
            if (Application.isPlaying) ToolPage.Box("Leave Play mode for the other steps.", MessageType.None);
            EditorGUILayout.LabelField("Version " + Edition.Version + (Edition.Debug ? " (debug)" : ""), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(SidebarWidth - 8));
        }

        void DrawStep(int i, int current, float height)
        {
            using (new EditorGUI.DisabledScope(Application.isPlaying && i != MenuStep))
            {
                var style = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontStyle = i == current ? FontStyle.Bold : FontStyle.Normal };
                bool picked = GUILayout.Toggle(i == current, Title(i), style, GUILayout.Height(height));
                if (picked && i != current) GoTo(i);
            }
        }

        // An avatar with a menu from step 7 runs a copy of its animator, so go back to the one that copy came from.
        // Otherwise use the Main Animator in Somnium's avatar settings, or the one on the Animator.
        internal static AnimatorController FindController(GameObject target)
        {
            if (target == null) return null;
            var source = MenuPage.SavedSource(target);
            if (source != null) return source;
            var main = FindMainAnimator(target);
            if (main != null && main.objectReferenceValue is AnimatorController) return (AnimatorController)main.objectReferenceValue;
            var animator = target.GetComponent<Animator>();
            return animator != null ? animator.runtimeAnimatorController as AnimatorController : null;
        }

        // The Main Animator field in Somnium's avatar settings, or null.
        internal static SerializedProperty FindMainAnimator(GameObject target)
        {
            foreach (var component in target.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null) continue; // missing script
                var property = new SerializedObject(component).FindProperty("AnimationsConfig.MainAnimator");
                if (property != null && property.propertyType == SerializedPropertyType.ObjectReference) return property;
            }
            return null;
        }
    }
}
