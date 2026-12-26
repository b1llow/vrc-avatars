using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using static SelestiaBoothInteractive;

internal static class SelestiaShadowLilyFit
{
    private const string Source = "Assets/KNIVES DESIGN/ShadowLily/Selestia";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var outfit = Attach(avatar, "ShadowLily", Source + "/ShadowLily_01_Silver.prefab");
        // Reparent only this instance's Jacket_OFF item into the fitted wardrobe.
        PrefabUtility.UnpackPrefabInstance(outfit, PrefabUnpackMode.OutermostRoot, InteractionMode.AutomatedAction);
        var jacket = new HashSet<string> { "Jacket", "Jacket Acc", "ArmBelt" };
        var parts = Parts(outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true),
            renderer => jacket.Contains(renderer.name) ? "外套" : renderer.name);
        var palettes = Palettes(outfit, PaletteFiles(Source).Concat(PaletteFiles(Source + "/Metal Color")), "ShadowLily_");
        BoothOutfitHelpers.RepairShadowLilyReflections(palettes, folder);
        var module = Configure(outfit, folder, 23, parts, palettes, label => label == "外套"
            ? outfit.GetComponentsInChildren<ModularAvatarObjectToggle>(true).Single(toggle => toggle.name == "Jacket_OFF") : null);
        RouteAuthorMenus(module, outfit);
        return outfit;
    }

    internal static void Fit(Transform outfit) => BoothOutfitHelpers.NormalizeLockedParentConstraints(outfit);
}
