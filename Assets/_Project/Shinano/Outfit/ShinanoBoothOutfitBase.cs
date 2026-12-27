using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// Shared scaffolding for BOOTH outfits fitted to the Shinano dress-up body: builds the standard
// 衣服部件 menu + Controls container compatible with ShinanoHair.InstallPopHairGhostToggle and
// ShinanoNostalgicRose.InstallMenu, Material Setter palettes, body blendshape syncing, missing
// ModularAvatarMergeArmature attachment, and vendor menu routing.
internal abstract class ShinanoBoothOutfitBase : IShinanoOutfit
{
    internal const string PartsMenu = "衣服部件";
    internal const string PaletteMenu = "服装配色";
    internal const string ControlsName = "Controls";
    private const string Prefix = "Shinano/Wear/";

    public abstract string Key { get; }
    public abstract string PrefabPath { get; }
    public virtual string RootName => Path.GetFileNameWithoutExtension(PrefabPath);

    protected virtual string OutfitFolder => ShinanoPaths.Outfits + "/" + Key;
    protected virtual string PartsAssetPath => OutfitFolder + "/Clothing Parts.asset";
    protected virtual string ColorParameter => "Shinano/" + Key + "/Color";
    protected virtual string[] SyncedBodyShapes => new[] { "Breast_big", "Breast_small", "Waist_corset", "Shrink_Hip" };

    public bool InstallOutfit(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var existing = avatar.transform.Find(PartsMenu);
        if (existing)
        {
            if (!existing.Find(ControlsName))
                throw new InvalidDataException("Missing clothing parts controls on " + avatar.name);
            ValidateOutfit(context);
            return false;
        }

        ProjectPaths.EnsureFolder(OutfitFolder);
        var outfit = context.OutfitRoot;
        EnsureMergeArmature(avatar, outfit);
        SyncBodyShapes(avatar, outfit);

        var target = CreateOrLoadPartsAsset();
        var (controls, parameters) = CreatePartsRoot(avatar, target);

        BuildPartMenu(context, outfit, controls, parameters, target);
        BuildPalettes(context, outfit, controls, parameters);
        ApplyExtraSetup(context, outfit, controls, parameters, target);

        ValidateOutfit(context);
        return true;
    }

    public virtual bool UpgradeOutfit(ShinanoOutfitContext context) => false;

    public virtual void ApplySceneFit(ShinanoOutfitContext context)
    {
    }

    public Transform PartControls(ShinanoOutfitContext context) =>
        context.Avatar.transform.Find(PartsMenu + "/" + ControlsName) ??
        throw new InvalidDataException("Missing clothing parts controls on " + context.Avatar.name);

    public virtual void ValidateOutfit(ShinanoOutfitContext context)
    {
        var avatar = context.Avatar;
        var root = avatar.transform.Find(PartsMenu);
        var controls = root ? root.Find(ControlsName) : null;
        var rootItem = root ? root.GetComponent<ModularAvatarMenuItem>() : null;
        var target = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(PartsAssetPath);
        if (!target || !rootItem || rootItem.Control.type != Control.ControlType.SubMenu ||
            rootItem.Control.subMenu != target || !root.GetComponent<ModularAvatarMenuInstaller>() ||
            !controls || !controls.GetComponent<ModularAvatarMenuGroup>() ||
            controls.GetComponent<ModularAvatarMenuInstaller>()?.installTargetMenu != target ||
            !controls.GetComponent<ModularAvatarParameters>())
            throw new InvalidDataException("Missing clothing parts menu on " + avatar.name + " for " + Key);
    }

