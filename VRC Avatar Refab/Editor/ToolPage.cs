// One step of VRC Avatar Refab. ToolkitWindow draws the steps and holds the avatar and animator they share.

using System;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public abstract class ToolPage : ScriptableObject
    {
        [SerializeField] GameObject seenAvatar;
        [SerializeField] AnimatorController seenController;

        internal ToolkitWindow Window { get; set; }

        // Text that continues on the next line when the window is too narrow, instead of being cut off.
        static GUIStyle report, title;
        internal static GUIStyle ReportStyle { get { return report ?? (report = new GUIStyle(EditorStyles.textArea) { wordWrap = true }); } }
        internal static GUIStyle TitleStyle { get { return title ?? (title = new GUIStyle(EditorStyles.boldLabel) { wordWrap = true }); } }

        // For a look at toggles that aren't connected to the avatar yet.
        [NonSerialized] internal GameObject StandInAvatar;
        [NonSerialized] internal AnimatorController StandInController;

        protected GameObject avatar { get { return StandInAvatar != null ? StandInAvatar : Window != null ? Window.Avatar : null; } }
        protected AnimatorController controller { get { return StandInController != null ? StandInController : Window != null ? Window.Controller : null; } }

        // The copy buttons are only in the debug version.
        internal static bool CopyButton(string label, params GUILayoutOption[] options)
        {
            return Edition.Debug && GUILayout.Button(label, options);
        }

        // Says under a button why it is grayed out. Draws nothing when there is no reason.
        internal static void GrayedOut(string reason)
        {
            if (reason != null) EditorGUILayout.LabelField("Grayed out: " + reason, EditorStyles.wordWrappedMiniLabel);
        }

        // A help box with a color behind it: blue explains, yellow warns, red is a problem.
        internal static void Box(string text, MessageType type)
        {
            EditorGUILayout.HelpBox(text, type);
            if (Event.current.type != EventType.Repaint || type == MessageType.None) return;
            EditorGUI.DrawRect(GUILayoutUtility.GetLastRect(), type == MessageType.Error ? new Color(0.9f, 0.25f, 0.2f, 0.22f)
                : type == MessageType.Warning ? new Color(0.95f, 0.75f, 0.1f, 0.2f) : new Color(0.25f, 0.55f, 0.95f, 0.12f));
        }

        // What a preview or a check found, in one line: green when the tool can be skipped or is done, yellow when there is something to look at, red after an error.
        internal class Verdict
        {
            public bool Skip, Failed;
            public string Text;

            public static Verdict Green(string text) { return new Verdict { Skip = true, Text = text }; }
            public static Verdict Yellow(string text) { return new Verdict { Text = text }; }

            public static Verdict Red(string text) { return new Verdict { Failed = true, Text = text }; }

            // Sums up a result text that a tool wrote. Short messages say enough by themselves.
            public static void Show(string result)
            {
                if (result.Length == 0) return;
                bool stopped = result.StartsWith("Stopped", StringComparison.Ordinal) || result.Contains("STOPPED:");
                bool nothing = !stopped && (result.Contains("Nothing was changed.") || result.Contains("nothing was changed.") || result.Contains("run this again."));
                bool failed = result.StartsWith("The toggles could not be connected", StringComparison.Ordinal);
                if (stopped || failed) Red("It stopped because of an error. The result says what went wrong.").Draw();
                else if (nothing) Yellow("Nothing was changed. The result says why.").Draw();
                else if (!result.Contains("\n")) Yellow(result).Draw();
                else if (result.Contains("\nCheck these:") || result.Contains("\nCheck: ") || result.Contains(", so check how ")) Yellow("Done, but there are things to check. The result lists them.").Draw();
                else Green("Done. The result has the details.").Draw();
            }

            public void Draw()
            {
                if (style == null) style = new GUIStyle(EditorStyles.label) { wordWrap = true, padding = new RectOffset(8, 8, 5, 5) };
                var content = new GUIContent((Skip ? "\u2714  " : Failed ? "\u2716  " : "\u26A0  ") + Text);
                var rect = GUILayoutUtility.GetRect(content, style, GUILayout.ExpandWidth(true));
                EditorGUI.DrawRect(rect, Skip ? new Color(0.25f, 0.75f, 0.35f, 0.3f) : Failed ? new Color(0.9f, 0.25f, 0.2f, 0.35f) : new Color(0.95f, 0.75f, 0.1f, 0.35f));
                GUI.Label(rect, content, style);
            }

            static GUIStyle style;
        }

        // What one step did for Quick setup. "Check" means that it is done, but there is something to look at.
        internal enum Level { Done, Skipped, Check, Stopped }

        internal class Outcome
        {
            public Level Level;
            public string Text, Detail;

            public static Outcome Done(string text, string detail = "") { return new Outcome { Level = Level.Done, Text = text, Detail = detail }; }
            public static Outcome Skip(string text) { return new Outcome { Level = Level.Skipped, Text = text, Detail = "" }; }
            public static Outcome Check(string text, string detail = "") { return new Outcome { Level = Level.Check, Text = text, Detail = detail }; }
            public static Outcome Stop(string text, string detail = "") { return new Outcome { Level = Level.Stopped, Text = text, Detail = detail }; }

            // The list that a tool put under "Check these", or "".
            public static string ToCheck(string report)
            {
                int start = report.IndexOf("\nCheck these:", StringComparison.Ordinal);
                return start < 0 ? "" : report.Substring(start + "\nCheck these:".Length).Trim();
            }
        }

        protected abstract void Draw();

        // The avatar or animator is not the one this page last saw.
        protected virtual void OnTargetChanged() { }

        // The page was opened from another step.
        protected virtual void OnOpened() { }

        // The project changed while this page was open.
        internal virtual void OnProjectChanged() { }

        internal void Refresh(bool opened)
        {
            if (seenAvatar != avatar || seenController != controller)
            {
                seenAvatar = avatar;
                seenController = controller;
                OnTargetChanged();
            }
            else if (opened) OnOpened();
        }

        internal void DrawPage()
        {
            Draw();
        }

        protected void Repaint()
        {
            if (Window != null) Window.Repaint();
        }

        protected void ShowNotification(GUIContent text)
        {
            if (Window != null) Window.ShowNotification(text);
        }
    }
}
