using System;
using System.Linq;
using UnityEngine;
using static SelestiaBoothInteractive;

internal static class SelestiaGeneiWasoFit
{
    private const string Source = "Assets/EXTENSION CLOTHING/幻影和装 - 月華ノ蛇艶 Gekkano Jaen/For Selestia";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var outfit = Attach(avatar, "GeneiWaso", Source + "/蛇艶 - Jaen.prefab");
        var skinned = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(renderer => !BoothOutfitHelpers.WithinGeneiWasoGimmick(renderer.transform, outfit.transform));
        var parts = Parts(skinned, renderer => renderer.name.StartsWith("Kamikazari", StringComparison.Ordinal)
            ? "发饰" : renderer.name);
        var palettes = Palettes(outfit, PaletteFiles(Source));
        BoothOutfitHelpers.IsolateGeneiWasoFace(outfit, folder);
        var module = Configure(outfit, folder, 7, parts, palettes);
        BoothOutfitHelpers.AddGeneiWasoPoseGuard(module.Fx, includeManualAfk: true);
        SelestiaLogicMotions.Repair(module.Fx);
        RouteAuthorMenus(module, outfit);
        return outfit;
    }
}
