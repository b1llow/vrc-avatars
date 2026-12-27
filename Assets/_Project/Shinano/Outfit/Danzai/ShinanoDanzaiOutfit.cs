using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// EXTENSION CLOTHING's Danzai Necropolis for Shinano: five vendor colour variants as an outfit palette, the
// vendor's torch-colour radial, and a saved switch for every garment and accessory.
internal sealed class ShinanoDanzaiOutfit : IShinanoOutfit
{
    internal static readonly ShinanoDanzaiOutfit Instance = new ShinanoDanzaiOutfit();

    internal const string Parameter = "Shinano/OutfitColor";
    internal const string Menu = "服装配色";
    internal const string PartsMenu = "衣服部件";
    private const string OutfitMenu = "断罪死都ネクロポリス";
    internal static readonly string[] Colors =
        { "Necropolis Black", "Anubis Black", "Obsidian", "Ancient White", "Sacred White" };
    private const string Vendor = "Assets/EXTENSION CLOTHING/断罪死都ネクロポリス 冥界の踊り子/";
    private const string Folder = ShinanoPaths.Outfits + "/Danzai";
    private const string LegacyPaletteGuid = "7a438bddae01a7341bba3526cc15ba20";
    private const string PartsAssetPath = Folder + "/Clothing Parts.asset";
    private const string Controls = "Controls";
    private const string Garments = "服装与裙摆";
    private const string Jewelry = "头颈与腰饰";
    private const string Limbs = "手足饰件";
    private const string Prefix = "Shinano/Wear/";
    private const string Top = Prefix + "Top";
    private const string Bottom = Prefix + "Bottom";
    private const string TorchColor = "TorchColor";
    internal static readonly (string Category, string Label, string Parameter, string[] Renderers)[] Groups =
    {
        ("", "双臂飘布", Prefix + "ArmDrape", new[] { "Arm Drape" }),
        (Garments, "上衣", Top, new[] { "Upper Cloth 1", "Upper Cloth 2" }),
        (Garments, "下装", Bottom, new[] { "Lower Cloth 1", "Lower Cloth 2" }),
        (Garments, "前裙摆", Prefix + "FrontDrape", new[] { "Front Drape" }),
        (Garments, "后裙摆", Prefix + "BackDrape", new[] { "Back Drape" }),
        (Garments, "两侧飘带", Prefix + "SideDrapes", new[] { "Side Drape L", "Side Drape R" }),
        (Garments, "腿部裙摆", Prefix + "LegDrapes", new[] { "Upper Leg Drape L", "Upper Leg Drape R" }),
        (Jewelry, "额冠", Prefix + "Crown", new[] { "Head Acc" }),
        (Jewelry, "耳坠", Prefix + "Earrings", new[] { "Earrings" }),
        (Jewelry, "颈饰", Prefix + "Neck", new[] { "Neck Cloth 1", "Neck Cloth 2" }),
        (Jewelry, "腰环", Prefix + "Belt", new[] { "Waist Ring" }),
        (Jewelry, "腹链", Prefix + "BellyChain", new[] { "Belly Chain" }),
        (Limbs, "指环", Prefix + "Rings", new[] { "Finger Ring" }),
        (Limbs, "上臂环", Prefix + "UpperArm", new[] { "Upper Arm Bungle" }),
        (Limbs, "小臂环", Prefix + "Forearm", new[] { "Lower Arm Bungle" }),
        (Limbs, "腿饰", Prefix + "LegBands", new[] { "Leg Band L", "Leg Bangle", "Leg Upper Band L", "Leg Upper Band R " }),
        (Limbs, "高跟鞋", Prefix + "Heels", new[] { "Highheel" })
    };

    private ShinanoDanzaiOutfit()
    {
    }

    public string Key => "Danzai";
    public string PrefabPath => Vendor + "Shinano/" + Colors[0] + ".prefab";
    public string RootName => Colors[0];

    public bool InstallOutfit(ShinanoOutfitContext context)
    {
        bool colorsChanged = InstallColors(context.Avatar);
        bool torchChanged = FitTorchColor(context.Avatar);
        bool partsChanged = InstallParts(context);
        return colorsChanged || torchChanged || partsChanged;
    }

