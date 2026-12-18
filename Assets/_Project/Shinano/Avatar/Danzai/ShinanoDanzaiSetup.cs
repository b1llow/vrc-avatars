using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

// Menu and batch entry points for Shinano wearing Danzai Necropolis. ShinanoAvatarComposer does the work.
public static class ShinanoDanzaiSetup
{
    public const string ScenePath = ShinanoDanzaiAvatars.ScenePath;
    public const string AvatarName = ShinanoDanzaiAvatars.AvatarName;
    public const string Output = ShinanoDanzaiAvatars.Output;
    public const string NsfwScenePath = ShinanoDanzaiAvatars.NsfwScenePath;
    public const string NsfwAvatarName = ShinanoDanzaiAvatars.NsfwAvatarName;
    public const string NsfwOutput = ShinanoDanzaiAvatars.NsfwOutput;
    private static ShinanoAvatar Ordinary => ShinanoDanzaiAvatars.Ordinary;
    private static ShinanoAvatar Nsfw => ShinanoDanzaiAvatars.Nsfw;

    [MenuItem("Tools/Shinano Danzai/Open or Create Avatar")]
    public static async void Prepare()
    {
        try { await PrepareAsync(); }
        catch (Exception error) { Debug.LogException(error); }
    }

    [MenuItem("Tools/Shinano Danzai/NSFW/Open or Create Avatar")]
    public static async void PrepareNsfw()
    {
        try { await PrepareNsfwAsync(); }
        catch (Exception error) { Debug.LogException(error); }
    }

    public static Task PrepareAsync() => ShinanoAvatarComposer.PrepareAsync(Ordinary);
    public static Task PrepareNsfwAsync() => ShinanoAvatarComposer.PrepareAsync(Nsfw);

    internal static void CheckSource(GameObject root) => ShinanoAvatarComposer.CheckSource(Ordinary, root);

    internal static void CheckNsfwSource(GameObject root) => ShinanoAvatarComposer.CheckSource(Nsfw, root);

    [MenuItem("Tools/Shinano Danzai/Build and Test Windows")]
    private static async void BuildFromMenu()
    {
        try { await BuildAsync(); }
        catch (Exception error) { Debug.LogException(error); }
    }

    [MenuItem("Tools/Shinano Danzai/NSFW/Build and Test Windows")]
    private static async void BuildNsfwFromMenu()
    {
        try { await BuildNsfwAsync(); }
        catch (Exception error) { Debug.LogException(error); }
    }

    public static Task<string> BuildAsync() => ShinanoAvatarComposer.BuildWindowsAsync(Ordinary);
    public static Task<string> BuildNsfwAsync() => ShinanoAvatarComposer.BuildWindowsAsync(Nsfw);

    // Upgrades the saved Danzai avatars in place, for example with
    // -executeMethod ShinanoDanzaiSetup.UpgradeAllScenes. Batch mode exits with 0 on success and 1 on failure.
    [MenuItem("Tools/Shinano Danzai/Upgrade All Scenes")]
    public static void UpgradeAllScenes()
    {
        try
        {
            ShinanoAvatarComposer.UpgradeScenes(ShinanoDanzaiAvatars.All);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            if (Application.isBatchMode) EditorApplication.Exit(1);
            return;
        }
        // With -quit, Unity finishes the import frame before shutdown. An immediate exit interrupts its cleanup.
        if (Application.isBatchMode && Array.IndexOf(Environment.GetCommandLineArgs(), "-quit") < 0)
            EditorApplication.Exit(0);
    }
}
