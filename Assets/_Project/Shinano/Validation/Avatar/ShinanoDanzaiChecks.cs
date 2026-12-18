using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.Core;

public static class ShinanoDanzaiChecks
{
    public static string BundlePath => ShinanoAvatarComposer.BundlePath(ShinanoDanzaiAvatars.Ordinary);
    public static string NsfwBundlePath => ShinanoAvatarComposer.BundlePath(ShinanoDanzaiAvatars.Nsfw);
    public static void CheckBundle(string path) => ShinanoAvatarComposer.CheckBundle(ShinanoDanzaiAvatars.Ordinary, path);
    public static void CheckNsfwBundle(string path) => ShinanoAvatarComposer.CheckBundle(ShinanoDanzaiAvatars.Nsfw, path);

    [MenuItem("Tools/Shinano Danzai/Validate Avatar Scenes")]
    public static void ValidateAll()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Validate saved Shinano scenes in Edit Mode.");
        var blueprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (var group in ShinanoDanzaiAvatars.All.GroupBy(item => item.ScenePath))
        {
            var scene = EditorSceneManager.OpenPreviewScene(group.Key);
            try
            {
                foreach (var definition in group)
                {
                    var root = ShinanoAvatarComposer.FindAvatar(scene, definition);
                    ShinanoAvatarComposer.CheckSavedAvatar(definition, root);
                    var manager = root.GetComponent<PipelineManager>();
                    if (!manager) throw new InvalidDataException("Missing pipeline manager on " + definition.Key);
                    // The hand-edited Op reference and ordinary avatar may share one identity.
                    if (definition.Profile != ShinanoProfile.HandEdited && !string.IsNullOrEmpty(manager.blueprintId) &&
                        !blueprints.Add(manager.blueprintId))
                        throw new InvalidDataException("Shared blueprint on " + definition.Key);
                    count++;
                }
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
        Debug.Log("SHINANO_AVATAR_SCENES_VALID count=" + count);
    }
}
