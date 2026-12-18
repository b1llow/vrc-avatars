using System;
using UnityEngine;

// Existing editor clients can keep their public entry points while switching to the new avatar definitions.
public static class ShinanoDanzaiPreview
{
    public static string Render(string bundlePath) => ShinanoPreview.Render(bundlePath, ShinanoDanzaiAvatars.Ordinary.OutputDirectory);
    public static string RenderNsfw(string bundlePath) => ShinanoPreview.Render(bundlePath, ShinanoDanzaiAvatars.Nsfw.OutputDirectory);
}

[Obsolete("Use ShinanoHair.")]
public static class ShinanoDanzaiHair
{
    public const string PrefabPath = ShinanoHair.PrefabPath;
    public const string MaterialGuid = ShinanoHair.MaterialGuid;
    public const string Parameter = ShinanoHair.Parameter;
    public const string HushPrefabPath = ShinanoHair.HushPrefabPath;
    public const string FancyPrefabPath = ShinanoHair.FancyPrefabPath;
    public static readonly string[] StockMeshes = ShinanoHair.StockMeshes;
    public static readonly string[] Labels = ShinanoHair.Labels;
}

[Obsolete("Use ShinanoBasePlugins.")]
public static class ShinanoDanzaiPlugins
{
    public static void Apply(GameObject root) => ShinanoBasePlugins.Apply(root);
    public static void Validate(GameObject root) => ShinanoBasePlugins.Validate(root);
    public static void ValidateCompiled(GameObject root) => ShinanoBasePlugins.ValidateCompiled(root);
}
