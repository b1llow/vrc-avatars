using System;
using System.IO;
using System.Linq;
using UnityEditor;

internal static class ShinanoDanzaiRelease
{
    // VRChat stores parentheses in the display name as their full-width equivalents.
    internal const string RemoteName = ShinanoDanzaiSetup.AvatarName + " （NSFW）";

    [InitializeOnLoadMethod]
    private static void Register()
    {
        AvatarReleaseBatch.RegisterProfile("shinano-danzai", entry => Resolve(entry, false));
        AvatarReleaseBatch.RegisterProfile("shinano-danzai-nsfw", entry => Resolve(entry, true));
        foreach (var scene in ShinanoDanzaiAvatars.All.Select(item => item.ScenePath).Distinct())
            AvatarReleaseBatch.RegisterSceneMove(ProjectPaths.Root + "/Avatars/Shinano/Danzai/" + Path.GetFileName(scene), scene);
    }

    private static AvatarReleaseTarget Resolve(AvatarReleaseEntry entry, bool nsfw)
    {
        var definition = ShinanoDanzaiAvatars.All.SingleOrDefault(item => item.Profile != ShinanoProfile.HandEdited &&
            item.HasSps == nsfw && item.ScenePath == entry.scene && item.RootName == entry.root);
        if (definition == null || definition.Key != entry.key)
            throw new InvalidDataException("Use a maintained Shinano scene and root for this release profile.");
        string name = nsfw ? RemoteName : definition.RootName;
        if (entry.name != name && entry.name != definition.RootName)
            throw new InvalidDataException("Unexpected avatar name for " + definition.Key);

        bool optimized = definition.Profile == ShinanoProfile.Optimized;
        return new AvatarReleaseTarget
        {
            Key = entry.key,
            ScenePath = definition.ScenePath,
            RootName = definition.RootName,
            Name = name,
            ExpectedAuthorId = AvatarReleaseBindings.RequireOwner(definition.Key, entry.blueprintId, entry.createNew),
            CreateNew = entry.createNew,
            BlueprintId = entry.blueprintId,
            ReplaceCover = entry.replaceCover,
            CoverPath = entry.cover,
            Description = entry.description,
            ContentWarnings = nsfw ? new[] { "content_sex" } : Array.Empty<string>(),
            ValidateSource = root =>
            {
                if (!optimized) ShinanoAvatarComposer.CheckSource(definition, root);
                else if (!root.transform.Find(ShinanoOpBuild.Marker))
                    throw new InvalidDataException("Missing the Optimized build profile on " + definition.Key);
            },
            ValidateBundle = path =>
            {
                if (optimized) ShinanoOptimizedBundle.InspectBundle(path, "windows", true);
                else
                {
                    ShinanoAvatarComposer.CheckBundle(definition, path);
                    ShinanoAvatarComposer.RenderPreview(definition);
                }
            }
        };
    }
}
