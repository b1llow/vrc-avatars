using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

// Installs the shared flight module on Selestia. The rig itself is built by ModularFlightModule.
public static class SelestiaFlightSetup
{
    internal const string Scene = SelestiaPaths.MainScene;
    // Selestia generated the shared flight assets; they keep their paths and GUIDs.
    internal const string Folder = ModularFlightModule.SharedAssetFolder;

    [MenuItem("Selestia/Flight/Install on Selestia")]
    public static void Run()
    {
        ProjectPaths.RequireSavedScenes(false, "installing flight");
        var scene = EditorSceneManager.OpenScene(Scene);
        var avatar = SelestiaPaths.Avatar(scene).GetComponent<VRCAvatarDescriptor>();
        var settings = avatar.expressionsMenu.controls.Single(c => c.name == "Avatar Settings").subMenu;
        if (ModularFlightModule.FindRig(avatar.transform))
        {
            ModularFlightModule.ValidateRig(avatar.gameObject, settings);
            if (!ModularFlightModule.UpgradeRig(avatar.transform, true))
            {
                Debug.Log("SELESTIA_FLIGHT_CURRENT");
                return;
            }
        }
        else
        {
            bool generate = !AssetDatabase.IsValidFolder(Folder);
            ProjectPaths.EnsureFolder(Folder);
            InstallRig(avatar, settings, createAssets: generate);
        }
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("Saving Selestia flight scene failed.");
        Debug.Log("SELESTIA_FLIGHT_INSTALLED");
    }

    // Creates a ModularFlightModule.RigName rig. The shared assets are attached from Folder, or generated there.
    internal static void InstallRig(VRCAvatarDescriptor avatar, VRCExpressionsMenu settings, bool createAssets = false) =>
        ModularFlightModule.InstallRig(avatar, settings, Folder, createAssets);
}
