using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

internal static class SelestiaModularMenu
{
    private const string BaseMenu = "Selestia Menu";
    private const string Settings = "Avatar Settings";

    internal static bool IsInstalled(VRCAvatarDescriptor avatar) =>
        avatar.transform.Find(BaseMenu)?.GetComponent<ModularAvatarMenuGroup>() != null;

    private static GameObject Child(Transform parent, string name) => ModularMenuBuilder.Child(parent, name);

    internal static ModularAvatarMenuItem Item(Transform parent, Control control) => ModularMenuBuilder.Item(parent, control);

    internal static IEnumerable<Control> PageControls(VRCExpressionsMenu menu) => ModularMenuBuilder.PageControls(menu);

    internal static ModularAvatarMenuItem Submenu(Transform parent, string label, Texture2D icon = null) =>
        ModularMenuBuilder.Submenu(parent, label, icon);

    // The hierarchy is serialized by the variant generator. Existing private scenes also go through this
    // entry point on their build copy, so they can be tested or released before their next regeneration.
    internal static void Install(VRCAvatarDescriptor avatar, bool includeSkins = true, bool includeHeadwear = true)
    {
        var root = avatar.expressionsMenu;
        if (!root || !avatar.transform.Find(SelestiaHairSetup.Feature) || IsInstalled(avatar)) return;
        var settings = root.controls.Single(c => c.name == Settings).subMenu;
        var group = Child(avatar.transform, BaseMenu);
        try
        {
            group.AddComponent<ModularAvatarMenuInstaller>();
            group.AddComponent<ModularAvatarMenuGroup>();
            var entries = root.controls.Select(c => Item(group.transform, c)).ToArray();
            // Only these stock headers precede the vendor menus. Entries within each submenu keep author order.
            foreach (string name in new[] { Settings, SelestiaMainMenus.Extra, "SELESTIA_facial", "动态表情", "衣服" })
                entries.SingleOrDefault(i => i.name == name)?.transform.SetAsFirstSibling();

            var features = Child(group.transform, "Settings modules").transform;
            if (includeSkins) SelestiaSkins.InstallMenu(features, settings);
            if (includeHeadwear) SelestiaHairAccessories.InstallMenu(avatar, features, SelestiaMainMenus.AccessoryParent(root));
            MoveControl(avatar, features, settings, SelestiaExpressionControls.Brightness, ParameterSyncType.Float);
            var animes = UniqueControl(root, c => c.name == "Animes")?.subMenu;
            if (animes) MoveControl(avatar, features, animes, SelestiaExpressionControls.ManualAfk, ParameterSyncType.Bool);
        }
        catch
        {
            Object.DestroyImmediate(group);
            throw;
        }
    }

    private static Control UniqueControl(VRCExpressionsMenu menu, Func<Control, bool> matches) =>
        ModularMenuBuilder.UniqueControl(menu, matches);

    internal static Control ParameterControl(VRCExpressionsMenu menu, string name) => ModularMenuBuilder.ParameterControl(menu, name);

    private static void MoveControl(VRCAvatarDescriptor avatar, Transform parent, VRCExpressionsMenu menu, string name, ParameterSyncType type)
    {
        var parameter = avatar.expressionParameters.FindParameter(name);
        if (parameter == null) return;
        var source = ParameterControl(menu, name);
        if (source == null) return;
        var item = Item(parent, source);
        item.gameObject.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = menu;
        item.gameObject.AddComponent<ModularAvatarParameters>().parameters.Add(ModularMenuBuilder.FromExpressionParameter(parameter, type));
    }

    internal static void ExtractAuthoring(VRCAvatarDescriptor avatar, string folder, bool includeSkins = true, bool includeHeadwear = true)
    {
        // The source menu and params are already private to this generation. Shared vendor submenus
        // remain untouched. In particular, Animes is a shared asset on all nine source descriptors.
        if (!AssetDatabase.GetAssetPath(avatar.expressionParameters).StartsWith(folder + "/", StringComparison.Ordinal))
            throw new InvalidOperationException("Expected variant-owned expression parameters in " + folder);
        Install(avatar, includeSkins, includeHeadwear);
        VRCExpressionsMenu Editable(VRCExpressionsMenu menu)
        {
            if (AssetDatabase.GetAssetPath(menu).StartsWith(folder + "/", StringComparison.Ordinal)) return menu;
            return SelestiaMainMenus.OwnedCopy(menu, folder + "/" + menu.name + ".asset");
        }
        MoveLegacyDefinitions(avatar, Editable, avatar.expressionParameters, false);
    }

