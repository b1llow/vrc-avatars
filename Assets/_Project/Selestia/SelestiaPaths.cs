using System;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;

internal static class SelestiaPaths
{
    internal const string Root = ProjectPaths.Root + "/Selestia";
    internal const string Base = Root + "/Base";
    internal const string BasePrefab = Base + "/Selestia Base.prefab";
    internal const string Hair = Root + "/Hair";
    internal const string Outfits = Root + "/Outfit";
    internal const string Avatars = Root + "/Avatar";
    internal const string MainScene = Avatars + "/Original/Authoring/SelestiaPrivate.unity";

    internal static string Output(string folder) => System.IO.Path.GetFullPath("Builds/SelestiaVariants/" + folder);

    internal static string AvatarKey(string path)
    {
        const string prefix = Avatars + "/";
        if (string.IsNullOrEmpty(path) || !path.StartsWith(prefix, StringComparison.Ordinal)) return null;
        int end = path.IndexOf('/', prefix.Length);
        return end > prefix.Length ? path.Substring(prefix.Length, end - prefix.Length) : null;
    }

    internal static GameObject Avatar(Scene scene) =>
        scene.GetRootGameObjects().Single(root => root.GetComponent<VRCAvatarDescriptor>() != null);
}
