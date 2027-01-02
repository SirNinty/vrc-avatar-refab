// Step 7 of VRC Avatar Refab: build the menu.
//
// Finds the toggles, choices and sliders in an avatar's animator and builds a Somnium menu from them:
// the Main Animator, the parameters with their buttons, and the hand gestures.
// Names and defaults come from the avatar's VRChat menu files when they are in the project. VRChat's SDK is not needed.
//
// Your animator is never edited. Each run writes a copy to Assets/SomniumMenuBuilder and the avatar uses that copy.
// The choices you make in this window are saved next to it, so you can come back and change them.
// In Play mode the window turns into a working copy of the menu, for testing the avatar.
//
// Inspired by Gesture Manager by BlackStartx: https://github.com/BlackStartx/VRC-Gesture-Manager
// It contains no code from Gesture Manager, and is not made or endorsed by its author.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    using Item = SomniumMenuModel.Item;
    using Kind = SomniumMenuModel.Kind;
    using Entry = SomniumMenuModel.Entry;
    using Button = SomniumMenuModel.Button;
    using Types = Dictionary<string, AnimatorControllerParameterType>;

    public class MenuPage : ToolPage
    {
        const string OutputParent = "Assets/SomniumMenuBuilder";
        const int MaxSynced = 32, MaxParameters = 100; // from Somnium's documentation
        // Somnium adds a Reset button and spreads everything over pages. With more than 22 buttons in all it makes one page too few, puts
        // the rest on the last page, and shows that page empty because it has more buttons than places. Found by Shodah, who made
        // AvatarForge, and it fits all of our own uploads: 22 buttons lost page 2, and 141 buttons lost page 13.
        const int MaxShown = 21;
        const int FirstPageButtons = 11, OtherPageButtons = 10; // counted in Somnium's menu, not documented

        // Somnium's gesture names with the numbers VRChat uses for the same hand signs. VRChat's open hand (2) has no match in Somnium.
        static readonly KeyValuePair<string, int>[] Gestures =
        {
            new KeyValuePair<string, int>("FIST", 1), new KeyValuePair<string, int>("POINT", 3), new KeyValuePair<string, int>("PEACE", 4),
            new KeyValuePair<string, int>("ROCK", 5), new KeyValuePair<string, int>("PISTOL", 6), new KeyValuePair<string, int>("THUMB_UP", 7)
        };

        // Saved in a file for each avatar.
        [Serializable]
        class Settings
        {
            public string Source = "", Output = ""; // GUIDs of your animator and of the copy this tool made
            public List<string> Written = new List<string>(); // parameters this tool put on the avatar
            public List<Item> Items = new List<Item>();
        }

        [SerializeField] Settings settings = new Settings();
        [SerializeField] List<string> skipped = new List<string>();
        [SerializeField] List<string> leftovers = new List<string>(); // do nothing on this avatar any more
        [SerializeField] Drivers drivers = new Drivers(); // which toggles VRChat switched off for each other
        [SerializeField] bool allowInternal;
        [SerializeField] string vrcFolder = "";
        [SerializeField] int vrcFiles;
        [SerializeField] string result = "";
        [SerializeField] int tab;
        [SerializeField] int wheelPage = 1;
        Vector2 scroll;
        // All items in menu order: gestures, then the wheel with its empty slots, then what is left out.
        List<Item> items { get { return settings.Items; } set { settings.Items = value; } }
        List<Item> shown = new List<Item>();
        List<Item> listed = new List<Item>();
        readonly Dictionary<Item, Entry> built = new Dictionary<Item, Entry>();
        // Without this, Unity turns "nothing" into an empty item whenever it reloads the scripts, for example around Play mode.
        [NonSerialized] Item dragged, slidingItem;
        bool draggedFromWheel, showLeftOut, showSkipped;

        Entry Get(Item item)
        {
            Entry entry;
            if (!built.TryGetValue(item, out entry)) built[item] = entry = SomniumMenuModel.Build(item);
            return entry;
        }

        int Count(Item item)
        {
            return Get(item).Buttons.Count;
        }

        List<Item> Wheel()
        {
            return items.Where(i => i.Ticked && Count(i) > 0).ToList();
        }

        protected override void Draw()
        {
            built.Clear();
            ToolPage.Box("Builds a Somnium menu from the toggles in your avatar's animator. Your animator is not edited: the avatar gets a copy of it.", MessageType.Info);
            if (Application.isPlaying)
            {
                scroll = EditorGUILayout.BeginScrollView(scroll);
                DrawPlayMenu();
                EditorGUILayout.EndScrollView();
                return;
            }

            // A suggested menu counts as if it is in use already.
            int synced = items.Count(i => i.Ticked && i.Kind != Kind.Gap) - (plan != null ? ideas.Sum(i => i.Saves) : 0);
            string problem = plan != null ? "A suggested menu is waiting on the Items tab. Press Use this menu or Cancel there first." : Problem(synced);
            if (problem != null) ToolPage.Box(problem, MessageType.Warning);
            using (new EditorGUI.DisabledScope(problem != null))
                if (GUILayout.Button("Set up the Somnium menu", GUILayout.Height(28))) EditorApplication.delayCall += Run;
            Verdict.Show(result);
            if (result.Length > 0)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("The result is at the bottom of the page.");
                    if (CopyButton("Copy result", GUILayout.Width(100))) EditorGUIUtility.systemCopyBuffer = result;
                }

            DrawGone();
            tab = GUILayout.Toolbar(Mathf.Min(tab, 1), new[] { "Items", "Menu order" });
            if (items.Count > 0) DrawCounter(Used() - (plan != null ? ideas.Sum(i => i.Saves) : 0));
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (items.Count == 0) EditorGUILayout.LabelField(controller == null ? "Pick your avatar and its FX controller at the top of the window to start." : "No toggles or sliders were found in this controller.", EditorStyles.wordWrappedLabel);
            else if (tab == 0) DrawItems();
            else DrawOrder();
            if (result.Length > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.TextArea(result, ReportStyle);
            }
            if (tab == 1) DrawCredit();
            EditorGUILayout.EndScrollView();
        }

        // Sits above the scrolling part, so it stays in view. Its height never changes, so the list does not jump when the limit is passed.
        static void DrawCounter(int used)
        {
            int left = MaxShown - used;
            var row = EditorGUILayout.GetControlRect(false, 28);
            EditorGUI.DrawRect(row, left < 0 ? new Color(0.9f, 0.25f, 0.2f, 0.35f) : left == 0 ? new Color(0.95f, 0.65f, 0.1f, 0.3f) : new Color(0.25f, 0.75f, 0.35f, 0.25f));
            var number = new GUIStyle(EditorStyles.boldLabel) { fontSize = 17, alignment = TextAnchor.MiddleCenter };
            GUI.Label(new Rect(row.x, row.y, 84, row.height), used + "/" + MaxShown, number);
            string text = left > 1 ? left + " places left in the menu."
                        : left == 1 ? "1 place left in the menu."
                        : left == 0 ? "The menu is full."
                        : "Leave out " + -left + " more, or combine some.";
            string why = "Counts the buttons in the menu. A toggle or slider is one button, a combined slider too, and gestures have none. With more than " + MaxShown +
                         ", Somnium shows the last page empty, and that page can hold up to 20 of your buttons.";
            var style = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            GUI.Label(new Rect(row.x + 88, row.y, Mathf.Max(0, row.width - 88), row.height), new GUIContent(left < 0 ? text + " Otherwise the last page comes up blank." : text, why), style);
        }

        static void DrawCredit()
        {
            EditorGUILayout.Space();
            if (EditorGUILayout.LinkButton("Inspired by Gesture Manager by BlackStartx")) Application.OpenURL("https://github.com/BlackStartx/VRC-Gesture-Manager");
        }

        // ---- Items ----

        // What the toolkit can't know: a few choices of taste. Every item can still be changed below.
        void DrawPreferences()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(vrcFiles > 0 ? "Item names come from " + (vrcFiles == 1 ? "the VRChat menu." : vrcFiles + " VRChat menu files.")
                                             : "No VRChat menu was found, so names and starting values are taken from the animator, where clothes are often all off. Export the toggles again with the newest PhysBone Exporter and import \"VRChat menu.txt\" from the package, then press Start again.", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Pick menu folder...", GUILayout.Width(140))) EditorApplication.delayCall += PickFolder;
                if (GUILayout.Button(new GUIContent("Start again", "Reads the animator again and forgets the choices made in this window."), GUILayout.Width(90))) EditorApplication.delayCall += Scan;
            }
            var types = items.Where(i => i.IsType).ToList();
            var colors = items.Where(i => MenuPlan.IsRealColor(i) && i.Kind != Kind.Gap && CanUse(i)).ToList();
            var gestures = items.Where(i => i.Kind == Kind.Gesture).ToList();
            if (types.Count + colors.Count + gestures.Count == 0) return;
            EditorGUILayout.LabelField("Your preferences", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(plan != null))
            {
                if (types.Count > 0)
                {
                    int now = types.All(i => i.AsButtons) ? 1 : types.Any(i => i.AsButtons) ? -1 : 0;
                    int picked = Preference("Sets, such as hairstyles", now, "One slider each", "A button for each item",
                                            "A slider takes one slot on the wheel for the whole set. Buttons show each name but fill more pages. Sets with more than " + SomniumMenuModel.MaxButtons + " buttons stay on a slider. You can also choose this for each set below.");
                    if (picked != now) foreach (var item in types) item.AsButtons = picked == 1;
                }
                if (colors.Count > 0)
                {
                    int now = Ticked(colors), picked = Preference("Colors", now, "In the menu", "Keep the default colors", "Whether players can change " + (colors.Count == 1 ? "the color item." : "the " + colors.Count + " color items."));
                    if (picked != now) foreach (var item in colors) item.Ticked = picked == 0;
                    if (picked >= 0 && picked != now) keepColors = picked == 0;
                }
                if (gestures.Count > 0)
                {
                    int now = Ticked(gestures), picked = Preference("Hand gestures", now, "On", "Off", "Hand signs that change something, such as fists changing the face. They work in VR only and take no place in the menu.");
                    if (picked != now) foreach (var item in gestures) item.Ticked = picked == 0;
                }
            }
            EditorGUILayout.Space();
        }

        // Neither choice is lit while it differs between the items. The explanation shows when the mouse is over the label.
        static int Preference(string label, int now, string first, string second, string why)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(label, why), GUILayout.Width(170));
                int picked = GUILayout.Toolbar(now, new[] { new GUIContent(first, why), new GUIContent(second, why) }, GUILayout.Width(360));
                GUILayout.FlexibleSpace();
                return picked;
            }
        }

        // 0 when all are ticked, 1 when none are, and -1 for some.
        static int Ticked(List<Item> some)
        {
            int ticked = some.Count(i => i.Ticked);
            return ticked == some.Count ? 0 : ticked == 0 ? 1 : -1;
        }

        void DrawStyle(Item item)
        {
            int buttons = Get(item).Options.Count - 1;
            var options = new[] { "One slider", buttons + (buttons == 1 ? " button" : " buttons") };
            int now = item.AsButtons ? 1 : 0;
            int picked = EditorGUILayout.Popup(now, options, GUILayout.Width(100));
            if (picked != now) item.AsButtons = picked == 1;
        }

        void DrawItems()
        {
            DrawPreferences();
            DrawSets();
            DrawIdeas();
            ToolPage.Box("Tick what players can change. Everything ticked is synced, so other people see it. The rest keeps its default look.\n" +
                                    "The name you type is the button's name in the game. Open an item to rename its options, untick ones you removed, set the default or change the slider order. " +
                                    "To save places in the menu, mark a few small items that belong together and press \"Combine\". Do one group at a time, because everything you mark becomes one slider.", MessageType.Info);
            var marked = items.Where(i => i.Picked && SomniumMenuModel.CanCombine(i)).ToList();
            int combinations = marked.Aggregate(1, (n, i) => Mathf.Min(9999, n * Get(i).Options.Count));
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(marked.Count < 2 || combinations > 40))
                    if (GUILayout.Button("Combine", GUILayout.Width(100))) EditorApplication.delayCall += () => Combine(marked);
                if (marked.Count > 0 && GUILayout.Button("Clear marks", GUILayout.Width(90))) EditorApplication.delayCall += () => { foreach (var item in marked) item.Picked = false; Repaint(); };
                GUILayout.Label(marked.Count < 2 ? "Mark two or more items on the right. They become one item with every combination."
                              : combinations > 40 ? "That would make " + combinations + " combinations, and 40 is the most. Mark fewer items, and combine one group at a time."
                              : marked.Count + " items become one with " + combinations + " combinations and save " + (marked.Count - 1) + (marked.Count == 2 ? " place." : " places."), EditorStyles.wordWrappedLabel);
            }

            EditorGUILayout.Space();
            if (Event.current.type == EventType.Layout) FindMissingColors();
            foreach (var item in items.Where(i => i.Ticked && i.Kind != Kind.Gap).ToList()) DrawItem(item);
            var leftOut = items.Where(i => !i.Ticked && i.Kind != Kind.Gap).ToList();
            var usable = leftOut.Where(CanUse).ToList();
            int locked = leftOut.Count - usable.Count + Dead().Count();
            if (leftOut.Count + locked > 0)
            {
                EditorGUILayout.Space();
                showLeftOut = EditorGUILayout.Foldout(showLeftOut, "Left out: " + usable.Count + " items" + (locked > 0 ? ", and " + locked + " grayed out" : ""), true);
                if (showLeftOut) DrawLeftOut(leftOut, usable);
            }
            if (skipped.Count == 0) return;
            showSkipped = EditorGUILayout.Foldout(showSkipped, "Not listed: " + skipped.Count + " that VRChat or face tracking controls, and Somnium does not", true);
            if (showSkipped) EditorGUILayout.LabelField(string.Join(", ", skipped), EditorStyles.wordWrappedMiniLabel);
        }

        // Items that had no button in VRChat are grayed out, unless the user asks for them.
        bool CanUse(Item item)
        {
            return item.Ticked || !item.Internal || allowInternal;
        }

        // Without VRCFury's own parameters, which nobody would look for.
        IEnumerable<string> Dead()
        {
            return leftovers.Where(n => !SomniumMenuModel.IsFury(n));
        }

        void DrawLeftOut(List<Item> leftOut, List<Item> usable)
        {
            foreach (var item in usable) DrawItem(item);
            if (leftOut.Any(i => i.Internal))
            {
                EditorGUILayout.Space();
                allowInternal = EditorGUILayout.ToggleLeft("Let me use items that had no button in VRChat", allowInternal);
            }
            foreach (var item in leftOut.Except(usable))
                DrawLocked(item.Label, string.Join(", ", item.Parts), "Had no menu button in VRChat. Contacts or other animations usually work these.");
            foreach (string name in Dead()) DrawLocked(SomniumMenuModel.Pretty(name), name, drivers.Presets.Contains(name)
                ? "Only switched other toggles in VRChat, which Somnium can't do." : "Changes nothing on this avatar any more. Step 6 can remove it.");
        }

        static void DrawLocked(string label, string parameter, string why)
        {
            using (new EditorGUI.DisabledScope(true))
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.Toggle(false, GUILayout.Width(18));
                EditorGUILayout.TextField(label, GUILayout.Width(240));
                GUILayout.Label(new GUIContent(why, parameter + ": " + why), EditorStyles.wordWrappedMiniLabel, GUILayout.ExpandWidth(true));
            }
        }

        void DrawItem(Item item)
        {
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                if (ideas.Count > 0)
                {
                    var idea = ideas.FirstOrDefault(i => i.Items.Contains(item));
                    if (idea != null) EditorGUI.DrawRect(row.rect, Tint(idea));
                    GUILayout.Label(idea != null ? Number(idea) : "", EditorStyles.boldLabel, GUILayout.Width(18));
                }
                item.Ticked = EditorGUILayout.Toggle(item.Ticked, GUILayout.Width(18));
                if (item.Kind == Kind.Gesture) GUILayout.Label(item.Label, GUILayout.Width(240));
                else item.Label = EditorGUILayout.TextField(item.Label, GUILayout.Width(240));
                if (item.IsType) DrawStyle(item);
                else GUILayout.Label(item.Kind == Kind.Gesture ? "gestures" : item.Kind == Kind.Slider ? "slider" : "on/off", GUILayout.Width(100));
                string from = string.Join(", ", item.Parts);
                // Takes all the room there is. Next to a flexible space, Unity can move the last word to a second line and cut it off.
                GUILayout.Label(new GUIContent(from, from), EditorStyles.wordWrappedMiniLabel, GUILayout.ExpandWidth(true));
                if (item.Parts.Length > 1 && GUILayout.Button("Split", GUILayout.Width(50))) EditorApplication.delayCall += () => Split(item);
                if (item.Kind != Kind.Gesture && GUILayout.Button(item.Open ? "Close" : "Open", GUILayout.Width(50))) item.Open = !item.Open;
                if (SomniumMenuModel.CanCombine(item)) item.Picked = GUILayout.Toggle(item.Picked, new GUIContent("", "Mark for Combine"), GUILayout.Width(18));
                else GUILayout.Space(22);
            }
            string glow = GlowNote(item);
            if (glow != null)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(ideas.Count > 0 ? 44 : 22);
                    GUILayout.Label(EditorGUIUtility.IconContent("console.warnicon.sml"), GUILayout.Width(20));
                    GUILayout.Label(glow, EditorStyles.wordWrappedMiniLabel, GUILayout.ExpandWidth(true));
                }
            List<Item> colors;
            if (item.Ticked && missing.TryGetValue(item, out colors))
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(ideas.Count > 0 ? 44 : 22);
                    GUILayout.Label("Not in the menu, but it goes with this: " + string.Join(", ", colors.Select(c => c.Label)), EditorStyles.wordWrappedMiniLabel, GUILayout.ExpandWidth(true));
                    if (GUILayout.Button("Add", GUILayout.Width(50))) EditorApplication.delayCall += () => { foreach (var color in colors) color.Ticked = true; Repaint(); };
                }
            if (!item.Open) return;
            EditorGUI.indentLevel += 2;
            if (item.Kind == Kind.Slider)
            {
                item.SliderDefault = EditorGUILayout.FloatField("Default", item.SliderDefault, GUILayout.Width(300));
                item.Min = EditorGUILayout.FloatField("Lowest", item.Min, GUILayout.Width(300));
                item.Max = EditorGUILayout.FloatField("Highest", item.Max, GUILayout.Width(300));
                if (item.Type == SomniumMenuModel.Float && item.Parts.Length == 1 &&
                    GUILayout.Button(new GUIContent("Use an on/off button instead", "For an effect that only has an off (0) and an on (1)."), GUILayout.Width(220)))
                {
                    item.Kind = Kind.Options;
                    item.Default = item.SliderDefault > 0.5f ? 1 : 0;
                    item.Options = new List<SomniumMenuModel.Option>
                    {
                        new SomniumMenuModel.Option { Name = item.Label + " off", Values = new[] { 0f } },
                        new SomniumMenuModel.Option { Name = item.Label, Values = new[] { 1f } }
                    };
                }
            }
            else
            {
                item.Default = EditorGUILayout.Popup("Default look", item.Default, item.Options.Select((o, i) => (i + 1) + ". " + o.Name.Replace('/', '-')).ToArray(), GUILayout.Width(400));
                for (int i = 0; i < item.Options.Count; i++)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var option = item.Options[i];
                        GUILayout.Space(30);
                        using (new EditorGUI.DisabledScope(i == item.Default)) option.On = GUILayout.Toggle(option.On || i == item.Default, "", GUILayout.Width(18));
                        option.Name = GUILayout.TextField(option.Name, GUILayout.Width(260));
                        using (new EditorGUI.DisabledScope(i == 0)) if (GUILayout.Button("Up", GUILayout.Width(40))) Swap(item, i, i - 1);
                        using (new EditorGUI.DisabledScope(i == item.Options.Count - 1)) if (GUILayout.Button("Down", GUILayout.Width(50))) Swap(item, i, i + 1);
                        if (i == item.Default) GUILayout.Label("default", EditorStyles.miniLabel);
                        string lost = Lost(item, option);
                        if (lost != null) GUILayout.Label(new GUIContent(IsGone(item, option) ? "its mesh is gone" : "part of it is gone", "No longer on this avatar: " + lost), EditorStyles.miniLabel);
                    }
            }
            EditorGUI.indentLevel -= 2;
            EditorGUILayout.Space();
        }

        // Sliders that brighten what glows, on an avatar where little or nothing does. By parameter.
        Dictionary<string, string> glowNotes = new Dictionary<string, string>();

        string GlowNote(Item item)
        {
            string note;
            return item.Kind == Kind.Slider && item.Parts.Length == 1 && glowNotes.TryGetValue(item.Parts[0], out note) ? note : null;
        }

        static void Swap(Item item, int a, int b)
        {
            var option = item.Options[a];
            item.Options[a] = item.Options[b];
            item.Options[b] = option;
            if (item.Default == a) item.Default = b;
            else if (item.Default == b) item.Default = a;
        }

        void Combine(List<Item> marked, string name = null)
        {
            if (marked.Any(i => !items.Contains(i))) return;
            var combined = SomniumMenuModel.Combine(marked);
            if (name != null) combined.Label = name;
            combined.Open = name == null;
            items.Insert(items.Where(marked.Contains).Select(i => items.IndexOf(i)).Min(), combined);
            items.RemoveAll(marked.Contains);
            Repaint();
        }

        // ---- Suggested combinations ----

        // Not saved: the items they point to are other objects after Unity reloads.
        [NonSerialized] List<MenuIdea> ideas = new List<MenuIdea>();
        [NonSerialized] bool asked, more;
        [NonSerialized] MenuPlan plan; // the suggested menu, until it is used or cancelled
        [NonSerialized] string before; // the items from before the suggestion, for Cancel
        [NonSerialized] string planned = ""; // what was left out, after the suggestion is used
        [SerializeField] bool keepColors = true; // the preference about colors

        // Easy to tell apart in Unity's dark and light look. Each group also has a number, for people who can't tell the colors apart.
        static readonly Color[] IdeaColors =
        {
            new Color(0.13f, 0.59f, 0.95f), new Color(1f, 0.60f, 0f), new Color(0.30f, 0.69f, 0.31f), new Color(0.91f, 0.12f, 0.39f),
            new Color(0.61f, 0.35f, 0.85f), new Color(0f, 0.74f, 0.83f), new Color(0.95f, 0.85f, 0.15f), new Color(0.60f, 0.45f, 0.35f)
        };

        static Color Tint(MenuIdea idea)
        {
            var color = IdeaColors[idea.Color % IdeaColors.Length];
            color.a = 0.35f;
            return color;
        }

        static string Number(MenuIdea idea)
        {
            return (idea.Color + 1).ToString(CultureInfo.InvariantCulture);
        }

        // Whether an item takes one of the places in the menu.
        static bool Counts(Item item)
        {
            return item.Kind != Kind.Gap && item.Kind != Kind.Gesture;
        }

        // Buttons in the menu. A slider or a toggle has one, and an item with a button for each choice has several.
        int Used()
        {
            return items.Where(i => i.Ticked && Counts(i)).Sum(i => Count(i));
        }

        int Over()
        {
            return Used() - MaxShown;
        }

        // Ticks everything, makes the sets, and then combines or leaves out as little as possible until it fits.
        void SuggestMenu()
        {
            SuggestMenu(null, null, true);
        }

        // "always" and "never" have parameters whose items the user wants in the menu, or doesn't.
        void SuggestMenu(ICollection<string> always, ICollection<string> never, bool look)
        {
            before = JsonUtility.ToJson(settings);
            foreach (var offer in Offers()) MakeSet(offer);
            if (look) ReadPlaces();
            Func<Item, bool> must = i => always != null && i.Parts.Any(always.Contains), not = i => never != null && !must(i) && i.Parts.Any(never.Contains);
            bool gestures = items.All(i => i.Kind != Kind.Gesture) || items.Any(i => i.Kind == Kind.Gesture && i.Ticked);
            var wanted = items.Where(i => i.Kind != Kind.Gap && (i.Ticked || !i.Internal) && !(i.Kind == Kind.Gesture && !gestures) && !(MenuPlan.IsRealColor(i) && !keepColors) &&
                                          !(i.Parts.Length > 0 && i.Kind != Kind.Gesture && i.Parts.All(leftovers.Contains)) && !i.Parts.Any(drivers.Presets.Contains) && !AllGone(i)).ToList();
            wanted = items.Where(i => i.Kind != Kind.Gap && (must(i) || wanted.Contains(i) && !not(i))).ToList();
            MenuPlan.Must = new HashSet<Item>(wanted.Where(must));
            var noEffect = wanted.Where(i => !must(i) && GlowNote(i) == GlowCheck.Nothing).ToList();
            wanted = wanted.Except(noEffect).ToList();
            MenuPlan.HardToSee = new HashSet<Item>(wanted.Where(i => GlowNote(i) != null));
            MenuPlan.Toggles = new Dictionary<Item, List<Item>>();
            if (pairs != null)
                foreach (var item in wanted)
                {
                    var toggles = pairs.TogglesOf(item, wanted);
                    if (toggles.Count > 0) MenuPlan.Toggles[item] = toggles;
                }
            var real = wanted.Where(Counts).ToList();
            // An item with several buttons takes more than one place.
            plan = MenuPlan.Make(real, Mathf.Max(1, MaxShown - real.Sum(i => Mathf.Max(0, Count(i) - 1))));
            plan.NoEffect = noEffect;
            var leftOut = new HashSet<Item>(plan.Tuning.Concat(plan.NoRoom));
            foreach (var item in items) if (item.Kind != Kind.Gap) item.Ticked = wanted.Contains(item) && !leftOut.Contains(item);
            ideas = plan.Ideas.ToList();
            asked = more = false;
            planned = "";
            Repaint();
        }

        // One line in Quick setup's list of what goes in the menu.
        internal class Row
        {
            public string Label, Where;
            public string[] Parts;
            public bool In;
        }

        [NonSerialized] string fresh; // the items before anything was suggested

        // For Quick setup: the menu it would make, without changing anything on the avatar.
        internal List<Row> Preview(bool colors, bool gestures, ICollection<string> always, ICollection<string> never)
        {
            bool first = fresh == null;
            if (first)
            {
                Scan();
                fresh = JsonUtility.ToJson(settings);
            }
            else settings = JsonUtility.FromJson<Settings>(fresh);
            built.Clear();
            keepColors = colors;
            foreach (var item in items.Where(i => i.Kind == Kind.Gesture)) item.Ticked = gestures;
            SuggestMenu(always, never, first);
            var rows = new List<Row>();
            foreach (var item in items.Where(i => Counts(i) && (i.Ticked || !i.Internal) && !i.Parts.All(leftovers.Contains) && !i.Parts.Any(drivers.Presets.Contains)))
            {
                var idea = plan.Ideas.Find(i => i.Items.Contains(item));
                rows.Add(new Row
                {
                    Label = item.Label, Parts = item.Parts, In = item.Ticked,
                    Where = !item.Ticked ? "left out" : idea != null ? "in " + idea.Name + ", with " + string.Join(", ", idea.Items.Where(i => i != item).Select(i => i.Label)) : ""
                });
            }
            return rows;
        }

        [SerializeField] bool chosen; // Quick setup has picked the items, so that later steps know what can still change

        // For Quick setup: picks what goes in the menu, without making it yet.
        internal Outcome Choose(bool colors, bool gestures, ICollection<string> always, ICollection<string> never)
        {
            if (items.Count == 0) return Outcome.Skip("The animator has no toggles, so there is no menu to make.");
            keepColors = colors;
            foreach (var item in items.Where(i => i.Kind == Kind.Gesture)) item.Ticked = gestures;
            SuggestMenu(always, never, true);
            UsePlan();
            chosen = true;
            return Outcome.Done("Picked what goes in the menu.");
        }

        // The parameters that the menu is going to work, with the ones that were on the avatar already.
        internal HashSet<string> Chosen()
        {
            if (!chosen) return null;
            var found = new HashSet<string>(items.Where(i => i.Ticked).SelectMany(i => i.Parts));
            SerializedObject data;
            SerializedProperty config;
            if (!FindConfig(out data, out config)) return found;
            var list = config.FindPropertyRelative("Parameters");
            for (int i = 0; i < list.arraySize; i++) found.Add(list.GetArrayElementAtIndex(i).FindPropertyRelative("Name").stringValue);
            return found;
        }

        // For Quick setup: sets up the menu that Choose picked.
        internal Outcome Auto(bool colors, bool gestures, ICollection<string> always, ICollection<string> never)
        {
            if (items.Count == 0) return Outcome.Skip("The animator has no toggles, so there is no menu to make.");
            SerializedObject data;
            SerializedProperty config;
            if (!FindConfig(out data, out config)) return Outcome.Stop("Somnium's avatar component is missing. Select the avatar, add Avatar SDK Config with Add Component in the Inspector, then try again.");
            if (!chosen) Choose(colors, gestures, always, never);
            // Combining can leave an item with more buttons than planned.
            var extra = new List<string>();
            while (Over() > 0)
            {
                var last = items.Last(i => i.Ticked && Counts(i));
                last.Ticked = false;
                extra.Add(last.Label);
            }
            string left = planned.Trim() + (extra.Count > 0 ? "\nAlso left out, because there is no room: " + string.Join(", ", extra) + "." : "");
            string problem = Problem(items.Count(i => i.Ticked && i.Kind != Kind.Gap));
            if (problem != null) return Outcome.Stop(problem);
            Run();
            if (!result.StartsWith("SOMNIUM MENU BUILDER", StringComparison.Ordinal)) return Outcome.Stop("The menu could not be made. " + result);
            string text = "Made a menu with " + Used() + " of " + MaxShown + " buttons" + (vrcFiles == 0 ? ". No VRChat menu was found, so check the names and the starting look" : "") + ".";
            return left.Trim().Length > 0 || vrcFiles == 0 ? Outcome.Check(text + (left.Trim().Length > 0 ? " Change it in step 7 if you miss something.\n" + left.Trim() : ""), result) : Outcome.Done(text, result);
        }

        // Every choice needs a mesh that is no longer there.
        bool AllGone(Item item)
        {
            return item.Kind == Kind.Options && !item.InMotion && item.Options.Count > 1 && item.Options.Where((o, i) => i != item.Default).All(o => IsGone(item, o));
        }

        void ReadPlaces()
        {
            try
            {
                EditorUtility.DisplayProgressBar("Build the menu", "Looking at where everything is worn", 0.5f);
                MenuIdea.Places = BodyPlaces.Find(avatar, controller);
            }
            catch (Exception e)
            {
                // The names alone still give a good suggestion.
                MenuIdea.Places = new Dictionary<string, string>();
                Debug.LogException(e);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        [NonSerialized] ColorPairs pairs; // which colors belong to which toggles
        [NonSerialized] Dictionary<Item, List<Item>> missing = new Dictionary<Item, List<Item>>(); // toggles in the menu whose colors aren't

        void FindMissingColors()
        {
            missing = new Dictionary<Item, List<Item>>();
            if (pairs == null || plan != null || !keepColors) return;
            var inMenu = items.Where(i => i.Ticked && i.Kind != Kind.Gap).ToList();
            foreach (var color in items.Where(i => !i.Ticked && i.Kind != Kind.Gap && CanUse(i) && GlowNote(i) == null && !i.Parts.All(leftovers.Contains)))
                foreach (var toggle in pairs.TogglesOf(color, inMenu))
                {
                    List<Item> list;
                    if (!missing.TryGetValue(toggle, out list)) missing.Add(toggle, list = new List<Item>());
                    list.Add(color);
                }
        }

        void UsePlan()
        {
            foreach (var idea in ideas.ToList()) Combine(idea.Items, idea.Name);
            planned = LeftOutNote();
            plan = null;
            ideas.Clear();
            Repaint();
        }

        void CancelPlan()
        {
            settings = JsonUtility.FromJson<Settings>(before);
            plan = null;
            ideas.Clear();
            Repaint();
        }

        string LeftOutNote()
        {
            Func<List<Item>, string> names = l => string.Join(", ", l.Where(i => items.Contains(i) && !i.Ticked).Select(i => i.Label));
            string tuning = names(plan.Tuning), room = names(plan.NoRoom), none = names(plan.NoEffect);
            return (none.Length > 0 ? "\nLeft out, because nothing on this avatar glows: " + none + "." : "") +
                   (tuning.Length > 0 ? "\nLeft out, because these only fine-tune the lighting: " + tuning + "." : "") +
                   (room.Length > 0 ? "\nLeft out, because there is no room: " + room + "." : "");
        }

        void DrawPlan()
        {
            if (plan == null)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("Suggest a menu that fits", "Starts from everything on the avatar, so it replaces what you ticked."), GUILayout.Width(180), GUILayout.Height(28))) EditorApplication.delayCall += SuggestMenu;
                    GUILayout.Label("Puts as much as possible in the menu, and combines or leaves out only what it has to. You see it first, and can change it afterwards.", EditorStyles.wordWrappedLabel);
                }
                if (planned.Length > 0) ToolPage.Box("The suggested menu is in place. To get something back, tick it under Left out below, and untick something else." + planned, MessageType.Info);
                return;
            }
            int total = Used() - ideas.Sum(i => i.Saves);
            string text = total + " of " + MaxShown + " places" + (ideas.Count == 0 ? ", with nothing combined." : ", with the " + (ideas.Count == 1 ? "combination" : ideas.Count + " combinations") + " below. The colors in the list show what goes together.");
            (total <= MaxShown ? Verdict.Green("This menu fits: " + text) : Verdict.Yellow("This menu doesn't fit yet: " + text + " Untick " + (total - MaxShown) + " more.")).Draw();
            string note = LeftOutNote().Trim();
            if (note.Length > 0) ToolPage.Box(note + "\nTo keep one of these, tick it under Left out and untick something else.", MessageType.Info);
            if (vrcFiles == 0) ToolPage.Box("This is a rougher suggestion than usual, because no VRChat menu was found. It can include things that were never in the avatar's menu. The top of this tab says how to add it.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(total > MaxShown))
                    if (GUILayout.Button("Use this menu", GUILayout.Height(28))) EditorApplication.delayCall += UsePlan;
                if (GUILayout.Button("Cancel", GUILayout.Width(90), GUILayout.Height(28))) EditorApplication.delayCall += CancelPlan;
            }
        }

        void Suggest()
        {
            ReadPlaces();
            // Toggles that belong in a set shouldn't be multiplied with each other.
            var inOffers = new HashSet<Item>(Offers().SelectMany(o => o));
            ideas = MenuIdea.Find(items.Where(i => !inOffers.Contains(i)).ToList(), Over());
            more = ideas.Count > IdeaColors.Length; // one color for each, so no two groups look the same
            ideas = ideas.Take(IdeaColors.Length).ToList();
            asked = true;
            Repaint();
        }

        string IdeaNote()
        {
            if (!asked) return "For your own choice of items: tick everything you want first, even when it's more than " + MaxShown + ". Nothing is combined until you say so.";
            int over = Over(), saves = ideas.Sum(i => i.Saves);
            string note = ideas.Count == 0 ? (more ? "Press the button again for more suggestions." : over > 0 ? "Your menu is " + over + " over the limit, and there are no more good combinations." : "There are no more good combinations.") + " You can also mark items yourself, or leave some out."
                : over > saves ? "Together these save " + saves + ", but your menu is " + over + " over the limit. " + (more ? "Combine these, then ask again for more." : "Leave out " + (over - saves) + " more.")
                : over > 0 ? "Your menu is " + over + " over the limit. The ones marked \"needed\" are enough to fix that, and the rest are optional."
                : "Your menu already fits, so these are optional. They make room for " + saves + " more.";
            return note + (Offers().Count > 0 ? " Make the sets above first, then ask again, because those save more." : "");
        }

        void DrawIdeas()
        {
            // Only before a layout, so the controls stay the same for the rest of the event.
            if (Event.current.type == EventType.Layout) ideas.RemoveAll(d => d.Items.Any(i => !i.Ticked || !items.Contains(i)));
            DrawPlan();
            if (plan == null)
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Suggest combinations", "Looks for ticked items that belong together, going by their names."), GUILayout.Width(180), GUILayout.Height(24))) EditorApplication.delayCall += Suggest;
                if (ideas.Count > 1 && GUILayout.Button("Combine all " + ideas.Count, GUILayout.Width(120), GUILayout.Height(24)))
                    EditorApplication.delayCall += () => { foreach (var idea in ideas.ToList()) Combine(idea.Items, idea.Name); };
                if (ideas.Count > 0 && GUILayout.Button("Hide", GUILayout.Width(60), GUILayout.Height(24))) EditorApplication.delayCall += () => { ideas.Clear(); asked = false; Repaint(); };
                GUILayout.Label(IdeaNote(), EditorStyles.wordWrappedLabel);
            }
            foreach (var idea in ideas)
                using (var row = new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUI.DrawRect(row.rect, Tint(idea));
                    GUILayout.Label(Number(idea), EditorStyles.boldLabel, GUILayout.Width(18));
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(idea.Name + (idea.Needed ? " (needed)" : "") + ": " + string.Join(", ", idea.Items.Select(i => i.Label)), TitleStyle);
                        GUILayout.Label("Why: " + idea.Why + " The slider gets " + idea.Steps + " steps, and it saves " + idea.Saves + (idea.Saves == 1 ? " place." : " places."), EditorStyles.wordWrappedLabel);
                    }
                    if (plan == null && GUILayout.Button("Combine", GUILayout.Width(80))) EditorApplication.delayCall += () => Combine(idea.Items, idea.Name);
                    if (plan == null && GUILayout.Button("Skip", GUILayout.Width(50))) EditorApplication.delayCall += () => { ideas.Remove(idea); Repaint(); };
                }
            if (ideas.Count > 0 && plan == null) EditorGUILayout.LabelField("Colors, sliders and large sets are not suggested, because combining those makes a slider too long to use.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();
        }

        // ---- Toggles that switch each other off ----

        // The sets that VRChat's parameter drivers made, as far as they are still separate on/off items.
        List<List<Item>> Offers()
        {
            var single = items.Where(i => i.Parts.Length == 1 && SomniumMenuModel.IsToggle(i) && CanUse(i)).GroupBy(i => i.Parts[0]).ToDictionary(g => g.Key, g => g.First());
            return drivers.Sets(single.ContainsKey).Select(s => items.Where(i => i.Parts.Length == 1 && s.Contains(i.Parts[0]) && single.ContainsValue(i)).ToList()).ToList();
        }

        void DrawSets()
        {
            var offers = Offers();
            if (offers.Count == 0) return;
            int saved = offers.Sum(o => Mathf.Max(0, o.Count(i => i.Ticked) - 1));
            ToolPage.Box("In VRChat, switching one of these on switches the others off. Somnium can't do that, so players could wear them all at once. " +
                                    "As a set they become one menu item, where only one can be on." + (saved > 0 ? " This also saves " + saved + (saved == 1 ? " place." : " places.") : ""), MessageType.Warning);
            foreach (var offer in offers)
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Make a set", GUILayout.Width(90))) EditorApplication.delayCall += () => MakeSet(offer);
                    string type = SetName(offer), names = string.Join(", ", offer.Select(i => i.Label));
                    GUILayout.Label(new GUIContent(type.Contains("/") ? names : type + ": " + names, string.Join("\n", offer.Select(i => i.Parts[0]))), EditorStyles.wordWrappedLabel);
                }
            if (offers.Count > 1 && GUILayout.Button("Make all " + offers.Count + " sets", GUILayout.Height(24))) EditorApplication.delayCall += () => { foreach (var offer in offers) MakeSet(offer); };
            EditorGUILayout.Space();
        }

        // What the set is, such as "Shoes", or a few of its names with a / between them.
        string SetName(List<Item> members)
        {
            return SomniumMenuModel.SetLabel(members, drivers.LayerOf(members.Select(i => i.Parts[0]).ToList()));
        }

        void MakeSet(List<Item> members)
        {
            if (members.Any(i => !items.Contains(i))) return;
            var set = SomniumMenuModel.OneOf(members, SetName(members));
            LeaveOutGone(set);
            items.Insert(items.IndexOf(members[0]), set);
            items.RemoveAll(members.Contains);
            Repaint();
        }

        void Split(Item item)
        {
            int place = items.IndexOf(item);
            if (place < 0) return;
            List<string> ignored;
            var again = Read(out ignored, true).Where(i => i.Parts.Length == 1 && item.Parts.Contains(i.Parts[0])).ToList();
            if (again.Count != item.Parts.Length)
            {
                result = "This item could not be split, because the animator no longer has all of its parameters.";
                Repaint();
                return;
            }
            foreach (var part in again) part.Ticked = item.Ticked;
            items.RemoveAt(place);
            items.InsertRange(place, again);
            Repaint();
        }

        // ---- Menu order ----

        void DrawOrder()
        {
            ToolPage.Box("The wheel looks like Somnium's menu. Drag an item onto a button to put it there, or onto MenuNext or MenuPrevious to " +
                                    "send it to that page. Click those two to turn the page. Drag an item off the wheel to remove it, which takes all of its buttons " +
                                    "and leaves their slots empty. Orange items in the list are not on the wheel; drag them onto it to add them.", MessageType.Info);
            shown = Wheel();
            int gaps = shown.Count(i => i.Kind == Kind.Gap);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(gaps == 0 ? "No empty slots." : "Empty slots: " + gaps + ". They are only for arranging. Somnium fills its pages without gaps, so anything after them moves up, also from one page to the page before it.",
                                EditorStyles.wordWrappedLabel);
                using (new EditorGUI.DisabledScope(gaps == 0))
                    if (GUILayout.Button("Close the gaps", GUILayout.Width(110)))
                    {
                        shown.RemoveAll(i => i.Kind == Kind.Gap);
                        SaveShown();
                    }
                using (new EditorGUI.DisabledScope(shown.Count == 0))
                    if (GUILayout.Button("Clear all", GUILayout.Width(80)))
                    {
                        foreach (var item in shown) item.Ticked = false;
                        shown.Clear();
                        SaveShown();
                        wheelPage = 1;
                    }
                if (GUILayout.Button(new GUIContent("Reload", "Goes back to the last menu you set up."), GUILayout.Width(70)))
                {
                    Load();
                    built.Clear();
                    shown = Wheel();
                }
            }

            // The items on the wheel in menu order, then a heading (null), then the items that are not on the wheel.
            listed = shown.Where(i => i.Kind != Kind.Gap).ToList();
            listed.Add(null);
            listed.AddRange(items.Where(i => !i.Ticked && CanUse(i) && i.Kind != Kind.Gap && Count(i) > 0));

            var area = GUILayoutUtility.GetRect(WheelSize + ListMinWidth, Mathf.Max(WheelSize, listed.Count * RowHeight + 6), GUILayout.ExpandWidth(true));
            // The wheel stays in view while the list scrolls.
            float top = Mathf.Clamp(scroll.y, area.y, area.yMax - WheelSize);
            DrawWheelAndList(new Rect(area.x, top, WheelSize, WheelSize),
                             new Rect(area.x + WheelSize, area.y + 3, area.width - WheelSize - 4, listed.Count * RowHeight));
        }

        const float WheelSize = 440, WheelOuter = 210, WheelInner = 125, ListMinWidth = 380, RowHeight = 21, PickerWidth = 80;
        const int WheelSlots = 12;

        // Works out what the 12 slots of the current page hold, and returns the number of pages.
        // While arranging, there is always an empty page to go to, also when nothing is on the wheel yet.
        int FillWheel(out Item[] owners, out Button[] buttons, out string[] labels, bool arranging = false)
        {
            var all = shown.SelectMany(i => Get(i).Buttons.Select(b => new KeyValuePair<Item, Button>(i, b))).ToList();
            int pages = PageOf(Mathf.Max(0, all.Count - 1));
            if (arranging) pages = Mathf.Max(pages, PageOf(MaxShown - 1)); // a full menu ends there, so no page after it
            wheelPage = Mathf.Clamp(wheelPage, 1, pages);
            int start = StartOf(wheelPage);

            // Like the game: slot 0 is at the top and the rest go anticlockwise. MenuPrevious is slot 0, MenuNext the last slot.
            owners = new Item[WheelSlots];
            buttons = new Button[WheelSlots];
            labels = new string[WheelSlots];
            int firstSlot = wheelPage == 1 ? 0 : 1;
            for (int slot = firstSlot; slot < WheelSlots - 1 && start + slot - firstSlot < all.Count; slot++)
            {
                owners[slot] = all[start + slot - firstSlot].Key;
                buttons[slot] = all[start + slot - firstSlot].Value;
                labels[slot] = buttons[slot].Name;
            }
            if (wheelPage > 1) labels[0] = "MenuPrevious";
            if (wheelPage < pages) labels[WheelSlots - 1] = "MenuNext";
            return pages;
        }

        void DrawWheelAndList(Rect wheel, Rect list)
        {
            Item[] owners;
            Button[] buttons;
            string[] labels;
            int pages = FillWheel(out owners, out buttons, out labels, true);

            var current = Event.current;
            int control = GUIUtility.GetControlID("SomniumWheel".GetHashCode(), FocusType.Passive);
            int slotOver = SlotAt(current.mousePosition - wheel.center);
            var dragArea = new Rect(list.x, list.y, list.width - PickerWidth - 4, list.height);
            int rowOver = dragArea.Contains(current.mousePosition) ? Mathf.Clamp((int)((current.mousePosition.y - list.y) / RowHeight), 0, listed.Count - 1) : -1;
            bool willRemove = dragged != null && shown.Contains(dragged) &&
                              (rowOver >= 0 ? !shown.Contains(listed[rowOver]) : draggedFromWheel && (current.mousePosition - wheel.center).magnitude > WheelOuter);

            if (current.type == EventType.Repaint)
            {
                PaintWheel(wheel.center, labels, owners, dragged != null ? slotOver : -1);
                var middle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 16 };
                GUI.Label(new Rect(wheel.center.x - 80, wheel.center.y - 20, 160, 40), "Page " + wheelPage + " of " + pages, middle);
            }
            for (int i = 0; i < listed.Count; i++)
            {
                var line = new Rect(list.x, list.y + i * RowHeight, list.width, RowHeight - 1);
                if (listed[i] == null) GUI.Label(new Rect(line.x + 4, line.y, line.width - 4, line.height), "Not on the wheel", EditorStyles.boldLabel);
                else DrawListRow(line, listed[i], pages, dragged != null && i == rowOver);
            }

            switch (current.GetTypeForControl(control))
            {
                case EventType.MouseDown:
                    if (current.button != 0) break;
                    if (slotOver >= 0 && labels[slotOver] != null && owners[slotOver] == null) wheelPage += slotOver == 0 ? -1 : 1;
                    else if (slotOver >= 0 ? owners[slotOver] != null && owners[slotOver].Kind != Kind.Gap : rowOver >= 0 && listed[rowOver] != null)
                    {
                        dragged = slotOver >= 0 ? owners[slotOver] : listed[rowOver];
                        draggedFromWheel = slotOver >= 0;
                        GUIUtility.hotControl = control;
                    }
                    else break;
                    current.Use();
                    Repaint();
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != control) break;
                    current.Use();
                    Repaint();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != control) break;
                    GUIUtility.hotControl = 0;
                    if (dragged == null) break;
                    if (willRemove) TakeOff(dragged);
                    else if (slotOver >= 0 && labels[slotOver] != null && owners[slotOver] == null) MoveToPage(dragged, wheelPage + (slotOver == 0 ? -1 : 1));
                    else if (slotOver >= 0 && (owners[slotOver] == null || owners[slotOver].Kind == Kind.Gap)) DropOnEmpty(owners[slotOver]);
                    else if (slotOver >= 0) DropOnItem(owners[slotOver]);
                    else if (rowOver >= 0 && shown.Contains(listed[rowOver])) DropOnItem(listed[rowOver]);
                    dragged = null;
                    current.Use();
                    Repaint();
                    break;
                case EventType.Repaint:
                    if (dragged != null)
                        GUI.Label(new Rect(current.mousePosition.x + 12, current.mousePosition.y - 10, 190, 20), (willRemove ? "Remove " : "") + dragged.Label, EditorStyles.helpBox);
                    break;
            }
        }

        void DrawListRow(Rect line, Item item, int pages, bool over)
        {
            int index = shown.IndexOf(item);
            bool onWheel = index >= 0;
            int before = onWheel ? shown.Take(index).Sum(i => Count(i)) : 0;
            int first = onWheel ? PageOf(before) : 0;
            int last = onWheel ? PageOf(before + Count(item) - 1) : 0;

            var color = first % 2 == 0 ? new Color(0.5f, 0.5f, 0.5f, 0.18f) : new Color(0.5f, 0.5f, 0.5f, 0.06f);
            if (!onWheel) color = new Color(0.95f, 0.55f, 0.10f, 0.40f);
            if (item == dragged) color = new Color(0.10f, 0.55f, 0.60f, 0.8f);
            else if (over && onWheel) color = new Color(0.20f, 0.50f, 0.75f, 0.8f);
            EditorGUI.DrawRect(line, color);

            var entry = Get(item);
            string names = entry.Buttons[0].Radial ? "slider" + (entry.Options.Count == 0 ? "" : ": " + string.Join(", ", entry.Options.Select(o => o.Name)))
                                                   : string.Join(", ", entry.Buttons.Select(b => b.Name));
            string page = !onWheel ? "Off" : IsPastLimit(item) ? "Not shown" : first == last ? "Page " + first : "Pages " + first + "-" + last;
            GUI.Label(new Rect(line.x + 4, line.y, 78, line.height), page, EditorStyles.boldLabel);
            GUI.Label(new Rect(line.x + 84, line.y, 120, line.height), new GUIContent(item.Label, item.Label));
            GUI.Label(new Rect(line.x + 206, line.y, Mathf.Max(0, line.width - 206 - PickerWidth - 6), line.height), new GUIContent(names, names), EditorStyles.miniLabel);

            var options = new[] { "Off" }.Concat(Enumerable.Range(1, pages).Select(n => "Page " + n)).ToArray();
            int picked = EditorGUI.Popup(new Rect(line.xMax - PickerWidth, line.y + 1, PickerWidth, line.height), first, options);
            if (picked == first) return;
            // Wait until the list has finished drawing before changing it.
            EditorApplication.delayCall += () =>
            {
                if (!items.Contains(item) || shown.Contains(item) != onWheel) return;
                if (picked == 0) TakeOff(item);
                else MoveToPage(item, picked);
                Repaint();
            };
        }

        static IEnumerable<Item> Gaps(int count)
        {
            return Enumerable.Range(0, count).Select(i => new Item { Kind = Kind.Gap, Ticked = true, Label = "Empty" });
        }

        // Takes an item off the wheel and leaves its slots empty.
        void TakeOff(Item item)
        {
            LeaveGaps(item);
            item.Ticked = false;
            SaveShown();
        }

        void LeaveGaps(Item item)
        {
            int index = shown.IndexOf(item);
            if (index < 0) return;
            shown.RemoveAt(index);
            shown.InsertRange(index, Gaps(Count(item)));
        }

        // Puts the dragged item in the place of another one, which moves along.
        void DropOnItem(Item target)
        {
            if (target == dragged) return;
            int to = shown.IndexOf(target);
            shown.Remove(dragged);
            shown.Insert(Mathf.Min(to, shown.Count), dragged);
            dragged.Ticked = true;
            SaveShown();
        }

        // Puts the dragged item in empty slots and leaves its old ones empty. No gap means the free space after the last item.
        void DropOnEmpty(Item gap)
        {
            LeaveGaps(dragged);
            int size = Count(dragged);
            if (gap == null)
            {
                FillUpTo(wheelPage);
                shown.Add(dragged);
            }
            else
            {
                int start = shown.IndexOf(gap), end = start;
                while (end + 1 < shown.Count && shown[end + 1].Kind == Kind.Gap) end++;
                // Use empty slots before this one too if there are not enough after it.
                while (start > 0 && end - start + 1 < size && shown[start - 1].Kind == Kind.Gap) start--;
                shown.RemoveRange(start, Mathf.Min(size, end - start + 1));
                shown.Insert(start, dragged);
            }
            dragged.Ticked = true;
            SaveShown();
        }

        // Moves an item to the start of a page.
        void MoveToPage(Item item, int page)
        {
            shown.Remove(item);
            FillUpTo(page);
            int target = 0, buttons = 0;
            while (target < shown.Count && PageOf(buttons) < page) buttons += Count(shown[target++]);
            shown.Insert(target, item);
            item.Ticked = true;
            SaveShown();
            wheelPage = page;
        }

        // Writes the wheel back. Gestures go first and what is left out goes last, so ticking an item adds it at the end.
        void SaveShown()
        {
            while (shown.Count > 0 && shown[shown.Count - 1].Kind == Kind.Gap) shown.RemoveAt(shown.Count - 1);
            var gestures = items.Where(i => i.Kind == Kind.Gesture).ToList();
            var off = items.Where(i => i.Kind != Kind.Gesture && i.Kind != Kind.Gap && !shown.Contains(i)).ToList();
            items = gestures.Concat(shown).Concat(off).ToList();
        }

        // Slot under a point measured from the middle of the wheel, or -1.
        static int SlotAt(Vector2 point)
        {
            if (point.magnitude < WheelInner || point.magnitude > WheelOuter) return -1;
            float angle = Mathf.Atan2(-point.y, point.x) * Mathf.Rad2Deg - 90f;
            return (Mathf.RoundToInt(angle / (360f / WheelSlots)) + WheelSlots) % WheelSlots;
        }

        void PaintWheel(Vector2 center, string[] labels, Item[] owners, int over, bool[] lit = null)
        {
            var style = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, wordWrap = true, fontSize = 11 };
            style.normal.textColor = Color.white;
            float step = 360f / WheelSlots;
            for (int slot = 0; slot < WheelSlots; slot++)
            {
                var color = new Color(0.12f, 0.12f, 0.16f);
                if (labels[slot] != null && owners[slot] == null) color = new Color(0.10f, 0.36f, 0.56f);
                else if (labels[slot] != null && owners[slot].Kind != Kind.Gap) color = new Color(0.06f, 0.26f, 0.42f);
                if (dragged != null && owners[slot] == dragged || lit != null && lit[slot]) color = new Color(0.10f, 0.55f, 0.60f);
                else if (slot == over) color = new Color(0.20f, 0.50f, 0.75f);

                // Thin slices, because a curved segment is not a convex shape.
                Handles.color = color;
                const int slices = 6;
                float left = 90f + slot * step - step / 2f + 1f, width = (step - 2f) / slices;
                for (int i = 0; i < slices; i++)
                {
                    Vector2 a = Direction(left + i * width), b = Direction(left + (i + 1) * width);
                    Handles.DrawAAConvexPolygon(center + a * WheelInner, center + a * WheelOuter, center + b * WheelOuter, center + b * WheelInner);
                }
                if (labels[slot] == null) continue;
                Vector2 middle = center + Direction(90f + slot * step) * ((WheelInner + WheelOuter) / 2f);
                GUI.Label(new Rect(middle.x - 40, middle.y - 22, 80, 44), labels[slot], style);
            }
        }

        static Vector2 Direction(float degrees)
        {
            return new Vector2(Mathf.Cos(degrees * Mathf.Deg2Rad), -Mathf.Sin(degrees * Mathf.Deg2Rad));
        }

        // True if the item lands on a page that Somnium leaves blank. Empty slots do not count, because Somnium closes them.
        bool IsPastLimit(Item item)
        {
            var real = shown.Where(i => i.Kind != Kind.Gap).ToList();
            int total = real.Sum(i => Count(i));
            if (total <= MaxShown) return false;
            int lastPage = 1 + (total - MaxShown + OtherPageButtons - 1) / OtherPageButtons;
            return PageOf(real.Take(real.IndexOf(item) + 1).Sum(i => Count(i)) - 1) >= lastPage;
        }

        // Adds empty slots until the given page starts.
        void FillUpTo(int page)
        {
            int missing = StartOf(page) - shown.Sum(i => Count(i));
            if (missing > 0) shown.AddRange(Gaps(missing));
        }

        // The first button of a page, counting buttons from 0 and pages from 1.
        static int StartOf(int page)
        {
            return page == 1 ? 0 : FirstPageButtons + (page - 2) * OtherPageButtons;
        }

        // Page of a button, counting buttons from 0 and pages from 1.
        static int PageOf(int button)
        {
            return button < FirstPageButtons ? 1 : 2 + (button - FirstPageButtons) / OtherPageButtons;
        }

        // ---- Play mode ----

        [NonSerialized] double nextLockCheck;
        [NonSerialized] bool unlocked;

        // The menu in Play mode. It sets the animator's parameters directly, so nothing here is saved to the avatar.
        void DrawPlayMenu()
        {
            var animator = avatar != null && avatar.scene.IsValid() ? avatar.GetComponent<Animator>() : null;
            if (animator == null)
            {
                ToolPage.Box("Pick the avatar's top object from the scene to test its menu.", MessageType.Warning);
                return;
            }
            shown = Wheel().Where(i => i.Kind != Kind.Gap).ToList();
            var output = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(settings.Output));
            if (shown.Count == 0 || output == null)
            {
                ToolPage.Box("This avatar has no menu yet. Leave Play mode and set it up first.", MessageType.Warning);
                return;
            }
            // Only for this Play mode session: use the menu's animator if the avatar runs another one or none.
            if (animator.runtimeAnimatorController != output) animator.runtimeAnimatorController = output;
            var types = animator.parameters.GroupBy(p => p.name).ToDictionary(g => g.Key, g => g.First().type);

            ToolPage.Box("Click a button to try it, as in Somnium's menu. Click it again to go back to the default. " +
                                    "Sliders open under the wheel. Nothing you change here is saved.", MessageType.Info);
            if (EditorApplication.timeSinceStartup > nextLockCheck)
            {
                nextLockCheck = EditorApplication.timeSinceStartup + 5;
                unlocked = avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                    .Any(m => m != null && m.HasProperty("_ShaderOptimizerEnabled") && !Fades.IsLocked(m));
            }
            if (unlocked)
                ToolPage.Box("Step 8 hasn't locked the materials yet. Until then, some color sliders do nothing, and others also change the wrong part.", MessageType.Warning);
            var missing = shown.Where(i => !types.ContainsKey(Get(i).Parameter)).Select(i => i.Label).ToList();
            if (missing.Count > 0)
                ToolPage.Box("Changed since the menu was last set up, so these do nothing: " + string.Join(", ", missing) +
                                        ". Leave Play mode and press \"Set up the Somnium menu\".", MessageType.Warning);

            var area = GUILayoutUtility.GetRect(WheelSize, WheelSize, GUILayout.ExpandWidth(true));
            Item[] owners;
            Button[] buttons;
            string[] labels;
            int pages = FillWheel(out owners, out buttons, out labels);
            var current = Event.current;
            int slotOver = SlotAt(current.mousePosition - area.center);
            if (slotOver >= 0 && labels[slotOver] == null) slotOver = -1;

            if (current.type == EventType.Repaint)
            {
                var lit = new bool[WheelSlots];
                for (int slot = 0; slot < WheelSlots; slot++)
                    lit[slot] = owners[slot] != null && (buttons[slot].Radial ? owners[slot] == slidingItem : IsOn(animator, types, owners[slot], buttons[slot]));
                PaintWheel(area.center, labels, owners, slotOver, lit);
                var middle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 16 };
                GUI.Label(new Rect(area.center.x - 80, area.center.y - 20, 160, 40), "Page " + wheelPage + " of " + pages, middle);
            }
            else if (current.type == EventType.MouseDown && current.button == 0 && slotOver >= 0)
            {
                var item = owners[slotOver];
                if (item == null) wheelPage += slotOver == 0 ? -1 : 1;
                else if (buttons[slotOver].Radial) slidingItem = item;
                else SetValue(animator, types, Get(item).Parameter, IsOn(animator, types, item, buttons[slotOver]) ? Get(item).Default : buttons[slotOver].Value);
                current.Use();
            }

            if (slidingItem != null && shown.Contains(slidingItem) && Get(slidingItem).Buttons[0].Radial && types.ContainsKey(Get(slidingItem).Parameter))
            {
                var entry = Get(slidingItem);
                var slider = entry.Buttons[0];
                float value = Mathf.Clamp(GetValue(animator, types, entry.Parameter), slider.Min, slider.Max);
                bool whole = types[entry.Parameter] == AnimatorControllerParameterType.Int;
                EditorGUI.BeginChangeCheck();
                value = whole
                    ? EditorGUILayout.IntSlider(slider.Name, Mathf.RoundToInt(value), Mathf.RoundToInt(slider.Min), Mathf.RoundToInt(slider.Max))
                    : EditorGUILayout.Slider(slider.Name, value, slider.Min, slider.Max);
                if (EditorGUI.EndChangeCheck()) SetValue(animator, types, entry.Parameter, value);
                int place = Mathf.RoundToInt(value - slider.Min);
                EditorGUILayout.LabelField(" ", whole && place < entry.Options.Count ? entry.Options[place].Name : "");
            }
            else EditorGUILayout.LabelField("Click a slider button on the wheel to open it here.");

            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (var gesture in items.Where(i => i.Kind == Kind.Gesture && i.Ticked))
                {
                    int now = Mathf.RoundToInt(GetValue(animator, types, gesture.Parts[0]));
                    var names = new[] { "None" }.Concat(Gestures.Select(g => Nice(g.Key))).ToArray();
                    int place = Mathf.Max(0, Array.FindIndex(Gestures, g => g.Value == now) + 1);
                    int picked = EditorGUILayout.Popup(gesture.Label, place, names);
                    if (picked == place) continue;
                    if (place > 0) RunActions(animator, types, gesture.Parts[0], Gestures[place - 1].Key, false);
                    SetValue(animator, types, gesture.Parts[0], picked == 0 ? 0f : Gestures[picked - 1].Value);
                    if (picked > 0) RunActions(animator, types, gesture.Parts[0], Gestures[picked - 1].Key, true);
                }
                if (GUILayout.Button("Reset everything", GUILayout.Height(24)))
                {
                    foreach (var gesture in items.Where(i => i.Kind == Kind.Gesture && i.Ticked))
                    {
                        int held = Array.FindIndex(Gestures, g => g.Value == Mathf.RoundToInt(GetValue(animator, types, gesture.Parts[0])));
                        if (held >= 0) RunActions(animator, types, gesture.Parts[0], Gestures[held].Key, false);
                    }
                    foreach (var item in items.Where(i => i.Ticked && i.Kind != Kind.Gap)) SetValue(animator, types, Get(item).Parameter, Get(item).Default);
                }
            }
            if (items.Any(i => i.Kind == Kind.Gesture && i.Ticked))
                EditorGUILayout.LabelField("Gestures show what they change on the avatar, such as the face. The fingers don't move here.", EditorStyles.wordWrappedMiniLabel);
            Repaint();
        }

        // What the user added to a gesture in Somnium's own settings, such as showing an item. Letting go puts back the default.
        void RunActions(Animator animator, Types types, string hand, string gesture, bool held)
        {
            SerializedObject data;
            SerializedProperty config;
            if (!FindConfig(out data, out config)) return;
            var list = data.FindProperty(config.propertyPath.Substring(0, config.propertyPath.Length - "AnimationsConfig".Length) + "GesturesConfig." + (hand == "GestureRight" ? "RightHandGestures" : "LeftHandGestures"));
            var parameters = config.FindPropertyRelative("Parameters");
            if (list == null) return;
            for (int i = 0; i < list.arraySize; i++)
            {
                var type = list.GetArrayElementAtIndex(i).FindPropertyRelative("Type");
                if (type.enumValueIndex < 0 || type.enumNames[type.enumValueIndex] != gesture) continue;
                var actions = list.GetArrayElementAtIndex(i).FindPropertyRelative("AnimatorActions");
                for (int a = 0; a < actions.arraySize; a++)
                {
                    string name = actions.GetArrayElementAtIndex(a).FindPropertyRelative("TransitionName").stringValue;
                    if (name == hand) continue;
                    float value = held ? actions.GetArrayElementAtIndex(a).FindPropertyRelative("Value").floatValue : 0f;
                    for (int p = 0; !held && p < parameters.arraySize; p++)
                        if (parameters.GetArrayElementAtIndex(p).FindPropertyRelative("Name").stringValue == name)
                            value = parameters.GetArrayElementAtIndex(p).FindPropertyRelative("DefaultValue").floatValue;
                    SetValue(animator, types, name, value);
                }
            }
        }

        static string Nice(string gesture)
        {
            return gesture[0] + gesture.Substring(1).ToLowerInvariant().Replace('_', ' ');
        }

        bool IsOn(Animator animator, Types types, Item item, Button button)
        {
            return !button.Radial && types.ContainsKey(Get(item).Parameter) && Mathf.Approximately(GetValue(animator, types, Get(item).Parameter), button.Value);
        }

        static float GetValue(Animator animator, Types types, string parameter)
        {
            AnimatorControllerParameterType type;
            if (!types.TryGetValue(parameter, out type)) return 0f;
            if (type == AnimatorControllerParameterType.Float) return animator.GetFloat(parameter);
            if (type == AnimatorControllerParameterType.Int) return animator.GetInteger(parameter);
            return animator.GetBool(parameter) ? 1f : 0f;
        }

        static void SetValue(Animator animator, Types types, string parameter, float value)
        {
            AnimatorControllerParameterType type;
            if (!types.TryGetValue(parameter, out type)) return;
            if (type == AnimatorControllerParameterType.Float) animator.SetFloat(parameter, value);
            else if (type == AnimatorControllerParameterType.Int) animator.SetInteger(parameter, Mathf.RoundToInt(value));
            else animator.SetBool(parameter, value > 0.5f);
        }

        // ---- Reading the avatar ----

        static string SettingsPath(GameObject target)
        {
            return OutputParent + "/" + FileName(target.name) + ".json";
        }

        static string FileName(string name)
        {
            return string.Join("_", name.Split(Path.GetInvalidFileNameChars())).Trim();
        }

        protected override void OnTargetChanged()
        {
            plan = null;
            planned = "";
            chosen = false;
            ideas.Clear();
            Load();
        }

        // An earlier step may have added toggles since this page was last open.
        protected override void OnOpened()
        {
            if (Application.isPlaying || avatar == null || controller == null) return;
            if (items.Count > 0) AddNew();
            else Scan();
        }

        // The animator an earlier menu for this avatar was made from. The avatar itself uses the copy with the menu.
        internal static AnimatorController SavedSource(GameObject target)
        {
            var saved = ReadSettings(target);
            return saved == null ? null : AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(saved.Source));
        }

        // The parameters that the avatar's menu works, or null when this tool made no menu for it.
        internal static HashSet<string> InMenu(GameObject target)
        {
            var saved = ReadSettings(target);
            return saved == null || saved.Written.Count == 0 ? null : new HashSet<string>(saved.Items.Where(i => i.Ticked).SelectMany(i => i.Parts).Concat(saved.Written));
        }

        // A copy of an avatar that has a menu already: takes that menu off the copy, so a new one can be made.
        internal static void Forget(GameObject original, GameObject copy)
        {
            var saved = ReadSettings(original);
            if (saved == null || saved.Written.Count == 0) return;
            var main = ToolkitWindow.FindMainAnimator(copy);
            var list = main == null ? null : main.serializedObject.FindProperty("AnimationsConfig.Parameters");
            if (list == null) return;
            for (int i = list.arraySize - 1; i >= 0; i--)
                if (saved.Written.Contains(list.GetArrayElementAtIndex(i).FindPropertyRelative("Name").stringValue)) list.DeleteArrayElementAtIndex(i);
            main.serializedObject.ApplyModifiedProperties();
        }

        internal static bool HasSettings(string avatarName)
        {
            return File.Exists(OutputParent + "/" + FileName(avatarName) + ".json");
        }

        // Every parameter that a layer listens to.
        internal static HashSet<string> ParametersOf(AnimatorStateMachine machine)
        {
            var conditions = new List<SomniumMenuModel.Condition>();
            var found = new HashSet<string>();
            Read(machine, conditions, found);
            found.UnionWith(conditions.Select(c => c.Parameter));
            return found;
        }

        static Settings ReadSettings(GameObject target)
        {
            if (target == null || !File.Exists(SettingsPath(target))) return null;
            try { return JsonUtility.FromJson<Settings>(File.ReadAllText(SettingsPath(target))); }
            catch (ArgumentException) { return null; }
        }

        void Load()
        {
            result = "";
            asked = false;
            skipped.Clear();
            built.Clear();
            wheelPage = 1;
            settings = ReadSettings(avatar) ?? new Settings();
            if (avatar == null || controller == null) settings.Items = new List<Item>();
            else if (items.Count > 0 && SavedSource(avatar) == controller) AddNew();
            else Scan();
        }

        // Starts from what the animator has now and forgets earlier choices.
        void Scan()
        {
            plan = null;
            planned = "";
            ideas.Clear();
            items = Read(out skipped);
            result = "";
            asked = false;
            wheelPage = 1;
            Repaint();
        }

        // Adds what the animator got since the menu was saved, and drops what it lost.
        void AddNew()
        {
            var now = Read(out skipped);
            foreach (var item in items) item.Internal = item.Parts.Length > 0 && item.Parts.All(p => now.Any(n => n.Internal && n.Parts[0] == p));
            items.RemoveAll(i => !i.Ticked && i.Kind != Kind.Gap && i.Kind != Kind.Gesture && i.Parts.All(leftovers.Contains));
            var parameters = new HashSet<string>(controller.parameters.Select(p => p.name));
            items.RemoveAll(i => i.Kind != Kind.Gap && i.Parts.Any(p => !parameters.Contains(p)));
            var known = new HashSet<string>(items.SelectMany(i => i.Parts));
            foreach (var item in now.Where(i => !i.Parts.Any(known.Contains)))
            {
                item.Ticked = false;
                items.Add(item);
            }
        }

        List<Item> Read(out List<string> ignored, bool all = false)
        {
            ignored = new List<string>();
            leftovers.Clear();
            vrcFiles = 0;
            if (avatar == null || controller == null) return new List<Item>();
            var parameters = controller.parameters.Select(p => new SomniumMenuModel.Parameter
            {
                Name = p.name, Type = (int)p.type,
                Default = p.type == AnimatorControllerParameterType.Float ? p.defaultFloat : p.type == AnimatorControllerParameterType.Int ? p.defaultInt : p.defaultBool ? 1f : 0f
            }).ToList();
            var conditions = new List<SomniumMenuModel.Condition>();
            var inMotion = new HashSet<string>();
            foreach (var layer in controller.layers) Read(layer.stateMachine, conditions, inMotion);
            ignored = parameters.Select(p => p.Name).Where(n => SomniumMenuModel.IsBuiltIn(n) && !n.StartsWith("Gesture")).ToList();
            var working = AnimatorCleanup.Working(avatar, controller);
            leftovers = parameters.Select(p => p.Name).Where(n => !working.Contains(n) && !SomniumMenuModel.IsBuiltIn(n)).ToList();
            drivers = AnimatorConnect.DriversOf(controller);
            // Without a VRChat menu, a set still shows which of VRCFury's own parameters are real toggles.
            var usable = new HashSet<string>(parameters.Select(p => p.Name).Where(n => working.Contains(n) && !SomniumMenuModel.IsBuiltIn(n)));
            var inSets = new HashSet<string>(drivers.Sets(usable.Contains).Where(s => s.Any(n => !SomniumMenuModel.IsFury(n))).SelectMany(s => s));
            var found = SomniumMenuModel.Discover(parameters, conditions, inMotion, ReadVrcMenus(parameters.Select(p => p.Name).ToList()), MaxShown, inSets);
            var made = TogglePage.Made();
            foreach (var item in found.Where(i => i.Parts.All(made.Contains))) item.Internal = false;
            FindGone();
            foreach (var item in found) LeaveOutGone(item);
            glowNotes = GlowCheck.Find(avatar, controller);
            try { pairs = new ColorPairs(avatar, controller); }
            catch (Exception e)
            {
                // Without it, colors are suggested by their names.
                pairs = null;
                Debug.LogException(e);
            }
            return found;
        }

        // ---- Spots for meshes that were cut ----

        class Spot
        {
            public readonly SortedSet<string> Missing = new SortedSet<string>();
            public bool Shows; // something that is still on the avatar
        }

        // For each parameter and value: what it tries to show.
        readonly Dictionary<string, Dictionary<float, Spot>> spots = new Dictionary<string, Dictionary<float, Spot>>();

        void FindGone()
        {
            spots.Clear();
            // The body often changes shape or hides skin with the clothes, so it says nothing about whether the clothes are there.
            var body = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null).OrderByDescending(r => r.sharedMesh.blendShapeCount).FirstOrDefault();
            var clips = new Dictionary<AnimationClip, Spot>();
            foreach (var layer in controller.layers) FindGone(layer.stateMachine, body, clips);
            numbered = new HashSet<string>(controller.parameters.Where(p => p.type == AnimatorControllerParameterType.Int).Select(p => p.name));
        }

        HashSet<string> numbered = new HashSet<string>(); // 0 can be a choice of its own for these. For the others it means off.

        void FindGone(AnimatorStateMachine machine, SkinnedMeshRenderer body, Dictionary<AnimationClip, Spot> clips)
        {
            var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>().Concat(machine.entryTransitions).Concat(machine.states.SelectMany(s => s.state.transitions));
            foreach (var child in machine.stateMachines)
            {
                transitions = transitions.Concat(machine.GetStateMachineTransitions(child.stateMachine));
                FindGone(child.stateMachine, body, clips);
            }
            foreach (var transition in transitions)
            {
                var state = transition.destinationState != null ? transition.destinationState : transition.destinationStateMachine != null ? transition.destinationStateMachine.defaultState : null;
                var clip = state != null ? state.motion as AnimationClip : null;
                if (clip == null) continue;
                Spot shown;
                if (!clips.TryGetValue(clip, out shown)) clips.Add(clip, shown = ShownBy(clip, body));
                if (shown.Missing.Count == 0 && !shown.Shows) continue;
                foreach (var group in transition.conditions.GroupBy(c => c.parameter))
                {
                    Dictionary<float, Spot> values;
                    if (!spots.TryGetValue(group.Key, out values)) spots.Add(group.Key, values = new Dictionary<float, Spot>());
                    for (int value = 0; value < 64; value++)
                    {
                        if (!group.All(c => SomniumMenuModel.Holds((int)c.mode, c.threshold, value))) continue;
                        Spot spot;
                        if (!values.TryGetValue(value, out spot)) values.Add(value, spot = new Spot());
                        spot.Missing.UnionWith(shown.Missing);
                        spot.Shows |= shown.Shows;
                    }
                }
            }
        }

        // Which objects a clip switches on: the ones that are gone by name, and whether any is still there.
        Spot ShownBy(AnimationClip clip, SkinnedMeshRenderer body)
        {
            var spot = new Spot();
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                bool tile = binding.propertyName.StartsWith("material._UDIMDiscardRow", StringComparison.Ordinal);
                if (!tile && binding.propertyName != "m_IsActive" && binding.propertyName != "m_Enabled") continue;
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null || curve.length == 0) continue;
                bool on = curve.Evaluate(clip.length) > 0.5f;
                if (on == tile) continue; // a tile is hidden at 1
                var target = binding.path.Length == 0 ? avatar.transform : avatar.transform.Find(binding.path);
                if (target == null) spot.Missing.Add(binding.path.Substring(binding.path.LastIndexOf('/') + 1));
                else if ((body == null || target != body.transform) && target.GetComponentsInChildren<Renderer>(true).Length > 0) spot.Shows = true;
            }
            return spot;
        }

        IEnumerable<Spot> SpotsOf(Item item, SomniumMenuModel.Option option)
        {
            for (int i = 0; i < item.Parts.Length && i < option.Values.Length; i++)
            {
                Dictionary<float, Spot> values;
                Spot spot;
                if (option.Values[i] == 0f && !numbered.Contains(item.Parts[i])) continue;
                if (spots.TryGetValue(item.Parts[i], out values) && values.TryGetValue(option.Values[i], out spot)) yield return spot;
            }
        }

        // The names of what an option should show but can't, or null.
        string Lost(Item item, SomniumMenuModel.Option option)
        {
            var names = SpotsOf(item, option).SelectMany(s => s.Missing).Distinct().ToList();
            return names.Count == 0 ? null : string.Join(", ", names);
        }

        bool IsGone(Item item, SomniumMenuModel.Option option)
        {
            return SpotsOf(item, option).Any(s => s.Missing.Count > 0 && !s.Shows);
        }

        List<SomniumMenuModel.Option> GoneSpots(Item item)
        {
            if (item.Kind != Kind.Options || item.InMotion) return new List<SomniumMenuModel.Option>();
            return item.Options.Where((o, i) => o.On && i != item.Default && IsGone(item, o)).ToList();
        }

        void LeaveOutGone(Item item)
        {
            foreach (var option in GoneSpots(item)) option.On = false;
        }

        void DrawGone()
        {
            var affected = items.Where(i => i.Ticked && GoneSpots(i).Count > 0).ToList();
            if (affected.Count == 0) return;
            ToolPage.Box("These menu items still have spots for meshes that are no longer on the avatar. They show nothing, but can still change the body's shape:\n" +
                                    string.Join("\n", affected.Select(i => i.Label + ": " + string.Join(", ", GoneSpots(i).Select(o => o.Name)))), MessageType.Warning);
            if (GUILayout.Button("Leave out the spots whose mesh is gone", GUILayout.Height(24)))
            {
                foreach (var item in affected) LeaveOutGone(item);
                result = "Left out. Set up the menu again to use this.";
                Repaint();
            }
        }

        static void Read(AnimatorStateMachine machine, List<SomniumMenuModel.Condition> conditions, HashSet<string> inMotion)
        {
            var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>().Concat(machine.entryTransitions);
            foreach (var child in machine.states)
            {
                var state = child.state;
                transitions = transitions.Concat(state.transitions);
                if (state.timeParameterActive) inMotion.Add(state.timeParameter);
                if (state.speedParameterActive) inMotion.Add(state.speedParameter);
                if (state.cycleOffsetParameterActive) inMotion.Add(state.cycleOffsetParameter);
                if (state.mirrorParameterActive) inMotion.Add(state.mirrorParameter);
                Read(state.motion, inMotion);
            }
            foreach (var child in machine.stateMachines)
            {
                transitions = transitions.Concat(machine.GetStateMachineTransitions(child.stateMachine));
                Read(child.stateMachine, conditions, inMotion);
            }
            foreach (var transition in transitions)
                foreach (var condition in transition.conditions)
                    conditions.Add(new SomniumMenuModel.Condition
                    {
                        Parameter = condition.parameter, Mode = (int)condition.mode, Threshold = condition.threshold,
                        Target = transition.destinationState != null ? transition.destinationState.name : ""
                    });
        }

        static void Read(Motion motion, HashSet<string> inMotion)
        {
            var tree = motion as BlendTree;
            if (tree == null) return;
            if (tree.blendType != BlendTreeType.Direct) inMotion.Add(tree.blendParameter);
            if (tree.blendType != BlendTreeType.Direct && tree.blendType != BlendTreeType.Simple1D) inMotion.Add(tree.blendParameterY);
            foreach (var child in tree.children)
            {
                if (tree.blendType == BlendTreeType.Direct) inMotion.Add(child.directBlendParameter);
                Read(child.motion, inMotion);
            }
        }

        void PickFolder()
        {
            string folder = EditorUtility.OpenFolderPanel("Folder with the avatar's VRChat menu files", string.IsNullOrEmpty(vrcFolder) ? "Assets" : vrcFolder, "");
            if (string.IsNullOrEmpty(folder)) return;
            vrcFolder = folder;
            Scan();
            if (vrcFiles == 0) result = "No VRChat menu files for this avatar were found in that folder.";
        }

        // Menu files are read as text, so VRChat's SDK is not needed. Only files that mention this avatar's parameters count.
        SomniumMenuModel.VrcMenu ReadVrcMenus(List<string> parameters)
        {
            var all = new SomniumMenuModel.VrcMenu();
            string folder = !string.IsNullOrEmpty(vrcFolder) && Directory.Exists(vrcFolder) ? vrcFolder : "Assets";
            var known = new HashSet<string>(parameters);
            string home = AssetDatabase.GetAssetPath(controller);
            var lists = new List<SomniumMenuModel.VrcMenu>();
            // Files closest to the animator come first, in case the project has more than one avatar.
            foreach (var path in SomniumMenuModel.VrcFiles(folder, SearchOption.AllDirectories).OrderByDescending(p => Shared(p.Replace('\\', '/'), home)).ThenBy(p => p))
            {
                if (new FileInfo(path).Length > 500000) continue;
                string text = File.ReadAllText(path).Replace("\r", "");
                if (!SomniumMenuModel.IsVrc(text)) continue;
                var file = new SomniumMenuModel.VrcMenu();
                SomniumMenuModel.ReadVrc(text, file);
                file.Controls.RemoveAll(c => !known.Contains(c.Parameter));
                if (file.Controls.Count > 0)
                {
                    vrcFiles++;
                    // Another avatar's menu can use the same parameter. The first file that has it wins.
                    file.Controls.RemoveAll(c => all.Controls.Any(o => o.Parameter == c.Parameter && o.Value == c.Value && o.Radial == c.Radial));
                    all.Controls.AddRange(file.Controls);
                }
                if (file.Defaults.Keys.Any(known.Contains)) lists.Add(file);
            }
            // Defaults come from one parameter list only: the one that fits this animator best.
            var best = lists.OrderByDescending(l => l.Defaults.Keys.Count(known.Contains)).FirstOrDefault();
            if (best != null && best.Defaults.Keys.Count(known.Contains) * 2 >= best.Defaults.Count) all.Defaults = best.Defaults;
            return all;
        }

        static int Shared(string a, string b)
        {
            int n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
            return a.Substring(0, n).Count(c => c == '/');
        }

        bool FindConfig(out SerializedObject data, out SerializedProperty config)
        {
            foreach (var script in avatar.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (script == null) continue;
                string origin = script.GetType().Namespace + " " + script.GetType().Assembly.GetName().Name;
                if (origin.IndexOf("Somnium", StringComparison.OrdinalIgnoreCase) < 0) continue;
                data = new SerializedObject(script);
                var property = data.GetIterator();
                while (property.Next(true))
                    if (property.name == "AnimationsConfig" && property.FindPropertyRelative("Parameters") != null)
                    {
                        config = property.Copy();
                        return true;
                    }
            }
            data = null;
            config = null;
            return false;
        }

        // ---- Setting up ----

        string Problem(int synced)
        {
            if (avatar == null || !avatar.scene.IsValid()) return "Pick the avatar from the scene.";
            if (avatar.GetComponent<Animator>() == null) return "The avatar object has no Animator. Pick the avatar's top object.";
            if (controller == null) return "Pick the avatar's FX controller at the top of the window.";
            if (!string.IsNullOrEmpty(settings.Output) && AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(controller)) == settings.Output)
                return "That is the copy this tool made. Pick your own animator.";
            if (synced > MaxSynced) return "Leave out " + (synced - MaxSynced) + " more. Somnium allows " + MaxSynced + " synced parameters.";
            return null;
        }

        void Run()
        {
            try
            {
                result = Apply();
            }
            catch (Exception e)
            {
                result = "Stopped because of an error: " + e.Message;
                Debug.LogException(e);
            }
            Repaint();
        }

        string Apply()
        {
            if (Application.isPlaying) return "Nothing was changed. Leave Play mode first.";
            built.Clear();
            SerializedObject data;
            SerializedProperty config;
            if (!FindConfig(out data, out config))
                return "No Somnium avatar component was found on this avatar. Add Somnium's Avatar SDK Config first, then run this again.";
            string gesturePath = config.propertyPath.Substring(0, config.propertyPath.Length - "AnimationsConfig".Length) + "GesturesConfig";
            var gestures = data.FindProperty(gesturePath);
            if (gestures == null) return "Somnium's gesture settings were not found, so nothing was changed.";

            items.RemoveAll(i => i.Kind == Kind.Gap);
            // Gestures go first, as on the avatars whose menu worked.
            var chosen = items.Where(i => i.Ticked && (i.Kind == Kind.Gesture || Count(i) > 0)).OrderBy(i => i.Kind == Kind.Gesture ? 0 : 1).ToList();
            var names = new HashSet<string>(controller.parameters.Select(p => p.name));
            var clash = chosen.FirstOrDefault(i => Get(i).Remapped && names.Contains(Get(i).Parameter));
            if (clash != null) return "Nothing was changed. The animator already has a parameter called " + Get(clash).Parameter + ", which " + clash.Label + " needs.";

            // Work out the totals, including entries this tool does not manage, before changing anything.
            var list = config.FindPropertyRelative("Parameters");
            var ours = new HashSet<string>(items.SelectMany(i => i.Parts).Concat(settings.Written));
            int keptSynced = 0, kept = 0;
            for (int i = 0; i < list.arraySize; i++)
            {
                var entry = list.GetArrayElementAtIndex(i);
                if (ours.Contains(entry.FindPropertyRelative("Name").stringValue)) continue;
                kept++;
                if (entry.FindPropertyRelative("NetworkSynced").boolValue) keptSynced++;
            }
            if (keptSynced + chosen.Count > MaxSynced)
                return "Nothing was changed. The avatar already has " + keptSynced + " other synced parameters, so leave out " + (keptSynced + chosen.Count - MaxSynced) + " more.";
            if (kept + chosen.Count > MaxParameters) return "Nothing was changed. That is more than " + MaxParameters + " parameters.";

            var output = CopyAnimator();
            SetDefaults(output);
            int rewritten = 0;
            foreach (var item in chosen.Where(i => Get(i).Remapped))
            {
                var entry = Get(item);
                output.AddParameter(new AnimatorControllerParameter { name = entry.Parameter, type = AnimatorControllerParameterType.Int, defaultInt = Mathf.RoundToInt(entry.Default) });
                foreach (var layer in output.layers) rewritten += Remap(layer.stateMachine, item, entry, output);
            }
            EditorUtility.SetDirty(output);
            AssetDatabase.SaveAssets();

            var animator = avatar.GetComponent<Animator>();
            Undo.RecordObject(animator, "Set up the Somnium menu");
            animator.runtimeAnimatorController = output;
            PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            Undo.RegisterCompleteObjectUndo(data.targetObject, "Set up the Somnium menu");
            config.FindPropertyRelative("MainAnimator").objectReferenceValue = output;
            for (int i = list.arraySize - 1; i >= 0; i--)
                if (ours.Contains(list.GetArrayElementAtIndex(i).FindPropertyRelative("Name").stringValue)) list.DeleteArrayElementAtIndex(i);

            foreach (var item in chosen)
            {
                var from = Get(item);
                var entry = Append(list);
                entry.FindPropertyRelative("Name").stringValue = from.Parameter;
                entry.FindPropertyRelative("Animator").objectReferenceValue = animator;
                SetEnum(entry.FindPropertyRelative("ValueType"), ((AnimatorControllerParameterType)from.Type).ToString());
                entry.FindPropertyRelative("DefaultValue").floatValue = from.Default;
                entry.FindPropertyRelative("NetworkSynced").boolValue = true;
                var menu = entry.FindPropertyRelative("Buttons");
                menu.ClearArray();
                foreach (var choice in from.Buttons)
                {
                    var button = Append(menu);
                    button.FindPropertyRelative("Name").stringValue = choice.Name;
                    button.FindPropertyRelative("Icon").objectReferenceValue = null;
                    SetEnum(button.FindPropertyRelative("Type"), choice.Radial ? "RadialPuppet" : "Toggle");
                    button.FindPropertyRelative("TransitionValue").floatValue = choice.Value;
                    button.FindPropertyRelative("MinTransitionValue").floatValue = choice.Min;
                    button.FindPropertyRelative("MaxTransitionValue").floatValue = choice.Radial ? choice.Max : 1f;
                }
            }
            int gestureCount = 0;
            foreach (var item in items.Where(i => i.Kind == Kind.Gesture))
                gestureCount += SetGestures(gestures.FindPropertyRelative(item.Parts[0] == "GestureRight" ? "RightHandGestures" : "LeftHandGestures"),
                                            item.Parts[0], chosen.Contains(item), animator);

            data.ApplyModifiedProperties();
            EditorUtility.SetDirty(data.targetObject);
            PrefabUtility.RecordPrefabInstancePropertyModifications(data.targetObject);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(avatar.scene);

            settings.Source = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(controller));
            settings.Output = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(output));
            settings.Written = chosen.Select(i => Get(i).Parameter).ToList();
            File.WriteAllText(SettingsPath(avatar), JsonUtility.ToJson(settings, true));
            AssetDatabase.ImportAsset(SettingsPath(avatar));

            var log = new StringBuilder();
            log.AppendLine("SOMNIUM MENU BUILDER: " + avatar.name);
            log.AppendLine("Animator made: " + AssetDatabase.GetAssetPath(output));
            log.AppendLine("Your animator, not changed: " + AssetDatabase.GetAssetPath(controller));
            log.AppendLine("Parameters: " + (kept + chosen.Count) + " of " + MaxParameters + (kept > 0 ? ", " + kept + " of them already there" : ""));
            log.AppendLine("Synced: " + (keptSynced + chosen.Count) + " of " + MaxSynced);
            log.AppendLine("Menu buttons: " + chosen.Sum(i => Count(i)));
            log.AppendLine("Hand gestures: " + gestureCount);
            log.AppendLine("Animator rules rewritten in the copy: " + rewritten);
            int position = 0;
            foreach (var item in chosen)
            {
                var entry = Get(item);
                string page = entry.Buttons.Count == 0 ? "" : "page " + PageOf(position) + ", ";
                position += entry.Buttons.Count;
                log.AppendLine("  " + item.Label + " (" + page + entry.Parameter + "): " +
                               (entry.Buttons.Count == 0 ? "gestures" : string.Join(", ", entry.Buttons.Select(b => b.Radial ? "slider" : b.Name))));
            }
            foreach (var offer in Offers()) log.AppendLine("Not made into a set, so these can be on at the same time: " + string.Join(", ", offer.Select(i => i.Label)));
            log.AppendLine("Save the scene (Ctrl+S) to keep this.");
            return log.ToString();
        }

        // Copies your animator, or refreshes the copy from an earlier run while keeping its place in the project.
        AnimatorController CopyAnimator()
        {
            if (!AssetDatabase.IsValidFolder(OutputParent)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(OutputParent));
            AssetDatabase.SaveAssets();
            string source = AssetDatabase.GetAssetPath(controller);
            string path = AssetDatabase.GUIDToAssetPath(settings.Output);
            if (string.IsNullOrEmpty(path) || !path.StartsWith(OutputParent + "/") || !File.Exists(path) || !File.Exists(source))
            {
                path = AssetDatabase.GenerateUniqueAssetPath(OutputParent + "/" + FileName(avatar.name) + " menu.controller");
                if (!AssetDatabase.CopyAsset(source, path)) throw new IOException("The animator could not be copied.");
            }
            else
            {
                // Unity complains when the name inside the file differs from the file's own name, so the copy gets its name first.
                string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(OutputParent, "Temporary"));
                try
                {
                    string fresh = folder + "/" + Path.GetFileName(path);
                    if (!AssetDatabase.CopyAsset(source, fresh)) throw new IOException("The animator could not be copied.");
                    var renamed = AssetDatabase.LoadAssetAtPath<AnimatorController>(fresh);
                    renamed.name = Path.GetFileNameWithoutExtension(path);
                    EditorUtility.SetDirty(renamed);
                    AssetDatabase.SaveAssets();
                    File.Copy(fresh, path, true);
                }
                finally { AssetDatabase.DeleteAsset(folder); }
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }
            var copy = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (copy == null) throw new IOException("The copied animator could not be opened.");
            copy.name = Path.GetFileNameWithoutExtension(path);
            return copy;
        }

        // Parameters outside Somnium's list keep the controller's own default, so those must match the intended look.
        void SetDefaults(AnimatorController output)
        {
            AnimatorConnect.SetDefaults(output, Defaults(output));
        }

        internal Dictionary<string, float> Defaults(AnimatorController output)
        {
            // VRChat's own list first, because it also has settings that never become a menu item.
            int files = vrcFiles;
            var defaults = new Dictionary<string, float>(ReadVrcMenus(output.parameters.Select(p => p.name).ToList()).Defaults);
            vrcFiles = files;
            foreach (var item in items)
                for (int i = 0; i < item.Parts.Length; i++)
                    if (item.Kind == Kind.Slider) defaults[item.Parts[i]] = item.SliderDefault;
                    else if (item.Kind == Kind.Options) defaults[item.Parts[i]] = item.Options[item.Default].Values[i];
            // VRChat fills these in from how hard the hand is squeezed. Somnium does not, and at 0 a fist would show nothing.
            defaults["GestureLeftWeight"] = 1f;
            defaults["GestureRightWeight"] = 1f;
            return defaults;
        }

        // Makes the copy listen to the item's new parameter instead of the original ones.
        int Remap(AnimatorStateMachine machine, Item item, Entry entry, AnimatorController output)
        {
            int changed = 0;
            var any = Remap(machine.anyStateTransitions, item, entry, output, ref changed);
            if (any != null) machine.anyStateTransitions = any;
            var start = Remap(machine.entryTransitions, item, entry, output, ref changed);
            if (start != null) machine.entryTransitions = start;
            foreach (var child in machine.states)
            {
                var list = Remap(child.state.transitions, item, entry, output, ref changed);
                if (list == null) continue;
                child.state.transitions = list;
                EditorUtility.SetDirty(child.state);
            }
            foreach (var child in machine.stateMachines)
            {
                var list = Remap(machine.GetStateMachineTransitions(child.stateMachine), item, entry, output, ref changed);
                if (list != null) machine.SetStateMachineTransitions(child.stateMachine, list);
                changed += Remap(child.stateMachine, item, entry, output);
            }
            EditorUtility.SetDirty(machine);
            return changed;
        }

        // A transition that suits several menu values becomes several transitions.
        T[] Remap<T>(T[] transitions, Item item, Entry entry, AnimatorController output, ref int changed) where T : AnimatorTransitionBase
        {
            var next = new List<T>();
            bool any = false;
            foreach (var transition in transitions)
            {
                next.Add(transition);
                var old = transition.conditions.Where(c => item.Parts.Contains(c.parameter)).ToList();
                if (old.Count == 0) continue;
                var rules = SomniumMenuModel.Rules(entry.Options.Select(o => old.All(c =>
                    SomniumMenuModel.Holds((int)c.mode, c.threshold, o.Values[Array.IndexOf(item.Parts, c.parameter)]))).ToArray());
                // It was for something that is not in the menu, such as a removed mesh. The original parameter stays at its default, so it can't happen.
                if (rules.Count == 0) continue;

                var rest = transition.conditions.Where(c => !item.Parts.Contains(c.parameter)).ToList();
                for (int i = 0; i < rules.Count; i++)
                {
                    var target = transition;
                    if (i > 0)
                    {
                        target = Instantiate(transition);
                        target.name = transition.name;
                        target.hideFlags = transition.hideFlags;
                        AssetDatabase.AddObjectToAsset(target, output);
                        next.Add(target);
                    }
                    target.conditions = rest.Concat(new[] { new AnimatorCondition { mode = (AnimatorConditionMode)rules[i].Key, parameter = entry.Parameter, threshold = rules[i].Value } }).ToArray();
                    EditorUtility.SetDirty(target);
                }
                any = true;
                changed++;
            }
            return any ? next.ToArray() : null;
        }

        // Adds an action to each of Somnium's gestures that sets the parameter while the hand sign is held. Returns how many were set.
        static int SetGestures(SerializedProperty list, string parameter, bool wanted, Animator animator)
        {
            int count = 0;
            foreach (var gesture in Gestures)
            {
                SerializedProperty entry = null;
                for (int i = 0; i < list.arraySize; i++)
                {
                    var type = list.GetArrayElementAtIndex(i).FindPropertyRelative("Type");
                    if (type.enumValueIndex >= 0 && type.enumNames[type.enumValueIndex] == gesture.Key) entry = list.GetArrayElementAtIndex(i);
                }
                if (entry == null)
                {
                    if (!wanted) continue;
                    entry = Append(list);
                    int index = Array.IndexOf(entry.FindPropertyRelative("Type").enumNames, gesture.Key);
                    if (index < 0)
                    {
                        // This version of Somnium's SDK does not have the gesture.
                        list.arraySize--;
                        continue;
                    }
                    entry.FindPropertyRelative("Type").enumValueIndex = index;
                    entry.FindPropertyRelative("AnimatorActions").ClearArray();
                    var calls = entry.FindPropertyRelative("Action.m_PersistentCalls.m_Calls");
                    if (calls != null) calls.ClearArray();
                }
                var actions = entry.FindPropertyRelative("AnimatorActions");
                for (int i = actions.arraySize - 1; i >= 0; i--)
                    if (actions.GetArrayElementAtIndex(i).FindPropertyRelative("TransitionName").stringValue == parameter) actions.DeleteArrayElementAtIndex(i);
                if (!wanted) continue;
                var action = Append(actions);
                action.FindPropertyRelative("Animator").objectReferenceValue = animator;
                SetEnum(action.FindPropertyRelative("ValueType"), "Int");
                action.FindPropertyRelative("TransitionName").stringValue = parameter;
                action.FindPropertyRelative("Value").floatValue = gesture.Value;
                count++;
            }
            return count;
        }

        static SerializedProperty Append(SerializedProperty list)
        {
            list.arraySize++;
            return list.GetArrayElementAtIndex(list.arraySize - 1);
        }

        static void SetEnum(SerializedProperty property, string name)
        {
            int index = Array.IndexOf(property.enumNames, name);
            if (index < 0) throw new InvalidOperationException("Somnium's list has no option called " + name + ".");
            property.enumValueIndex = index;
        }
    }

    // Everything here works on plain data, without Unity, so it can be tested on its own.
    static class SomniumMenuModel
    {
        public const int MaxButtons = 10; // on one parameter, from Somnium's documentation
        public const int Float = 1, Int = 3, Bool = 4; // as Unity numbers the parameter types

        public enum Kind { Slider, Options, Gesture, Gap }

        [Serializable]
        public class Option
        {
            public string Name;
            public float[] Values; // one for each of the item's parameters
            public bool On = true;
        }

        [Serializable]
        public class Item
        {
            public string Label = "";
            public Kind Kind;
            public string[] Parts = new string[0];
            public string Menu = ""; // the name of its new parameter, when it should not be made from the names of its parts
            public int Type; // of the animator parameter, when there is only one
            public List<Option> Options = new List<Option>();
            public int Default; // place in Options
            public float SliderDefault, Min, Max = 1f;
            public bool Ticked, AsButtons, InMotion, IsColor, Picked, Open;
            public bool Internal; // had no button in the VRChat menu

            public bool IsType { get { return Kind == Kind.Options && Options.Count > 2; } }
        }

        public class Button
        {
            public string Name;
            public bool Radial;
            public float Value, Min, Max;
        }

        // What one item becomes in Somnium's list.
        public class Entry
        {
            public string Parameter;
            public int Type;
            public float Default;
            public bool Remapped; // needs a new parameter in the animator
            public List<Option> Options = new List<Option>();
            public List<Button> Buttons = new List<Button>();
        }

        public class Parameter { public string Name; public int Type; public float Default; }
        public class Condition { public string Parameter; public int Mode; public float Threshold; public string Target; }
        public class Control { public string Name, Parameter; public float Value; public bool Radial; }

        public class VrcMenu
        {
            public List<Control> Controls = new List<Control>();
            public Dictionary<string, float> Defaults = new Dictionary<string, float>();
        }

        // An on/off button is called by one of its options, so those take over the name that was typed for the item.
        // Options that got names of their own keep them.
        static void FollowName(Item item)
        {
            if (item.Kind != Kind.Options || item.Parts.Length != 1 || item.Options.Count != 2 || item.Options[0].Name != item.Options[1].Name + " off") return;
            item.Options[0].Name = item.Label + " off";
            item.Options[1].Name = item.Label;
        }

        public static Entry Build(Item item)
        {
            FollowName(item);
            var entry = new Entry();
            if (item.Kind == Kind.Gap) { entry.Buttons.Add(new Button { Name = "Empty" }); return entry; }
            entry.Parameter = item.Parts[0];
            entry.Type = item.Type;
            if (item.Kind == Kind.Gesture) return entry;
            if (item.Kind == Kind.Slider)
            {
                entry.Default = item.SliderDefault;
                entry.Buttons.Add(new Button { Name = item.Label, Radial = true, Min = item.Min, Max = item.Max });
                return entry;
            }

            int normal = Math.Max(0, Math.Min(item.Default, item.Options.Count - 1));
            entry.Options = item.Options.Where((o, i) => o.On || i == normal).ToList();
            normal = entry.Options.IndexOf(item.Options[normal]);
            int count = entry.Options.Count;
            bool single = item.Parts.Length == 1;
            bool canRemap = !item.InMotion;
            bool buttons = count <= 2 || item.AsButtons && (count - 1 <= MaxButtons || !canRemap);
            bool inOrder = single && entry.Options.Select((o, i) => o.Values[0] == entry.Options[0].Values[0] + i).All(x => x);

            // The animator's own values can be used unless several parameters share the item, or a slider would have to skip or reorder some.
            if (!canRemap && !inOrder) buttons = true;
            entry.Remapped = !single || !buttons && !inOrder;
            if (entry.Remapped)
            {
                entry.Parameter = string.IsNullOrEmpty(item.Menu) ? string.Join("_", item.Parts) + "_Menu" : item.Menu;
                entry.Type = Int;
            }
            Func<int, float> value = i => entry.Remapped ? i : entry.Options[i].Values[0];
            entry.Default = value(normal);
            if (count < 2) return entry;
            if (!buttons)
                entry.Buttons.Add(new Button { Name = item.Label, Radial = true, Min = value(0), Max = value(count - 1) });
            else
                for (int i = 0; i < count; i++)
                    if (i != normal && entry.Buttons.Count < MaxButtons)
                        entry.Buttons.Add(new Button { Name = entry.Options[i].Name, Value = value(i) });
            return entry;
        }

        // Joins several items into one that has every combination of their options.
        public static Item Combine(List<Item> items)
        {
            var result = new Item
            {
                Label = string.Join(" + ", items.Select(i => i.Label)), Kind = Kind.Options, Type = Int, Ticked = true,
                Parts = items.SelectMany(i => i.Parts).ToArray(), IsColor = items.All(i => i.IsColor)
            };
            result.Options.Add(new Option { Name = "", Values = new float[0] });
            foreach (var item in items)
            {
                // The default comes first, so the combined default is the first option as well.
                var own = Build(item).Options;
                var normal = item.Options[item.Default];
                own = own.OrderBy(o => o == normal ? 0 : 1).ToList();
                result.Options = own.SelectMany(o => result.Options.Select(r => new Option
                {
                    Name = o == normal ? r.Name : r.Name == "" ? o.Name : r.Name + " + " + o.Name,
                    Values = r.Values.Concat(o.Values).ToArray()
                })).ToList();
            }
            result.Options[0].Name = "Default";
            return result;
        }

        public static string SetLabel(List<Item> items, string layer)
        {
            if (!string.IsNullOrEmpty(layer)) return layer;
            // Such as "Puppy ears" and "Kitty ears". Otherwise the names in a row.
            var last = items.Select(i => i.Label.Split(' ').Last().ToLowerInvariant()).Distinct().ToList();
            return last.Count == 1 ? Sentence(last) : string.Join(" / ", items.Take(3).Select(i => i.Label)) + (items.Count > 3 ? " ..." : "");
        }

        // Joins on/off items into one where at most one is on. The first option is all of them off.
        public static Item OneOf(List<Item> items, string label)
        {
            foreach (var item in items) FollowName(item);
            var result = new Item
            {
                Label = label, Kind = Kind.Options, Type = Int, Ticked = items.Any(i => i.Ticked),
                Parts = items.Select(i => i.Parts[0]).ToArray(), Menu = Regex.Replace(items[0].Parts[0], "[^0-9A-Za-z]+", "_") + "_Set", IsColor = items.All(i => i.IsColor), Internal = items.All(i => i.Internal)
            };
            result.Options.Add(new Option { Name = label.Contains("/") ? "None" : label + " off", Values = new float[items.Count] });
            for (int i = 0; i < items.Count; i++)
            {
                var values = new float[items.Count];
                values[i] = 1f;
                result.Options.Add(new Option { Name = items[i].Options[1].Name, Values = values, On = items[i].Options[1].On });
                if (result.Default == 0 && items[i].Default == 1) result.Default = i + 1;
            }
            return result;
        }

        // An item with off (0) and on (1), of which the rules can be rewritten.
        public static bool IsToggle(Item item)
        {
            return CanCombine(item) && item.Options.Count == 2 && item.Options[0].Values[0] == 0f && item.Options[1].Values[0] == 1f;
        }

        public static bool CanCombine(Item item)
        {
            return item.Kind == Kind.Options && !item.InMotion;
        }

        // Parameters that VRChat, face tracking or locomotion add-ons fill in by themselves. Somnium does not, so a menu for them is no use.
        static readonly HashSet<string> BuiltIn = new HashSet<string>
        {
            "IsLocal", "PreviewMode", "Viseme", "Voice", "GestureLeft", "GestureRight", "GestureLeftWeight", "GestureRightWeight",
            "AngularY", "VelocityX", "VelocityY", "VelocityZ", "VelocityMagnitude", "Upright", "Grounded", "Seated", "AFK", "TrackingType",
            "VRMode", "MuteSelf", "InStation", "Earmuffs", "IsOnFriendsList", "AvatarVersion", "IsAnimatorEnabled", "ScaleModified",
            "ScaleFactor", "ScaleFactorInverse", "EyeHeightAsMeters", "EyeHeightAsPercent", "VRCEmote", "VRCFaceBlendH", "VRCFaceBlendV",
            // The switches of the usual face tracking template, which only work its own layers.
            "EyeTrackingActive", "LipTrackingActive", "FaceTrackingEmulation", "FaceTrackingLimits", "RemoteModeActive", "Smoothing/Local", "Smoothing/Remote"
        };
        static readonly string[] BuiltInStarts = { "FT/", "v2/", "Go/", "GoGo", "OSCm/", "VRCOSC/", "_", "VRCF" };

        // VRCFury's own parameters, such as VF56_Hat/LastSynced or VF_78zPBTjy_Clothing/Dress.
        public static bool IsFury(string name)
        {
            return Regex.IsMatch(name, @"^VF\d*_");
        }

        public static bool IsBuiltIn(string name)
        {
            return BuiltIn.Contains(name) || BuiltInStarts.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase));
        }

        // Finds what can go in a menu. "inMotion" has the parameters that drive blend trees or a clip's position.
        public static List<Item> Discover(List<Parameter> parameters, List<Condition> conditions, HashSet<string> inMotion, VrcMenu vrc, int limit, HashSet<string> inSets = null)
        {
            var found = new List<Item>();
            var inMenu = vrc.Controls.Select(c => c.Parameter).Distinct().ToList();
            inMenu.RemoveAll(n => parameters.All(p => p.Name != n));
            // VRCFury adds hundreds of parameters of its own, named like VF56_Hat/LastSynced. Leave those out, unless they had a menu button.
            Func<string, bool> fury = IsFury;
            foreach (var parameter in parameters)
            {
                string name = parameter.Name;
                var used = conditions.Where(c => c.Parameter == name).ToList();
                if (name == "GestureLeft" || name == "GestureRight")
                {
                    if (used.Count > 0)
                        found.Add(new Item { Kind = Kind.Gesture, Type = parameter.Type, Parts = new[] { name }, Label = name == "GestureLeft" ? "Left hand gestures" : "Right hand gestures" });
                    continue;
                }
                if (fury(name) && !inMenu.Contains(name) && (inSets == null || !inSets.Contains(name))) continue;
                if (IsBuiltIn(name) || used.Count == 0 && !inMotion.Contains(name) || parameter.Type != Float && parameter.Type != Int && parameter.Type != Bool) continue;

                float normal;
                if (!vrc.Defaults.TryGetValue(name, out normal)) normal = parameter.Default;
                var controls = vrc.Controls.Where(c => c.Parameter == name).ToList();
                var item = new Item { Type = parameter.Type, Parts = new[] { name }, Label = Pretty(name), InMotion = inMotion.Contains(name) };
                bool toggle = parameter.Type == Bool || parameter.Type == Float && (controls.Count > 0 ? controls.All(c => !c.Radial) : !item.InMotion);

                if (parameter.Type == Float && !toggle)
                {
                    item.Kind = Kind.Slider;
                    item.SliderDefault = normal;
                    // Some tools add a parameter that always stays at 1. Without a menu entry it looks like a slider, so leave it out.
                    if (controls.Count == 0 && normal == 1f && used.Count == 0) continue;
                }
                else
                {
                    item.Kind = Kind.Options;
                    if (toggle) normal = normal > 0.5f ? 1f : 0f;
                    var values = toggle ? new List<float> { 0f, 1f } : used.SelectMany(Values).Concat(new[] { normal }).Where(v => v >= 0f).Distinct().OrderBy(v => v).ToList();
                    if (values.Count < 2) continue;
                    foreach (float value in values)
                        item.Options.Add(new Option { Name = toggle ? "" : NameOf(item.Label, name, value, used, controls), Values = new[] { value } });
                    item.Default = values.IndexOf(normal);
                    if (!toggle) Tidy(item);
                }
                // A button that is only called "1" made sense on its own page in VRChat, but not here.
                if (controls.Count == 1 && (toggle || item.Kind == Kind.Slider) && Clean(controls[0].Name).Any(c => !char.IsDigit(c))) item.Label = Clean(controls[0].Name);
                if (toggle)
                {
                    item.Options[0].Name = item.Label + " off";
                    item.Options[1].Name = item.Label;
                }
                item.IsColor = Regex.IsMatch(name + " " + item.Label, "colou?r|hue|tint|saturation|brightness", RegexOptions.IgnoreCase);
                found.Add(item);
            }

            // Two items with the same name get the names of their parameters, when those do differ.
            foreach (var same in found.Where(i => i.Kind != Kind.Gesture).GroupBy(i => i.Label).Where(g => g.Count() > 1 && g.Select(i => Pretty(i.Parts[0])).Distinct().Count() == g.Count()).ToList())
                foreach (var item in same)
                {
                    foreach (var option in item.Options.Where(o => o.Name == item.Label || o.Name == item.Label + " off"))
                        option.Name = Pretty(item.Parts[0]) + option.Name.Substring(item.Label.Length);
                    item.Label = Pretty(item.Parts[0]);
                }

            Func<Item, int> group = i => i.Kind == Kind.Gesture ? 0 : i.IsColor ? 4 : i.IsType ? 1 : i.Kind == Kind.Options ? 2 : 3;
            Func<Item, int> place = i => inMenu.Contains(i.Parts[0]) ? inMenu.IndexOf(i.Parts[0]) : int.MaxValue;
            found = found.OrderBy(i => i.Kind == Kind.Gesture || inMenu.Count == 0 || place(i) < int.MaxValue ? 0 : 1).ThenBy(i => fury(i.Parts[0]) ? 1 : 0).ThenBy(group).ThenBy(place).ToList();
            // With a VRChat menu to go by, only tick what it had. The rest is usually worked by contacts or other animations.
            foreach (var item in found.Where(i => i.Kind == Kind.Gesture)) item.Ticked = true;
            foreach (var item in found.Where(i => i.Kind != Kind.Gesture && (inMenu.Count == 0 || place(i) < int.MaxValue)).Take(limit)) item.Ticked = true;
            foreach (var item in found) item.Internal = item.Kind != Kind.Gesture && inMenu.Count > 0 && place(item) == int.MaxValue;
            return found;
        }

        // Condition modes as Unity numbers them: 1 If, 2 IfNot, 3 Greater, 4 Less, 6 Equals, 7 NotEqual.
        static IEnumerable<float> Values(Condition condition)
        {
            float t = condition.Threshold;
            if (condition.Mode == 6 || condition.Mode == 7) yield return t;
            if (condition.Mode == 3) yield return (float)Math.Floor(t) + 1f;
            if (condition.Mode == 4) yield return (float)Math.Ceiling(t) - 1f;
        }

        public static bool Holds(int mode, float threshold, float value)
        {
            switch (mode)
            {
                case 1: return value != 0f;
                case 2: return value == 0f;
                case 3: return value > threshold;
                case 4: return value < threshold;
                case 6: return value == threshold;
                case 7: return value != threshold;
                default: throw new InvalidOperationException("Unknown condition mode " + mode + ".");
            }
        }

        // Conditions (mode, number) that together are true for exactly the menu values marked in "allowed".
        public static List<KeyValuePair<int, float>> Rules(bool[] allowed)
        {
            var values = Enumerable.Range(0, allowed.Length).Where(i => allowed[i]).ToList();
            var rules = new List<KeyValuePair<int, float>>();
            if (values.Count > 1 && values[values.Count - 1] - values[0] == values.Count - 1)
            {
                if (values[values.Count - 1] == allowed.Length - 1) { rules.Add(new KeyValuePair<int, float>(3, values[0] - 1)); return rules; }
                if (values[0] == 0) { rules.Add(new KeyValuePair<int, float>(4, values.Count)); return rules; }
            }
            foreach (int value in values) rules.Add(new KeyValuePair<int, float>(6, value));
            return rules;
        }

        static string NameOf(string label, string parameter, float value, List<Condition> used, List<Control> controls)
        {
            var control = controls.FirstOrDefault(c => !c.Radial && c.Value == value && Clean(c.Name) != "");
            if (control != null) return Clean(control.Name);
            // Otherwise use the name of the animation that this value leads to, without the words it shares with the parameter.
            // Waiting steps often have longer names, so take the shortest.
            var target = used.Where(c => c.Mode == 6 && c.Threshold == value && !string.IsNullOrEmpty(c.Target)).OrderBy(c => c.Target.Length).FirstOrDefault();
            if (target == null) return label + " " + value.ToString(CultureInfo.InvariantCulture);
            var shared = new HashSet<string>(Words(parameter).Select(w => w.ToLowerInvariant().TrimEnd('s')));
            var words = Words(target.Target).Where(w => !shared.Contains(w.ToLowerInvariant().TrimEnd('s'))).ToList();
            string name = Sentence(words);
            return name == "" || name == "On" ? label + " " + value.ToString(CultureInfo.InvariantCulture) : name;
        }

        // Drops a first word that every option has, and makes names such as "Off" and "2" clear on their own.
        static void Tidy(Item item)
        {
            while (item.Options.All(o => o.Name.Contains(" ")) && item.Options.Select(o => o.Name.Split(' ')[0]).Distinct().Count() == 1)
                foreach (var option in item.Options) option.Name = Sentence(option.Name.Split(' ').Skip(1).ToList());
            foreach (var option in item.Options)
            {
                string last = option.Name.Split(' ').Last().ToLowerInvariant();
                if (last == "off" || last == "none") option.Name = item.Label + " off";
                else if (option.Name.All(char.IsDigit)) option.Name = item.Label + " " + option.Name;
            }
        }

        static string Clean(string name)
        {
            name = Regex.Replace(Regex.Replace(name ?? "", "<[^>]*>", ""), @"\s+", " ").Trim();
            return name.Contains("_") ? Sentence(Words(name)) : name;
        }

        static List<string> Words(string name)
        {
            name = Regex.Replace(name, @"^VF(\d+|_[0-9A-Za-z]{8})_", "");
            name = Regex.Replace(name, "([a-z0-9]{2})([A-Z])", "$1 $2");
            return name.Split(new[] { '_', '-', '/', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        static string Sentence(List<string> words)
        {
            string text = string.Join(" ", words.Select(w => w.Length > 2 && w.Any(char.IsLetter) && w.ToUpperInvariant() == w ? w.ToLowerInvariant() : w));
            return text == "" ? "" : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        public static string Pretty(string parameter)
        {
            string last = parameter.TrimEnd('/').Split('/').Last();
            string name = Sentence(Words(last));
            return name == "" ? parameter : name;
        }

        // Files that can hold a VRChat menu or its starting values: VRChat's own, and the list that PhysBone Exporter writes.
        public static IEnumerable<string> VrcFiles(string folder, SearchOption where)
        {
            return Directory.GetFiles(folder, "*.asset", where).Concat(Directory.GetFiles(folder, "VRChat menu*.txt", where));
        }

        public static bool IsVrc(string text)
        {
            return text.Contains("\n  controls:\n") || text.Contains("\n  parameters:\n") && text.Contains("\n    valueType:");
        }

        // Reads a VRChat expressions menu or parameter list from the text of its .asset file. This works without VRChat's scripts.
        public static void ReadVrc(string text, VrcMenu into)
        {
            var lines = text.Replace("\r", "").Split('\n');
            string section = "", name = "", key = "";
            int type = 0;
            string parameter = "";
            float value = 0f;
            var subs = new List<string>();
            Action finish = () =>
            {
                if (section == "controls")
                {
                    if ((type == 101 || type == 102) && parameter != "") into.Controls.Add(new Control { Name = name, Parameter = parameter, Value = value });
                    if (type == 203 && subs.Count > 0) into.Controls.Add(new Control { Name = name, Parameter = subs[0], Radial = true });
                    if (type == 201 || type == 202)
                        for (int i = 0; i < subs.Count; i++) into.Controls.Add(new Control { Name = name + " " + (i + 1), Parameter = subs[i], Radial = true });
                }
                // VRChat counts any number except 0 as on for a toggle (type 2), and some avatars have odd ones, such as 0.05.
                if (section == "parameters" && name != "") into.Defaults[name] = type == 2 && value != 0f ? 1f : value;
                type = 0; parameter = ""; name = ""; value = 0f; key = ""; subs = new List<string>();
            };
            foreach (var line in lines)
            {
                if (line == "  controls:" || line == "  parameters:") { finish(); section = line.Trim().TrimEnd(':'); continue; }
                if (section == "") continue;
                if (line.StartsWith("  - ")) { finish(); if (line.StartsWith("  - name:")) name = Text(line.Substring(9)); continue; }
                if (!line.StartsWith("    ")) { if (line.Trim() != "") { finish(); section = ""; } continue; }
                if (line.StartsWith("    - name:")) { if (key == "subParameters" && Text(line.Substring(11)) != "") subs.Add(Text(line.Substring(11))); continue; }
                if (line.StartsWith("      name:")) { if (key == "parameter") parameter = Text(line.Substring(11)); continue; }
                var match = Regex.Match(line, @"^    (\w+): ?(.*)$");
                if (!match.Success) continue;
                key = match.Groups[1].Value;
                string rest = match.Groups[2].Value;
                if (key == "type" || key == "valueType") int.TryParse(rest, out type);
                if (key == "value" || key == "defaultValue") float.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }
            finish();
        }

        public static string Text(string yaml)
        {
            yaml = yaml.Trim();
            if (yaml.Length > 1 && yaml[0] == '\'' && yaml[yaml.Length - 1] == '\'') return yaml.Substring(1, yaml.Length - 2).Replace("''", "'");
            if (yaml.Length > 1 && yaml[0] == '"' && yaml[yaml.Length - 1] == '"')
            {
                yaml = Regex.Replace(yaml.Substring(1, yaml.Length - 2), @"\\u([0-9a-fA-F]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
                return yaml.Replace("\\n", " ").Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            return yaml;
        }
    }
}
