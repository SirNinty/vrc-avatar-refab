// Step 1 of VRC Avatar Refab: add toggles.
//
// Adds toggles to an avatar's animator, for example a hat, a pair of glasses or a sword on the back.
//   On/off: one or more objects that show and hide together.
//   Set:    several options, such as three hats, where only one shows at a time.
// An option can also play an animation clip you already have, for toggles that change more than which objects show.
//
// Somnium's converter leaves constraints behind. If an item was held in place by one, choose the bone it should be attached to instead.
//
// Use this before merging parts (step 3) and building the menu (step 7), which then finds the new toggles by itself.
// The animator is backed up first. Running it again with the same name replaces a toggle that this tool made.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    public class TogglePage : ToolPage
    {
        const string OutputParent = "Assets/AvatarToggleMaker";

        [Serializable]
        class Part
        {
            public GameObject Object;
            public Transform AttachTo;
        }

        [Serializable]
        class Option
        {
            public string Name = "";
            public List<Part> Parts = new List<Part>();
            public AnimationClip Clip;
        }

        [Serializable]
        class Toggle
        {
            public string Name = "";
            public bool IsSet;
            public int Default;
            // On/off toggles have two options, off and on. Sets have one for each choice.
            public List<Option> Options = new List<Option>();
        }

        [SerializeField] List<Toggle> toggles = new List<Toggle>();
        [SerializeField] string result = "";
        Vector2 scroll;
        [NonSerialized] Transform hips;

        protected override void OnTargetChanged()
        {
            hips = null;
        }

        protected override void Draw()
        {
            ToolPage.Box("You can skip this step if your avatar already has all its toggles. \"Connect the toggles\" on the \"Check VRChat parts\" page brings those over, and step 7 puts them in the menu.\n\n" +
                                    "Use it only for items that have no toggle yet, such as a hat or a sword you added yourself, or to attach a loose item to a bone. " +
                                    "Select the items in the Hierarchy, then use the buttons below.", MessageType.Info);

            var picked = Selection.gameObjects.Where(g => avatar != null && g != avatar && g.transform.IsChildOf(avatar.transform)).OrderBy(g => g.transform.GetSiblingIndex()).ToList();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(picked.Count == 0))
                {
                    if (GUILayout.Button(picked.Count < 2 ? "Selected item: on/off" : "Selected " + picked.Count + " items: on/off each"))
                        foreach (var item in picked) toggles.Add(OnOff(item));
                    using (new EditorGUI.DisabledScope(picked.Count < 2))
                        if (GUILayout.Button("Selected items: one set")) toggles.Add(SetOf(picked));
                }
                if (GUILayout.Button("Empty on/off", GUILayout.Width(90))) toggles.Add(OnOff(null));
                if (GUILayout.Button("Empty set", GUILayout.Width(80))) toggles.Add(SetOf(new List<GameObject>()));
            }
            if (picked.Count == 0) GrayedOut("select one or more items of the avatar in the Hierarchy first.");
            else if (picked.Count == 1) GrayedOut("a set needs two or more selected items.");

            string problem = Problem();
            if (problem != null) ToolPage.Box(problem, MessageType.Warning);
            using (new EditorGUI.DisabledScope(problem != null))
                if (GUILayout.Button(toggles.Count == 1 ? "Add 1 toggle to the animator" : "Add " + toggles.Count + " toggles to the animator", GUILayout.Height(28)))
                    EditorApplication.delayCall += Run;

            scroll = EditorGUILayout.BeginScrollView(scroll);
            Toggle remove = null;
            foreach (var toggle in toggles) if (DrawToggle(toggle)) remove = toggle;
            if (remove != null) toggles.Remove(remove);
            if (result.Length > 0)
            {
                EditorGUILayout.Space();
                Verdict.Show(result);
                if (CopyButton("Copy result")) EditorGUIUtility.systemCopyBuffer = result;
                EditorGUILayout.TextArea(result, ReportStyle);
            }
            EditorGUILayout.EndScrollView();
        }

        // Returns true if the toggle should be removed from the list.
        bool DrawToggle(Toggle toggle)
        {
            bool remove = false;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    toggle.Name = EditorGUILayout.TextField(toggle.IsSet ? "Set" : "On/off", toggle.Name);
                    remove = GUILayout.Button("Remove", GUILayout.Width(70));
                }
                if (!toggle.IsSet)
                {
                    toggle.Default = EditorGUILayout.Toggle("On by default", toggle.Default == 1) ? 1 : 0;
                    DrawOption(toggle.Options[1], "Clip when on (optional)");
                    toggle.Options[0].Clip = (AnimationClip)EditorGUILayout.ObjectField(new GUIContent("Clip when off (optional)",
                        "Without one, everything the other clip changes goes back to how it looks in the scene now."), toggle.Options[0].Clip, typeof(AnimationClip), false);
                    return remove;
                }

                if (toggle.Options.Count > 0)
                    toggle.Default = EditorGUILayout.Popup("Default", Mathf.Clamp(toggle.Default, 0, toggle.Options.Count - 1), toggle.Options.Select((o, i) => (i + 1) + ". " + o.Name.Replace('/', '-')).ToArray());
                Option gone = null;
                foreach (var option in toggle.Options)
                {
                    EditorGUILayout.Space();
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        option.Name = EditorGUILayout.TextField("Option", option.Name);
                        if (GUILayout.Button("X", GUILayout.Width(24))) gone = option;
                    }
                    EditorGUI.indentLevel++;
                    DrawOption(option, "Clip (optional)");
                    EditorGUI.indentLevel--;
                }
                if (gone != null) toggle.Options.Remove(gone);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Add option")) toggle.Options.Add(new Option { Name = "Option " + (toggle.Options.Count + 1) });
                    if (GUILayout.Button(new GUIContent("Add \"None\"", "An option that hides the whole set."))) toggle.Options.Insert(0, new Option { Name = "None" });
                }
            }
            return remove;
        }

        void DrawOption(Option option, string clipLabel)
        {
            Part gone = null;
            foreach (var part in option.Parts)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    part.Object = (GameObject)EditorGUILayout.ObjectField("Shows", part.Object, typeof(GameObject), true);
                    if (GUILayout.Button("X", GUILayout.Width(24))) gone = part;
                }
                string constraint = part.Object == null ? null : ConstraintOn(part.Object.transform);
                if (part.Object == null && part.AttachTo == null) continue;
                if (constraint != null && part.AttachTo == null)
                    ToolPage.Box(constraint + " has a constraint, which Somnium removes. Choose the bone this item should follow, such as Chest for a sword on the back.", MessageType.Warning);
                else if (part.Object != null && part.AttachTo == null)
                {
                    if (hips == null && avatar != null) hips = MeshAdvice.FindHips(avatar);
                    if (MeshAdvice.NeedsBone(part.Object, hips))
                        ToolPage.Box("No bone of the body moves " + part.Object.name + ", so it won't follow the avatar. Move it to where it belongs in the scene, then choose the bone it should follow, such as Chest for a sword on the back.", MessageType.Warning);
                }
                part.AttachTo = (Transform)EditorGUILayout.ObjectField(new GUIContent("Attach to bone", "Moves the item under this bone. It stays where it is now. Leave this empty if the item already follows the body."), part.AttachTo, typeof(Transform), true);
            }
            if (gone != null) option.Parts.Remove(gone);
            var added = (GameObject)EditorGUILayout.ObjectField("Add an object", null, typeof(GameObject), true);
            if (added != null) option.Parts.Add(new Part { Object = added });
            option.Clip = (AnimationClip)EditorGUILayout.ObjectField(clipLabel, option.Clip, typeof(AnimationClip), false);
        }

        static Toggle OnOff(GameObject item)
        {
            var toggle = new Toggle { Name = item == null ? "New toggle" : item.name, Default = item == null || item.activeSelf ? 1 : 0 };
            toggle.Options.Add(new Option { Name = "Off" });
            toggle.Options.Add(new Option { Name = "On" });
            if (item != null) toggle.Options[1].Parts.Add(new Part { Object = item });
            return toggle;
        }

        static Toggle SetOf(List<GameObject> items)
        {
            var toggle = new Toggle { Name = "New set", IsSet = true };
            foreach (var item in items) toggle.Options.Add(new Option { Name = item.name, Parts = new List<Part> { new Part { Object = item } } });
            toggle.Default = Mathf.Max(0, items.FindIndex(i => i.activeSelf));
            return toggle;
        }

        // The name of the closest object with a constraint, from the item up to the avatar, or null.
        string ConstraintOn(Transform item)
        {
            for (var t = item; t != null && avatar != null && t != avatar.transform; t = t.parent)
                if (t.GetComponents<Component>().Any(c => c != null && c.GetType().Name.EndsWith("Constraint", StringComparison.Ordinal))) return t.name;
            return null;
        }

        string Problem()
        {
            if (avatar == null) return "Pick your avatar at the top of the window.";
            if (EditorUtility.IsPersistent(avatar)) return "Use the avatar in the scene, not a prefab from the Project window.";
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Leave Play mode first.";
            if (controller == null) return "Pick the avatar's FX controller at the top of the window.";
            if (toggles.Count == 0) return "Add at least one toggle.";
            var names = new HashSet<string>();
            foreach (var toggle in toggles)
            {
                string name = toggle.Name.Trim();
                if (name == "") return "Give every toggle a name.";
                if (!names.Add(name)) return "Two toggles are called " + name + ".";
                if (toggle.IsSet && toggle.Options.Count < 2) return name + " needs at least two options.";
                if (toggle.Options.All(o => o.Clip == null && o.Parts.All(p => p.Object == null))) return name + " does not show anything yet.";
                foreach (var part in toggle.Options.SelectMany(o => o.Parts).Where(p => p.Object != null))
                {
                    if (part.Object == avatar || !part.Object.transform.IsChildOf(avatar.transform)) return part.Object.name + " is not part of this avatar.";
                    if (part.AttachTo == null) continue;
                    if (!part.AttachTo.IsChildOf(avatar.transform)) return part.AttachTo.name + " is not part of this avatar.";
                    if (part.AttachTo.IsChildOf(part.Object.transform)) return part.Object.name + " can't be attached to itself.";
                    if (part.Object.transform.parent != part.AttachTo && PrefabUtility.IsPartOfPrefabInstance(part.Object) && !PrefabUtility.IsOutermostPrefabInstanceRoot(part.Object))
                        return "To attach " + part.Object.name + " to a bone, first right-click the avatar in the Hierarchy and choose Prefab > Unpack Completely.";
                }
                bool layer = controller.layers.Any(l => l.name == name), parameter = controller.parameters.Any(p => p.name == name);
                if ((layer || parameter) && !MadeHere(name)) return "The animator already has a " + (layer ? "layer" : "parameter") + " called " + name + ". Choose another name.";
            }
            return null;
        }

        // True if this tool made the layer: all of its clips are in this tool's folder.
        bool MadeHere(string name)
        {
            var layer = controller.layers.FirstOrDefault(l => l.name == name);
            return layer != null && layer.stateMachine.states.Length > 0 &&
                   layer.stateMachine.states.All(s => s.state.motion != null && AssetDatabase.GetAssetPath(s.state.motion).StartsWith(OutputParent + "/"));
        }

        void Run()
        {
            if (Problem() != null) return;
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Add avatar toggles");
            string backup = null;
            try
            {
                backup = Backup();
                result = Build(backup);
                toggles.Clear();
                EditorSceneManager.MarkSceneDirty(avatar.scene);
            }
            catch (Exception e)
            {
                Undo.RevertAllDownToGroup(undo);
                Debug.LogException(e);
                result = "Stopped because of an error: " + e.Message + "\nThe avatar in the scene was put back." +
                         (backup == null ? " The animator was not changed." : " The animator may be half changed. Its backup is " + backup + ".");
            }
            Repaint();
        }

        string Backup()
        {
            if (!AssetDatabase.IsValidFolder(OutputParent)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(OutputParent));
            AssetDatabase.SaveAssets();
            string path = AssetDatabase.GenerateUniqueAssetPath(OutputParent + "/" + controller.name + " backup.controller");
            if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(controller), path)) throw new IOException("The animator backup could not be made.");
            return path;
        }

        string Build(string backup)
        {
            var log = new StringBuilder("AVATAR TOGGLE MAKER: " + avatar.name + "\n");
            var warnings = new List<string>();
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(OutputParent, FileName(avatar.name)));
            // Match the other toggles, because mixing the two kinds of states causes glitches.
            var states = controller.layers.SelectMany(l => States(l.stateMachine)).ToList();
            bool writeDefaults = states.Count(s => s.writeDefaultValues) * 2 >= states.Count;

            // Attach everything first, so all the new clips use the final places in the hierarchy.
            var animated = new HashSet<string>(controller.animationClips.Where(c => c != null).SelectMany(Bindings).Select(b => b.path));
            foreach (var part in toggles.SelectMany(t => t.Options).SelectMany(o => o.Parts).Where(p => p.Object != null && p.AttachTo != null))
            {
                var item = part.Object.transform;
                if (item.parent != part.AttachTo)
                {
                    string old = AnimationUtility.CalculateTransformPath(item, avatar.transform);
                    if (animated.Any(p => p == old || p.StartsWith(old + "/")))
                        warnings.Add("Older animations still look for " + item.name + " in its old place, so those no longer affect it.");
                    Undo.SetTransformParent(item, part.AttachTo, "Attach to bone");
                    log.AppendLine("Attached " + item.name + " to " + part.AttachTo.name);
                }
                foreach (var constraint in item.GetComponents<Component>().Where(c => c != null && c.GetType().Name.EndsWith("Constraint", StringComparison.Ordinal)).ToList())
                    Undo.DestroyObjectImmediate(constraint);
            }

            foreach (var toggle in toggles)
            {
                string name = toggle.Name.Trim();
                RemoveOld(name);
                AddToggle(toggle, name, folder, writeDefaults);
                if (!Made().Contains(name)) File.AppendAllText(MadeList, name + "\n");
                log.AppendLine(name + ": " + (toggle.IsSet ? string.Join(", ", toggle.Options.Select((o, i) => i + " " + o.Name)) : "on/off") +
                               ", default " + (toggle.IsSet ? toggle.Options[toggle.Default].Name : toggle.Default == 1 ? "on" : "off"));
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            log.AppendLine("Write Defaults: " + (writeDefaults ? "on" : "off") + ", like most of the animator");
            log.AppendLine("Animator backup: " + backup);
            foreach (string warning in warnings.Distinct()) log.AppendLine("Check: " + warning);
            log.AppendLine("Next: test the toggles in Play mode, save the scene, then go to step 7 to build the menu.");
            return log.ToString();
        }

        // The toggles this step made. The menu step reads it, since these had no button in VRChat either but do belong in the menu.
        const string MadeList = OutputParent + "/toggles.txt";

        internal static HashSet<string> Made()
        {
            return new HashSet<string>(File.Exists(MadeList) ? File.ReadAllLines(MadeList) : new string[0]);
        }

        void RemoveOld(string name)
        {
            for (int i = controller.layers.Length - 1; i >= 0; i--) if (controller.layers[i].name == name) controller.RemoveLayer(i);
            for (int i = controller.parameters.Length - 1; i >= 0; i--) if (controller.parameters[i].name == name) controller.RemoveParameter(i);
        }

        void AddToggle(Toggle toggle, string name, string folder, bool writeDefaults)
        {
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = name, type = toggle.IsSet ? AnimatorControllerParameterType.Int : AnimatorControllerParameterType.Bool,
                defaultBool = toggle.Default == 1, defaultInt = toggle.Default
            });
            controller.AddLayer(name);
            var layers = controller.layers;
            layers[layers.Length - 1].defaultWeight = 1f;
            controller.layers = layers;
            var machine = controller.layers[controller.layers.Length - 1].stateMachine;

            // Every option sets everything the toggle can change, so nothing is left over from the option before it.
            var floats = new Dictionary<EditorCurveBinding, float>();
            var references = new Dictionary<EditorCurveBinding, UnityEngine.Object>();
            foreach (var clip in toggle.Options.Select(o => o.Clip).Where(c => c != null))
            {
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    float value;
                    if (!floats.ContainsKey(binding) && AnimationUtility.GetFloatValue(avatar, binding, out value)) floats[binding] = value;
                }
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                {
                    UnityEngine.Object value;
                    if (!references.ContainsKey(binding) && AnimationUtility.GetObjectReferenceValue(avatar, binding, out value)) references[binding] = value;
                }
            }
            var objects = toggle.Options.SelectMany(o => o.Parts).Select(p => p.Object).Where(o => o != null).Distinct().ToList();

            for (int i = 0; i < toggle.Options.Count; i++)
            {
                var option = toggle.Options[i];
                var clip = new AnimationClip { name = name + " " + option.Name };
                foreach (var pair in floats) AnimationUtility.SetEditorCurve(clip, pair.Key, Constant(pair.Value));
                foreach (var pair in references) AnimationUtility.SetObjectReferenceCurve(clip, pair.Key, new[] { new ObjectReferenceKeyframe { time = 0f, value = pair.Value } });
                if (option.Clip != null)
                {
                    foreach (var binding in AnimationUtility.GetCurveBindings(option.Clip)) AnimationUtility.SetEditorCurve(clip, binding, AnimationUtility.GetEditorCurve(option.Clip, binding));
                    foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(option.Clip))
                        AnimationUtility.SetObjectReferenceCurve(clip, binding, AnimationUtility.GetObjectReferenceCurve(option.Clip, binding));
                    AnimationUtility.SetAnimationClipSettings(clip, AnimationUtility.GetAnimationClipSettings(option.Clip));
                }
                foreach (var item in objects)
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(AnimationUtility.CalculateTransformPath(item.transform, avatar.transform), typeof(GameObject), "m_IsActive"),
                                                    Constant(option.Parts.Any(p => p.Object == item) ? 1f : 0f));
                AssetDatabase.CreateAsset(clip, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + FileName(clip.name) + ".anim"));

                var state = machine.AddState(FileName(clip.name).Replace('.', '_'), new Vector3(400f, i * 60f, 0f));
                state.motion = clip;
                state.writeDefaultValues = writeDefaults;
                var transition = machine.AddAnyStateTransition(state);
                transition.hasExitTime = false;
                transition.duration = 0f;
                transition.canTransitionToSelf = false;
                transition.AddCondition(toggle.IsSet ? AnimatorConditionMode.Equals : i == 1 ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, i, name);
                if (i == toggle.Default) machine.defaultState = state;
            }

            // Show the default look in the scene as well.
            foreach (var item in objects)
            {
                Undo.RecordObject(item, "Default look");
                item.SetActive(toggle.Options[toggle.Default].Parts.Any(p => p.Object == item));
            }
        }

        static AnimationCurve Constant(float value)
        {
            return AnimationCurve.Constant(0f, 1f / 60f, value);
        }

        static IEnumerable<EditorCurveBinding> Bindings(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip));
        }

        static IEnumerable<AnimatorState> States(AnimatorStateMachine machine)
        {
            return machine.states.Select(s => s.state).Concat(machine.stateMachines.SelectMany(m => States(m.stateMachine)));
        }

        static string FileName(string name)
        {
            return string.Join("_", name.Split(Path.GetInvalidFileNameChars().Concat("/\\:*?\"<>|").ToArray())).Trim().TrimEnd('.');
        }

    }
}
