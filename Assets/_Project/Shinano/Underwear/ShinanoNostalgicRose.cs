using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

// MURASAKIYA's Nostalgic Rose lingerie as Shinano's undergarment below an outfit. Fabric and rose palettes are
// MA Material Setter rules; the stock-undergarment entry restores the dress-up base's own fitted undergarments.
internal static class ShinanoNostalgicRose
{
    internal const string Menu = "Nostalgic Rose";
    internal const string FabricMenu = "内衣款式";
    internal const string FlowerMenu = "玫瑰配色";
    internal const string FabricParameter = "Shinano/RoseFabric";
    internal const string FlowerParameter = "Shinano/RoseColor";
    internal const string MeshRoot = "Nostalgic Rose Rig";
    internal const string Garment = "Lingerie";
    internal const string Flowers = "Roses";
    internal const int StockIndex = 23;
    private const string LegacyPaletteGuid = "9420636e6c80ff1459217ea5ec6cd89c";
    private const string StockLabel = "原装内衣";
    private const string EffectsMenu = "花瓣特效";
    private const string Particles = "パーテイクルMA (1)";
    private const string Folder = "Assets/MURASAKIYA/Nostalgic Rose Lingerie/shinano/";
    private static readonly string[] Upper = { "bra", "choker" };
    private static readonly string[] Lower = { "shorts", "gater", "garter leg L", "garter leg R" };

    internal static readonly string[] FabricPaths = new[] { 7 }.Concat(Enumerable.Range(0, 15).Where(i => i != 7))
        .Select(i => Folder + "flower lace/lingerie set shinano_" + i + ".prefab")
        .Concat(Enumerable.Range(0, 8).Select(i => Folder + "check/lingerie set shinano_" + i + ".prefab")).ToArray();
    internal static readonly string[] FabricLabels =
    {
        "黑色花边", "纯白花边", "蓝白花边", "橙白花边", "淡紫白花边", "粉白花边", "红白花边", "粉黑白花边",
        "黑酒红花边", "黑紫花边", "黑酒红花边 II", "黑白花边", "粉黑白花边 II", "黑白花边 II", "黑深蓝花边",
        "黑粉格纹", "黑紫格纹", "黑红格纹", "黑白格纹", "蓝色格纹", "淡紫格纹", "粉色格纹", "红色格纹"
    };
    internal static readonly string[] FlowerPaths = new[] { "red", "black", "blue", "pink", "purple", "white" }
        .Select(color => Folder + "rose acc with particle/" + color + " rose.prefab").ToArray();
    internal static readonly string[] FlowerLabels = { "红玫瑰", "黑玫瑰", "蓝玫瑰", "粉玫瑰", "紫玫瑰", "白玫瑰" };

    internal static IEnumerable<GameObject> Fallbacks(Transform rig, bool upper)
    {
        var garment = rig.Find(Garment);
        foreach (string name in upper ? Upper : Lower)
            yield return garment.Find(name).gameObject;
        if (!upper) yield break;
        var flowers = rig.Find(Flowers);
        // MA moves these attachments to their avatar bones during the build.
        foreach (var proxy in flowers.GetComponentsInChildren<ModularAvatarBoneProxy>(true))
            yield return proxy.gameObject;
        yield return flowers.Find(Particles).gameObject;
    }

    private static IEnumerable<GameObject> AllFallbacks(Transform rig) => Fallbacks(rig, true).Concat(Fallbacks(rig, false));

    // The lingerie and roses, hidden until an outfit's part switch shows them as its undergarment fallback.
    internal static bool InstallRig(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var existing = avatar.transform.Find(MeshRoot);
        if (existing)
        {
            ValidateRig(existing);
            return false;
        }
        var fabrics = LoadPrefabs(FabricPaths);
        var flowers = LoadPrefabs(FlowerPaths);
        var rig = ModularMenuBuilder.Child(avatar.transform, MeshRoot).transform;
        Instantiate(fabrics[0], rig, Garment);
        Instantiate(flowers[0], rig, Flowers);
        foreach (var part in AllFallbacks(rig))
        {
            part.SetActive(false);
            PrefabUtility.RecordPrefabInstancePropertyModifications(part);
        }
        ValidateRig(rig);
        return true;
    }

