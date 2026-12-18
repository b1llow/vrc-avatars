using System;
using System.Linq;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

internal static class SelestiaNade
{
    internal const string GesturePrefab =
        "Assets/FUKA/Addon/F_ふかなでジェスチャー/Prefab_Zh/Selestia/[CHS]F_ふかなでジェスチャー_調整2.prefab";

    internal const string GestureObject = "[CHS]F_ふかなでジェスチャー_調整2";

    // Selestia's modules install into the Avatar Settings submenu of the vendor descriptor menu.
    internal static VRCExpressionsMenu AvatarSettings(VRCAvatarDescriptor avatar) =>
        avatar.expressionsMenu.controls.Single(control => control.name == "Avatar Settings").subMenu;

    internal static void RouteMenus(VRCAvatarDescriptor avatar, bool recordOverrides = false)
    {
        if (ModularNadeModule.MenuInstallers(avatar.transform, GestureObject).Any())
            ModularNadeModule.RouteMenus(avatar.transform, GestureObject, AvatarSettings(avatar), recordOverrides);
    }

    internal static void CheckCompiledMenus(VRCAvatarDescriptor source, VRCAvatarDescriptor compiled)
    {
        if (source) ModularNadeModule.ValidateCompiledMenus(source, compiled, GestureObject);
    }

    // Generation must retain both NadeSystem and the gesture even on Original, which is not a Tier 1 outfit.
    internal static bool EnsureInstalled(VRCAvatarDescriptor avatar)
    {
        bool present = avatar.transform.Find(ModularNadeModule.ModuleName);
        bool gesture = avatar.transform.Find(GestureObject);
        if (present != gesture) throw new InvalidOperationException("Incomplete NadeSystem pair on " + avatar.name);
        var settings = AvatarSettings(avatar);
        if (!present) ModularNadeModule.InstallModules(avatar, GesturePrefab, settings);
        bool routed = ModularNadeModule.RouteMenus(avatar.transform, GestureObject, settings, true);
        ModularNadeModule.ValidateSource(avatar.transform, GestureObject, settings, avatar.name, GesturePrefab);
        return !present || routed;
    }
}
