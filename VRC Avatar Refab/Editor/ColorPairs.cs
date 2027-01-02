// Part of step 7 of VRC Avatar Refab: finds which color sliders belong to which toggles.
//
// Someone who can put on glasses also wants to change their color. Names don't always say that they belong together,
// so this looks at what the animations do: one shows or hides a mesh, and the other changes the materials of the same mesh.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    using Item = SomniumMenuModel.Item;

    class ColorPairs
    {
        const string Any = "*";

        readonly Transform root;
        readonly Renderer body;
        // What each parameter shows or hides, and what it recolors. A merged mesh is listed by UV tile, because each part has its own.
        readonly Dictionary<string, HashSet<string>> switched = new Dictionary<string, HashSet<string>>(), recolored = new Dictionary<string, HashSet<string>>();
        readonly Dictionary<Renderer, List<HashSet<int>>> tiles = new Dictionary<Renderer, List<HashSet<int>>>();

        internal ColorPairs(GameObject avatar, AnimatorController controller)
        {
            root = avatar.transform;
            // The body is always on, and clothes often change something about it.
            body = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null).OrderByDescending(r => r.sharedMesh.blendShapeCount).FirstOrDefault();
            var clips = new Dictionary<string, HashSet<AnimationClip>>();
            foreach (var layer in controller.layers.Where(l => l.stateMachine != null))
            {
                GlowCheck.Read(layer.stateMachine, clips);
                ReadTransitions(layer.stateMachine, clips);
            }
            var done = new Dictionary<AnimationClip, HashSet<string>[]>();
            foreach (var pair in clips)
            {
                switched[pair.Key] = new HashSet<string>();
                recolored[pair.Key] = new HashSet<string>();
                foreach (var clip in pair.Value)
                {
                    HashSet<string>[] found;
                    if (!done.TryGetValue(clip, out found)) done.Add(clip, found = Look(clip));
                    switched[pair.Key].UnionWith(found[0]);
                    recolored[pair.Key].UnionWith(found[1]);
                }
            }
        }

        // The toggles that show or hide what this item recolors. Empty when it isn't a color item.
        internal List<Item> TogglesOf(Item color, IEnumerable<Item> items)
        {
            var paints = Of(color, recolored);
            if (paints.Count == 0 || !MenuPlan.IsRealColor(color) && (color.IsColor || Of(color, switched).Count > 0)) return new List<Item>();
            return items.Where(i => i != color && !MenuPlan.IsRealColor(i) && Of(i, switched).Overlaps(paints)).ToList();
        }

        static HashSet<string> Of(Item item, Dictionary<string, HashSet<string>> from)
        {
            var all = new HashSet<string>();
            HashSet<string> found;
            if (item.Kind == SomniumMenuModel.Kind.Gap || item.Kind == SomniumMenuModel.Kind.Gesture) return all;
            foreach (string part in item.Parts) if (from.TryGetValue(part, out found)) all.UnionWith(found);
            return all;
        }

        static void ReadTransitions(AnimatorStateMachine machine, Dictionary<string, HashSet<AnimationClip>> clips)
        {
            var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>().Concat(machine.entryTransitions).Concat(machine.states.SelectMany(s => s.state.transitions));
            foreach (var child in machine.stateMachines)
            {
                transitions = transitions.Concat(machine.GetStateMachineTransitions(child.stateMachine));
                ReadTransitions(child.stateMachine, clips);
            }
            foreach (var transition in transitions.Where(t => t.destinationState != null))
                foreach (string parameter in transition.conditions.Select(c => c.parameter).Distinct())
                    GlowCheck.Add(clips, parameter, MenuUse.Clips(transition.destinationState.motion));
        }

        // What a clip shows or hides, and what it recolors.
        HashSet<string>[] Look(AnimationClip clip)
        {
            HashSet<string> shows = new HashSet<string>(), paints = new HashSet<string>();
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var target = root.Find(binding.path);
                if (target == null || target == root) continue;
                var tile = Regex.Match(binding.propertyName, "^material\\._UDIMDiscardRow([0-3])_([0-3])");
                if (tile.Success) shows.Add(binding.path + "#" + (int.Parse(tile.Groups[1].Value) * 4 + int.Parse(tile.Groups[2].Value)));
                else if (binding.propertyName == "m_IsActive")
                    foreach (var renderer in target.GetComponentsInChildren<Renderer>(true).Where(r => r != body)) shows.Add(AnimationUtility.CalculateTransformPath(renderer.transform, root) + "#" + Any);
                else if (binding.propertyName == "m_Enabled" && typeof(Renderer).IsAssignableFrom(binding.type)) shows.Add(binding.path + "#" + Any);
            }
            foreach (var use in Fades.Uses(new[] { clip }).Where(u => !Fades.IsLighting(u.Property) && u.Property.IndexOf("Dissolve", StringComparison.OrdinalIgnoreCase) < 0))
            {
                var renderer = RendererAt(use.Path);
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                // A setting with a material's name behind it only moves that material.
                var slots = Enumerable.Range(0, materials.Length).Where(i => materials[i] != null && Fades.IsNamed(materials[i], use.Property)).ToList();
                if (slots.Count == 0) slots = Enumerable.Range(0, materials.Length).Where(i => materials[i] != null && materials[i].HasProperty(use.Property)).ToList();
                foreach (int slot in slots) Paint(paints, use.Path, renderer, slot);
            }
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                var slot = Regex.Match(binding.propertyName, @"^m_Materials\.Array\.data\[(\d+)\]$");
                var renderer = slot.Success ? RendererAt(binding.path) : null;
                if (renderer != null) Paint(paints, binding.path, renderer, int.Parse(slot.Groups[1].Value));
            }
            return new[] { shows, paints };
        }

        Renderer RendererAt(string path)
        {
            var target = root.Find(path);
            var renderer = target != null ? target.GetComponent<Renderer>() : null;
            return renderer == body ? null : renderer;
        }

        void Paint(HashSet<string> paints, string path, Renderer renderer, int slot)
        {
            paints.Add(path + "#" + Any);
            var all = TilesOf(renderer);
            if (slot < all.Count) foreach (int tile in all[slot]) paints.Add(path + "#" + tile);
        }

        // The UV tiles that each material slot of a merged mesh uses.
        List<HashSet<int>> TilesOf(Renderer renderer)
        {
            List<HashSet<int>> found;
            if (tiles.TryGetValue(renderer, out found)) return found;
            tiles.Add(renderer, found = new List<HashSet<int>>());
            var skinned = renderer as SkinnedMeshRenderer;
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = skinned != null ? skinned.sharedMesh : filter != null ? filter.sharedMesh : null;
            var tiled = renderer.sharedMaterials.FirstOrDefault(m => m != null && Shaders.HidesTiles(m));
            if (mesh == null || tiled == null) return found;
            var uv = new List<Vector2>();
            mesh.GetUVs(Mathf.Clamp(Mathf.RoundToInt(tiled.GetFloat("_UDIMDiscardUV")), 0, 7), uv);
            if (uv.Count != mesh.vertexCount) return found;
            for (int slot = 0; slot < mesh.subMeshCount; slot++)
            {
                var used = new HashSet<int>();
                foreach (int point in mesh.GetIndices(slot))
                {
                    int x = Mathf.FloorToInt(uv[point].x), y = Mathf.FloorToInt(uv[point].y);
                    if (x >= 0 && x < 4 && y >= 0 && y < 4) used.Add(y * 4 + x);
                }
                found.Add(used);
            }
            return found;
        }
    }
}
