using System;
using System.Collections.Generic;
using System.Linq;

internal enum ShinanoProfile
{
    Standard,
    HandEdited,
    Optimized
}

internal enum ShinanoAccessory
{
    StockEars,
    StockTail,
    PopHairGhosts,
    NostalgicRose
}

internal sealed class ShinanoAvatar : AvatarDefinition<IShinanoOutfit, ShinanoHair.Style, ShinanoAccessory>
{
    internal ShinanoProfile Profile { get; }
    internal string BundleName { get; }
    internal ShinanoAvatar CopyFrom { get; }
    internal bool CompactParameters { get; }
    internal bool HasSps => Has(AvatarModules.Sps);

    internal ShinanoAvatar(string key, string scenePath, string rootName, string outputDirectory, string bundleName,
        IEnumerable<IShinanoOutfit> outfits, IEnumerable<ShinanoHair.Style> hairstyles, ShinanoHair.Style defaultHair,
        IEnumerable<ShinanoAccessory> accessories, AvatarModules modules, ShinanoAvatar copyFrom = null,
        ShinanoProfile profile = ShinanoProfile.Standard, bool compactParameters = false)
        : base(key, ShinanoBasePlugins.Prefab, scenePath, rootName, outputDirectory, outfits, hairstyles, defaultHair,
            accessories, modules)
    {
        Profile = profile;
        BundleName = bundleName;
        CompactParameters = compactParameters;
        if (Outfits.Count == 0) throw new ArgumentException("The Shinano dress-up base needs a fitted outfit.");
        CopyFrom = copyFrom;
        if (Outfits.Select(fit => fit.RootName).Distinct().Count() != Outfits.Count)
            throw new ArgumentException("Each fitted garment needs its own root on " + key);
        if (Wears(ShinanoAccessory.PopHairGhosts) && !Hairstyles.Contains(ShinanoHair.Style.Pop))
            throw new ArgumentException("The ghost ornaments require P♡P.Hair 16.");
        if (HasSps && compactParameters)
            throw new ArgumentException("An SPS avatar cannot use compact expression parameters.");
        if (HasSps && (copyFrom == null || copyFrom.HasSps || copyFrom.ScenePath == scenePath ||
            !Has(AvatarModules.Skins | AvatarModules.WindowsOptimization)))
            throw new ArgumentException("An SPS copy needs an independent ordinary source, body atlas and compression profile.");
    }
}
