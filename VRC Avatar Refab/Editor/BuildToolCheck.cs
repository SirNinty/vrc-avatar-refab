// Finds the parts of an avatar that only work in VRChat: VRCFury, Modular Avatar, PhysBones, contacts, constraints and so on.
//
// In a Somnium project most of these are missing scripts, and Unity can't say what a missing script was. The saved scene and
// prefab files still can, so this reads those as text. It only looks. PartsPage shows the result and has the buttons.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;

namespace SomniumAvatarToolkit
{
    internal enum PartKind { Fury, Modular, Constraints, Contacts, PhysBones, OtherVRChat, Unknown }

    // One script on the avatar. Script is null when it is missing.
    internal class VRChatPart
    {
        public PartKind Kind;
        public string Name;
        public GameObject Object;
        public Component Script;
    }

    internal static class BuildToolCheck
    {
        const string ModularNamespace = "nadena.dev.modular_avatar";

        // What a file says about one script: which object it is on, and what it was.
        internal struct Found
        {
            public string Owner, Name;
            public PartKind Kind;
        }

        // VRCFury features that change nothing in Somnium, so nobody needs a warning about them.
        static readonly HashSet<string> Harmless = new HashSet<string>
        {
            "ShowInFirstPerson", "FixWriteDefaults", "MakeWriteDefaultsOff", "MakeWriteDefaultsOff2", "UnlimitedParameters", "OverrideMenuSettings",
            "SetIcon", "MoveMenuItem", "ReorderMenuItem", "DirectTreeOptimizer", "AnchorOverrideFix", "AnchorOverrideFix2", "BoundingBoxFix", "BoundingBoxFix2",
            "SecurityLock", "DescriptorDebug", "MmdCompatibility"
        };

        // The script ids of the Modular Avatar parts that matter, from version 1.20.1.
        static readonly Dictionary<string, string> ModularScripts = new Dictionary<string, string>
        {
            { "3b29d45007c5493d926d2cd45a489529", "Menu Item" }, { "7ef83cb0c23d4d7c9d41021e544a1978", "Menu Installer" },
            { "1fad1419b52a42ae89b0df52eb861e47", "Menu Install Target" }, { "97e46a47dd8a425eb4ce9411defe313d", "Menu Group" },
            { "2df373bf91cf30b4bbd495e11cb1a2ec", "Merge Armature" }, { "1bb122659f724ebf85fe095ac02dc339", "Merge Animator" },
            { "229dd561ca024a6588e388160921a70f", "Merge Blend Tree" }, { "42581d8044b64899834d3d515ab3a144", "Bone Proxy" },
            { "71a96d4ea0c344f39e277d82035bf9bd", "Parameters" }, { "6fd7cab7d93b403280f2f9da978d8a4f", "Blendshape Sync" },
            { "a162bb8ec7e24a5abcf457887f1df3fa", "Object Toggle" }, { "2db441f589c3407bb6fb5f02ff8ab541", "Shape Changer" },
            { "0adf335711644e34b6c635e94ae61fa7", "Material Setter" }, { "b259b73280ead4e4fbbdafc5e29175d1", "Material Swap" },
            { "34bd6a44656b4f2aa58598c1d54e2454", "Reactive Move" }, { "762726b8618cac7419e39bdc2b572b3d", "Mesh Cutter" },
            { "7e949680c0864ee7b441d9b2c93b890b", "Replace Object" }, { "09a660aa9d4e47d992adcac5a05dd808", "Scale Adjuster" },
            { "a8d5b07828ba4eefb9acc305478369d0", "Move Independently" }, { "4e6bb6a99e499d2489ccf296662fa3cd", "Move To" },
            { "dc5f8bfae24244aeaedcd6c2bb7264f9", "Remove Vertex Color" }, { "ba18e6eae93342fd8774b3f3f132928a", "Floor Adjuster" }
        };

        // VRChat's own scripts are in a few libraries. These are the ids of the libraries.
        const string PhysBoneLibrary = "2a2c05204084d904aa4945ccff20d8e5", ContactLibrary = "80f1b8067b0760e4bb45023bc2e9de66";
        const string AvatarLibrary = "67cc4cb7839cd3741b63733d5adf0442", UploadLibrary = "4ecd63eff847044b68db9453ce219299";

        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+)( stripped)?");
        static readonly Regex Script = new Regex(@"m_Script:\s*\{fileID:\s*(-?\d+),\s*guid:\s*(\w+)");
        static readonly Regex Holder = new Regex(@"m_GameObject:\s*\{fileID:\s*(-?\d+)");
        static readonly Regex Source = new Regex(@"m_CorrespondingSourceObject:\s*\{fileID:\s*(-?\d+),\s*guid:\s*(\w+)");
        static readonly Regex Feature = new Regex(@"class:\s*(\w+),\s*ns:\s*VF\.Model\.Feature\b");