    // The fabric, rose and petal menus, appended to the outfit's undergarment menu after its part switches.
    internal static bool InstallMenu(ShinanoOutfitContext context, Transform parent)
    {
        var avatar = context.Avatar;
        var rig = avatar.transform.Find(MeshRoot);
        if (!rig) throw new InvalidOperationException("Install the Nostalgic Rose rig before its menu.");
        if (parent.Find(Menu))
        {
            Validate(context);
            return false;
        }
        var menu = ModularMenuBuilder.Submenu(parent, Menu).transform;
        var parameters = menu.gameObject.AddComponent<ModularAvatarParameters>();
        parameters.parameters.Add(ModularMenuBuilder.SavedInt(FabricParameter, ModularMenuBuilder.RequiredIntBits(StockIndex + 1)));
        var fabricMenu = ModularMenuBuilder.Submenu(menu, FabricMenu).transform;
        ModularPaletteBuilder.AddPalette(fabricMenu, FabricParameter, FabricLabels, FabricSlots(rig));
        parameters.parameters.Add(ModularMenuBuilder.SavedInt(FlowerParameter, ModularMenuBuilder.RequiredIntBits(FlowerLabels.Length)));
        var flowerMenu = ModularMenuBuilder.Submenu(menu, FlowerMenu).transform;
        ModularPaletteBuilder.AddPalette(flowerMenu, FlowerParameter, FlowerLabels, FlowerSlots(rig));
        var stock = ModularMenuBuilder.Item(fabricMenu, ModularMenuBuilder.Choice(StockLabel, FabricParameter, StockIndex));
        // This menu follows the outfit's clothing switches in hierarchy order. Its active rule
        // suppresses the unselected fallback without changing the user's top/bottom preferences.
        foreach (var rule in StockRules(context, rig))
            ModularWardrobeBuilder.ObjectRule(stock.gameObject, rule.Inverted, rule.Targets);

        var particleModule = rig.Find(Flowers).Find(Particles);
        var effects = particleModule.GetComponent<ModularAvatarParameters>();
        for (int i = 0; i < effects.parameters.Count; i++)
        {
            var effect = effects.parameters[i];
            effect.localOnly = true;
            effects.parameters[i] = effect;
        }
        PrefabUtility.RecordPrefabInstancePropertyModifications(effects);
        ModularMenuBuilder.ProxySubmenu(menu, EffectsMenu, particleModule.gameObject);
        Validate(context);
        return true;
    }

    // Selecting the stock undergarment hides every Nostalgic Rose fallback; any other fabric hides the stock ones.
    private static IEnumerable<(bool Inverted, (GameObject Target, bool Active)[] Targets)> StockRules(
        ShinanoOutfitContext context, Transform rig)
    {
        yield return (false, AllFallbacks(rig).Select(part => (part, false)).ToArray());
        yield return (true, new[] { context.StockUndergarment(true), context.StockUndergarment(false) }
            .Select(part => (part, false)).ToArray());
    }

    private static Transform Instantiate(GameObject source, Transform parent, string name)
    {
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(source, parent);
        instance.name = name;
        PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
        return instance.transform;
    }

    private static GameObject[] LoadPrefabs(string[] paths) => paths.Select(path =>
        AssetDatabase.LoadAssetAtPath<GameObject>(path) ?? throw new FileNotFoundException("Import Nostalgic Rose for Shinano.", path)).ToArray();

    private static List<ModularPaletteBuilder.PaletteSlot> FabricSlots(Transform rig) =>
        ModularPaletteBuilder.SlotsFromVariants(rig.Find(Garment), LoadPrefabs(FabricPaths), includeParticles: true);

    private static List<ModularPaletteBuilder.PaletteSlot> FlowerSlots(Transform rig) =>
        ModularPaletteBuilder.SlotsFromVariants(rig.Find(Flowers), LoadPrefabs(FlowerPaths), includeParticles: true);

