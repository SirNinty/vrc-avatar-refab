using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace SomniumAvatarToolkit
{
    // Looks at the colors in a cubemap or matcap, to tell plain metal from a colored or special effect.
    // The limits come from measuring 641 matcaps and a few cubemaps, so this is a good guess and not a certainty.
    class Shine
    {
        const int Size = 32;
        const int Hues = 12;

        public string Text; // completes "its reflection ..."
        public bool Special;

        static readonly Dictionary<string, Shine> known = new Dictionary<string, Shine>();

        public static Shine OfMatcap(Material material) { return Of(material, "_Matcap", "_MatcapColor", "_MatcapHueShift"); }
        public static Shine OfCubemap(Material material) { return Of(material, "_CubeMap", "_CubeMapColor", "_CubeMapHueShift"); }

        static Shine Of(Material material, string map, string tint, string hue)
        {
            if (Number(material, hue + "Enabled") > 0.5f && Number(material, hue + "Speed") != 0)
                return new Shine { Special = true, Text = "keeps changing color" };
            Texture texture = material.HasProperty(map) ? material.GetTexture(map) : null;
            if (texture == null) return new Shine { Text = "is plain" };
            Color color = material.HasProperty(tint) ? material.GetColor(tint) : Color.white;
            string key = texture.GetInstanceID() + "|" + texture.updateCount + "|" + color;
            Shine shine;
            if (!known.TryGetValue(key, out shine)) known.Add(key, shine = Measure(Pixels(texture), color, texture is Cubemap));
            return shine;
        }

        static float Number(Material material, string property)
        {
            return material.HasProperty(property) ? material.GetFloat(property) : 0;
        }

        static Shine Measure(List<Color32> pixels, Color tint, bool cube)
        {
            var byHue = new float[Hues];
            float light = 0, colored = 0;
            Vector2 direction = Vector2.zero;
            foreach (Color32 pixel in pixels)
            {
                float r = pixel.r / 255f * tint.r, g = pixel.g / 255f * tint.g, b = pixel.b / 255f * tint.b;
                float high = Mathf.Max(r, g, b), strength = high - Mathf.Min(r, g, b);
                float angle = Mathf.Atan2(Mathf.Sqrt(3) * (g - b), 2 * r - g - b);
                light += high;
                colored += strength;
                direction += strength * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                byHue[(int)(Mathf.Repeat(angle / (2 * Mathf.PI), 1) * Hues) % Hues] += strength;
            }
            float amount = light > 0 ? colored / light : 0;
            float agreement = colored > 0 ? direction.magnitude / colored : 1; // 1 when every color has the same hue
            int hues = 0;
            foreach (float part in byHue) if (part > colored * 0.04f) hues++;

            // A photo of a landscape already has blue sky and brown ground, so a cubemap needs far more colors to stand out.
            if (cube ? amount > 0.3f && hues >= 7 : amount > 0.22f && agreement < 0.85f)
                return new Shine { Special = true, Text = "has several colors" };
            if (cube ? amount > 0.5f && agreement > 0.9f : amount > 0.35f)
                return new Shine { Text = "is " + Name(Mathf.Repeat(Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg, 360)) };
            return new Shine { Text = "is plain" };
        }

        static string Name(float hue)
        {
            return hue < 18 || hue >= 345 ? "red" : hue < 55 ? "gold, orange or brown" : hue < 70 ? "yellow" : hue < 165 ? "green"
                : hue < 200 ? "turquoise" : hue < 255 ? "blue" : hue < 290 ? "purple" : "pink";
        }

        static List<Color32> Pixels(Texture texture)
        {
            var pixels = new List<Color32>();
            var cube = texture as Cubemap;
            if (cube == null)
            {
                Color32[] all = MaterialPage.Read(texture, Size, Size, 1, 1, true);
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                        if (new Vector2(x - Size / 2f + 0.5f, y - Size / 2f + 0.5f).magnitude <= Size * 0.45f) pixels.Add(all[y * Size + x]); // a matcap is a circle
                return pixels;
            }
            // Copied on the graphics card, because most cubemaps aren't marked as readable.
            int mip = 0;
            while (mip + 1 < cube.mipmapCount && cube.width >> (mip + 1) >= Size * 2) mip++;
            int width = cube.width >> mip;
            Texture2D face = null;
            try
            {
                face = new Texture2D(width, width, cube.graphicsFormat, TextureCreationFlags.None);
                for (int i = 0; i < 6; i++)
                {
                    Graphics.CopyTexture(cube, i, mip, face, 0, 0);
                    pixels.AddRange(MaterialPage.Read(face, Size, Size, 1, 1, true));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("Couldn't read the colors of the cubemap " + cube.name + ": " + e.Message);
                pixels.Clear();
            }
            finally
            {
                if (face != null) UnityEngine.Object.DestroyImmediate(face);
            }
            return pixels;
        }
    }
}
