// For step 7: finds sliders that only make glowing parts brighter, on an avatar where little or nothing glows.
// Such a slider works, but nobody can see it, and it takes up a place in the menu.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    static class GlowCheck
    {
        internal const string Nothing = "Changes nothing you can see. It only makes glowing parts brighter, and nothing it works on glows.";
        internal const string Sparkles = "Hard to see. It only makes glowing parts brighter, and here those are just small sparkles.";

        enum Glow { None, Sparkles, Yes }

        const float Weak = 0.02f; // too little light to notice, also when a slider makes it a few times brighter

        // Poiyomi's settings: brighten all glow, or the glow of one emission. A renamed setting has the material's name behind it.
        static readonly Regex Setting = new Regex(@"^_(PPEmissionMultiplier|EmissionStrength[123]?)($|_)");

        // What can glow in Poiyomi: its switch, its strength, its color, and the number of a theme color that replaces that color.
        static readonly string[][] Sources =
        {
            new[] { "_EnableEmission", "_EmissionStrength", "_EmissionColor", "_EmissionColorThemeIndex" },
            new[] { "_EnableEmission1", "_EmissionStrength1", "_EmissionColor1", "_EmissionColor1ThemeIndex" },
            new[] { "_EnableEmission2", "_EmissionStrength2", "_EmissionColor2", "_EmissionColor2ThemeIndex" },
            new[] { "_EnableEmission3", "_EmissionStrength3", "_EmissionColor3", "_EmissionColor3ThemeIndex" },
            new[] { "_EnableRimLighting", "_RimStrength", "_RimLightColor", "_RimLightColorThemeIndex" },
            new[] { "_EnableRim2Lighting", "_Rim2Strength", "_Rim2LightColor", "_Rim2LightColorThemeIndex" },
            new[] { "_MatcapEnable", "_MatcapEmissionStrength", "_MatcapColor", "_MatcapColorThemeIndex" },
            new[] { "_Matcap2Enable", "_Matcap2EmissionStrength", "_Matcap2Color", "_Matcap2ColorThemeIndex" },
            new[] { "_Matcap3Enable", "_Matcap3EmissionStrength", "_Matcap3Color", "_Matcap3ColorThemeIndex" },
            new[] { "_Matcap4Enable", "_Matcap4EmissionStrength", "_Matcap4Color", "_Matcap4ColorThemeIndex" },
            new[] { "_CubeMapEnabled", "_CubeMapEmissionStrength", "_CubeMapColor", "_CubeMapColorThemeIndex" },
            new[] { "_DecalEnabled", "_DecalEmissionStrength", "_DecalColor", "_DecalColorThemeIndex" },
            new[] { "_DecalEnabled1", "_DecalEmissionStrength1", "_DecalColor1", "_DecalColor1ThemeIndex" },
            new[] { "_DecalEnabled2", "_DecalEmissionStrength2", "_DecalColor2", "_DecalColor2ThemeIndex" },
            new[] { "_DecalEnabled3", "_DecalEmissionStrength3", "_DecalColor3", "_DecalColor3ThemeIndex" },
            new[] { "_EnableDepthRimLighting", "_DepthRimEmission", "_DepthRimColor", "_DepthRimColorThemeIndex" },
            new[] { "_BackFaceEnabled", "_BackFaceEmissionStrength", "_BackFaceColor", "_BackFaceColorThemeIndex" },
            new[] { "_EnableOutlines", "_OutlineEmission", "_LineColor", "_LineColorThemeIndex" }
        };

        // Effects with many settings of their own. When one is on, this check stays quiet, because it can't tell.
        static readonly string[] Unsure =
        {
            "_EnableTouchGlow", "_EnableFlipbook", "_EnableFlipbook1", "_EnablePathing", "_VoronoiEnabled", "_EnableTruchet", "_TextEnabled",
            "_PoiInternalParallax", "_EnableALDecal", "_VideoEffectsEnable", "_EnableDissolve", "_RGBMaskEnabled"
        };

        // Parameter of a slider > what to tell about it.
        internal static Dictionary<string, string> Find(GameObject avatar, AnimatorController controller)
        {
            var notes = new Dictionary<string, string>();
            var driven = new Dictionary<string, HashSet<AnimationClip>>();
            foreach (var layer in controller.layers) Read(layer.stateMachine, driven);
            var all = controller.animationClips.Where(c => c != null).Distinct().ToList();
            foreach (var slider in driven)
            {
                var uses = Fades.Uses(slider.Value).ToList();
                if (uses.Count == 0 || uses.Any(u => !Setting.IsMatch(u.Property))) continue;
                // It has to do nothing else, such as switching an object on.
                if (slider.Value.Any(c => AnimationUtility.GetObjectReferenceCurveBindings(c).Length > 0 ||
                                          AnimationUtility.GetCurveBindings(c).Any(b => !b.propertyName.StartsWith("material.", StringComparison.Ordinal)))) continue;
                var most = Glow.None;
                bool found = false;
                foreach (var use in uses)
                {
                    var target = avatar.transform.Find(use.Path);
                    var renderer = target != null ? target.GetComponent<Renderer>() : null;
                    if (renderer == null) continue;
                    string setting = "_" + Setting.Match(use.Property).Groups[1].Value;
                    var materials = renderer.sharedMaterials.Concat(Swapped(all, use.Path)).Where(Shaders.IsPoiyomi).Distinct().ToList();
                    if (materials.Count > 0) found = true;
                    // Another toggle can switch the glow on.
                    if (all.Any(c => !slider.Value.Contains(c) && Lights(c, use.Path))) most = Glow.Yes;
                    foreach (var material in materials)
                    {
                        var glow = setting == "_PPEmissionMultiplier" ? Of(material) : Glows(material, Sources.First(s => s[1] == setting), true) ? Glow.Yes : Glow.None;
                        if (glow > most) most = glow;
                    }
                    if (most == Glow.Yes) break;
                }
                if (found && most != Glow.Yes) notes[slider.Key] = most == Glow.None ? Nothing : Sparkles;
            }
            return notes;
        }

        static Glow Of(Material material)
        {
            if (Unsure.Any(p => On(material, p)) || Sources.Any(s => Glows(material, s, false))) return Glow.Yes;
            // The other two rim styles have their own strength settings.
            if (On(material, "_EnableRimLighting") && On(material, "_RimStyle") || On(material, "_EnableRim2Lighting") && On(material, "_Rim2Style")) return Glow.Yes;
            // Poiyomi only lets sparkles glow above a brightness of 1.
            bool sparkles = On(material, "_GlitterEnable") && Number(material, "_GlitterBrightness") > 1 &&
                            (On(material, "_GlitterRandomColors") || On(material, "_GlitterColorThemeIndex") || Brightness(material, "_GlitterColor") > Weak);
            return sparkles ? Glow.Sparkles : Glow.None;
        }

        static bool Glows(Material material, string[] source, bool strengthMoves)
        {
            return On(material, source[0]) && (strengthMoves || Number(material, source[1]) * Mathf.Max(1, Brightness(material, source[2])) > Weak) &&
                   (On(material, source[3]) || Brightness(material, source[2]) > Weak);
        }

        // Whether a clip changes something about the glow of this mesh.
        static bool Lights(AnimationClip clip, string path)
        {
            return AnimationUtility.GetCurveBindings(clip).Any(b => b.path == path && b.propertyName.StartsWith("material.", StringComparison.Ordinal) &&
                b.propertyName.IndexOf("PPEmission", StringComparison.Ordinal) < 0 &&
                (b.propertyName.IndexOf("Emission", StringComparison.Ordinal) >= 0 || b.propertyName.IndexOf("Glow", StringComparison.Ordinal) >= 0 || b.propertyName.IndexOf("_Rim", StringComparison.Ordinal) >= 0));
        }

        static IEnumerable<Material> Swapped(List<AnimationClip> clips, string path)
        {
            return clips.SelectMany(c => AnimationUtility.GetObjectReferenceCurveBindings(c).Where(b => b.path == path)
                .SelectMany(b => AnimationUtility.GetObjectReferenceCurve(c, b)).Select(k => k.value).OfType<Material>());
        }

        static float Number(Material material, string property)
        {
            return material.HasProperty(property) ? material.GetFloat(property) : 0;
        }

        static bool On(Material material, string property)
        {
            return Number(material, property) > 0.5f;
        }

        // A color that isn't there counts as white, so that a different Poiyomi version can't cause a wrong warning.
        static float Brightness(Material material, string property)
        {
            return material.HasProperty(property) ? material.GetColor(property).maxColorComponent : 1;
        }

        // Which clips each parameter blends or plays through.
        internal static void Read(AnimatorStateMachine machine, Dictionary<string, HashSet<AnimationClip>> driven)
        {
            foreach (var child in machine.states)
            {
                if (child.state.timeParameterActive) Add(driven, child.state.timeParameter, Clips(child.state.motion));
                Read(child.state.motion, driven);
            }
            foreach (var child in machine.stateMachines) Read(child.stateMachine, driven);
        }

        static void Read(Motion motion, Dictionary<string, HashSet<AnimationClip>> driven)
        {
            var tree = motion as BlendTree;
            if (tree == null) return;
            if (tree.blendType != BlendTreeType.Direct) Add(driven, tree.blendParameter, Clips(tree));
            if (tree.blendType != BlendTreeType.Direct && tree.blendType != BlendTreeType.Simple1D) Add(driven, tree.blendParameterY, Clips(tree));
            foreach (var child in tree.children)
            {
                if (tree.blendType == BlendTreeType.Direct) Add(driven, child.directBlendParameter, Clips(child.motion));
                Read(child.motion, driven);
            }
        }

        static IEnumerable<AnimationClip> Clips(Motion motion)
        {
            var tree = motion as BlendTree;
            if (tree != null) return tree.children.SelectMany(c => Clips(c.motion));
            return motion is AnimationClip ? new[] { (AnimationClip)motion } : new AnimationClip[0];
        }

        internal static void Add(Dictionary<string, HashSet<AnimationClip>> driven, string parameter, IEnumerable<AnimationClip> clips)
        {
            if (string.IsNullOrEmpty(parameter)) return;
            HashSet<AnimationClip> known;
            if (!driven.TryGetValue(parameter, out known)) driven.Add(parameter, known = new HashSet<AnimationClip>());
            known.UnionWith(clips);
        }
    }
}
