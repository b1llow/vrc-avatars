using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

internal enum SelestiaHairstyle
{
    Stock,
    Fancy,
    Hush
}

internal enum SelestiaAccessory
{
    Headwear,
    NostalgicRose
}

// Each definition selects a reusable base and one or more fitted garments independently of the scene key.
internal sealed class SelestiaAvatar : AvatarDefinition<SelestiaOutfit, SelestiaHairstyle, SelestiaAccessory>
{
    internal SelestiaAvatar(string key, IEnumerable<SelestiaOutfit> outfits, IEnumerable<SelestiaHairstyle> hair,
        SelestiaHairstyle defaultHair, IEnumerable<SelestiaAccessory> accessories, AvatarModules modules)
        : base(key, SelestiaPaths.BasePrefab, SelestiaPaths.Avatars + "/" + key + "/" + key + ".unity",
            "Selestia", SelestiaPaths.Output(key), outfits, hair, defaultHair, accessories, modules)
    {
        if (Outfits.Count == 0 || Outfits.Select(fit => fit.Key).Distinct().Count() != Outfits.Count)
            throw new ArgumentException("Expected distinct fitted garments on " + key);
        if (!Hairstyles.Contains(SelestiaHairstyle.Stock))
            throw new ArgumentException("The Selestia hair selector uses the native style as its saved-value fallback.");
    }

    internal int DefaultHairColor => DefaultHair switch
    {
        SelestiaHairstyle.Stock => 0,
        SelestiaHairstyle.Fancy => 1,
        SelestiaHairstyle.Hush => SelestiaHushHair.FirstColor,
        _ => throw new InvalidDataException("Unsupported default hairstyle on " + Key)
    };

    internal bool IncludesStock => Outfits.Any(fit => fit.Key == "Original");

    internal string Folder => SelestiaPaths.Avatars + "/" + Key;
    internal string Menus => Folder + "/Menus";

    internal bool MatchesWardrobe(Transform root)
    {
        if (IncludesStock ? !SelestiaStock.HasStockGarments(root) : SelestiaStock.StockGarments(root).Length != 0) return false;
        var equipped = root.Cast<Transform>().Where(child => SelestiaOutfit.VendorFolders.ContainsKey(child.name))
            .Select(child => child.name).OrderBy(name => name, StringComparer.Ordinal);
        return equipped.SequenceEqual(Outfits.Select(fit => fit.Key).Where(name => name != "Original")
            .OrderBy(name => name, StringComparer.Ordinal));
    }
}

internal static partial class SelestiaAvatars
{
    private const AvatarModules Standard = AvatarModules.Flight | AvatarModules.Skins | AvatarModules.WindowsOptimization;
    private const AvatarModules Tracked = Standard | AvatarModules.FaceTracking;
    private const AvatarModules WithNade = Tracked | AvatarModules.Nade;

    private static readonly SelestiaHairstyle[] StandardHair =
        { SelestiaHairstyle.Stock, SelestiaHairstyle.Fancy };

    // Each composition lives beside its scene. Keep the inspection order explicit.
    internal static readonly IReadOnlyList<SelestiaAvatar> All = new[]
    {
        Original, Chromium, ShadowLily, LilithVice, DropDead, SuccubusSister, NocturneClassmate, GeneiWaso, VelvetCurse
    };

    // Unbound local drafts not yet listed in Tools/AvatarRelease/selestia.json.
    internal static readonly IReadOnlyList<SelestiaAvatar> Drafts = new[]
    {
        DanzaiSailor
    };

    internal static readonly IReadOnlyList<SelestiaAvatar> AllWithDrafts = All.Concat(Drafts).ToArray();

    static SelestiaAvatars()
    {
        if (!All.Select(item => item.Key).OrderBy(key => key, StringComparer.Ordinal)
            .SequenceEqual(SelestiaOutfitVariants.Names.Keys.OrderBy(key => key, StringComparer.Ordinal)))
            throw new InvalidDataException("The avatar definitions and maintained release names must match.");
    }

    internal static bool IsDraft(string key) => Drafts.Any(item => item.Key == key);

    internal static SelestiaAvatar For(string key) => AllWithDrafts.Single(item => item.Key == key);

    internal static void InstallWearables(SelestiaAvatar definition, GameObject avatar)
    {
        bool fancy = definition.Hairstyles.Contains(SelestiaHairstyle.Fancy);
        bool hush = definition.Hairstyles.Contains(SelestiaHairstyle.Hush);
        // Hush extends Fancy's controller. The optional Fancy mesh can still be omitted from the finished avatar.
        if (fancy || hush) SelestiaFancyHair.InstallOn(avatar);
        if (hush) SelestiaHushHair.InstallOn(avatar);
        if (hush && !fancy) Object.DestroyImmediate(avatar.transform.Find(SelestiaFancyHair.Root).gameObject);
        if (definition.DefaultHair != SelestiaHairstyle.Stock) SelectDefaultHair(avatar, definition);
        SelestiaMainMenus.Apply(avatar, definition.Has(AvatarModules.Skins), definition.Wears(SelestiaAccessory.Headwear));
        if (definition.Wears(SelestiaAccessory.Headwear) &&
            !avatar.transform.Find("Selestia Menu/Settings modules/" + SelestiaHairAccessories.Accessories))
            throw new InvalidDataException("Missing fitted headwear on " + definition.Key);
    }

