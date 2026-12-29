// Lists the parts of an avatar that only work in VRChat, and what to do about each one before moving to Somnium.
// PhysBone Exporter shows this list. It belongs next to PhysBoneExporter.cs, and it never changes the avatar.
//
// Everything is recognised by name, so this file compiles whether or not a project has these tools.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarTools
{
    internal static class VRChatPartsCheck
    {
        internal class Note
        {
            public string Title, Text;
            public List<GameObject> Objects = new List<GameObject>(); // for the Select button
            public bool Warning; // something will be missing or look different
            public string Menu; // the menu item that makes a finished copy
        }

        const int FxLayer = 5; // VRChat's number for the FX layer

        // VRCFury features that change nothing in Somnium.
        static readonly HashSet<string> Harmless = new HashSet<string>
        {
            "ShowInFirstPerson", "FixWriteDefaults", "MakeWriteDefaultsOff", "MakeWriteDefaultsOff2", "UnlimitedParameters", "OverrideMenuSettings",
            "SetIcon", "MoveMenuItem", "ReorderMenuItem", "DirectTreeOptimizer", "AnchorOverrideFix", "AnchorOverrideFix2", "BoundingBoxFix", "BoundingBoxFix2",
            "SecurityLock", "DescriptorDebug", "MmdCompatibility"
        };

        // Animator parameters that VRChat fills in by itself.
        static readonly HashSet<string> BuiltIn = new HashSet<string>
        {
            "IsLocal", "PreviewMode", "Viseme", "Voice", "GestureLeft", "GestureRight", "GestureLeftWeight", "GestureRightWeight", "AngularY", "VelocityX",
            "VelocityY", "VelocityZ", "VelocityMagnitude", "Upright", "Grounded", "Seated", "AFK", "TrackingType", "VRMode", "MuteSelf", "InStation", "Earmuffs",
            "IsOnFriendsList", "AvatarVersion", "IsAnimatorEnabled", "ScaleModified", "ScaleFactor", "ScaleFactorInverse", "EyeHeightAsMeters", "EyeHeightAsPercent"
        };

        public static List<Note> Find(GameObject avatar)
        {
            if (avatar == null) return new List<Note>();
            var scripts = avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(s => s != null).ToList();
            var notes = new List<Note>();
            AddUploadTools(scripts, notes);

            var constraints = avatar.GetComponentsInChildren<Component>(true).Where(c => c is IConstraint || c != null && Inherits(c.GetType(), "VRCConstraintBase")).ToList();
            if (constraints.Count > 0)
                notes.Add(NewNote("Constraints (" + constraints.Count + ")", "On " + Names(constraints) + ". Somnium removes them. If one holds an item in place, use \"Attach to bone\" in step 1 of VRC Avatar Refab.", constraints));
            var contacts = scripts.Where(s => Inherits(s.GetType(), "ContactBase")).ToList();
            if (contacts.Count > 0)
                notes.Add(NewNote("Contacts (" + contacts.Count + ")", "On " + Names(contacts) + ". They don't work in Somnium, so touch reactions such as headpats stop. Toggles that a contact switches need a menu button.", contacts));

            AddAnimator(scripts, notes);

            var others = scripts.Where(s => (s.GetType().Namespace ?? "").StartsWith("VRC.", StringComparison.Ordinal) && !IsKnown(s.GetType())).ToList();
            if (others.Count > 0)
                notes.Add(NewNote("Other VRChat scripts (" + others.Count + ")", Counts(others.Select(s => s.GetType().Name)) + ". They do nothing in Somnium.", others));
            var bones = scripts.Where(s => Inherits(s.GetType(), "VRCPhysBoneBase")).ToList();
            if (bones.Count > 0) notes.Add(NewNote("PhysBones (" + bones.Count + ")", "Export them with button 2 above, then rebuild them in step 5 of VRC Avatar Refab.", bones));
            AddMaterials(avatar, FindFx(scripts), notes);
            return notes.OrderBy(n => n.Warning ? 0 : 1).ToList();
        }

        // Says before the export what will become of each material.
        static void AddMaterials(GameObject avatar, AnimatorController controller, List<Note> notes)
        {
            var all = AnimatorExport.AllMaterials(avatar, controller);
            var special = all.Where(m => !AnimatorExport.IsKnown(m)).ToList();
            var kept = special.Where(m => AnimatorExport.FilesOf(m) != null).ToList();
            var lost = special.Except(kept).ToList();
            var shiny = all.Where(AnimatorExport.HasShine).ToList();
            var others = all.Except(special).Where(m => m.shader.name.IndexOf("poiyomi", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            string byStep1 = controller != null ? "Step 1 above takes them along, and \"Connect the toggles\" in VRC Avatar Refab puts them back."
                : "They normally go along with the toggles, but this avatar has no FX animator, so copy them to the Somnium project yourself.";
            if (lost.Count > 0)
                AddMaterialNote(notes, avatar, lost, true, "Materials that will NOT convert", "Their special shader doesn't work in Somnium's Unity project, or can't be copied. They turn plain or white. Give them a Poiyomi material before you export, or rebuild them afterwards.");
            if (kept.Count > 0)
                AddMaterialNote(notes, avatar, kept, controller == null, "Materials that keep their own shader", "Somnium's converter can't translate this shader. " + byStep1 + " Check them in the game with a headset too, because some older shaders only draw on one of the headset's two screens.");
            if (shiny.Count > 0)
                AddMaterialNote(notes, avatar, shiny, controller == null, "Materials with a cubemap or matcap", "Somnium's converter can leave these pictures behind, which makes metal look white. " + byStep1);
            if (others.Count > 0)
                AddMaterialNote(notes, avatar, others, false, "Materials on another common shader", "They are converted, but can look a little different, so compare them afterwards.");
        }

        static void AddMaterialNote(List<Note> notes, GameObject avatar, List<Material> materials, bool warning, string title, string text)
        {
            var on = avatar.GetComponentsInChildren<Renderer>(true).Where(r => r.sharedMaterials.Any(materials.Contains));
            var names = materials.Select(m => m.name + " (" + ShaderName(m.shader.name) + ")").Distinct().OrderBy(n => n).ToList();
            var note = NewNote(title + " (" + materials.Count + ")", text + "\n" + string.Join(", ", names.Take(20)) + (names.Count > 20 ? " and " + (names.Count - 20) + " more" : ""), on);
            note.Warning = warning;
            notes.Add(note);
        }

        // The last part of a locked shader's name is only a code.
        static string ShaderName(string name)
        {
            return name.StartsWith("Hidden/Locked/", StringComparison.Ordinal) ? "locked" : name.Split('/').Last();
        }

        static Note NewNote(string title, string text, IEnumerable<Component> on = null)
        {
            var note = new Note { Title = title, Text = text };
            if (on != null) note.Objects = on.Select(c => c.gameObject).Distinct().ToList();
            return note;
        }

        // VRCFury, Modular Avatar and similar tools do their work during a VRChat upload, so the result is not on the avatar in the scene.
        static void AddUploadTools(List<MonoBehaviour> scripts, List<Note> notes)
        {
            var fury = new List<string>();
            var modular = new List<string>();
            var other = new List<string>();
            var toggles = new List<string>();
            var makers = new List<Component>();
            var otherScripts = new List<Component>();
            foreach (var script in scripts)
            {
                var type = script.GetType();
                string space = type.Namespace ?? "";
                if (type.FullName == "VF.Model.VRCFury")
                {
                    int before = fury.Count;
                    ReadFury(script, fury, toggles);
                    if (fury.Count > before) makers.Add(script);
                }
                else if (space.StartsWith("nadena.dev.modular_avatar", StringComparison.Ordinal))
                {
                    modular.Add(Words(type.Name.Replace("ModularAvatar", "")));
                    makers.Add(script);
                }
                // VRChat's own mark for scripts that are taken off during an upload.
                else if (!space.StartsWith("VF.", StringComparison.Ordinal) && !space.StartsWith("VRC.", StringComparison.Ordinal) && type.GetInterfaces().Any(i => i.Name == "IEditorOnly"))
                {
                    other.Add(Words(type.Name));
                    otherScripts.Add(script);
                }
            }
            if (fury.Count + modular.Count > 0)
            {
                string text = "Their toggles and joined clothes are only added during a VRChat upload, so they would be missing in Somnium.";
                if (fury.Count > 0) text += "\nVRCFury: " + Counts(fury);
                if (toggles.Count > 0) text += "\nVRCFury toggles: " + string.Join(", ", toggles.Take(20)) + (toggles.Count > 20 ? " and " + (toggles.Count - 20) + " more" : "");
                if (modular.Count > 0) text += "\nModular Avatar: " + Counts(modular);
                text += "\nDo this first: make a finished copy, which has all of it built in. Then export the toggles and PhysBones from the copy, and take that copy to your Somnium project.";
                if (fury.Count > 0) text += " Do it before you build or upload again, because VRCFury clears the files it made for the copy.";
                var note = NewNote(fury.Count == 0 ? "Modular Avatar" : modular.Count == 0 ? "VRCFury" : "VRCFury and Modular Avatar", text, makers);
                note.Warning = true;
                note.Menu = fury.Count > 0 ? "Tools/VRCFury/Build an Editor Test Copy" : "Tools/Modular Avatar/Manual bake avatar";
                notes.Add(note);
            }
            if (other.Count > 0)
                notes.Add(NewNote("Other upload tools (" + other.Count + ")", Counts(other) + ". They also only work during a VRChat upload. Check each tool's guide for a way to apply it by hand first.", otherScripts));
        }

        static void ReadFury(MonoBehaviour script, List<string> fury, List<string> toggles)
        {
            var from = new SerializedObject(script);
            var features = new List<SerializedProperty> { from.FindProperty("content") };
            var older = from.FindProperty("config.features");
            if (older != null) for (int i = 0; i < older.arraySize; i++) features.Add(older.GetArrayElementAtIndex(i));
            foreach (var feature in features)
            {
                if (feature == null || feature.propertyType != SerializedPropertyType.ManagedReference) continue;
                string name = feature.managedReferenceFullTypename.Split('.', ' ').Last();
                if (name.Length == 0 || Harmless.Contains(name)) continue;
                fury.Add(Words(name));
                var label = feature.FindPropertyRelative("name");
                if (name == "Toggle" && label != null && label.propertyType == SerializedPropertyType.String && label.stringValue.Length > 0) toggles.Add(label.stringValue);
            }
        }

        static void AddAnimator(List<MonoBehaviour> scripts, List<Note> notes)
        {
            var controller = FindFx(scripts);
            if (controller == null) return;
            var drivers = new List<string>();
            var driven = new List<string>();
            var others = new List<string>();
            var used = new HashSet<string>();
            foreach (var layer in controller.layers)
                foreach (var machine in Machines(layer.stateMachine))
                {
                    var behaviours = machine.behaviours.Concat(machine.states.SelectMany(s => s.state.behaviours));
                    foreach (var behaviour in behaviours.Where(b => b != null))
                    {
                        string name = behaviour.GetType().Name;
                        if (name == "VRCAvatarParameterDriver")
                        {
                            drivers.Add(layer.name);
                            var list = new SerializedObject(behaviour).FindProperty("parameters");
                            for (int i = 0; list != null && i < list.arraySize; i++) driven.Add(list.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue);
                        }
                        else if (name.StartsWith("VRC", StringComparison.Ordinal)) others.Add(name);
                    }
                    var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>().Concat(machine.entryTransitions).Concat(machine.states.SelectMany(s => s.state.transitions))
                        .Concat(machine.stateMachines.SelectMany(m => machine.GetStateMachineTransitions(m.stateMachine)));
                    foreach (var transition in transitions.Where(t => t != null)) used.UnionWith(transition.conditions.Select(c => c.parameter));
                    foreach (var state in machine.states.Select(s => s.state))
                    {
                        if (state.timeParameterActive) used.Add(state.timeParameter);
                        if (state.speedParameterActive) used.Add(state.speedParameter);
                        AddParameters(state.motion as BlendTree, used);
                    }
                }

            if (drivers.Count > 0)
                notes.Add(NewNote("Parameter drivers (" + drivers.Count + ")", "In the animator layers " + Short(drivers.Distinct()) + ". They change " + Short(driven.Distinct()) +
                          ". Somnium has no parameter drivers, so toggles that switch each other this way need their own menu button."));
            used.IntersectWith(BuiltIn);
            if (used.Count > 0)
                notes.Add(NewNote("Parameters that VRChat sets", "The animator uses " + string.Join(", ", used.OrderBy(n => n)) +
                          ". In Somnium they keep their starting value unless you set them there. Hand gestures have their own settings in Somnium's avatar component."));
            if (others.Count > 0) notes.Add(NewNote("Other VRChat animator scripts", Counts(others) + ". They do nothing in Somnium."));
        }

        internal static AnimatorController FindFx(IEnumerable<MonoBehaviour> scripts)
        {
            var descriptor = scripts.FirstOrDefault(s => s.GetType().Name == "VRCAvatarDescriptor");
            var layers = descriptor != null ? new SerializedObject(descriptor).FindProperty("baseAnimationLayers") : null;
            for (int i = 0; layers != null && i < layers.arraySize; i++)
            {
                var layer = layers.GetArrayElementAtIndex(i);
                if (layer.FindPropertyRelative("type").intValue == FxLayer) return layer.FindPropertyRelative("animatorController").objectReferenceValue as AnimatorController;
            }
            return null;
        }

        static IEnumerable<AnimatorStateMachine> Machines(AnimatorStateMachine machine)
        {
            if (machine == null) return Enumerable.Empty<AnimatorStateMachine>();
            return new[] { machine }.Concat(machine.stateMachines.SelectMany(m => Machines(m.stateMachine)));
        }

        static void AddParameters(BlendTree tree, HashSet<string> used)
        {
            if (tree == null) return;
            if (tree.blendType != BlendTreeType.Direct) used.Add(tree.blendParameter);
            if (tree.blendType != BlendTreeType.Direct && tree.blendType != BlendTreeType.Simple1D) used.Add(tree.blendParameterY);
            foreach (var child in tree.children)
            {
                if (tree.blendType == BlendTreeType.Direct) used.Add(child.directBlendParameter);
                AddParameters(child.motion as BlendTree, used);
            }
        }

        static bool IsKnown(Type type)
        {
            return type.Name == "VRCAvatarDescriptor" || type.Name == "PipelineManager" || Inherits(type, "VRCConstraintBase") || Inherits(type, "ContactBase") ||
                   Inherits(type, "VRCPhysBoneBase") || Inherits(type, "VRCPhysBoneColliderBase");
        }

        static bool Inherits(Type type, string name)
        {
            for (; type != null; type = type.BaseType) if (type.Name == name) return true;
            return false;
        }

        static string Names(IEnumerable<Component> components)
        {
            return Short(components.Select(c => c.gameObject.name).Distinct());
        }

        static string Short(IEnumerable<string> names)
        {
            var all = names.ToList();
            return string.Join(", ", all.Take(10)) + (all.Count > 10 ? " and " + (all.Count - 10) + " more" : "");
        }

        static string Counts(IEnumerable<string> names)
        {
            return string.Join(", ", names.GroupBy(n => n).OrderBy(g => g.Key).Select(g => g.Count() + " " + g.Key));
        }

        // "ArmatureLink" becomes "Armature Link".
        static string Words(string name)
        {
            return Regex.Replace(name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'), "(?<=[a-z])(?=[A-Z])", " ");
        }
    }
}
