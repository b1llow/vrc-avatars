using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// MURASAKIYA's Nostalgic Rose lingerie as Selestia's undergarment below an outfit.
// Fabric and rose palettes are MA Material Setter rules.
internal static class SelestiaNostalgicRose
{
    internal const string Menu = "Nostalgic Rose";
    internal const string FabricMenu = "内衣款式";
    internal const string FlowerMenu = "玫瑰配色";
    internal const string FabricParameter = "Selestia/RoseFabric";
    internal const string FlowerParameter = "Selestia/RoseColor";
    internal const string MeshRoot = "Nostalgic Rose Rig";
    internal const string Garment = "Lingerie";
    internal const string Flowers = "Roses";
    internal const int StockIndex = 23;
    private const string StockLabel = "原装内衣";
    private const string OffLabel = "关闭内衣";
    private const string EffectsMenu = "花瓣特效";
    private const string Particles = "パーテイクルMA (1)";
    private const string Folder = "Assets/MURASAKIYA/Nostalgic Rose Lingerie/selestia/";
    private static readonly string[] Upper = { "bra", "choker" };
    private static readonly string[] Lower = { "shorts", "gater", "garter leg L", "garter leg R" };
    private static readonly string[] BodyShapes = { "Breast_big", "Breast_small", "Waist_corset" };
    private const string VendorCoverage = "Rose coverage";
    private static readonly string[] DropDeadSwitches = { "IsBustier", "IsInner", "IsDropDead" };

    internal static readonly string[] FabricPaths = new[] { 7 }.Concat(Enumerable.Range(0, 15).Where(i => i != 7))
        .Select(i => Folder + "flower lace/lingerie set selestia_" + i + ".prefab")
        .Concat(Enumerable.Range(0, 8).Select(i => Folder + "check/lingerie set selestia_" + i + ".prefab")).ToArray();
    internal static readonly string[] FabricLabels =
    {
        "黑色花边", "纯白花边", "蓝白花边", "橙白花边", "淡紫白花边", "粉白花边", "红白花边", "粉黑白花边",
        "黑酒红花边", "黑紫花边", "黑酒红花边 II", "黑白花边", "粉黑白花边 II", "黑白花边 II", "黑深蓝花边",
        "黑粉格纹", "黑紫格纹", "黑红格纹", "黑白格纹", "蓝色格纹", "淡紫格纹", "粉色格纹", "红色格纹"
    };
    // Exact vendor filenames include trailing spaces on all roses except purple. No black rose exists for Selestia.
    internal static readonly string[] FlowerPaths = new[]
    {
        "red rose .prefab",
        "blue rose .prefab",
        "pink rose .prefab",
        "purple rose.prefab",
        "white rose .prefab"
    }.Select(file => Folder + "rose acc with particle/" + file).ToArray();
    internal static readonly string[] FlowerLabels = { "红玫瑰", "蓝玫瑰", "粉玫瑰", "紫玫瑰", "白玫瑰" };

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