    protected abstract void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target);

    protected virtual void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
    }

    protected virtual void ApplyExtraSetup(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
    }

    // Returns up to maxColors Material Setter slots for the combined wardrobe's shared color parameter.
    public virtual List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors) =>
        new List<ModularPaletteBuilder.PaletteSlot>();

    // Categorizes this outfit's toggleable renderers into the 5 shared wardrobe slots.
    public virtual (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var all = DiscoverSkinnedMeshes(outfit);
        var outer = all.Where(r => MatchesAny(r.name, "outer", "jacket", "coat", "cardigan", "cordigan", "blazer", "haori"))
            .Select(r => r.gameObject).ToArray();
        var used = new HashSet<GameObject>(outer);
        var bottom = all.Where(r => !used.Contains(r.gameObject) && MatchesAny(r.name, "skirt", "bottom", "panties", "shorts", "lower"))
            .Select(r => r.gameObject).ToArray();
        used.UnionWith(bottom);
        var top = all.Where(r => !used.Contains(r.gameObject) && MatchesAny(r.name, "top", "shirt", "sailor", "dress", "bodysuit", "kimono"))
            .Select(r => r.gameObject).ToArray();
        used.UnionWith(top);
        var shoes = all.Where(r => !used.Contains(r.gameObject) && MatchesAny(r.name, "shoe", "boot", "heel", "sandal", "loafer", "lofa", "geta", "sanmaiba", "sock"))
            .Select(r => r.gameObject).ToArray();
        used.UnionWith(shoes);
        var accessories = all.Select(r => r.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (outer, top, bottom, shoes, accessories);
    }

    protected static bool MatchesAny(string name, params string[] tokens) =>
        tokens.Any(token => name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);

    protected static void EnsureMergeArmature(GameObject avatar, Transform outfit)
    {
        if (outfit.GetComponentsInChildren<ModularAvatarMergeArmature>(true).Length > 0) return;
        var armature = outfit.Find("Armature");
        if (!armature)
        {
            var hips = outfit.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Hips");
            armature = hips ? hips.parent : null;
        }
        if (!armature) throw new InvalidDataException("Missing Armature on outfit " + outfit.name);
        ModularRigUtility.AttachMergeArmature(armature.gameObject, ModularRigUtility.Armature(avatar));
    }

    protected void SyncBodyShapes(GameObject avatar, Transform outfit)
    {
        var body = avatar.transform.Find(ShinanoBasePlugins.BodyRenderer)?.GetComponent<SkinnedMeshRenderer>();
        if (!body || !body.sharedMesh) return;
        foreach (var smr in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            ModularRigUtility.SyncBlendshapesToBody(smr, body, SyncedBodyShapes, requireOnBody: true);
    }

    private VRCExpressionsMenu CreateOrLoadPartsAsset()
    {
        var target = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(PartsAssetPath);
        if (!target)
        {
            ProjectPaths.EnsureFolder(OutfitFolder);
            target = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            AssetDatabase.CreateAsset(target, PartsAssetPath);
        }
        return target;
    }

    private static (Transform Controls, ModularAvatarParameters Parameters) CreatePartsRoot(
        GameObject avatar, VRCExpressionsMenu target)
    {
        var root = ModularMenuBuilder.AssetSubmenu(avatar.transform, PartsMenu, target);
        root.gameObject.AddComponent<ModularAvatarMenuInstaller>();
        var controls = ModularMenuBuilder.Child(root.transform, ControlsName);
        controls.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = target;
        controls.AddComponent<ModularAvatarMenuGroup>();
        var parameters = controls.AddComponent<ModularAvatarParameters>();
        return (controls.transform, parameters);
    }

    protected static SkinnedMeshRenderer[] DiscoverSkinnedMeshes(Transform outfit, Func<Transform, bool> exclude = null) =>
        outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(smr => smr.sharedMesh && smr.gameObject.activeSelf && !smr.CompareTag(ModularRigUtility.EditorOnlyTag))
            .Where(smr => exclude == null || !exclude(smr.transform))
            .ToArray();

    protected static void RouteVendorMenus(Transform outfit, VRCExpressionsMenu target,
        Func<ModularAvatarMenuInstaller, bool> filter = null)
    {
        foreach (var installer in outfit.GetComponentsInChildren<ModularAvatarMenuInstaller>(true))
        {
            if (filter != null && !filter(installer)) continue;
            if (installer.installTargetMenu == target) continue;
            if (installer.installTargetMenu || installer.menuToAppend) continue;
            installer.installTargetMenu = target;
            ModularRigUtility.RecordPrefabModification(installer);
        }
    }

    protected static void InstallIntPalette(Transform parent, ModularAvatarParameters parameters,
        string parameter, IReadOnlyList<string> labels, IReadOnlyList<ModularPaletteBuilder.PaletteSlot> slots,
        string menuLabel = PaletteMenu, int? bitWidth = null)
    {
        if (slots.Count == 0 || labels.Count < 2) return;
        int width = bitWidth ?? ModularMenuBuilder.RequiredIntBits(labels.Count);
        ModularMenuBuilder.SetParameter(parameters, ModularMenuBuilder.SavedInt(parameter, width));
        var menu = ModularMenuBuilder.Submenu(parent, menuLabel);
        ModularPaletteBuilder.AddPalette(menu.transform, parameter, labels, slots);
    }

    // Two-entry palette backed by a 1-bit synced Bool parameter (0/false = default, 1/true = alternate).
    protected static void InstallBoolPalette(Transform parent, ModularAvatarParameters parameters,
        string parameter, string defaultLabel, string alternateLabel,
        IReadOnlyList<ModularPaletteBuilder.PaletteSlot> slots, string menuLabel)
    {
        if (slots.Count == 0) return;
        ModularMenuBuilder.SetParameter(parameters, ModularMenuBuilder.SavedBool(parameter, false));
        var menu = ModularMenuBuilder.Submenu(parent, menuLabel);
        var defaultItem = ModularMenuBuilder.Item(menu.transform,
            ModularMenuBuilder.Choice(defaultLabel, parameter, 0, type: Control.ControlType.Button));
        defaultItem.isDefault = true;
        var altItem = ModularMenuBuilder.Item(menu.transform,
            ModularMenuBuilder.Choice(alternateLabel, parameter, 1, type: Control.ControlType.Toggle));
        altItem.isDefault = false;
        ModularPaletteBuilder.ApplyToItems(new[] { defaultItem, altItem }, slots);
    }

    protected static void AddPartToggle(Transform parent, ModularAvatarParameters parameters,
        string label, string parameter, IEnumerable<GameObject> targets, IEnumerable<GameObject> fallbacks = null)
    {
        var list = targets.Where(go => go).Distinct().ToArray();
        if (list.Length == 0) return;
        var actions = list.Select(go => (go, false))
            .Concat((fallbacks ?? Enumerable.Empty<GameObject>()).Where(go => go).Select(go => (go, true)));
        ModularWardrobeBuilder.AddWearToggle(parent, parameters, label, parameter, actions);
    }

    protected static string PartParam(string name) => Prefix + name;

    protected static GameObject LoadPrefab(string path) =>
        AssetDatabase.LoadAssetAtPath<GameObject>(path) ??
        throw new FileNotFoundException("Missing outfit prefab: " + path);

    protected static string[] PaletteFiles(string folder, string prefix = "") =>
        Directory.GetFiles(folder, prefix + "*.prefab", SearchOption.TopDirectoryOnly)
            .Select(path => path.Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    protected static string[] NumberedPaths(string baseWithoutExt, int count) =>
        new[] { baseWithoutExt + ".prefab" }
            .Concat(Enumerable.Range(1, count - 1).Select(i => baseWithoutExt + " " + i + ".prefab"))
            .ToArray();

    protected static Dictionary<string, Dictionary<Renderer, Material[]>> LoadPalettesMap(
        Transform outfit, IReadOnlyList<string> paths, string stripPrefix = "")
    {
        var result = new Dictionary<string, Dictionary<Renderer, Material[]>>();
        foreach (var path in paths)
        {
            var prefab = LoadPrefab(path);
            string label = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(stripPrefix) && label.StartsWith(stripPrefix, StringComparison.Ordinal))
                label = label.Substring(stripPrefix.Length);
            label = label.Replace('_', ' ').Trim();
            if (result.ContainsKey(label)) label += " " + result.Count;
            var map = ModularPaletteBuilder.MapByPath(outfit, prefab);
            result.Add(label, map);
        }
        return result;
    }
}
