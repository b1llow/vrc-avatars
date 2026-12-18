using System;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

internal static class SelestiaMainMenus
{
    private const string Facial = "SELESTIA_facial";
    private const string Dynamic = "动态表情";
    private const string Settings = "Avatar Settings";
    internal const string Extra = "Avatar Extra";
    private static readonly string[] ExtraToggles = { "NadeNade_Head", "NadeNade_Arm", "Particle" };

    // Keep the GUID of each menu and parameter asset when the owner is explicitly recomposed.
    internal static T OwnedCopy<T>(T source, string path) where T : ScriptableObject
    {
        var copy = AssetDatabase.LoadAssetAtPath<T>(path);
        if (copy && copy == source) return copy;
        if (copy && source) EditorUtility.CopySerialized(source, copy);
        if (!copy)
        {
            if (File.Exists(path)) throw new InvalidDataException("Cannot replace a different asset at " + path);
            copy = source ? Object.Instantiate(source) : ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(copy, path);
        }
        copy.name = Path.GetFileNameWithoutExtension(path);
        EditorUtility.SetDirty(copy);
        return copy;
    }

    internal static bool IsVariantMenu(VRCExpressionsMenu root) => SelestiaPaths.AvatarKey(AssetDatabase.GetAssetPath(root)) != null;