    internal static void Install(GameObject avatar, string primaryOutfitKey, bool hasStockUnderwear)
    {
        var rig = avatar.transform.Find(MeshRoot);
        if (!rig)
        {
            var fabrics = LoadPrefabs(FabricPaths);
            var flowers = LoadPrefabs(FlowerPaths);
            rig = ModularMenuBuilder.Child(avatar.transform, MeshRoot).transform;
            var garment = Instantiate(fabrics[0], rig, Garment);
            Instantiate(flowers[0], rig, Flowers);
            var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
            foreach (var smr in garment.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                ModularRigUtility.SyncBlendshapesToBody(smr, body, BodyShapes, requireOnBody: false);
            foreach (var part in AllFallbacks(rig))
            {
                part.SetActive(false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(part);
            }
        }
        var clothingMenu = avatar.transform.Find(primaryOutfitKey + "/衣服");
        if (!clothingMenu)
            throw new InvalidOperationException("Missing clothing menu at " + primaryOutfitKey + "/衣服 for Nostalgic Rose.");
        CheckCoverage(clothingMenu, rig, install: true);
        InstallMenu(avatar, rig, clothingMenu, hasStockUnderwear);
        Validate(avatar, hasStockUnderwear);
    }

    private static void InstallMenu(GameObject avatar, Transform rig, Transform parent, bool hasStockUnderwear)
    {
        var existing = parent.Find(Menu);
        if (existing)
        {
            existing.SetAsLastSibling();
            return;
        }
        var menu = ModularMenuBuilder.Submenu(parent, Menu).transform;
        menu.SetAsLastSibling();
        var parameters = menu.gameObject.AddComponent<ModularAvatarParameters>();
        parameters.parameters.Add(ModularMenuBuilder.SavedInt(FabricParameter, ModularMenuBuilder.RequiredIntBits(StockIndex + 1)));
        var fabricMenu = ModularMenuBuilder.Submenu(menu, FabricMenu).transform;
        ModularPaletteBuilder.AddPalette(fabricMenu, FabricParameter, FabricLabels, FabricSlots(rig));
        parameters.parameters.Add(ModularMenuBuilder.SavedInt(FlowerParameter, ModularMenuBuilder.RequiredIntBits(FlowerLabels.Length)));
        var flowerMenu = ModularMenuBuilder.Submenu(menu, FlowerMenu).transform;
        ModularPaletteBuilder.AddPalette(flowerMenu, FlowerParameter, FlowerLabels, FlowerSlots(rig));
        string switchLabel = hasStockUnderwear ? StockLabel : OffLabel;
        var offSwitch = ModularMenuBuilder.Item(fabricMenu, ModularMenuBuilder.Choice(switchLabel, FabricParameter, StockIndex));
        // This menu follows the outfit's clothing switches in hierarchy order. Its active rule
        // suppresses the unselected fallback without changing the user's top/bottom preferences.
        foreach (var rule in StockRules(avatar, rig, hasStockUnderwear))
            ModularWardrobeBuilder.ObjectRule(offSwitch.gameObject, rule.Inverted, rule.Targets);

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
    }

    // Match the fitted part labels, not substrings such as Skirt Chain, Dress Acc or Sailor Ribbon.
    private static (bool Upper, bool Lower) FallbackRole(ModularAvatarMenuItem item)
    {
        return item.Control.parameter.name switch
        {
            "Top" or "IsInner" or "IsBustier" => (true, false),
            "SELESTIA_costume" or "IsDropDead" or "SS_P_Bikini" => (true, true),
            _ => item.Control.name switch
            {
                "连衣裙" or "连体衣" => (true, true),
                "上衣" or "胸罩" or "Tops" or "Top Inner" or "Top Outer" or "A_Sailor Tops" => (true, false),
                "下装" or "裙子" or "裙摆" or "内裤" or "Skirt" or "Short Pants" or "Lower" or
                    "A_Sailor Skirt" or "C_Under Wear" => (false, true),
                _ => (false, false)
            }
        };
    }

    private static IEnumerable<ModularAvatarMenuItem> CoverageItems(Transform clothingMenu, bool install)
    {
        // DROP DEAD retains the vendor's menu asset. These non-installed items listen to its existing
        // parameters in the same outfit scope without duplicating the visible switches.
        if (clothingMenu.parent.name == "DropDead")
        {
            var vendor = clothingMenu.parent.GetComponent<ModularAvatarParameters>();
            if (!vendor || DropDeadSwitches.Any(name => !vendor.parameters.Any(p => p.nameOrPrefix == name)))
                throw new InvalidDataException("Missing DROP DEAD garment parameters.");
            var group = clothingMenu.parent.Find(VendorCoverage);
            if (!group && install)
            {
                group = ModularMenuBuilder.Child(clothingMenu.parent, VendorCoverage).transform;
                group.SetSiblingIndex(clothingMenu.GetSiblingIndex());
                foreach (string name in DropDeadSwitches)
                    ModularMenuBuilder.Item(group, ModularMenuBuilder.Choice(name, name, 1));
            }
            if (!group || group.childCount != DropDeadSwitches.Length || group.GetSiblingIndex() >= clothingMenu.GetSiblingIndex())
                throw new InvalidDataException("Missing DROP DEAD coverage switches before the clothing menu.");
            for (int i = 0; i < DropDeadSwitches.Length; i++)
            {
                var item = group.GetChild(i).GetComponent<ModularAvatarMenuItem>();
                if (!item || item.Control.type != Control.ControlType.Toggle || item.Control.parameter?.name != DropDeadSwitches[i] ||
                    item.Control.value != 1 || item.automaticValue)
                    throw new InvalidDataException("Invalid DROP DEAD coverage switch: " + DropDeadSwitches[i]);
                yield return item;
            }
        }
        foreach (Transform child in clothingMenu)
            if (child.TryGetComponent(out ModularAvatarMenuItem item) && item.Control.type == Control.ControlType.Toggle)
                yield return item;
    }

    private static void CheckCoverage(Transform clothingMenu, Transform rig, bool install)
    {
        var upper = Fallbacks(rig, true).ToArray();
        var lower = Fallbacks(rig, false).ToArray();
        var fallbackSet = upper.Concat(lower).ToHashSet();
        bool hasUpper = false, hasLower = false;
        foreach (var item in CoverageItems(clothingMenu, install))
        {
            var role = FallbackRole(item);
            var existing = item.GetComponents<ModularAvatarObjectToggle>()
                .Where(rule => rule.Objects.Any(o => fallbackSet.Contains(o.Object.Get(rule)))).ToArray();
            if (!role.Upper && !role.Lower && existing.Length == 0) continue;
            var expected = new List<(bool Inverted, (GameObject Target, bool Active)[] Targets)>(2);
            if (role.Upper) AddCoverage(upper, ref hasUpper);
            if (role.Lower) AddCoverage(lower, ref hasLower);

            void AddCoverage(GameObject[] parts, ref bool covered)
            {
                // MA's last applicable rule wins. The first missing piece enables the fallback; any
                // other *worn* covering layer suppresses it. A whole-outfit removal overrides both.
                string parameter = item.Control.parameter.name;
                bool whole = parameter is "SELESTIA_costume" or "IsDropDead";
                bool show = whole || !covered;
                bool inverted = parameter != "SELESTIA_costume" && show;
                expected.Add((inverted, parts.Select(part => (part, show)).ToArray()));
                if (!whole) covered = true;
            }

            if (existing.Length == expected.Count && !existing.Where((rule, i) =>
                !ModularWardrobeBuilder.RuleMatches(rule, expected[i].Inverted, expected[i].Targets)).Any())
                continue;
            if (!install || existing.Any(rule => rule.Objects.Any(o => !fallbackSet.Contains(o.Object.Get(rule)))))
                throw new InvalidDataException("Invalid Nostalgic Rose fallback on " + item.name + ".");
            foreach (var rule in existing) UnityEngine.Object.DestroyImmediate(rule);
            foreach (var rule in expected) ModularWardrobeBuilder.ObjectRule(item.gameObject, rule.Inverted, rule.Targets);
        }
    }

    private static IEnumerable<GameObject> StockUnderwear(GameObject avatar)
    {
        var garments = SelestiaStock.StockGarments(avatar.transform);
        var bra = garments.SingleOrDefault(t => t.name == "Selestia_underwear_bra");
        var panty = garments.SingleOrDefault(t => t.name == "Selestia_underwear_panty");
        if (!bra || !panty)
            throw new InvalidDataException("Missing Selestia stock underwear meshes on " + avatar.name);
        return new[] { bra.gameObject, panty.gameObject };
    }

    // Selecting stock/off hides every Nostalgic Rose fallback; on Original, any other fabric hides the stock underwear.
    private static IEnumerable<(bool Inverted, (GameObject Target, bool Active)[] Targets)> StockRules(
        GameObject avatar, Transform rig, bool hasStockUnderwear)
    {
        yield return (false, AllFallbacks(rig).Select(part => (part, false)).ToArray());
        if (hasStockUnderwear)
            yield return (true, StockUnderwear(avatar).Select(part => (part, false)).ToArray());
    }

    private static Transform Instantiate(GameObject source, Transform parent, string name)
    {
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(source, parent);
        instance.name = name;
        PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
        return instance.transform;
    }

    private static GameObject[] LoadPrefabs(string[] paths) => paths.Select(path =>
        AssetDatabase.LoadAssetAtPath<GameObject>(path) ??
        throw new FileNotFoundException("Import Nostalgic Rose for Selestia.", path)).ToArray();

    private static List<ModularPaletteBuilder.PaletteSlot> FabricSlots(Transform rig) =>
        ModularPaletteBuilder.SlotsFromVariants(rig.Find(Garment), LoadPrefabs(FabricPaths), includeParticles: true);

    private static List<ModularPaletteBuilder.PaletteSlot> FlowerSlots(Transform rig) =>
        ModularPaletteBuilder.SlotsFromVariants(rig.Find(Flowers), LoadPrefabs(FlowerPaths), includeParticles: true);

    private static Transform FindMenu(GameObject avatar)
    {
        var menus = avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true).Where(item => item.name == Menu &&
            item.TryGetComponent<ModularAvatarParameters>(out var parameters) &&
            parameters.parameters.Any(p => p.nameOrPrefix == FabricParameter)).Take(2).ToArray();
        return menus.Length == 1 ? menus[0].transform : null;
    }

    private static void ValidateRig(Transform rig)
    {
        var garment = rig.Find(Garment);
        var flowers = rig.Find(Flowers);
        if (!garment || !flowers || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(garment.gameObject) != FabricPaths[0] ||
            PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(flowers.gameObject) != FlowerPaths[0] ||
            AllFallbacks(rig).Any(part => part.activeSelf))
            throw new InvalidDataException("Incomplete Selestia Nostalgic Rose undergarments.");
        var particleModule = flowers.Find(Particles);
        var effects = particleModule ? particleModule.GetComponent<ModularAvatarParameters>() : null;
        if (!effects || effects.parameters.Any(p => !p.localOnly))
            throw new InvalidDataException("Nostalgic Rose particle parameters must be localOnly.");
    }

    private static void ValidatePalettes(GameObject avatar, Transform rig, Transform menu)
    {
        var fabricMenu = menu.Find(FabricMenu);
        var flowerMenu = menu.Find(FlowerMenu);
        if (!fabricMenu || !flowerMenu || fabricMenu.childCount != FabricPaths.Length + 1 || flowerMenu.childCount != FlowerPaths.Length)
            throw new InvalidDataException("Incomplete Selestia Nostalgic Rose palettes.");
        var parameters = menu.GetComponent<ModularAvatarParameters>();
        ModularMenuBuilder.RequireParameter(parameters, FabricParameter, ParameterSyncType.Int, 5, true, false, 0);
        ModularMenuBuilder.RequireParameter(parameters, FlowerParameter, ParameterSyncType.Int, 3, true, false, 0);
        ModularPaletteBuilder.ValidatePalette(ModularPaletteBuilder.PaletteItems(fabricMenu, FabricLabels.Length), FabricParameter,
            FabricLabels, FabricSlots(rig), avatar.name + " Nostalgic Rose fabric palette");
        ModularPaletteBuilder.ValidatePalette(ModularPaletteBuilder.PaletteItems(flowerMenu, FlowerLabels.Length), FlowerParameter,
            FlowerLabels, FlowerSlots(rig), avatar.name + " Nostalgic Rose flower palette");
    }

    internal static void Validate(GameObject avatar, bool hasStockUnderwear)
    {
        var rig = avatar.transform.Find(MeshRoot);
        var menu = FindMenu(avatar);
        if (!rig || !menu)
            throw new InvalidDataException("Incomplete Selestia Nostalgic Rose undergarments or palettes.");
        ValidateRig(rig);
        ValidatePalettes(avatar, rig, menu);

        string switchLabel = hasStockUnderwear ? StockLabel : OffLabel;
        var offSwitch = menu.Find(FabricMenu).GetChild(StockIndex).GetComponent<ModularAvatarMenuItem>();
        var rules = offSwitch ? offSwitch.GetComponents<ModularAvatarObjectToggle>() : Array.Empty<ModularAvatarObjectToggle>();
        var expected = StockRules(avatar, rig, hasStockUnderwear).ToArray();
        if (!offSwitch || offSwitch.Control.name != switchLabel || offSwitch.Control.type != Control.ControlType.Toggle ||
            offSwitch.Control.parameter?.name != FabricParameter || offSwitch.Control.value != StockIndex || offSwitch.automaticValue ||
            offSwitch.isDefault || offSwitch.GetComponent<ModularAvatarMaterialSetter>() || rules.Length != expected.Length ||
            rules.Where((rule, i) => !ModularWardrobeBuilder.RuleMatches(rule, expected[i].Inverted, expected[i].Targets)).Any())
            throw new InvalidDataException("Invalid Nostalgic Rose stock/off switch.");
        var particleModule = rig.Find(Flowers).Find(Particles);
        if (!ModularMenuBuilder.IsProxyOf(menu.Find(EffectsMenu)?.GetComponent<ModularAvatarMenuItem>(), particleModule.gameObject))
            throw new InvalidDataException("Missing the Nostalgic Rose petal effect menu.");

        // Ensure Nostalgic Rose submenu is last in its clothing menu so its rule takes precedence.
        if (menu.GetSiblingIndex() != menu.parent.childCount - 1)
            throw new InvalidDataException("The Nostalgic Rose menu must be the last entry in " + menu.parent.name + ".");

        CheckCoverage(menu.parent, rig, install: false);

        // MA applies the rule that comes last in hierarchy order. Outfit switches that show these undergarments
        // must come before the stock/off entry, so that it can suppress the unselected set.
        var guarded = new HashSet<GameObject>(expected.SelectMany(rule => rule.Targets).Select(target => target.Target));
        var order = avatar.GetComponentsInChildren<ModularAvatarObjectToggle>(true).ToList();
        int first = order.IndexOf(rules[0]);
        foreach (var rule in order.Skip(first + 1))
            if (!rule.transform.IsChildOf(menu) && !rule.transform.IsChildOf(rig) &&
                rule.Objects.Any(entry => guarded.Contains(entry.Object.Get(rule))))
                throw new InvalidDataException("The Nostalgic Rose menu must follow " + rule.name + " in hierarchy order.");
    }
}
