// Part of step 7 of VRC Avatar Refab: suggests which menu items to combine.
//
// Somnium's menu has room for a limited number of parameters. Combining items saves some, but the new slider gets a step for every mix,
// so only short items that belong together are worth it. This goes by their names, since that is all an animator says about them.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SomniumAvatarToolkit
{
    using Item = SomniumMenuModel.Item;

    // A whole menu that fits: what is in it, what to combine and what to leave out.
    class MenuPlan
    {
        public List<MenuIdea> Ideas = new List<MenuIdea>();
        public List<Item> Tuning = new List<Item>(), NoRoom = new List<Item>(); // left out: only tune the lighting, or didn't fit
        public List<Item> NoEffect = new List<Item>(); // left out: nobody would see it change anything
        internal static HashSet<Item> Must = new HashSet<Item>(); // the user wants these in the menu
        internal static HashSet<Item> HardToSee = new HashSet<Item>(); // the first to go when there is no room
        internal static Dictionary<Item, List<Item>> Toggles = new Dictionary<Item, List<Item>>(); // color items, with the toggles of the same clothes
        public int Total;

        // Players rarely miss these. They correct how VRChat's worlds light an avatar.
        static readonly Regex Technical = new Regex(@"light(ing)?|shadows?|brightness|emission|glow|monochrom\w*|grayscale|smoothing|final colou?r|unlit|exposure", RegexOptions.IgnoreCase);
        static readonly Regex Useful = new Regex(@"brightness|emission|glow", RegexOptions.IgnoreCase);

        static readonly Regex Clothes = new Regex(@"\b(hair|tops?|shirts?|jackets?|coats?|hoodies?|pants|jeans|shorts|skirts?|dress|bottoms?|shoes?|boots?|clothes|clothing|outfit)\b", RegexOptions.IgnoreCase);

        // Starts with everything ticked and takes the smallest step again and again, until it fits.
        public static MenuPlan Make(List<Item> items, int limit)
        {
            var plan = new MenuPlan();
            var left = items.ToList(); // in the menu, and not in a group
            Func<int> total = () => left.Count + plan.Ideas.Count;
            // A color is worth most while its clothes can be put on. Those that the user asked for bring their colors along.
            Func<Item, float> costOf = item =>
            {
                float cost = CostToDrop(item);
                List<Item> toggles;
                if (cost >= 1000f || HardToSee.Contains(item) || !Toggles.TryGetValue(item, out toggles)) return cost;
                if (toggles.Any(Must.Contains)) return 500f;
                return toggles.Any(t => left.Contains(t) || plan.Ideas.Any(i => i.Items.Contains(t))) ? Math.Max(cost, 10f) : cost;
            };
            while (total() > limit)
            {
                float best = float.MaxValue;
                Action act = null;
                foreach (var item in Enumerable.Reverse(left).Where(i => i.Kind != SomniumMenuModel.Kind.Gesture))
                {
                    float cost = costOf(item);
                    if (cost >= best) continue;
                    best = cost;
                    var dropped = item;
                    act = () => { left.Remove(dropped); (IsTuning(dropped) ? plan.Tuning : plan.NoRoom).Add(dropped); };
                }
                // On an avatar with very much, a whole group can matter less than what is still left.
                foreach (var idea in plan.Ideas)
                {
                    float cost = idea.Items.Sum(costOf) * 0.6f;
                    if (cost >= best) continue;
                    best = cost;
                    var dropped = idea;
                    act = () => { plan.Ideas.Remove(dropped); plan.NoRoom.AddRange(dropped.Items); };
                }
                foreach (var idea in MenuIdea.Pairs(left).Concat(plan.Ideas.SelectMany(i => i.Grown(left))))
                {
                    if (idea.Cost >= best) continue;
                    best = idea.Cost;
                    var made = idea;
                    act = () => { if (made.From != null) plan.Ideas.Remove(made.From); plan.Ideas.Add(made); left.RemoveAll(made.Items.Contains); };
                }
                if (act == null) break;
                act();
            }
            // The settings of a gadget, such as Flashlight Hand, do nothing without the toggle that switches it on.
            foreach (var toggle in plan.NoRoom.Where(i => !IsTuning(i)).ToList())
            {
                var name = Regex.Match(toggle.Label, @"^(.+?) (toggle|on ?/ ?off)$", RegexOptions.IgnoreCase);
                if (!name.Success) continue;
                var setting = left.Find(i => !Must.Contains(i) && i.Label.StartsWith(name.Groups[1].Value + " ", StringComparison.OrdinalIgnoreCase));
                if (setting == null) continue;
                left[left.IndexOf(setting)] = toggle;
                plan.NoRoom.Remove(toggle);
                plan.NoRoom.Add(setting);
            }
            for (int i = 0; i < plan.Ideas.Count; i++) plan.Ideas[i].Finish(i, plan.Ideas);
            plan.Total = total();
            return plan;
        }

        // Sliders such as Minimum Brightness have a color word in their name, but nobody would call them a color.
        internal static bool IsRealColor(Item item)
        {
            return item.IsColor && (!IsTuning(item) || Regex.IsMatch(item.Label, "hue|tint|saturation", RegexOptions.IgnoreCase));
        }

        static bool IsTuning(Item item)
        {
            return item.Kind == SomniumMenuModel.Kind.Slider && Technical.IsMatch(item.Label);
        }

        // The higher, the more a player would miss it. A short combination costs 1, and a long one 6.
        static float CostToDrop(Item item)
        {
            if (Must.Contains(item)) return 1000f;
            if (HardToSee.Contains(item)) return 0.5f;
            if (IsTuning(item)) return Useful.IsMatch(item.Label) ? 2f : 0.9f;
            // A player who can recolor clothes and hair misses that more than one of many accessories.
            if (item.IsColor && Clothes.IsMatch(item.Label)) return 10f;
            if (item.IsColor) return 6.5f;
            // Something to wear, going by its name or by where its mesh sits. The rest is often a gadget's setting.
            bool known = MenuIdea.Known(item);
            return item.Kind == SomniumMenuModel.Kind.Slider ? (known ? 5.5f : 4f) : item.IsType ? (known ? 20f : 7f) : known ? 8f : 2.5f;
        }
    }

    // Items to combine, and why.
    class MenuIdea
    {
        public List<Item> Items;
        public string Name, Why;
        public int Steps, Color;
        public bool Needed; // to get below the limit
        int certainty; // 0 is the best reason

        public int Saves { get { return Items.Count - 1; } }

        // A slider with more steps than this is hard to use, although Combine itself allows more.
        const int MostSteps = 16;
        // Larger sets, such as tops or hairstyles, are easier to use on a slider of their own.
        const int MostOptions = 5;

        class Area
        {
            public readonly string Name, Why;
            public readonly Regex Words;
            public readonly string Where = ""; // the parts of the body where its items sit, for things to wear
            public Area(string name, string where, string words, string why) : this(name, words, why) { Where = where; }
            public Area(string name, string words, string why)
            {
                Name = name;
                Why = why;
                Words = new Regex(@"\b(" + words + @")\b", RegexOptions.IgnoreCase);
            }
        }

        // The first one that fits an item counts, so the narrow ones come first.
        static readonly Area[] Areas =
        {
            new Area("Animal parts", @"(animal|kitty|cat|bunny|puppy|dog|fox|wolf|elf)\w* (ears?|tails?|paws?)|tails?|paws?|wings?|horns?|antlers?|halo", "They are parts of the same character look, so they are often changed together."),
            new Area("Piercings", @"piercings?|ear ?rings?|septum|studs?|hoops?|gauges|(nose|lip|brow|eyebrow|tongue) rings?", "They are all small jewelry on the head, which players rarely change one by one."),
            new Area("Face details", @"beard|m[ou]+stache|stubble|facial hair|(eye)?brows?|(eye)?lash(es)?|freckles|blush(ing)?|fangs|teeth|lipstick|eye ?liner|eye ?shadow|make ?up|tears|sweat|mouth|lips", "They are all small details on the face."),
            new Area("Body art", @"tattoos?|scars?|(body )?writing|body ?paint|tan ?lines?|birthmarks?", "They are all drawn on the skin."),
            new Area("Hair", @"hair|bangs|fringe|pony ?tails?|pig ?tails|braids?|(hair )?bun|hair ?clips?|bow", "They are all part of the hairstyle."),
            new Area("Headwear", "Head", @"hat|cap|beanie|headphones?|headset|(sun)?glasses|goggles|mask|helmet|hood|crown|tiara|headband|eye ?patch|visor|veil|ears?", "They are all worn on the head."),
            new Area("Neckwear", "Neck Chest", @"necklaces?|choc?kers?|collars?|lanyard|scarf|(bow ?)?tie|pendant|chain|dog ?tags?", "They are all worn around the neck."),
            new Area("Hands and arms", "Arms", @"bracelet\w*|bangles?|arms? torus|strap ?hands?|hand ?straps?|(wrist)?watch|gloves?|nails?|cuffs?|arm ?(bands?|warmers?|braces?|straps?)|(bicep|wrist|hand) straps?|sleeves?|finger rings?|hand ?cuffs?", "They are all worn on the hands and arms."),
            new Area("Waist", "Waist Chest", @"belts?|harness(es)?|(belly|navel) rings?|(waist|hip) (straps?|chain)|corset|suspenders|fanny pack", "They are all worn around the waist."),
            new Area("Legs and feet", "Legs", @"stockings?|socks?|garters?|thigh ?highs?|(leg|thigh|knee) ?(warmers?|straps?|pads?|bands?)|anklets?|tights|leggings|shoes?|boots?|heels?|sneakers|loafers|sandals", "They are all worn on the legs and feet."),
            new Area("Top layers", "Chest Waist Arms", @"shirt|t ?shirt|blouse|jacket|coat|hoodie|bra|tops?|sweater|vest|cardigan|cape|cloak|dress", "They are worn over each other on the upper body."),
            new Area("Bottom layers", "Waist Legs", @"pants|trousers|jeans|shorts|skirt|bottoms?|panties|panty|underwear|boxers|briefs|thong", "They are worn over each other on the lower body."),
            new Area("Carried items", @"pencil|pen|ruler|phone|swords?|guns?|staff|wand|book|umbrella|microphone|mic|bag|purse|backpack|cigarette|vape|cup|drink|guitar|shield|clipboard|weapons?|knife|dagger|axe|shotgun|rifle|pistol|revolver|katana|bat|hammer", "They are all things to hold or carry."),
            new Area("Effects", @"particles?|lights?|glow|sparkles?|aura|trails?|smoke|fire", "They are all effects around the avatar.")
        };

        static readonly Regex Side = new Regex(@"\b(left|right|l|r)\b", RegexOptions.IgnoreCase);

        // Suggests groups among the items in the menu. "over" is how many parameters there are too many, and those groups come first.
        // Items for which there is no good group are left alone.
        public static List<MenuIdea> Find(List<Item> items, int over)
        {
            var left = items.Where(Fits).ToList();
            var found = new List<MenuIdea>();

            // The left and right one of the same thing.
            foreach (var pair in left.GroupBy(i => Bare(i.Label).ToLowerInvariant()).Where(g => g.Key != "" && g.Count() == 2 && g.All(i => Side.IsMatch(i.Label)) && g.Select(i => i.Label).Distinct().Count() == 2).ToList())
                Take(found, left, pair.ToList(), Upper(Bare(pair.First().Label)) + " (both sides)", 0, "They are the left and right one of the same thing.");

            foreach (var area in Areas)
                Take(found, left, left.Where(i => AreaOf(i) == area).ToList(), area.Name, 1, area.Why);

            // Whatever is left, when the creator kept it together.
            foreach (var folder in left.Where(i => AreaOf(i) == null && Folder(i) != "").GroupBy(Folder).ToList())
                Take(found, left, folder.ToList(), folder.Key, 2, "The avatar's creator kept them in one group, called \"" + folder.Key + "\". Their names don't say more, so check that they fit together.");

            // The best reasons come first, then the shortest sliders. When there are too many parameters, the first ones are enough to fix that.
            found = found.OrderBy(f => f.certainty).ThenBy(f => (float)f.Steps / f.Saves).ToList();
            foreach (var idea in found)
            {
                if (over <= 0) break;
                idea.Needed = true;
                over -= idea.Saves;
            }
            for (int i = 0; i < found.Count; i++) found[i].Color = i;
            return found;
        }

        public MenuIdea From; // the smaller group this one was made from
        public float Cost;
        Area area;

        // Every two items that belong together.
        public static IEnumerable<MenuIdea> Pairs(List<Item> left)
        {
            var usable = left.Where(Fits).ToList();
            for (int a = 0; a < usable.Count; a++)
                for (int b = a + 1; b < usable.Count; b++)
                {
                    var idea = Join(null, usable[a], usable[b]);
                    if (idea != null) yield return idea;
                }
        }

        // This group with one more item.
        public IEnumerable<MenuIdea> Grown(List<Item> left)
        {
            return left.Where(Fits).Select(i => Join(this, i)).Where(i => i != null);
        }

        static MenuIdea Join(MenuIdea from, params Item[] added)
        {
            var all = from != null ? from.Items.Concat(added).ToList() : added.ToList();
            int steps = all.Aggregate(1, (n, i) => n * Count(i));
            if (steps > MostSteps) return null;
            var shared = AreaOf(all[0]);
            string folder = Folder(all[0]);
            bool sides = all.Count == 2 && Side.IsMatch(all[0].Label) && Side.IsMatch(all[1].Label) && all[0].Label != all[1].Label && Bare(all[0].Label) != "" &&
                         Bare(all[0].Label).Equals(Bare(all[1].Label), StringComparison.OrdinalIgnoreCase);
            bool same = shared != null && all.All(i => AreaOf(i) == shared);
            // The creator's folder only counts when nothing says where the items belong.
            if (!sides && !same && (folder == "" || all.Any(i => AreaOf(i) != null || Folder(i) != folder))) return null;

            var idea = new MenuIdea { Items = all, Steps = steps, From = from, area = same ? shared : null, certainty = sides ? 0 : same ? 1 : 2 };
            idea.Cost = steps <= 4 ? 1f : steps <= 6 ? 1.5f : steps <= 9 ? 3f : steps <= 12 ? 4.5f : 6f;
            // Small differences decide which of the equally short ones comes first.
            if (sides) idea.Cost -= 0.5f;
            else if (!same) idea.Cost += 0.6f;
            else idea.Cost += 0.01f * Array.IndexOf(First, shared.Name) - (Alike(added.Last().Label, all[0].Label) ? 0.2f : 0f) + (all.Any(ByPlace) ? 0.05f : 0f);
            idea.Name = sides ? Upper(Bare(all[0].Label)) + " (both sides)" : same ? shared.Name : folder;
            idea.Why = sides ? "They are the left and right one of the same thing."
                : same ? shared.Why + (all.Any(ByPlace) ? " The toolkit looked at where their meshes sit on the body." : "")
                : "The avatar's creator kept them in one group, called \"" + folder + "\". Their names don't say more, so check that they fit together.";
            return idea;
        }

        // The least important things first, because it matters less when those are together. Clothes come last.
        static readonly string[] First = { "Piercings", "Neckwear", "Hands and arms", "Body art", "Face details", "Waist", "Animal parts", "Headwear", "Hair", "Carried items", "Effects", "Legs and feet", "Bottom layers", "Top layers" };

        // Bracelet and BraceletSpikes.
        static bool Alike(string a, string b)
        {
            int same = 0;
            while (same < a.Length && same < b.Length && char.ToLowerInvariant(a[same]) == char.ToLowerInvariant(b[same])) same++;
            return same >= 4;
        }

        // Gives the group its color, and a number when there is more than one of its kind.
        public void Finish(int color, List<MenuIdea> all)
        {
            Color = color;
            Needed = true;
            if (area == null) return;
            var kind = all.Where(i => i.area == area).ToList();
            if (kind.Count > 1 && kind.IndexOf(this) > 0) Name = area.Name + " " + (kind.IndexOf(this) + 1);
        }

        // Colors stay apart, because players want to change those on their own.
        static bool Fits(Item item)
        {
            return item.Ticked && SomniumMenuModel.CanCombine(item) && !item.IsColor && !Regex.IsMatch(item.Label, "colou?r|hue", RegexOptions.IgnoreCase) && Count(item) > 1 && Count(item) <= MostOptions;
        }

        static int Count(Item item)
        {
            return SomniumMenuModel.Build(item).Options.Count;
        }

        // Fills one group after the other, the shortest items first.
        static void Take(List<MenuIdea> found, List<Item> left, List<Item> members, string name, int certainty, string why)
        {
            int number = 1;
            members = members.OrderBy(Count).ToList();
            while (members.Count > 1)
            {
                var group = new List<Item>();
                int steps = 1;
                foreach (var item in members.Where(m => steps * Count(m) <= MostSteps).ToList())
                {
                    if (steps * Count(item) > MostSteps) break;
                    steps *= Count(item);
                    group.Add(item);
                }
                if (group.Count < 2) return;
                found.Add(new MenuIdea { Items = group, Steps = steps, Name = number == 1 ? name : name + " " + number, Why = why, certainty = certainty });
                number++;
                members.RemoveAll(group.Contains);
                left.RemoveAll(group.Contains);
            }
        }

        // Where each parameter's meshes sit on the body: Head, Neck, Chest, Waist, Arms or Legs. Empty without an avatar.
        public static Dictionary<string, string> Places = new Dictionary<string, string>();

        // The area for things that sit in a place, when their name says nothing.
        static readonly Dictionary<string, string> Usual = new Dictionary<string, string>
        {
            { "Head", "Headwear" }, { "Neck", "Neckwear" }, { "Chest", "Top layers" }, { "Waist", "Waist" }, { "Arms", "Hands and arms" }, { "Legs", "Legs and feet" }
        };

        static Area AreaOf(Item item)
        {
            if (Gadget.IsMatch(item.Label)) return null;
            var named = Named(item);
            string place;
            if (item.Parts.Length != 1 || !Places.TryGetValue(item.Parts[0], out place)) return named;
            // Where it sits is a fact and a name can mislead, such as a chain that hangs from the belt.
            if (named == null || named.Where != "" && !named.Where.Split(' ').Contains(place)) return Areas.First(a => a.Name == Usual[place]);
            return named;
        }

        public static bool Known(Item item)
        {
            return AreaOf(item) != null;
        }

        static bool ByPlace(Item item)
        {
            return AreaOf(item) != Named(item);
        }

        // Settings of a gadget or of an avatar system, whatever else is in their name.
        static readonly Regex Gadget = new Regex(@"\b(grab|drop|pointer|reset|legacy|debug|testing|tracking|fallback|audio ?link|visemes?|physbones?|colliders?|contacts?|sfx|sounds?|mode)\b", RegexOptions.IgnoreCase);

        static Area Named(Item item)
        {
            if (Gadget.IsMatch(item.Label)) return null;
            // The label is what the creator showed to players, so it counts more than the parameter's name.
            return Areas.FirstOrDefault(a => a.Words.IsMatch(item.Label)) ??
                   (Regex.IsMatch(item.Label, "^rings?$", RegexOptions.IgnoreCase) ? Areas.First(a => a.Name == "Hands and arms") : null) ??
                   (item.Parts.Length == 1 ? Areas.FirstOrDefault(a => a.Words.IsMatch(SomniumMenuModel.Pretty(item.Parts[0]))) : null);
        }

        // "Clothing" for Clothing/Dress.
        static string Folder(Item item)
        {
            string name = Regex.Replace(item.Parts[0], @"^VF(\d+|_[0-9A-Za-z]{8})_", "");
            int end = name.LastIndexOf('/');
            return end > 0 && item.Parts.All(p => p.Contains("/")) ? name.Substring(0, end) : "";
        }

        static string Bare(string label)
        {
            return Regex.Replace(Side.Replace(label, " "), @"\s+", " ").Trim();
        }

        static string Upper(string text)
        {
            return char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }
}
