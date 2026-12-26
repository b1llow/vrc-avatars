using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

// Metadata and entrypoints for the combined All-8 Shinano wardrobe avatar.
internal static class ShinanoWardrobeAvatars
{
    internal const string Key = "ShinanoWardrobe";
    internal const string Folder = ShinanoPaths.Avatars + "/Wardrobe";
    internal const string ScenePath = Folder + "/Shinano Wardrobe.unity";
    internal const string AvatarName = "Shinano - Wardrobe";
    internal const string OutputDirectory = "Builds/ShinanoWardrobe";
    internal const string BundleName = "Shinano-Wardrobe-Windows";
    internal const string BundlePath = OutputDirectory + "/" + BundleName + ".vrca";

    // Tune down to 1 if the combined .vrca approaches the 200 MiB compressed / 500 MiB uncompressed limits.
    internal const int WardrobePaletteLimit = 2;

    [MenuItem("Tools/Shinano Wardrobe/Prepare All-8 Wardrobe")]
    public static async void PrepareMenu()
    {
        try { await PrepareAsync(); }
        catch (Exception e) { Debug.LogException(e); }
    }

    public static Task PrepareAsync() => ShinanoWardrobeComposer.PrepareAsync();

    public static Task<string> BuildWindowsAsync() => ShinanoWardrobeComposer.BuildWindowsAsync();
}
