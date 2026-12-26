using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using static ShinanoAccessory;
using static ShinanoHair.Style;

// Registry of the 7 new single-outfit Standard SFW Shinano avatar scenes and batch entrypoints.
internal static class ShinanoOutfitAvatars
{
    private static readonly ShinanoHair.Style[] Hair = { Pop, Stock, Fancy };
    private static readonly ShinanoAccessory[] Accessories = { PopHairGhosts, NostalgicRose };
    private const AvatarModules Modules = ShinanoBasePlugins.Standard;

    internal static readonly ShinanoAvatar DanzaiSailor = Create(
        "ShinanoDanzaiSailor", "DanzaiSailor", "Danzai Sailor", ShinanoDanzaiSailorOutfit.Instance);

    internal static readonly ShinanoAvatar HoukagoDistortion = Create(
        "ShinanoHoukagoDistortion", "HoukagoDistortion", "Houkago Distortion", ShinanoHoukagoDistortionOutfit.Instance);

    internal static readonly ShinanoAvatar ShadowLily = Create(
        "ShinanoShadowLily", "ShadowLily", "Shadow Lily", ShinanoShadowLilyOutfit.Instance);

    internal static readonly ShinanoAvatar LilithVice = Create(
        "ShinanoLilithVice", "LilithVice", "Lilith Vice", ShinanoLilithViceOutfit.Instance);

    internal static readonly ShinanoAvatar Chromium = Create(
        "ShinanoChromium", "Chromium", "Chromium", ShinanoChromiumOutfit.Instance);

    internal static readonly ShinanoAvatar GeneiWaso = Create(
        "ShinanoGeneiWaso", "GeneiWaso", "Genei Waso", ShinanoGeneiWasoOutfit.Instance);

    internal static readonly ShinanoAvatar VelvetCurse = Create(
        "ShinanoVelvetCurse", "VelvetCurse", "Velvet Curse", ShinanoVelvetCurseOutfit.Instance);

    internal static readonly IReadOnlyList<ShinanoAvatar> All = new[]
    {
        DanzaiSailor,
        HoukagoDistortion,
        ShadowLily,
        LilithVice,
        Chromium,
        GeneiWaso,
        VelvetCurse
    };

    private static ShinanoAvatar Create(string avatarKey, string folderKey, string displayName, IShinanoOutfit outfit)
    {
        string folder = ShinanoPaths.Avatars + "/" + folderKey;
        string scenePath = folder + "/Shinano " + displayName + ".unity";
        string rootName = "Shinano - " + displayName;
        string output = "Builds/" + avatarKey;
        string bundle = "Shinano-" + folderKey;
        return new ShinanoAvatar(avatarKey, scenePath, rootName, output, bundle,
            new[] { outfit }, Hair, Pop, Accessories, Modules, compactParameters: true);
    }

    internal static ShinanoAvatar Find(string key) =>
        All.SingleOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Outfits[0].Key, key, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException("Unknown Shinano single-outfit avatar: " + key);

    [MenuItem("Tools/Shinano Wardrobe/Prepare All 7 Single Outfits")]
    public static async void PrepareAllSingleOutfitsMenu()
    {
        try { await PrepareAllSingleOutfitsAsync(); }
        catch (Exception e) { Debug.LogException(e); }
    }

    public static async Task PrepareAllSingleOutfitsAsync()
    {
        foreach (var definition in All)
        {
            await ShinanoAvatarComposer.PrepareAsync(definition);
            Debug.Log("SHINANO_PREPARED " + definition.Key + " -> " + definition.ScenePath);
        }
    }

    public static Task<string> BuildSingleOutfitWindowsAsync(string key) =>
        ShinanoAvatarComposer.BuildWindowsAsync(Find(key));

    [MenuItem("Tools/Shinano Wardrobe/Upgrade Existing Danzai (Remove Hush)")]
    public static void UpgradeExistingDanzaiRemoveHush() =>
        ShinanoAvatarComposer.UpgradeScenes(ShinanoDanzaiAvatars.All);
}