    private static void SelectDefaultHair(GameObject avatar, SelestiaAvatar definition)
    {
        var hair = avatar.transform.Find(SelestiaHairSetup.Feature).GetComponent<ModularAvatarParameters>();
        int index = hair.parameters.FindIndex(p => p.nameOrPrefix == SelestiaFancyHair.Color);
        if (index < 0) throw new InvalidDataException("Missing " + SelestiaFancyHair.Color);
        var selector = hair.parameters[index];
        bool hush = definition.DefaultHair == SelestiaHairstyle.Hush;
        selector.defaultValue = definition.DefaultHairColor;
        hair.parameters[index] = selector;
        ModularRigUtility.RecordPrefabModification(hair);
        var selected = avatar.transform.Find(hush ? SelestiaHushHair.Root : SelestiaFancyHair.Root).gameObject;
        selected.SetActive(true);
        ModularRigUtility.RecordPrefabModification(selected);
        var headband = avatar.transform.Find(SelestiaHairSetup.Headband).GetComponent<SkinnedMeshRenderer>();
        foreach (var renderer in SelestiaHairSetup.GetHairRenderers(avatar).Append(headband))
        {
            renderer.enabled = false;
            ModularRigUtility.RecordPrefabModification(renderer);
        }
    }

    // Keep each prefab's MA parameter and reactive rules in its own hierarchy. A single top-level
    // menu gives each fitted garment an unambiguous entry without changing single-outfit menus.
    private static void GroupClothingMenus(SelestiaAvatar definition, GameObject avatar)
    {
        if (definition.Outfits.Count == 1) return;
        var clothing = ModularMenuBuilder.Submenu(avatar.transform, "衣服");
        clothing.gameObject.AddComponent<ModularAvatarMenuInstaller>();
        foreach (var fit in definition.Outfits)
        {
            var menu = avatar.transform.Find(fit.Key + "/衣服")?.GetComponent<ModularAvatarMenuItem>();
            if (!menu) throw new InvalidDataException("Missing clothing menu on " + fit.Key);
            ModularMenuBuilder.ProxySubmenu(clothing.transform, fit.Key, menu.gameObject, menu.Control.icon);
        }
    }

    // Apply optional modules on the scene instance, leaving the source prefab unchanged.
    private static void EnsureModules(SelestiaAvatar definition, GameObject root)
    {
        if (definition.Has(AvatarModules.Flight))
        {
            ModularFlightModule.UpgradeRig(root.transform, true);
            ModularFlightModule.ValidateRig(root);
        }
        else
        {
            var rig = ModularFlightModule.FindRig(root.transform);
            if (rig) Object.DestroyImmediate(rig.gameObject);
        }
        if (definition.Has(AvatarModules.Nade))
            SelestiaNade.EnsureInstalled(root.GetComponent<VRCAvatarDescriptor>());
    }

    internal static void Compose(SelestiaAvatar definition, string blueprintId, Scene scene)
    {
        string key = definition.Key;
        var basePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(definition.BaseModel);
        if (!basePrefab) throw new FileNotFoundException("Missing Selestia base prefab", definition.BaseModel);
        var previous = scene.GetRootGameObjects().SingleOrDefault(root => root.GetComponent<VRCAvatarDescriptor>());
        var avatar = (GameObject)PrefabUtility.InstantiatePrefab(basePrefab, scene);
        avatar.name = definition.RootName;
        if (previous)
        {
            avatar.transform.SetPositionAndRotation(previous.transform.position, previous.transform.rotation);
            avatar.transform.localScale = previous.transform.localScale;
            avatar.transform.SetSiblingIndex(previous.transform.GetSiblingIndex());
            ModularRigUtility.RecordPrefabModification(avatar.transform);
            Object.DestroyImmediate(previous);
        }
        foreach (var fit in definition.Outfits) fit.Attach(avatar.transform);
        GroupClothingMenus(definition, avatar);
        var pm = avatar.GetComponent<PipelineManager>();
        pm.blueprintId = blueprintId;
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var parameters = SelestiaMainMenus.OwnedCopy(descriptor.expressionParameters, definition.Menus + "/Parameters.asset");
        var menu = SelestiaMainMenus.OwnedCopy(descriptor.expressionsMenu, definition.Menus + "/Menu.asset");
        menu.Parameters = parameters;
        descriptor.expressionParameters = parameters;
        descriptor.expressionsMenu = menu;
        if (!definition.IncludesStock)
        {
            var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
            foreach (string shape in new[] { "Foot_hill", "Stocking", "Shrink_Foot", "Shrink_Toe", "Shrink_Knee", "Shrink_Elbow" })
            {
                int index = body.sharedMesh.GetBlendShapeIndex(shape);
                if (index >= 0) body.SetBlendShapeWeight(index, 0);
            }
            PrefabUtility.RecordPrefabInstancePropertyModifications(body);
        }
        else if (definition.Outfits.Count > 1) SelestiaOriginalFit.ShareStockFits(avatar, definition.Menus);
        InstallWearables(definition, avatar);
        foreach (var fit in definition.Outfits) fit.Fit(avatar);
        if (definition.Wears(SelestiaAccessory.NostalgicRose))
            SelestiaNostalgicRose.Install(avatar, definition.Outfits[0].Key, definition.IncludesStock);
        if (definition.Has(AvatarModules.FaceTracking)) SelestiaFaceTracking.InstallOn(avatar, key);
        EnsureModules(definition, avatar);
        if (definition.Has(AvatarModules.WindowsOptimization))
            SelestiaShadowLilyOptimization.Apply(avatar, key, allowUnbound: true);
        ModularRigUtility.NormalizeObjectReferences(avatar, resolvePaths: true);
        PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
        PrefabUtility.RecordPrefabInstancePropertyModifications(pm);
        EditorUtility.SetDirty(descriptor);
        EditorUtility.SetDirty(pm);
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
    }
}
