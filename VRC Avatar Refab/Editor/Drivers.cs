// Part of step 7 of VRC Avatar Refab: finds toggles that switch each other off.
//
// VRChat animators can hold "parameter drivers": when one outfit goes on, the driver switches the others off. The script behind
// them belongs to VRChat, so Unity can't load it here and Somnium doesn't run it. Its settings are still in the text of the
// animator file, so this reads them there. Step 7 then puts such toggles in one menu item, where only one can be on.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SomniumAvatarToolkit
{
    // What the drivers of one animator do.
    [Serializable]
    internal class Drivers
    {
        // Switching "From" on switches "To" off.
        [Serializable]
        public class Link
        {
            public string From, To, Layer;
        }

        public List<Link> Links = new List<Link>();
        public List<string> Presets = new List<string>(); // only set other parameters, and then go back to 0

        class Block
        {
            public int Kind;
            public string Text;
        }

        class Change
        {
            public string Name;
            public int Type; // 0 is Set
            public float Value;
        }

        // Unity continues long names on the next line, further to the right.
        const string Rest = @": ?(.*(?:\n {6,}.*)*)";
        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+).*\n", RegexOptions.Multiline);
        static readonly Regex Id = new Regex(@"\{fileID: (-?\d+)");
        static readonly Regex Condition = new Regex(@"m_ConditionMode: (\d+)\n    m_ConditionEvent" + Rest + @"\n    m_EventTreshold: (\S+)");
        static readonly Regex Layer = new Regex(@"^    m_Name" + Rest + @"\n    m_StateMachine: \{fileID: (-?\d+)", RegexOptions.Multiline);

        public static Drivers Read(string text)
        {
            var found = new Drivers();
            if (!text.Contains("\n  localOnly:")) return found;
            text = text.Replace("\r", "");
            var blocks = new Dictionary<string, Block>();
            var headers = Header.Matches(text);
            for (int i = 0; i < headers.Count; i++)
            {
                int start = headers[i].Index + headers[i].Length, end = i + 1 < headers.Count ? headers[i + 1].Index : text.Length;
                blocks[headers[i].Groups[2].Value] = new Block { Kind = int.Parse(headers[i].Groups[1].Value, CultureInfo.InvariantCulture), Text = text.Substring(start, end - start) };
            }

            // The conditions that lead into each state. 1101 is a transition, 1109 one from the entry.
            var into = new Dictionary<string, List<List<KeyValuePair<string, bool>>>>();
            foreach (var block in blocks.Values.Where(b => b.Kind == 1101 || b.Kind == 1109))
            {
                string target = Regex.Match(block.Text, @"m_DstState: \{fileID: (-?\d+)").Groups[1].Value;
                List<List<KeyValuePair<string, bool>>> ways;
                if (!into.TryGetValue(target, out ways)) into.Add(target, ways = new List<List<KeyValuePair<string, bool>>>());
                ways.Add(Condition.Matches(block.Text).Cast<Match>().Select(m => new KeyValuePair<string, bool>(Name(m.Groups[2].Value),
                    NeedsOn(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Number(m.Groups[3].Value)))).ToList());
            }

            var layers = new Dictionary<string, string>(); // from a state to the name of its layer
            foreach (var controller in blocks.Values.Where(b => b.Kind == 91))
                foreach (Match layer in Layer.Matches(controller.Text)) Walk(layer.Groups[2].Value, Name(layer.Groups[1].Value), blocks, layers, new HashSet<string>());

            var resets = new HashSet<string>();
            var others = new HashSet<string>(); // also lead to a state that doesn't switch them back
            foreach (var state in blocks.Where(b => b.Value.Kind == 1102))
            {
                List<List<KeyValuePair<string, bool>>> ways;
                if (!into.TryGetValue(state.Key, out ways)) continue;
                // Whatever has to be on, no matter how the state is reached.
                var on = ways.Select(w => w.Where(c => c.Value).Select(c => c.Key)).Aggregate((a, b) => a.Intersect(b)).Distinct().ToList();
                if (on.Count == 0) continue;
                var changes = Ids(state.Value.Text, "m_StateMachineBehaviours").Where(blocks.ContainsKey).SelectMany(id => Changes(blocks[id].Text)).ToList();
                var off = changes.Where(c => c.Type == 0 && c.Value == 0f).Select(c => c.Name).Distinct().ToList();
                string layer;
                layers.TryGetValue(state.Key, out layer);
                foreach (string from in on)
                {
                    if (off.Contains(from)) resets.Add(from);
                    else others.Add(from);
                    if (off.Contains(from)) continue;
                    foreach (string to in off)
                        if (!found.Links.Any(l => l.From == from && l.To == to && l.Layer == layer)) found.Links.Add(new Link { From = from, To = to, Layer = layer ?? "" });
                }
            }
            found.Presets = resets.Except(others).OrderBy(n => n, StringComparer.Ordinal).ToList();
            return found;
        }

        // Splits the parameters into sets in which every one switches off every other one. "usable" says which can go in a set.
        public List<List<string>> Sets(Func<string, bool> usable)
        {
            var off = Links.Where(l => l.From != l.To && usable(l.From) && usable(l.To)).ToLookup(l => l.From, l => l.To);
            Func<string, string, bool> both = (a, b) => off[a].Contains(b) && off[b].Contains(a);
            var left = Links.SelectMany(l => new[] { l.From, l.To }).Distinct().Where(n => off[n].Any(o => both(n, o))).ToList();
            var sets = new List<List<string>>();
            while (left.Count > 1)
            {
                // Starts with the one that has the most partners, so the biggest set comes first.
                var first = left.OrderByDescending(n => left.Count(o => both(n, o))).First();
                var set = new List<string> { first };
                foreach (string name in left.Where(n => n != first).OrderByDescending(n => left.Count(o => both(n, o))))
                    if (set.All(s => both(s, name))) set.Add(name);
                left.RemoveAll(set.Contains);
                if (set.Count > 1) sets.Add(set);
            }
            return sets;
        }

        // The layer that works most of a set usually has a good name for it, such as "Shoes". Otherwise null.
        public string LayerOf(List<string> set)
        {
            string best = Links.Where(l => set.Contains(l.From) && set.Contains(l.To)).GroupBy(l => Regex.Replace(l.Layer, @"^\[VF\d+\]\s*", "").Trim())
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            return string.IsNullOrEmpty(best) || best.IndexOfAny(new[] { '/', '\\', '+', '_' }) >= 0 ? null : best;
        }

        static void Walk(string machine, string layer, Dictionary<string, Block> blocks, Dictionary<string, string> layers, HashSet<string> seen)
        {
            Block block;
            if (!seen.Add(machine) || !blocks.TryGetValue(machine, out block)) return;
            foreach (Match state in Regex.Matches(block.Text, @"m_State: \{fileID: (-?\d+)")) layers[state.Groups[1].Value] = layer;
            foreach (Match child in Regex.Matches(block.Text, @"^    m_StateMachine: \{fileID: (-?\d+)", RegexOptions.Multiline)) Walk(child.Groups[1].Value, layer, blocks, layers, seen);
        }

        static IEnumerable<string> Ids(string text, string list)
        {
            var match = Regex.Match(text, "^  " + list + @":\n((?:  - .*\n)*)", RegexOptions.Multiline);
            return Id.Matches(match.Groups[1].Value).Cast<Match>().Select(m => m.Groups[1].Value);
        }

        static IEnumerable<Change> Changes(string text)
        {
            int start = text.IndexOf("\n  parameters:\n", StringComparison.Ordinal);
            if (start < 0 || !text.Contains("\n  localOnly:")) yield break;
            foreach (string part in Regex.Split(text.Substring(start + 1), @"^  - ", RegexOptions.Multiline).Skip(1))
            {
                string entry = "    " + part;
                var name = Regex.Match(entry, "^    name" + Rest, RegexOptions.Multiline);
                if (!name.Success) continue;
                int type;
                int.TryParse(Regex.Match(entry, @"^    type: (\d+)", RegexOptions.Multiline).Groups[1].Value, out type);
                yield return new Change { Name = Name(name.Groups[1].Value), Type = type, Value = Number(Regex.Match(entry, @"^    value: (\S+)", RegexOptions.Multiline).Groups[1].Value) };
            }
        }

        // Condition modes as Unity numbers them: 1 If, 3 Greater, 6 Equals.
        static bool NeedsOn(int mode, float threshold)
        {
            return mode == 1 || mode == 3 && threshold >= 0f || mode == 6 && threshold > 0f;
        }

        static float Number(string text)
        {
            float value;
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0f;
        }

        static string Name(string yaml)
        {
            return SomniumMenuModel.Text(Regex.Replace(yaml, @"\n +", " "));
        }
    }
}