    // The fabric and rose menu, found by its parameter declaration rather than by its position.
    private static Transform FindMenu(GameObject avatar)
    {
        var menus = avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true).Where(item => item.name == Menu &&
            item.TryGetComponent<ModularAvatarParameters>(out var parameters) &&
            parameters.parameters.Any(p => p.nameOrPrefix == FabricParameter)).Take(2).ToArray();
        return menus.Length == 1 ? menus[0].transform : null;
    }

    // Replaces the legacy palette animator with Material Setter rules on the existing menu items, in place.
    // Avatars without the rig are left alone. Returns whether anything changed.
    internal static bool Upgrade(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var rig = avatar.transform.Find(MeshRoot);
        if (!rig) return false;
        var menu = FindMenu(avatar);
        if (!menu) throw new InvalidDataException("Missing the Nostalgic Rose menu on " + avatar.name);
        bool changed = false;
        foreach (var legacy in ModularPaletteBuilder.LegacyMerges(rig, LegacyPaletteGuid))
        {
            Object.DestroyImmediate(legacy);
            changed = true;
        }
        var fabricItems = ModularPaletteBuilder.PaletteItems(menu.Find(FabricMenu), FabricLabels.Length);
        if (ModularPaletteBuilder.ApplyPalette(fabricItems, FabricSlots(rig))) changed = true;
        var flowerItems = ModularPaletteBuilder.PaletteItems(menu.Find(FlowerMenu), FlowerLabels.Length);
        if (ModularPaletteBuilder.ApplyPalette(flowerItems, FlowerSlots(rig))) changed = true;
        ValidatePalettes(avatar, rig, menu);
        return changed;
    }

    private static void ValidateRig(Transform rig)
    {
        var garment = rig.Find(Garment);
        var flowers = rig.Find(Flowers);
        if (!garment || !flowers || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(garment.gameObject) != FabricPaths[0] ||
            PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(flowers.gameObject) != FlowerPaths[0] ||
            AllFallbacks(rig).Any(part => part.activeSelf))
            throw new InvalidDataException("Incomplete Shinano Nostalgic Rose undergarments.");
        if (ModularPaletteBuilder.LegacyMerges(rig, LegacyPaletteGuid).Any())
            throw new InvalidDataException("The Nostalgic Rose palettes still use their legacy animator. Upgrade the saved Shinano scenes.");
    }

    private static void ValidatePalettes(GameObject avatar, Transform rig, Transform menu)
    {
        var fabricMenu = menu.Find(FabricMenu);
        var flowerMenu = menu.Find(FlowerMenu);
        if (!fabricMenu || !flowerMenu || fabricMenu.childCount != FabricPaths.Length + 1 || flowerMenu.childCount != FlowerPaths.Length)
            throw new InvalidDataException("Incomplete Shinano Nostalgic Rose palettes.");
        var parameters = menu.GetComponent<ModularAvatarParameters>();
        ModularMenuBuilder.RequireParameter(parameters, FabricParameter, ParameterSyncType.Int, 5, true, false, 0);
        ModularMenuBuilder.RequireParameter(parameters, FlowerParameter, ParameterSyncType.Int, 3, true, false, 0);
        ModularPaletteBuilder.ValidatePalette(ModularPaletteBuilder.PaletteItems(fabricMenu, FabricLabels.Length), FabricParameter,
            FabricLabels, FabricSlots(rig), avatar.name + " Nostalgic Rose fabric palette");
        ModularPaletteBuilder.ValidatePalette(ModularPaletteBuilder.PaletteItems(flowerMenu, FlowerLabels.Length), FlowerParameter,
            FlowerLabels, FlowerSlots(rig), avatar.name + " Nostalgic Rose flower palette");
    }

    internal static void Validate(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var rig = avatar.transform.Find(MeshRoot);
        var menu = FindMenu(avatar);
        if (!rig || !menu || menu.parent != context.PartControls)
            throw new InvalidDataException("Incomplete Shinano Nostalgic Rose undergarments or palettes.");
        ValidateRig(rig);
        ValidatePalettes(avatar, rig, menu);

        var stock = menu.Find(FabricMenu).GetChild(StockIndex).GetComponent<ModularAvatarMenuItem>();
        var rules = stock ? stock.GetComponents<ModularAvatarObjectToggle>() : Array.Empty<ModularAvatarObjectToggle>();
        var expected = StockRules(context, rig).ToArray();
        if (!stock || stock.Control.name != StockLabel || stock.Control.type != Control.ControlType.Toggle ||
            stock.Control.parameter?.name != FabricParameter || stock.Control.value != StockIndex || stock.automaticValue ||
            stock.isDefault || stock.GetComponent<ModularAvatarMaterialSetter>() || rules.Length != expected.Length ||
            rules.Where((rule, i) => !ModularWardrobeBuilder.RuleMatches(rule, expected[i].Inverted, expected[i].Targets)).Any())
            throw new InvalidDataException("Invalid Nostalgic Rose stock undergarment switch.");
        var particleModule = rig.Find(Flowers).Find(Particles);
        if (!ModularMenuBuilder.IsProxyOf(menu.Find(EffectsMenu)?.GetComponent<ModularAvatarMenuItem>(), particleModule.gameObject))
            throw new InvalidDataException("Missing the Nostalgic Rose petal effect menu.");

        // MA applies the rule that comes last in hierarchy order. Outfit switches that show these undergarments
        // must come before the stock entry, so that it can suppress the unselected set. Vendor rules inside the
        // lingerie and roses are not outfit switches.
        var guarded = new HashSet<GameObject>(expected.SelectMany(rule => rule.Targets).Select(target => target.Target));
        var order = avatar.GetComponentsInChildren<ModularAvatarObjectToggle>(true).ToList();
        int first = order.IndexOf(rules[0]);
        foreach (var rule in order.Skip(first + 1))
            if (!rule.transform.IsChildOf(menu) && !rule.transform.IsChildOf(rig) &&
                rule.Objects.Any(entry => guarded.Contains(entry.Object.Get(rule))))
                throw new InvalidDataException("The Nostalgic Rose menu must follow " + rule.name + " in hierarchy order.");
    }
}