    internal static void Apply(GameObject avatar, bool includeSkins, bool includeHeadwear)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var root = descriptor.expressionsMenu;
        string menuPath = AssetDatabase.GetAssetPath(root);
        string scenePath = avatar.scene.path;
        // Original and its authoring scene share a release key, but must never edit each other's menus.
        string folder = Path.GetDirectoryName(scenePath)?.Replace('\\', '/') + "/Menus";
        if (SelestiaPaths.AvatarKey(scenePath) == null || menuPath != folder + "/Menu.asset" ||
            AssetDatabase.GetAssetPath(descriptor.expressionParameters) != folder + "/Parameters.asset")
            throw new InvalidOperationException("Expected menus and parameters belonging to " + scenePath);
        bool installed = SelestiaModularMenu.IsInstalled(descriptor);
        if (installed && HasCurrentLayout(root)) return;
        VRCExpressionsMenu Editable(VRCExpressionsMenu source, string name)
        {
            if (source == root) return root;
            string path = folder + "/" + name + ".asset";
            var copy = OwnedCopy(source, path);
            copy.Parameters = descriptor.expressionParameters;
            return copy;
        }
        Arrange(descriptor, Editable);
        // Arrange has just copied Avatar Extra into this generation. Remove the stock controls only on that copy.
        if (!includeHeadwear) SelestiaHairAccessories.Exclude(descriptor, ExtraMenu(descriptor.expressionsMenu));
        Check(descriptor, false);
        if (!installed) SelestiaModularMenu.ExtractAuthoring(descriptor, folder, includeSkins, includeHeadwear);
        var updated = descriptor.expressionsMenu;
        foreach (var menu in new[] { updated, Header(updated, Settings).subMenu, ExtraMenu(updated), FacialMenu(updated) })
            AssetDatabase.SaveAssetIfDirty(menu);
    }

    internal static void UpgradeBuildLayout(BuildContext context, VRCAvatarDescriptor avatar)
    {
        if (HasCurrentLayout(avatar.expressionsMenu)) return;
        Arrange(avatar, (source, name) =>
        {
            var copy = source ? Object.Instantiate(source) : ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            copy.name = source ? source.name : name;
            context.AssetSaver.SaveAsset(copy);
            return copy;
        });
    }

    private static bool HasCurrentLayout(VRCExpressionsMenu root) =>
        Header(root, Extra)?.subMenu && Header(Header(root, Extra).subMenu, Facial)?.subMenu &&
        Header(root, Facial) == null && Header(Header(root, Settings)?.subMenu, Extra) == null;

    private static Control Header(VRCExpressionsMenu menu, string name) =>
        menu ? SelestiaModularMenu.PageControls(menu).SingleOrDefault(c => c.name == name) : null;

    internal static VRCExpressionsMenu ExtraMenu(VRCExpressionsMenu root) =>
        Header(root, Extra)?.subMenu ?? Header(Header(root, Settings)?.subMenu, Extra)?.subMenu;

    internal static VRCExpressionsMenu FacialMenu(VRCExpressionsMenu root) =>
        Header(ExtraMenu(root), Facial)?.subMenu ?? Header(root, Facial)?.subMenu;

    internal static VRCExpressionsMenu AccessoryParent(VRCExpressionsMenu root) =>
        ExtraMenu(root) ?? Header(root, Settings)?.subMenu;

    private static void Arrange(VRCAvatarDescriptor avatar, Func<VRCExpressionsMenu, string, VRCExpressionsMenu> editable)
    {
        var original = avatar.expressionsMenu;
        var oldSettings = Header(original, Settings).subMenu;
        var oldGroup = ExtraMenu(original) ?? Header(oldSettings, "NadeNade")?.subMenu;
        var oldFacial = FacialMenu(original);
        var root = editable(original, "Menu");
        var settings = editable(oldSettings, "Settings");
        var group = editable(oldGroup, Extra);
        var facial = editable(oldFacial, "Facial");
        var facialHeader = Header(root, Facial) ?? Header(group, Facial);
        var extraHeader = Header(root, Extra) ?? Header(settings, Extra) ?? Header(settings, "NadeNade");
        var entries = settings.controls.Concat(group.controls).Where(c => c != facialHeader).ToArray();
        var toggles = ExtraToggles.Select(name => entries.Single(c => c.name == name)).ToList();
        var halo = settings.controls.Where(c => c.parameter?.name == "Halo").ToArray();
        settings.controls.RemoveAll(c => c == extraHeader || toggles.Contains(c) || halo.Contains(c));
        group.controls.RemoveAll(c => c == facialHeader || toggles.Contains(c));
        group.controls.InsertRange(0, toggles);
        group.controls.AddRange(halo);
        facialHeader.subMenu = facial;
        group.controls.Add(facialHeader);
        var dynamic = Header(root, Dynamic);
        if (dynamic != null)
        {
            if (Header(facial, Dynamic) == null) facial.controls.Add(dynamic);
            root.controls.Remove(dynamic);
        }
        // The rescery module installs its control into this submenu on each build.
        // Retire the historical baked copy so removing the module removes that control too.
        facial.controls.RemoveAll(c => c.name == Dynamic &&
            AssetDatabase.GetAssetPath(c.subMenu) == SelestiaPaths.Root + "/Expressions/Integration/Dynamic Expression Menu.asset");
        extraHeader ??= new Control { type = Control.ControlType.SubMenu, icon = toggles[0].icon };
        extraHeader.name = Extra;
        extraHeader.subMenu = group;
        int index = root.controls.IndexOf(facialHeader);
        if (index >= 0) root.controls[index] = extraHeader;
        else if (!root.controls.Contains(extraHeader)) root.controls.Add(extraHeader);
        Header(root, Settings).subMenu = settings;
        avatar.expressionsMenu = root;

        VRCExpressionsMenu Replacement(VRCExpressionsMenu menu)
        {
            if (!menu) return menu;
            if (menu == original) return root;
            if (menu == oldSettings) return settings;
            if (menu == oldFacial) return facial;
            return menu == oldGroup ? group : menu;
        }
        var menuGroup = avatar.transform.Find("Selestia Menu");
        foreach (var item in avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true))
        {
            if (item.Control == null) continue;
            if (item.transform.parent == menuGroup && item.Control.name == Facial)
            {
                item.gameObject.name = Extra;
                item.Control = extraHeader;
            }
            else item.Control.subMenu = Replacement(item.Control.subMenu);
        }
        foreach (var installer in avatar.GetComponentsInChildren<ModularAvatarMenuInstaller>(true))
            installer.installTargetMenu = Replacement(installer.installTargetMenu);
        foreach (var menu in new[] { root, settings, group, facial }) EditorUtility.SetDirty(menu);
    }

    internal static Control FindDynamic(VRCExpressionsMenu root)
    {
        var direct = Header(root, Dynamic);
        var nested = Header(FacialMenu(root), Dynamic);
        if (direct != null && nested != null) throw new InvalidOperationException("Duplicate dynamic expression menu.");
        return nested ?? direct;
    }

    internal static void Check(VRCAvatarDescriptor descriptor, bool compiled = true, VRCAvatarDescriptor source = null)
    {
        var root = descriptor.expressionsMenu;
        if (!HasCurrentLayout(root)) throw new InvalidOperationException("Expected Avatar Extra at the root with SELESTIA_facial beneath it.");
        var group = ExtraMenu(root);
        var facial = FacialMenu(root);
        var settings = Header(root, Settings).subMenu;
        var dynamic = FindDynamic(root);
        var paramsExpected = new[] { "NadeNade_Head_toggle", "NadeNade_Arm_toggle", "Particle" };
        var toggles = group.controls.Take(ExtraToggles.Length);
        // A fresh modular installation contributes its facial submenu during NDMF resolving.
        bool validDynamic = dynamic != null
            ? dynamic.type == Control.ControlType.SubMenu && dynamic.subMenu && SelestiaModularMenu.PageControls(facial).Contains(dynamic)
            : !compiled || source && !SelestiaDynamicExpressionSetup.HasResceryModule(source);
        if (!validDynamic ||
            root.controls.Count > VRCExpressionsMenu.MAX_CONTROLS || facial.controls.Count > VRCExpressionsMenu.MAX_CONTROLS ||
            settings.controls.Count > VRCExpressionsMenu.MAX_CONTROLS ||
            settings.controls.Any(c => ExtraToggles.Contains(c.name) || c.parameter?.name == "Halo" ||
                c.name == SelestiaHairAccessories.Accessories || c.name == "NadeNade") ||
            !toggles.Select(c => c.name).SequenceEqual(ExtraToggles) ||
            toggles.Where((c, i) => !c.icon || c.type != Control.ControlType.Toggle || c.value != 1 || c.parameter?.name != paramsExpected[i]).Any())
            throw new InvalidOperationException("Invalid Facial or Avatar Extra menu layout.");
        if (!compiled) return;
        if (source)
        {
            SelestiaNade.CheckCompiledMenus(source, descriptor);
            SelestiaModularMenu.CheckFlightPlacement(source, descriptor);
        }
        var builtControls = SelestiaModularMenu.PageControls(group).ToArray();
        var layout = HeadwearLayout(source, out var parent);
        if (layout == Headwear.Removed)
        {
            string removedHalo = SelestiaStock.HasStockGarments(source.transform) ? "Halo" : SelestiaHairAccessories.OutfitHalo;
            var names = new[] { removedHalo, SelestiaHairAccessories.Ribbon };
            if (builtControls.Any(c => c.name == SelestiaHairAccessories.Accessories || names.Contains(c.parameter?.name)) ||
                names.Any(name => descriptor.expressionParameters.FindParameter(name) != null))
                throw new InvalidOperationException("Removing the headwear module left a menu or expression parameter.");
            return;
        }
        if (layout == Headwear.Legacy)
        {
            var expected = parent.controls.Where(c => c.parameter?.name == "Halo");
            var actual = builtControls.Where(c => c.parameter?.name == "Halo");
            if (!actual.Select(c => (c.name, c.type, c.value)).SequenceEqual(expected.Select(c => (c.name, c.type, c.value))))
                throw new InvalidOperationException("Compiled Avatar Extra changed the authored legacy Halo controls.");
            foreach (string name in new[] { "Halo", SelestiaHairAccessories.Ribbon })
            {
                var original = source.expressionParameters.FindParameter(name);
                if (original == null) continue;
                var result = descriptor.expressionParameters.FindParameter(name);
                if (result == null || original.valueType != result.valueType || original.defaultValue != result.defaultValue ||
                    original.saved != result.saved || original.networkSynced != result.networkSynced)
                    throw new InvalidOperationException("Compiled Avatar Extra changed the authored " + name + " parameter.");
            }
            return;
        }
        var accessories = builtControls.SingleOrDefault(c => c.name == SelestiaHairAccessories.Accessories)?.subMenu;
        if (!accessories) throw new InvalidOperationException("Compiled Avatar Extra is missing the headwear module.");
        bool stock = SelestiaStock.HasStockGarments(descriptor.transform);
        string halo = stock ? "Halo" : SelestiaHairAccessories.OutfitHalo;
        if (!accessories.controls.Select(c => c.parameter?.name).SequenceEqual(new[] { halo, SelestiaHairAccessories.Ribbon }) ||
            accessories.controls.Any(c => c.type != Control.ControlType.Toggle || c.value != 1) ||
            descriptor.expressionParameters.FindParameter(halo)?.defaultValue != (stock ? 1 : 0))
            throw new InvalidOperationException("Avatar Extra headwear must use the outfit's halo preference and original ribbon.");
    }

    internal enum Headwear
    {
        Modular, Legacy, Removed
    }

    internal static Headwear HeadwearLayout(VRCAvatarDescriptor source, out VRCExpressionsMenu parent)
    {
        parent = null;
        if (!source) return Headwear.Modular;
        var menu = AccessoryParent(source.expressionsMenu);
        parent = menu;
        if (SelestiaHairAccessories.MigratableHalo(menu) != null ||
            source.GetComponentsInChildren<ModularAvatarMenuInstaller>(true).Any(i => i.installTargetMenu == menu &&
                i.GetComponent<ModularAvatarParameters>()?.parameters.Any(p => p.nameOrPrefix == SelestiaHairAccessories.Ribbon) == true &&
                !i.GetComponentsInParent<Transform>(true).Any(t => t.CompareTag("EditorOnly"))))
            return Headwear.Modular;
        var parameters = source.expressionParameters;
        if (menu.controls.Any(c => c.parameter?.name == "Halo") || parameters.FindParameter("Halo") != null ||
            parameters.FindParameter(SelestiaHairAccessories.Ribbon) != null) return Headwear.Legacy;
        return Headwear.Removed;
    }
}
