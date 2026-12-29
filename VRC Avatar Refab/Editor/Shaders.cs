// What the toolkit needs to know about the shaders that Somnium's converter can give an avatar.

using System;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    static class Shaders
    {
        // Poiyomi and lilToon use the same names for the tiles, but each has its own switch for the feature.
        const string PoiyomiSwitch = "_EnableUDIMDiscardOptions";
        const string PoiyomiKeyword = "POI_UDIMDISCARD";
        const string LilToonSwitch = "_UDIMDiscardCompile";

        internal static bool IsPoiyomi(Material material)
        {
            return Named(material, "poiyomi");
        }

        internal static bool IsLilToon(Material material)
        {
            return Named(material, "liltoon");
        }

        static bool Named(Material material, string name)
        {
            return material != null && material.shader != null && material.shader.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string TileSwitch(Material material)
        {
            if (material == null || !material.HasProperty("_UDIMDiscardUV")) return null;
            return material.HasProperty(PoiyomiSwitch) ? PoiyomiSwitch : material.HasProperty(LilToonSwitch) ? LilToonSwitch : null;
        }

        // Whether the shader can hide a part of a mesh by its UV tile. The small lilToon Lite and FakeShadow shaders can't.
        internal static bool CanHideTiles(Material material)
        {
            return TileSwitch(material) != null;
        }

        internal static bool HidesTiles(Material material)
        {
            string property = TileSwitch(material);
            return property != null && material.GetFloat(property) > 0.5f;
        }

        internal static void TurnOnTiles(Material material)
        {
            string property = TileSwitch(material);
            material.SetFloat(property, 1);
            if (property == PoiyomiSwitch) material.EnableKeyword(PoiyomiKeyword);
        }
    }
}
