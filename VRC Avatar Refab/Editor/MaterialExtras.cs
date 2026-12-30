// For step 4: what happens to Poiyomi's other effects when different materials become one.
// The combined material starts as a copy of one of them. Without this, its glow, rim light and so on would spread to
// every part, and its masks would land in the wrong places, because the parts move inside the combined picture.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    static class MaterialExtras
    {
        class Effect
        {
            public string Switch, Keyword, Name;
            public string Prefix;      // set: it only stays when these settings are the same on every material
            public string[] Pictures;  // these follow the mesh's UVs
            public Func<Material, bool> Shows; // set: it can be switched on without doing anything
        }

        // Metal, reflections, the first matcap, the cubemap and the fine detail are handled by MaterialPage itself.
        static readonly Effect[] Effects =
        {
            new Effect { Switch = "_MainColorAdjustToggle", Keyword = "COLOR_GRADING_HDR", Name = "its color adjustment, such as another hue", Prefix = "_Main,_Saturation,_ColorGrading", Pictures = new[] { "_MainColorAdjustTexture", "_MainTintTexture" }, Shows = AdjustsColor },
            Glow("", ""), Glow("1", "1"), Glow("2", "2"), Glow("3", "3"),
            new Effect { Switch = "_Matcap2Enable", Keyword = "COLOR_GRADING_HDR_3D", Name = "its second matcap", Prefix = "_Matcap2", Pictures = new[] { "_Matcap2Mask" } },
            new Effect { Switch = "_Matcap3Enable", Keyword = "POI_MATCAP2", Name = "its third matcap", Prefix = "_Matcap3", Pictures = new[] { "_Matcap3Mask" } },
            new Effect { Switch = "_Matcap4Enable", Keyword = "POI_MATCAP3", Name = "its fourth matcap", Prefix = "_Matcap4", Pictures = new[] { "_Matcap4Mask" } },
            new Effect { Switch = "_EnableRimLighting", Keyword = "_GLOSSYREFLECTIONS_OFF", Name = "its rim light", Pictures = new[] { "_RimMask", "_RimTex", "_RimColorTex", "_Set_RimLightMask" } },
            new Effect { Switch = "_EnableRim2Lighting", Keyword = "POI_RIM2", Name = "its second rim light", Pictures = new[] { "_Rim2Mask", "_Rim2Tex", "_Rim2ColorTex", "_Set_Rim2LightMask" } },
            new Effect { Switch = "_EnableDepthRimLighting", Keyword = "_POI_DEPTH_RIMLIGHT", Name = "its depth rim light", Pictures = new[] { "_DepthRimMask" } },
            new Effect { Switch = "_EnableEnvironmentalRim", Keyword = "POI_ENVIRORIM", Name = "its environmental rim", Pictures = new[] { "_RimEnviroMask" } },
            new Effect { Switch = "_GlitterEnable", Keyword = "_SUNDISK_SIMPLE", Name = "its glitter", Prefix = "_Glitter", Pictures = new[] { "_GlitterMask", "_GlitterColorMap" } },
            new Effect { Switch = "_ClearCoatBRDF", Keyword = "POI_CLEARCOAT", Name = "its clear coat", Prefix = "_ClearCoat", Pictures = new[] { "_ClearCoatMaps" } },
            new Effect { Switch = "_StylizedSpecular", Keyword = "POI_STYLIZED_StylizedSpecular", Name = "its stylized shine", Pictures = new[] { "_HighColor_Tex", "_Set_HighColorMask", "_SmoothnessTex", "_MetallicGlossMap", "_ReflectionColorTex" } },
            new Effect { Switch = "_EnableAniso", Keyword = "POI_ANISOTROPICS", Name = "its hair shine", Pictures = new[] { "_AnisoColorMap" } },
            new Effect { Switch = "_SubsurfaceScattering", Keyword = "POI_SUBSURFACESCATTERING", Name = "its light shining through", Pictures = new[] { "_SSSThicknessMap" } },
            new Effect { Switch = "_BacklightEnabled", Keyword = "POI_BACKLIGHT", Name = "its backlight", Pictures = new[] { "_BacklightColorTex" } },
            new Effect { Switch = "_PoiSkinEnabled", Keyword = "POI_SKIN", Name = "its skin detail", Prefix = "_PoiSkin", Pictures = new[] { "_PoiSkinDetailMap" } },
            new Effect { Switch = "_UseBump2ndMap", Keyword = "POI_BUMP2NDMAP", Name = "its second normal map", Pictures = new[] { "_Bump2ndMap", "_Bump2ndScaleMask" } },
            new Effect { Switch = "_EnableBentNormal", Keyword = "POI_BENTNORMALMAP", Name = "its bent normal map", Pictures = new[] { "_BentNormalMap" } },
            new Effect { Switch = "_BackFaceEnabled", Keyword = "POI_BACKFACE", Name = "its different inside", Prefix = "_BackFace", Pictures = new[] { "_BackFaceTexture", "_BackFaceMask" } },
            new Effect { Switch = "_RGBMaskEnabled", Keyword = "VIGNETTE", Name = "its extra color layers", Prefix = "_RGBA,_Red,_Green,_Blue,_Alpha", Pictures = new[] { "_RGBMask", "_RedTexture", "_GreenTexture", "_BlueTexture", "_AlphaTexture", "_RgbNormalR", "_RgbNormalG", "_RgbNormalB", "_RgbNormalA" } },
            Decal("", "a decal"), Decal("1", "its second decal"), Decal("2", "its third decal"), Decal("3", "its fourth decal"),
            new Effect { Switch = "_EnableFlipbook", Name = "its flipbook", Prefix = "_Flipbook", Pictures = new[] { "_FlipbookTexArray", "_FlipbookMask" } },
            new Effect { Switch = "_EnableFlipbook1", Name = "its second flipbook", Prefix = "_Flipbook", Pictures = new[] { "_FlipbookTexArray1", "_FlipbookMask1" } },
            new Effect { Switch = "_EnableDissolve", Keyword = "DISTORT", Name = "its dissolve effect", Prefix = "_Dissolve", Pictures = new[] { "_DissolveNoiseTexture", "_DissolveToTexture", "_DissolveDetailNoise", "_DissolveMask" } },
            new Effect { Switch = "_EnablePathing", Keyword = "POI_PATHING", Name = "its moving pattern", Prefix = "_Pathing", Pictures = new[] { "_PathingMap", "_PathingColorMap" } },
            new Effect { Switch = "_VoronoiEnabled", Keyword = "POI_VORONOI", Name = "its cell pattern", Prefix = "_Voronoi", Pictures = new[] { "_VoronoiMask", "_VoronoiNoise" } },
            new Effect { Switch = "_PoiInternalParallax", Keyword = "POI_INTERNALPARALLAX", Name = "its inner depth effect", Prefix = "_ParallaxInternal", Pictures = new[] { "_ParallaxInternalMap", "_ParallaxInternalMapMask" } },
            new Effect { Switch = "_PoiParallax", Keyword = "POI_PARALLAX", Name = "its height map", Pictures = new[] { "_HeightMap", "_Heightmask" } },
            new Effect { Switch = "_EnableDistortion", Keyword = "USER_LUT", Name = "its distortion", Prefix = "_Distortion", Pictures = new[] { "_DistortionMask", "_DistortionFlowTexture", "_DistortionFlowTexture1" } },
            new Effect { Switch = "_EnableOutlines", Name = "its outline", Pictures = new[] { "_OutlineMask", "_OutlineTexture" } }
        };

        // Shadow pictures, and the lighting type that reads them. -1: every type.
        static readonly Dictionary<string, int> Shadows = new Dictionary<string, int>
        {
            { "_LightingDetailShadowMaps", -1 }, { "_LightingShadowMasks", -1 },
            { "_ShadowBorderMask", 1 }, { "_ShadowColorTex", 1 }, { "_Shadow2ndColorTex", 1 }, { "_Shadow3rdColorTex", 1 }, { "_ShadowStrengthMask", 1 }, { "_MultilayerMathBlurMap", 1 },
            { "_SkinThicknessMap", 3 }, { "_1st_ShadeMap", 4 }, { "_2nd_ShadeMap", 4 }, { "_ClothMetallicSmoothnessMap", 7 }, { "_SDFShadingTexture", 8 }
        };

        static Effect Glow(string number, string end)
        {
            return new Effect
            {
                Switch = "_EnableEmission" + number, Name = "its glow", Prefix = "_Emission", Pictures = new[] { "_EmissionMap" + end, "_EmissionMask" + end },
                Shows = m => Number(m, "_EmissionStrength" + number) > 0 &&
                             (Number(m, "_EmissionColor" + (number == "" ? "" : number) + "ThemeIndex") > 0 || !m.HasProperty("_EmissionColor" + number) || m.GetColor("_EmissionColor" + number).maxColorComponent > 0)
            };
        }

        static Effect Decal(string number, string name)
        {
            // A decal has a place on the UVs, so it can never stay.
            return new Effect { Switch = "_DecalEnabled" + number, Name = name, Prefix = "*", Pictures = new[] { "_DecalTexture" + number, "_DecalMask" } };
        }

        static bool AdjustsColor(Material m)
        {
            return Number(m, "_Saturation") != 0 || Number(m, "_MainChromatize") != 0 || Number(m, "_MainBrightness") != 0 ||
                   m.HasProperty("_MainGamma") && !Mathf.Approximately(m.GetFloat("_MainGamma"), 1) ||
                   m.HasProperty("_MainTintColor") && m.GetColor("_MainTintColor").a > 0 ||
                   Number(m, "_MainHueShiftToggle") > 0.5f && (Number(m, "_MainHueShift") != 0 || Number(m, "_MainHueShiftSpeed") != 0 || Number(m, "_MainHueShiftSelectOrShift") < 0.5f) ||
                   Number(m, "_ColorGradingToggle") > 0.5f && Number(m, "_MainGradationStrength") > 0;
        }

        static bool Has(Material m, Effect effect)
        {
            return Number(m, effect.Switch) > 0.5f && (effect.Shows == null || effect.Shows(m));
        }

        static bool HasPicture(Material m, string property)
        {
            return m.HasProperty(property) && m.GetTexture(property) != null;
        }

        // An effect can stay when every part has it and no picture tells where it goes.
        static bool Stays(Effect effect, List<Material> materials)
        {
            if (effect.Prefix == "*" || materials.Any(m => !Has(m, effect) || effect.Pictures.Any(p => HasPicture(m, p)))) return false;
            return effect.Prefix == null || materials.All(m => SameSettings(materials[0], m, effect.Prefix.Split(',')));
        }

        static bool SameSettings(Material a, Material b, string[] prefixes)
        {
            Shader shader = a.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (!prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) || !b.HasProperty(name)) continue;
                switch (shader.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color: if (a.GetColor(name) != b.GetColor(name)) return false; break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: if (a.GetVector(name) != b.GetVector(name)) return false; break;
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        // The main picture is allowed to differ, because it is what gets combined.
                        if (name != "_MainTex" && a.GetTexture(name) != b.GetTexture(name)) return false;
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Int: if (a.GetInteger(name) != b.GetInteger(name)) return false; break;
                    default: if (!Mathf.Approximately(a.GetFloat(name), b.GetFloat(name))) return false; break;
                }
            }
            return true;
        }

        // What a material loses when it is combined with the others. Empty when nothing.
        internal static string Lost(Material m, IEnumerable<Material> all)
        {
            List<Material> materials = all.Distinct().ToList();
            List<string> lost = Effects.Where(e => Has(m, e) && !Stays(e, materials)).Select(e => e.Name).Distinct().ToList();
            float type = m.HasProperty("_LightingMode") ? m.GetFloat("_LightingMode") : -1;
            if (Number(m, "_ShadingEnabled") > 0.5f && Shadows.Any(s => (s.Value < 0 || s.Value == Mathf.RoundToInt(type)) && HasPicture(m, s.Key)))
                lost.Add("its own shadow picture");
            return lost.Count < 2 ? string.Concat(lost) : string.Join(", ", lost.Take(lost.Count - 1)) + " and " + lost.Last();
        }

        // A picture that is laid out for the old UVs. Poiyomi has a UV choice for each of those, called the same with UV behind it.
        internal static bool FollowsUvs(Material m, string property)
        {
            return m.shader.FindPropertyIndex(property + "UV") >= 0 || Effects.Any(e => e.Pictures.Contains(property));
        }

        // Takes everything out of the new material that belonged to one part only.
        internal static void Clean(Material combined, IEnumerable<Material> all, ICollection<string> keep)
        {
            List<Material> materials = all.Distinct().ToList();
            if (materials.Count < 2) return;
            foreach (Effect effect in Effects)
            {
                if (!combined.HasProperty(effect.Switch) || Number(combined, effect.Switch) < 0.5f || Stays(effect, materials)) continue;
                combined.SetFloat(effect.Switch, 0);
                if (effect.Keyword != null) combined.DisableKeyword(effect.Keyword);
            }
            foreach (string property in combined.GetTexturePropertyNames())
            {
                if (keep.Contains(property) || combined.GetTexture(property) == null || !FollowsUvs(combined, property)) continue;
                combined.SetTexture(property, null);
                combined.DisableKeyword("PROP_" + property.TrimStart('_').ToUpperInvariant());
            }
        }

        // Lighting settings that can't differ inside one material.
        internal static string OtherLight(Material m, Material start)
        {
            if (m == start) return "";
            if (Number(m, "_ShadingEnabled") != Number(start, "_ShadingEnabled") || Number(m, "_LightingMode") != Number(start, "_LightingMode")) return "its shadows will look like those of " + start.name;
            float change = Number(start, "_LightingMinLightBrightness") - Number(m, "_LightingMinLightBrightness");
            return Mathf.Abs(change) < 0.2f ? "" : change < 0 ? "gets darker in dark places" : "gets brighter in dark places";
        }

        // ---------- Matcap ----------

        // The ways in which Poiyomi can lay a matcap over the color. All of them are multiplied by the matcap's mask.
        static readonly string[] MatcapBlends = { "_MatcapReplace", "_MatcapMultiply", "_MatcapAdd", "_MatcapMixed", "_MatcapScreen", "_MatcapAddToLight", "_MatcapEmissionStrength" };

        // 0 when the first matcap doesn't show at all.
        internal static float MatcapStrength(Material m)
        {
            return On(m, "_MatcapEnable") ? MatcapBlends.Sum(b => Mathf.Max(0, Number(m, b))) : 0;
        }

        // The same matcap picture, but laid over the color in another way. How strong it is doesn't matter, because the mask takes care of that.
        internal static bool OtherMatcapSettings(Material m, Material source)
        {
            float own = MatcapStrength(m), other = source != null ? MatcapStrength(source) : 0;
            if (own <= 0 || other <= 0 || m == source) return false;
            return MatcapBlends.Any(b => Mathf.Abs(Number(m, b) / own - Number(source, b) / other) > 0.05f)
                || new[] { "_MatcapIntensity", "_MatcapUVMode", "_MatcapBaseColorMix", "_MatcapBorder" }.Any(p => Mathf.Abs(Number(m, p) - Number(source, p)) > 0.05f)
                || m.HasProperty("_MatcapColor") && source.HasProperty("_MatcapColor") && m.GetColor("_MatcapColor") != source.GetColor("_MatcapColor");
        }

        internal static void CopyMatcap(Material from, Material combined)
        {
            // _Matcap2 to _Matcap4 are the other matcaps, which Clean takes care of.
            Copy(from, combined, n => n.StartsWith("_Matcap", StringComparison.OrdinalIgnoreCase) && !(n.Length > 7 && n[7] >= '2' && n[7] <= '4'));
        }

        // A matcap that can't stay, as one color. The same sum as in Poiyomi's shader.
        internal class FlatMatcap
        {
            readonly Color color;
            readonly float replace, multiply, add, mixed, screen;

            public FlatMatcap(Material m, Color average)
            {
                Color tint = m.HasProperty("_MatcapColor") ? m.GetColor("_MatcapColor") : Color.white;
                color = average * tint.linear * Get(m, "_MatcapIntensity", 1);
                replace = Number(m, "_MatcapReplace") * tint.a;
                multiply = Number(m, "_MatcapMultiply") * tint.a;
                add = Number(m, "_MatcapAdd") * tint.a;
                mixed = Number(m, "_MatcapMixed") * tint.a;
                screen = Number(m, "_MatcapScreen") * tint.a;
            }

            public Color Over(Color under, float mask)
            {
                return new Color(One(under.r, color.r, mask), One(under.g, color.g, mask), One(under.b, color.b, mask), under.a);
            }

            float One(float under, float cap, float mask)
            {
                under = Mathf.Lerp(under, cap, replace * mask);
                under *= Mathf.Lerp(1, cap, multiply * mask);
                under += cap * add * mask;
                under = Mathf.Lerp(under, 1 - (1 - under) * (1 - cap), screen * mask);
                return Mathf.Clamp01(under * (1 + cap * mixed * mask));
            }
        }

        // ---------- Masks ----------

        // Which channel of a mask a material reads, and whether it turns it around.
        internal class Mask
        {
            readonly int channel;
            readonly bool invert;

            public Mask(Material m, string name)
            {
                channel = (int)Get(m, name + "Channel", 0);
                invert = On(m, name + "Invert");
            }

            public float Of(Color32 raw) { return Turn(Channel(raw, channel), invert); }
        }

        // Gives the combined material a mask that has the old settings worked in, so those go back to normal.
        internal static void SetMask(Material combined, string name, Texture picture)
        {
            Shader shader = combined.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string property = shader.GetPropertyName(i);
                if (property.Length == name.Length || !property.StartsWith(name, StringComparison.Ordinal)) continue;
                switch (shader.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: combined.SetVector(property, shader.GetPropertyDefaultVectorValue(i)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range: combined.SetFloat(property, shader.GetPropertyDefaultFloatValue(i)); break;
                }
            }
            combined.SetTexture(name, picture);
            combined.EnableKeyword("PROP_" + name.TrimStart('_').ToUpperInvariant()); // Poiyomi doesn't look at the matcap's mask without it
        }

        static void Copy(Material from, Material to, Func<string, bool> wanted)
        {
            Shader shader = to.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (!wanted(name) || !from.HasProperty(name)) continue;
                switch (shader.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color: to.SetColor(name, from.GetColor(name)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: to.SetVector(name, from.GetVector(name)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Texture: if (!FollowsUvs(to, name)) to.SetTexture(name, from.GetTexture(name)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Int: to.SetInteger(name, from.GetInteger(name)); break;
                    default: to.SetFloat(name, from.GetFloat(name)); break;
                }
            }
        }

        // ---------- Metal ----------

        internal const string MetalMap = "_MochieMetallicMaps";

        internal static bool HasMetal(Material m) { return Number(m, "_MochieBRDF") > 0.5f; }

        // How bright the highlights of a material can get. Poiyomi allows up to 5, and a picture only holds 0 to 1.
        internal static float Highlight(Material m)
        {
            return !HasMetal(m) ? 0 : Mathf.Max(Get(m, "_MochieSpecularStrength", 1), On(m, "_MochieSpecularMaskInvert") ? 1 : 0);
        }

        // Metal, smoothness, reflection and highlight of one pixel, with the material's sliders worked in. The same sum as in Poiyomi's shader.
        internal static Color32 Metal(Settings s, Color32 raw, float brightest)
        {
            if (!s.On) return new Color32(0, 0, 0, 0);
            float highlight = Channel(raw, s.HighlightChannel) * s.Highlight;
            if (s.HighlightInvert) highlight = 1 - highlight;
            return new Color(
                Turn(Channel(raw, s.MetalChannel) * s.Metal, s.MetalInvert),
                Turn(Channel(raw, s.SmoothChannel) * s.Smooth, s.SmoothInvert),
                Turn(Channel(raw, s.ReflectChannel) * s.Reflect, s.ReflectInvert),
                brightest > 0 ? Mathf.Clamp01(highlight / brightest) : 0);
        }

        // Read once for each material, because asking the material for every pixel is slow.
        internal class Settings
        {
            public bool On, MetalInvert, SmoothInvert, ReflectInvert, HighlightInvert;
            public float Metal, Smooth, Reflect, Highlight;
            public int MetalChannel, SmoothChannel, ReflectChannel, HighlightChannel;

            public Settings(Material m)
            {
                On = HasMetal(m);
                Metal = Get(m, "_MochieMetallicMultiplier", 0);
                Smooth = Get(m, "_MochieRoughnessMultiplier", 1);
                Reflect = Get(m, "_MochieReflectionStrength", 1);
                Highlight = Get(m, "_MochieSpecularStrength", 1);
                MetalChannel = (int)Get(m, MetalMap + "MetallicChannel", 0);
                SmoothChannel = (int)Get(m, MetalMap + "RoughnessChannel", 1);
                ReflectChannel = (int)Get(m, MetalMap + "ReflectionMaskChannel", 2);
                HighlightChannel = (int)Get(m, MetalMap + "SpecularMaskChannel", 3);
                MetalInvert = MaterialExtras.On(m, "_MochieMetallicMapInvert");
                SmoothInvert = MaterialExtras.On(m, "_MochieRoughnessMapInvert");
                ReflectInvert = MaterialExtras.On(m, "_MochieReflectionMaskInvert");
                HighlightInvert = MaterialExtras.On(m, "_MochieSpecularMaskInvert");
            }
        }

        // Makes the combined material read the picture that Metal made. "from" gives the settings that can't differ, such as the tint.
        internal static void SetMetal(Material combined, Material from, Texture picture, float brightest)
        {
            Shader shader = combined.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (!name.StartsWith("_Mochie", StringComparison.Ordinal) && !name.StartsWith("_RefSpec", StringComparison.Ordinal) || !from.HasProperty(name)) continue;
                switch (shader.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color: combined.SetColor(name, from.GetColor(name)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: combined.SetVector(name, from.GetVector(name)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Texture: combined.SetTexture(name, from.GetTexture(name)); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Int: combined.SetInteger(name, from.GetInteger(name)); break;
                    default: combined.SetFloat(name, from.GetFloat(name)); break;
                }
            }
            combined.SetTexture(MetalMap, picture);
            var values = new Dictionary<string, float>
            {
                { "_MochieBRDF", 1 }, { "_MochieMetallicMultiplier", 1 }, { "_MochieRoughnessMultiplier", 1 }, { "_MochieReflectionStrength", 1 }, { "_MochieSpecularStrength", brightest },
                { MetalMap + "MetallicChannel", 0 }, { MetalMap + "RoughnessChannel", 1 }, { MetalMap + "ReflectionMaskChannel", 2 }, { MetalMap + "SpecularMaskChannel", 3 },
                { "_MochieMetallicMapInvert", 0 }, { "_MochieRoughnessMapInvert", 0 }, { "_MochieReflectionMaskInvert", 0 }, { "_MochieSpecularMaskInvert", 0 },
                { MetalMap + "UV", 0 }, { MetalMap + "Stochastic", 0 }, { "_PBRSplitMaskSample", 0 }
            };
            foreach (var value in values) if (combined.HasProperty(value.Key)) combined.SetFloat(value.Key, value.Value);
            combined.EnableKeyword("MOCHIE_PBR");
            combined.EnableKeyword("PROP_MOCHIEMETALLICMAPS");
            // Its direction picture was made for the old UVs.
            if (On(combined, "_GGXAnisotropics") && (HasPicture(from, "_AnisotropyMap") || HasPicture(from, "_AnisotropyDirectionMap")))
            {
                combined.SetFloat("_GGXAnisotropics", 0);
                combined.DisableKeyword("GGX_ANISOTROPICS");
            }
        }

        static float Channel(Color32 raw, int channel)
        {
            return channel == 0 ? raw.r / 255f : channel == 1 ? raw.g / 255f : channel == 2 ? raw.b / 255f : channel == 3 ? raw.a / 255f : 1;
        }

        static float Turn(float value, bool invert) { return Mathf.Clamp01(invert ? 1 - value : value); }
        static float Get(Material m, string property, float fallback) { return m.HasProperty(property) ? m.GetFloat(property) : fallback; }
        static float Number(Material m, string property) { return Get(m, property, 0); }
        static bool On(Material m, string property) { return Number(m, property) > 0.5f; }
    }
}
