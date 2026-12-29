// The groups that step 3 suggests, with the reason for each. Doesn't use Unity, so it can be tested on its own.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SomniumAvatarToolkit
{
    public class MergeIdea
    {
        public string Name = "";
        public string[] Materials = new string[0];
        public bool Fixed; // a face, a body or an already merged mesh, which is best left alone
        public int Group; // 0 is "Don't merge", the rest is the place in MergePage.Groups
        public string Why = "";
    }

    public static class MergeIdeas
    {
        const int Most = 16, HeadGroup = 5, AccessoryGroup = 6;

        // Words that are common in mesh names, by group. The first group with a match wins, so "HighTops" counts as shoes.
        static readonly KeyValuePair<int, string>[] GroupWords =
        {
            new KeyValuePair<int, string>(4, "shoe shoes boot boots sneaker sneakers heel heels sandal sandals slipper slippers hightops sock socks stockings"),
            new KeyValuePair<int, string>(5, "hat hats cap beanie helmet glasses sunglasses goggles mask earring earrings piercing piercings headphones headband horn horns crown veil tiara"),
            new KeyValuePair<int, string>(1, "hair hairs hairstyle bangs fringe ponytail braid braids"),
            new KeyValuePair<int, string>(3, "pants pant trousers jean jeans shorts skirt leggings boxers underwear panties tights"),
            new KeyValuePair<int, string>(2, "top tops shirt tshirt sweater hoodie jacket coat vest tank tanktop bra blouse turtleneck dress corset"),
            new KeyValuePair<int, string>(6, "acces acc accessory accessories glove gloves bracelet bracelets ring rings necklace necklaces choker chocker belt strap straps brace watch chain harness bag backpack scarf tie")
        };
        static readonly KeyValuePair<int, string>[] Starts =
        {
            new KeyValuePair<int, string>(1, "HAIR_"), new KeyValuePair<int, string>(2, "TOP_"), new KeyValuePair<int, string>(3, "PANTS_"),
            new KeyValuePair<int, string>(4, "SHOES_"), new KeyValuePair<int, string>(5, "ACCES_HEAD_"), new KeyValuePair<int, string>(6, "ACCES_")
        };

        public static void Suggest(List<MergeIdea> parts)
        {
            var free = parts.Where(p => !p.Fixed).ToList();
            foreach (var part in free)
            {
                part.Group = FromName(part.Name);
                if (part.Group > 0) part.Why = "its name";
            }

            // Parts that share a material need one slot instead of two when they are in the same mesh.
            foreach (var part in free.Where(p => p.Group == 0).ToList())
            {
                var friend = free.Where(p => p.Group > 0 && HasRoom(free, p.Group))
                    .Select(p => new { Part = p, Shared = p.Materials.Intersect(part.Materials).Where(m => m.Length > 0).ToList() })
                    .Where(p => p.Shared.Count > 0).OrderByDescending(p => p.Shared.Count).FirstOrDefault();
                if (friend == null) continue;
                part.Group = friend.Part.Group;
                part.Why = "same material as " + friend.Part.Name;
            }

            // Many creators start the names of similar parts the same way, such as TP-Jacket and TP-Corset.
            foreach (var same in free.Where(p => Start(p.Name).Length > 0).GroupBy(p => Start(p.Name).ToLowerInvariant()).ToList())
            {
                var known = same.Where(p => p.Group > 0).GroupBy(p => p.Group).OrderByDescending(g => g.Count()).ToList();
                if (known.Count == 0 || known[0].Count() < 2 || known[0].Count() * 2 <= known.Sum(g => g.Count())) continue;
                foreach (var part in same.Where(p => p.Group == 0).ToList())
                {
                    if (!HasRoom(free, known[0].Key)) break;
                    part.Group = known[0].Key;
                    part.Why = "named like the other " + Start(part.Name) + " parts";
                }
            }

            // A group needs at least two parts.
            foreach (var group in free.Where(p => p.Group > 0).GroupBy(p => p.Group).Where(g => g.Count() == 1).ToList())
            {
                var alone = group.First();
                bool moves = alone.Group == HeadGroup && free.Any(p => p.Group == AccessoryGroup) && HasRoom(free, AccessoryGroup);
                alone.Group = moves ? AccessoryGroup : 0;
                alone.Why = moves ? "the only head accessory" : "";
            }
            // The one that it joined may have been alone too, and stopped being in a group just before.
            foreach (var group in free.Where(p => p.Group > 0).GroupBy(p => p.Group).Where(g => g.Count() == 1).ToList())
            {
                group.First().Group = 0;
                group.First().Why = "";
            }
        }

        static bool HasRoom(List<MergeIdea> parts, int group)
        {
            return parts.Count(p => p.Group == group) < Most;
        }

        // The letters before the first "-" or "_", such as TP in TP-Jacket.
        static string Start(string name)
        {
            return Regex.Match(name, "^[A-Za-z]{1,6}(?=[-_])").Value;
        }

        static int FromName(string name)
        {
            foreach (var start in Starts) if (name.StartsWith(start.Value, StringComparison.Ordinal)) return start.Key;

            // "LongHair_02" becomes long, hair.
            var words = Regex.Matches(name, "[A-Z]+(?![a-z])|[A-Z]?[a-z]+").Cast<Match>().Select(m => m.Value.ToLowerInvariant()).ToList();
            var pairs = words.Zip(words.Skip(1), (a, b) => a + b).ToList(); // "HighTops" is also hightops
            foreach (var group in GroupWords)
                if (group.Value.Split(' ').Any(w => words.Contains(w) || pairs.Contains(w))) return group.Key;
            // "Handstrap" ends with strap. Short words would match too much, such as "ring" in "string".
            foreach (var group in GroupWords)
                if (group.Value.Split(' ').Any(w => w.Length > 4 && words.Any(n => n.EndsWith(w, StringComparison.Ordinal)))) return group.Key;
            return 0;
        }
    }
}
