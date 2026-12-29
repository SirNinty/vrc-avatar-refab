// Switches on MagicaCloth 2 in the physics step when it is in the project, so the toolkit also works without it.

using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;

namespace SomniumAvatarToolkit
{
    [InitializeOnLoad]
    static class MagicaClothCheck
    {
        const string Symbol = "SOMNIUM_TOOLKIT_MAGICACLOTH";

        static MagicaClothCheck()
        {
            EditorApplication.delayCall += Check;
        }

        static void Check()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            bool found = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetType("MagicaCloth2.MagicaCloth") != null);
            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            var symbols = PlayerSettings.GetScriptingDefineSymbols(target).Split(';').Where(s => s.Trim() != "").ToList();
            if (!found || symbols.Contains(Symbol)) return;
            symbols.Add(Symbol);
            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", symbols)); // Unity compiles again by itself
        }
    }
}