    // Replaces the legacy palette animator with Material Setter rules on the existing colour items, in place.
    public bool UpgradeOutfit(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var menu = avatar.transform.Find(Menu);
        if (!menu) return false;
        bool changed = false;
        foreach (var legacy in ModularPaletteBuilder.LegacyMerges(menu, LegacyPaletteGuid))
        {
            UnityEngine.Object.DestroyImmediate(legacy);
            changed = true;
        }
        var items = ModularPaletteBuilder.PaletteItems(menu, Colors.Length);
        var slots = PaletteSlots(avatar);
        if (ModularPaletteBuilder.ApplyPalette(items, slots)) changed = true;
        ModularPaletteBuilder.ValidatePalette(items, Parameter, Colors, slots, avatar.name + " outfit palette");
        return changed;
    }

    public Transform PartControls(ShinanoOutfitContext context) =>
        context.Avatar.transform.Find(PartsMenu + "/" + Controls) ??
        throw new InvalidDataException("Missing clothing parts controls on " + context.Avatar.name);

    public List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        var prefabs = Colors.Take(Math.Max(2, maxColors))
            .Select(name => AssetDatabase.LoadAssetAtPath<GameObject>(Vendor + "Shinano/" + name + ".prefab")
                ?? throw new InvalidDataException("Missing Shinano outfit palette " + name)).ToArray();
        return ModularPaletteBuilder.SlotsFromVariants(outfit, prefabs, material =>
            AssetDatabase.GetAssetPath(material).StartsWith(Vendor + "_MaterialPack/", StringComparison.Ordinal));
    }

    public (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        GameObject[] FindActive(params string[] names) => names
            .Select(name => outfit.Find(name))
            .Where(child => child && child.gameObject.activeSelf && child.GetComponent<SkinnedMeshRenderer>())
            .Select(child => child.gameObject)
            .ToArray();
        return (
            FindActive("Arm Drape"),
            FindActive("Upper Cloth 1", "Upper Cloth 2"),
            FindActive("Lower Cloth 1", "Lower Cloth 2", "Front Drape", "Back Drape",
                "Side Drape L", "Side Drape R", "Upper Leg Drape L", "Upper Leg Drape R"),
            FindActive("Highheel"),
            FindActive("Head Acc", "Earrings", "Neck Cloth 1", "Neck Cloth 2", "Waist Ring", "Belly Chain",
                "Finger Ring", "Upper Arm Bungle", "Lower Arm Bungle",
                "Leg Band L", "Leg Bangle", "Leg Upper Band L", "Leg Upper Band R "));
    }

    public void ApplySceneFit(ShinanoOutfitContext context)
    {
    }

    public void ValidateOutfit(ShinanoOutfitContext context)
    {
        ValidateColors(context.Avatar);
        ValidateTorchColor(context.Avatar);
        ValidateParts(context);
    }

    private static bool InstallColors(GameObject avatar)
    {
        var outfit = FindOutfitMenu(avatar);
        var existing = avatar.transform.Find(Menu);
        if (existing)
        {
            bool changed = PlaceUnderOutfit(outfit, existing);
            ValidateColors(avatar);
            return changed;
        }
        var menu = ModularMenuBuilder.Submenu(avatar.transform, Menu);
        menu.gameObject.AddComponent<ModularAvatarParameters>().parameters.Add(ModularMenuBuilder.SavedInt(Parameter, ModularMenuBuilder.RequiredIntBits(Colors.Length)));
        ModularPaletteBuilder.AddPalette(menu.transform, Parameter, Colors, PaletteSlots(avatar));
        PlaceUnderOutfit(outfit, menu.transform);
        ValidateColors(avatar);
        return true;
    }

    internal static Transform FindOutfitMenu(GameObject avatar)
    {
        var outfit = avatar.transform.Find(Colors[0]);
        var item = outfit ? outfit.GetComponentsInChildren<ModularAvatarMenuItem>(true)
            .SingleOrDefault(i => i.name == OutfitMenu && i.Control.type == Control.ControlType.SubMenu &&
                i.MenuSource == SubmenuSource.Children && !i.menuSource_otherObjectChildren) : null;
        if (!item) throw new InvalidDataException("Missing Danzai outfit menu in " + Colors[0]);
        return item.transform;
    }

    private static bool PlaceUnderOutfit(Transform outfit, Transform palette)
    {
        // Keep the saved parameter and the palette rules at their original avatar scope. The suit's
        // submenu reads the palette controls from that module through MA's children source.
        var entry = outfit.Find(Menu);
        bool changed = !ModularMenuBuilder.IsProxyOf(entry ? entry.GetComponent<ModularAvatarMenuItem>() : null, palette.gameObject);
        ModularMenuBuilder.ProxySubmenu(outfit, Menu, palette.gameObject);
        return changed;
    }

    // The vendor's actual per-renderer assignments, including nested prop overrides.
    // Some slots intentionally keep the black material on another palette.
    private static List<ModularPaletteBuilder.PaletteSlot> PaletteSlots(GameObject avatar)
    {
        var prefabs = Colors.Select(name => AssetDatabase.LoadAssetAtPath<GameObject>(Vendor + "Shinano/" + name + ".prefab")
            ?? throw new InvalidDataException("Missing Shinano outfit palette " + name)).ToArray();
        var outfit = avatar.transform.Find(Colors[0]) ?? throw new InvalidDataException("Missing the worn " + Colors[0]);
        return ModularPaletteBuilder.SlotsFromVariants(outfit, prefabs, material =>
            AssetDatabase.GetAssetPath(material).StartsWith(Vendor + "_MaterialPack/", StringComparison.Ordinal));
    }

    private static void ValidateColors(GameObject avatar)
    {
        var menu = avatar.transform.Find(Menu);
        var entry = FindOutfitMenu(avatar).Find(Menu)?.GetComponent<ModularAvatarMenuItem>();
        if (!menu || !entry || !ModularMenuBuilder.IsProxyOf(entry, menu.gameObject) ||
            !menu.Cast<Transform>().Select(c => c.name).SequenceEqual(Colors))
            throw new InvalidDataException("Missing outfit palette controls in the Danzai outfit menu.");
        if (ModularPaletteBuilder.LegacyMerges(menu, LegacyPaletteGuid).Any())
            throw new InvalidDataException("Upgrade the legacy Danzai palette before validating the outfit.");
        ModularMenuBuilder.RequireParameter(menu.GetComponent<ModularAvatarParameters>(), Parameter, ParameterSyncType.Int, 3,
            true, false, 0);
        var slots = PaletteSlots(avatar);
        if (!slots.Any(s => s.Materials[0].name == "Tops " + Colors[0]) ||
            !slots.Any(s => s.Materials[0].name == "Bottom " + Colors[0]))
            throw new InvalidDataException("Missing upper or lower garment in Shinano palettes.");
        ModularPaletteBuilder.ValidatePalette(ModularPaletteBuilder.PaletteItems(menu, Colors.Length), Parameter, Colors, slots,
            avatar.name + " outfit palette");
    }

    private static ModularAvatarParameters TorchModule(GameObject avatar)
    {
        var modules = avatar.transform.Find(Colors[0]).GetComponentsInChildren<ModularAvatarParameters>(true)
            .Where(m => m.parameters.Any(p => p.nameOrPrefix == TorchColor)).Take(2).ToArray();
        if (modules.Length != 1) throw new InvalidDataException("Expected the vendor's torch-color radial in " + Colors[0]);
        return modules[0];
    }

    // The radial and the four-second hue animation span the positive unit interval.
    private static bool FitTorchColor(GameObject avatar)
    {
        var module = TorchModule(avatar);
        var hue = module.parameters.Single(p => p.nameOrPrefix == TorchColor);
        if (hue.syncType != ParameterSyncType.Float || hue.localOnly)
            throw new InvalidOperationException("Expected the vendor's synced torch-color radial.");
        return ModularMenuBuilder.SetParameterWidth(module, TorchColor, ParameterSyncType.Float, 5, ParameterRepresentation.Unsigned);
    }

    private static void ValidateTorchColor(GameObject avatar)
    {
        var hue = TorchModule(avatar).parameters.Single(p => p.nameOrPrefix == TorchColor);
        if (hue.syncType != ParameterSyncType.Float || hue.localOnly || hue.bitWidth != 5 ||
            hue.representation != ParameterRepresentation.Unsigned)
            throw new InvalidDataException("The Danzai torch color must be a synced, unsigned 5-bit float.");
    }

    private static IEnumerable<(GameObject Target, bool Active)> Objects(ShinanoOutfitContext context, string parameter,
        string[] names)
    {
        var outfit = context.OutfitRoot;
        foreach (var name in names)
        {
            var part = outfit.Find(name);
            if (!part || !part.GetComponent<SkinnedMeshRenderer>() || !part.gameObject.activeSelf)
                throw new InvalidDataException("Expected an enabled garment mesh: " + name);
            yield return (part.gameObject, false);
        }
        // The original dress-up prefab includes fitted underwear for either garment independently.
        if (parameter != Top && parameter != Bottom) yield break;
        foreach (var fallback in context.UndergarmentFallbacks(parameter == Top))
            yield return (fallback, true);
    }

    private static bool InstallParts(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var existing = avatar.transform.Find(PartsMenu);
        if (existing)
        {
            var controls = existing.Find(Controls);
            if (!controls) throw new InvalidDataException("Missing clothing parts controls.");
            ValidateParts(context);
            return false;
        }

        var vendor = FindOutfitMenu(avatar).GetComponent<ModularAvatarMenuInstaller>();
        if (!vendor || vendor.installTargetMenu || vendor.menuToAppend)
            throw new InvalidDataException("Unexpected Danzai menu installer.");
        var target = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(PartsAssetPath);
        if (!target)
        {
            ProjectPaths.EnsureFolder(Folder);
            target = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            AssetDatabase.CreateAsset(target, PartsAssetPath);
        }
        var root = ModularMenuBuilder.AssetSubmenu(avatar.transform, PartsMenu, target);
        root.gameObject.AddComponent<ModularAvatarMenuInstaller>();
        var groupRoot = ModularMenuBuilder.Child(root.transform, Controls);
        groupRoot.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = target;
        groupRoot.AddComponent<ModularAvatarMenuGroup>();
        var parameters = groupRoot.AddComponent<ModularAvatarParameters>();
        foreach (var category in Groups.GroupBy(g => g.Category))
        {
            var parent = category.Key.Length == 0 ? groupRoot.transform :
                ModularMenuBuilder.Submenu(groupRoot.transform, category.Key).transform;
            foreach (var group in category)
                ModularWardrobeBuilder.AddWearToggle(parent, parameters, group.Label, group.Parameter,
                    Objects(context, group.Parameter, group.Renderers));
        }
        // Route the author's existing menu installer, leaving its entire hierarchy and icon intact.
        vendor.installTargetMenu = target;
        PrefabUtility.RecordPrefabInstancePropertyModifications(vendor);
        ValidateParts(context);
        return true;
    }

    private static void ValidateParts(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var root = avatar.transform.Find(PartsMenu);
        var controls = root ? root.Find(Controls) : null;
        var rootItem = root ? root.GetComponent<ModularAvatarMenuItem>() : null;
        var target = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(PartsAssetPath);
        var vendor = FindOutfitMenu(avatar).GetComponent<ModularAvatarMenuInstaller>();
        if (!target || !rootItem || rootItem.Control.type != Control.ControlType.SubMenu ||
            rootItem.Control.subMenu != target || !root.GetComponent<ModularAvatarMenuInstaller>() ||
            !vendor || vendor.installTargetMenu != target || !controls ||
            !controls.GetComponent<ModularAvatarMenuGroup>() ||
            controls.GetComponent<ModularAvatarMenuInstaller>()?.installTargetMenu != target)
            throw new InvalidDataException("Missing clothing parts menu or vendor submenu.");
        var parameters = controls.GetComponent<ModularAvatarParameters>();
        foreach (var group in Groups)
        {
            var path = group.Category.Length == 0 ? group.Label : group.Category + "/" + group.Label;
            ModularWardrobeBuilder.ValidateWearToggle(controls, parameters, path, group.Parameter,
                Objects(context, group.Parameter, group.Renderers));
        }
    }
}
