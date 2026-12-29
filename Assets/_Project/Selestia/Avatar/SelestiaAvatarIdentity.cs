using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using zhuozhi.MA2BTPro;

internal static partial class SelestiaAvatars
{
    internal static string WardrobeKey(Transform root)
    {
        var matches = AllWithDrafts.Where(definition => definition.MatchesWardrobe(root)).ToArray();
        if (matches.Length == 1) return matches[0].Key;
        if (matches.Length == 0 || !root.TryGetComponent<VRCAvatarDescriptor>(out var descriptor)) return null;
        // Multiple avatars may share the same garments. Only use an unambiguous authoring or release identity.
        string path = AssetDatabase.GetAssetPath(descriptor.expressionParameters);
        var owner = matches.SingleOrDefault(item => path.StartsWith(
            SelestiaOutfitVariants.Root + "/" + item.Key + "/", StringComparison.Ordinal));
        if (owner != null) return owner.Key;
        var manager = root.GetComponent<PipelineManager>();
        if (!manager || string.IsNullOrEmpty(manager.blueprintId)) return null;
        return matches.SingleOrDefault(item => PinnedBlueprint(item.Key) == manager.blueprintId)?.Key;
    }

    internal static string PinnedBlueprint(string key) => IsDraft(key) ? "" : AvatarReleaseBindings.Blueprint(key);

    internal static bool TryGetKey(GameObject avatar, out string key)
    {
        key = null;
        if (!avatar || !avatar.TryGetComponent<PipelineManager>(out var manager) ||
            !avatar.TryGetComponent<VRCAvatarDescriptor>(out var descriptor)) return false;
        var candidate = WardrobeKey(avatar.transform);
        if (candidate == null) return false;
        // The separate main authoring scene has its own assets and shares Original's blueprint.
        if (candidate == "Original" && !avatar.TryGetComponent<MAToBlendTreePro>(out _)) return false;
        if (string.IsNullOrEmpty(manager.blueprintId))
        {
            // A freshly generated derivative has no blueprint until the SDK reserves one.
            if (candidate == "Original" || !AssetDatabase.GetAssetPath(descriptor.expressionParameters)
                .StartsWith(SelestiaOutfitVariants.Root + "/" + candidate + "/", StringComparison.Ordinal)) return false;
        }
        else if (manager.blueprintId != PinnedBlueprint(candidate) &&
            !SelestiaUnboundLocalTest.Matches(candidate, manager.blueprintId, descriptor)) return false;
        key = candidate;
        return true;
    }
}