        public static List<VRChatPart> Find(GameObject avatar)
        {
            var parts = new List<VRChatPart>();
            if (avatar == null) return parts;
            foreach (var component in avatar.GetComponentsInChildren<Component>(true))
            {
                PartKind kind;
                if (component != null && KindOf(component, out kind))
                    parts.Add(new VRChatPart { Kind = kind, Name = Words(component.GetType().Name.Replace("ModularAvatar", "")), Object = component.gameObject, Script = component });
            }

            var missing = new Dictionary<GameObject, int>();
            foreach (var t in avatar.GetComponentsInChildren<Transform>(true))
            {
                int count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                if (count > 0) missing[t.gameObject] = count;
            }
            if (missing.Count == 0) return parts;

            var known = new Dictionary<GameObject, int>();
            try
            {
                var files = new HashSet<string>();
                var owners = Owners(avatar, missing.Keys, files);
                foreach (string guid in files)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(path)) continue;
                    using (var reader = new StreamReader(path))
                        foreach (var found in Read(reader, guid))
                        {
                            GameObject on;
                            if (!owners.TryGetValue(found.Owner, out on)) continue;
                            int count;
                            known.TryGetValue(on, out count);
                            if (count >= missing[on]) continue; // some were already removed since the file was saved
                            known[on] = count + 1;
                            parts.Add(new VRChatPart { Kind = found.Kind, Name = found.Name, Object = on });
                        }
                }
            }
            catch (IOException e)
            {
                Debug.LogWarning("Could not read what the missing scripts were: " + e.Message);
            }
            foreach (var pair in missing)
            {
                int count;
                known.TryGetValue(pair.Key, out count);
                for (; count < pair.Value; count++) parts.Add(new VRChatPart { Kind = PartKind.Unknown, Name = "Missing script", Object = pair.Key });
            }
            return parts;
        }

        // One line for the top of the window, or "" when neither upload tool was used.
        public static string Warning(List<VRChatPart> parts)
        {
            bool fury = parts.Any(p => p.Kind == PartKind.Fury), modular = parts.Any(p => p.Kind == PartKind.Modular);
            if (!fury && !modular) return "";
            return "Parts of this avatar were set up with " + (fury && modular ? "VRCFury and Modular Avatar, which only finish their" : (fury ? "VRCFury" : "Modular Avatar") + ", which only finishes its") +
                   " work during a VRChat upload. Here, toggles can be missing and clothes may not follow the body.";
        }

        // "2 Armature Link, 3 Full Controller"
        public static string Counts(IEnumerable<VRChatPart> parts)
        {
            return string.Join(", ", parts.GroupBy(p => p.Name).OrderBy(g => g.Key).Select(g => g.Count() + " " + g.Key));
        }

        // Scripts that are not missing, because their tool is in this project.
        static bool KindOf(Component component, out PartKind kind)
        {
            var type = component.GetType();
            string space = type.Namespace ?? "";
            kind = PartKind.Unknown;
            if (component is IConstraint || Inherits(type, "VRCConstraintBase")) kind = PartKind.Constraints;
            else if (space.StartsWith(ModularNamespace, StringComparison.Ordinal))
                kind = ModularScripts.ContainsKey(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour((MonoBehaviour)component)))) ? PartKind.Modular : PartKind.OtherVRChat;
            else if (type.FullName == "VF.Model.VRCFury") kind = PartKind.Fury;
            else if (Inherits(type, "VRCPhysBoneBase") || Inherits(type, "VRCPhysBoneColliderBase")) kind = PartKind.PhysBones;
            else if (Inherits(type, "ContactBase")) kind = PartKind.Contacts;
            else if (space.StartsWith("VRC.", StringComparison.Ordinal) || space.StartsWith("VF.", StringComparison.Ordinal)) kind = PartKind.OtherVRChat;
            return kind != PartKind.Unknown;
        }

        static bool Inherits(Type type, string name)
        {
            for (; type != null; type = type.BaseType) if (type.Name == name) return true;
            return false;
        }

        // Where each object with a missing script can be saved, as "file id|object id".
        static Dictionary<string, GameObject> Owners(GameObject avatar, IEnumerable<GameObject> objects, HashSet<string> files)
        {
            var owners = new Dictionary<string, GameObject>();
            string scene = AssetDatabase.AssetPathToGUID(avatar.scene.path ?? "");
            foreach (var item in objects)
            {
                if (!string.IsNullOrEmpty(scene))
                {
                    files.Add(scene);
                    var id = GlobalObjectId.GetGlobalObjectIdSlow(item);
                    if (id.targetPrefabId == 0 && id.targetObjectId != 0) owners[scene + "|" + unchecked((long)id.targetObjectId)] = item;
                }
                for (var source = PrefabUtility.IsPartOfPrefabAsset(item) ? item : PrefabUtility.GetCorrespondingObjectFromSource(item);
                     source != null; source = PrefabUtility.GetCorrespondingObjectFromSource(source))
                {
                    string guid;
                    long local;
                    if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out guid, out local)) continue;
                    files.Add(guid);
                    owners[guid + "|" + local] = item;
                }
            }
            return owners;
        }

        // Reads one scene or prefab file.
        internal static List<Found> Read(TextReader reader, string file)
        {
            var result = new List<Found>();
            string line = reader.ReadLine();
            if (line == null || !line.StartsWith("%YAML", StringComparison.Ordinal)) return result; // saved as binary
            var sources = new Dictionary<string, string>(); // objects that come from another prefab
            var text = new StringBuilder();
            Match header = null;
            while (true)
            {
                line = reader.ReadLine();
                if (line == null || line.StartsWith("--- ", StringComparison.Ordinal))
                {
                    if (header != null) Block(header, text.ToString(), sources, result);
                    if (line == null) break;
                    text.Length = 0;
                    header = Header.Match(line);
                    // Only scripts, and the stand-ins for objects from other prefabs. The rest can be very long.
                    if (!header.Success || !(header.Groups[1].Value == "114" || header.Groups[1].Value == "1" && header.Groups[3].Success)) header = null;
                }
                else if (header != null) text.Append(line).Append('\n');
            }
            for (int i = 0; i < result.Count; i++)
            {
                var found = result[i];
                string source;
                found.Owner = sources.TryGetValue(found.Owner, out source) ? source : file + "|" + found.Owner;
                result[i] = found;
            }
            return result;
        }

        static void Block(Match header, string text, Dictionary<string, string> sources, List<Found> result)
        {
            if (header.Groups[1].Value == "1")
            {
                var source = Source.Match(text);
                if (source.Success) sources[header.Groups[2].Value] = source.Groups[2].Value + "|" + source.Groups[1].Value;
                return;
            }
            var found = new Found { Owner = Holder.Match(text).Groups[1].Value };
            if (Identify(text, out found.Kind, out found.Name)) result.Add(found);
        }

        static bool Identify(string text, out PartKind kind, out string name)
        {
            var script = Script.Match(text);
            string id = script.Groups[1].Value, library = script.Groups[2].Value;
            kind = PartKind.OtherVRChat;
            if (ModularScripts.TryGetValue(library, out name)) kind = PartKind.Modular;
            else if (text.Contains("\n  vrcfuryVersion:") || Feature.IsMatch(text))
            {
                var features = Feature.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
                string main = features.FirstOrDefault(f => !Harmless.Contains(f));
                if (main != null) kind = PartKind.Fury;
                name = main != null ? Words(main) : "VRCFury " + (features.Count > 0 ? Words(features[0]) : "part");
            }
            else if (library == PhysBoneLibrary)
            {
                kind = PartKind.PhysBones;
                name = text.Contains("\n  insideBounds:") ? "PhysBone collider" : "PhysBone";
            }
            else if (library == ContactLibrary)
            {
                kind = PartKind.Contacts;
                name = text.Contains("\n  receiverType:") ? "Contact Receiver" : "Contact Sender";
            }
            else if (text.Contains("\n  FreezeToWorld:"))
            {
                kind = PartKind.Constraints;
                name = "VRChat constraint";
            }
            else if (library == AvatarLibrary) name = id == "542108242" ? "Avatar Descriptor" : id == "1610797297" ? "Spatial Audio Source" : "VRChat script";
            else if (library == UploadLibrary) name = "Pipeline Manager";
            return name != null;
        }

        // "ArmatureLink" becomes "Armature Link".
        static string Words(string name)
        {
            return Regex.Replace(name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'), "(?<=[a-z])(?=[A-Z])", " ");
        }
    }
}