    private static void MoveLegacyDefinitions(VRCAvatarDescriptor avatar, Func<VRCExpressionsMenu, VRCExpressionsMenu> editable,
        VRCExpressionParameters parameters, bool buildCopy)
    {
        var root = avatar.expressionsMenu;
        var settings = root.controls.Single(c => c.name == Settings).subMenu;
        var accessoryParent = SelestiaMainMenus.AccessoryParent(root);
        var animes = UniqueControl(root, c => c.name == "Animes")?.subMenu;
        var replacements = new Dictionary<VRCExpressionsMenu, VRCExpressionsMenu>();
        VRCExpressionsMenu Edit(VRCExpressionsMenu source)
        {
            if (replacements.TryGetValue(source, out var existing)) return existing;
            var copy = editable(source);
            replacements.Add(source, copy);
            return copy;
        }
        var rootCopy = Edit(root);
        if (buildCopy) rootCopy.controls.Clear();
        var moved = new HashSet<string>();
        var featureRoot = avatar.transform.Find(BaseMenu + "/Settings modules");
        var owners = featureRoot ? featureRoot.GetComponentsInChildren<ModularAvatarParameters>(true) : Array.Empty<ModularAvatarParameters>();
        bool Owned(VRCExpressionsMenu menu, string name) => owners.Any(owner =>
            owner.GetComponent<ModularAvatarMenuInstaller>()?.installTargetMenu == menu && owner.parameters.Any(p => p.nameOrPrefix == name));
        bool Extract(VRCExpressionsMenu menu, string legacyName, string ownerName)
        {
            if (!menu || !Owned(menu, ownerName) || ParameterControl(menu, legacyName) == null) return false;
            var copy = Edit(menu);
            var control = ParameterControl(copy, legacyName);
            if (control == null) return false;
            copy.controls.Remove(control);
            moved.Add(legacyName);
            return true;
        }
        string halo = SelestiaStock.HasStockGarments(avatar.transform) ? "Halo" : SelestiaHairAccessories.OutfitHalo;
        if (Extract(accessoryParent, "Halo", halo))
        {
            // Older layouts reach the headwear submenu through Settings.
            if (Owned(accessoryParent, SelestiaHairAccessories.Ribbon)) moved.Add(SelestiaHairAccessories.Ribbon);
            if (settings.controls.Any(c => c.subMenu == accessoryParent)) Edit(settings);
        }
        Extract(settings, SelestiaExpressionControls.Brightness, SelestiaExpressionControls.Brightness);
        Extract(animes, SelestiaExpressionControls.ManualAfk, SelestiaExpressionControls.ManualAfk);
        ModularMenuBuilder.RetargetMenus(avatar.gameObject, replacements);
        if (!buildCopy)
            foreach (var menu in replacements.Values) EditorUtility.SetDirty(menu);
        parameters.parameters = parameters.parameters.Where(p => p == null || !moved.Contains(p.name)).ToArray();
        if (!buildCopy) EditorUtility.SetDirty(parameters);
        avatar.expressionParameters = parameters;
        avatar.expressionsMenu = rootCopy;
    }

    internal static void Prepare(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var hair = avatar?.transform.Find(SelestiaHairSetup.Feature);
        if (!hair || !avatar.expressionsMenu || !avatar.expressionParameters) return;
        SelestiaMainMenus.UpgradeBuildLayout(context, avatar);
        Install(avatar);
        var settings = avatar.expressionsMenu.controls.Single(c => c.name == Settings).subMenu;
        SelestiaHipSize.Prepare(context, settings);
        var flightRig = ModularFlightModule.FindRig(avatar.transform);
        if (flightRig)
        {
            // Older scenes append an asset from the rig itself. Current rigs install a Fly child.
            var installer = flightRig.GetComponent<ModularAvatarMenuInstaller>();
            if (installer && installer.menuToAppend)
            {
                installer.installTargetMenu = settings;
                ExtractFlight(installer);
            }
            var fly = flightRig.Find(ModularFlightModule.MenuName)?.GetComponent<ModularAvatarMenuInstaller>();
            if (fly) fly.installTargetMenu = settings;
        }
        SelestiaNade.RouteMenus(avatar);
        VRCExpressionsMenu Editable(VRCExpressionsMenu menu) => ModularMenuBuilder.BuildCopy(context, menu);
        var parameters = Object.Instantiate(avatar.expressionParameters);
        context.AssetSaver.SaveAsset(parameters);
        MoveLegacyDefinitions(avatar, Editable, parameters, true);

        // Explicit root-asset targets are visited before untargeted root installers. Hair comes first,
        // followed by the outfit's installer and the extracted stock group in hierarchy order.
        var hairInstaller = hair.GetComponent<ModularAvatarMenuInstaller>();
        if (hairInstaller)
        {
            hairInstaller.installTargetMenu = avatar.expressionsMenu;
            SelestiaHairAccessories.ExtractHair(hairInstaller, avatar);
        }
        avatar.transform.Find(BaseMenu).SetAsLastSibling();
    }

    internal static void RemoveEmptyActions(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        if (!avatar || !avatar.transform.Find(SelestiaHairSetup.Feature) || !avatar.expressionsMenu) return;
        // MA has resolved every installer here, including third-party additions to Actions.
        ModularMenuBuilder.RemoveEmptySubmenu(context, avatar.expressionsMenu, "Actions");
    }

    internal static void CheckFlightPlacement(VRCAvatarDescriptor source, VRCAvatarDescriptor avatar)
    {
        var root = PageControls(avatar.expressionsMenu).ToArray();
        var actions = root.SingleOrDefault(c => c.name == "Actions")?.subMenu;
        if (actions && (!PageControls(actions).Any() || PageControls(actions).Any(c => c.name == ModularFlightModule.MenuName)))
            throw new InvalidOperationException("Actions is empty or still contains Fly.");
        if (!source || !ModularFlightModule.FindRig(source.transform)) return;
        ModularFlightModule.RequireFlightMenu(root.Single(c => c.name == Settings).subMenu);
    }

    private static void ExtractFlight(ModularAvatarMenuInstaller installer)
    {
        var group = installer.gameObject.AddComponent<ModularAvatarMenuGroup>();
        foreach (var entry in installer.menuToAppend.controls)
        {
            if (entry.type == Control.ControlType.SubMenu && entry.subMenu)
            {
                var menu = Submenu(group.transform, entry.name, entry.icon);
                foreach (var control in entry.subMenu.controls) Item(menu.transform, control);
            }
            else Item(group.transform, entry);
        }
        installer.menuToAppend = null;
    }
}
