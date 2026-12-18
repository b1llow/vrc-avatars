using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

internal static class SelestiaBuildMenus
{
    // The avatar catalogue supplies build identity. Cache it before NDMF flattens the outfit roots.
    internal static Func<GameObject, string> ResolveAvatar { private get; set; }

    private sealed class BuildTarget
    {
        internal string Key;
    }

    internal static string GetBuildKey(BuildContext context) => context.GetState(ctx => new BuildTarget
        { Key = ResolveAvatar(ctx.AvatarRootObject) }).Key;

    internal static void PrepareMenuForBuild(BuildContext context)
    {
        var key = GetBuildKey(context);
        SelestiaStock.RestoreStockPaths(context.AvatarRootObject);
        if (key == null) return;
        // Previously generated BOOTH scenes copied MA definitions into the descriptor for the SDK panel.
        // Keep their original network order when reopened. Newly prepared scenes have no duplicate entries.
        var avatar = context.AvatarRootObject;
        var legacy = avatar.transform.Find((key == "DropDead" ? key + "/" : "") + key + " Clothing Controls");
        var owner = legacy ? legacy.GetComponent<ModularAvatarParameters>() : null;
        if (!owner) return;
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var asset = descriptor.expressionParameters;
        var names = new HashSet<string>(owner.parameters.Where(p => p.nameOrPrefix.StartsWith("SV_" + key + "_", StringComparison.Ordinal)).Select(p => p.nameOrPrefix));
        var retained = asset.parameters.Where(p => p == null || !names.Contains(p.name)).ToArray();
        if (retained.Length == asset.parameters.Length) return;
        var copy = UnityEngine.Object.Instantiate(asset);
        copy.parameters = retained;
        context.AssetSaver.SaveAsset(copy);
        descriptor.expressionParameters = copy;
    }
}
