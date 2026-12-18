using System;
using static SelestiaNade;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3A.Editor;

public static class SelestiaNadeTier1
{
    private sealed class Target
    {
        public Target(string key, string scenePath, string blueprintId)
        {
            Key = key;
            ScenePath = scenePath;
            BlueprintId = blueprintId;
        }

        public string Key { get; }
        public string ScenePath { get; }
        public string BlueprintId { get; }
    }

    private static readonly Target[] TierOneTargets = SelestiaAvatars.All
        .Where(item => item.Key != "Original" && item.Has(AvatarModules.Nade))
        .Select(item => new Target(item.Key, item.ScenePath, SelestiaAvatars.PinnedBlueprint(item.Key)))
        .ToArray();

    [MenuItem("Tools/Selestia/Nade Tier 1/Install on Tier 1 Variants")]
    public static void InstallTierOneVariants()
    {
        foreach (var target in TierOneTargets)
            Install(target);
        AssetDatabase.SaveAssets();
        ValidateTierOneVariants();
        Debug.Log("SELESTIA_NADE_TIER1_INSTALL_COMPLETE scenes=" + TierOneTargets.Length);
    }

    [MenuItem("Tools/Selestia/Nade Tier 1/Validate Tier 1 Variants")]
    public static void ValidateTierOneVariants()
    {
        foreach (var target in TierOneTargets)
            Validate(target);
        Debug.Log("SELESTIA_NADE_TIER1_VALIDATION_COMPLETE scenes=" + TierOneTargets.Length);
    }

    public static bool IsTierOne(string key) =>
        TierOneTargets.Any(target => target.Key == key);

    public static void ValidateForRelease(string key, GameObject avatarObject)
    {
        var target = TierOneTargets.SingleOrDefault(entry => entry.Key == key);
        if (target == null)
            throw new InvalidOperationException("Unknown Tier 1 target " + key);
        if (!avatarObject)
            throw new InvalidOperationException(key + " release validation received no avatar.");
        var avatar = Avatar(avatarObject.scene, target.BlueprintId);
        Require(avatar.gameObject == avatarObject,
            target.ScenePath + " release validation selected an unexpected avatar root.");
        Validate(target, avatar);
    }

    [MenuItem("Tools/Selestia/Nade Tier 1/Stabilize Tier 1 Variants for Release")]
    public static void StabilizeTierOneVariantsForRelease()
    {
        RunStabilization(Application.isBatchMode);
    }

    private static async void RunStabilization(bool exitWhenDone)
    {
        int exitCode = 1;
        try
        {
            foreach (var target in TierOneTargets)
                await Stabilize(target);
            AssetDatabase.SaveAssets();
            Debug.Log("SELESTIA_NADE_TIER1_STABILIZATION_COMPLETE scenes=" + TierOneTargets.Length);
            exitCode = 0;
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
        finally
        {
            if (exitWhenDone) EditorApplication.Exit(exitCode);
        }
    }

    private static async Task Stabilize(Target target)
    {
        var scene = EditorSceneManager.OpenScene(target.ScenePath, OpenSceneMode.Single);
        var avatar = Avatar(scene, target.BlueprintId);
        Selection.activeGameObject = avatar.gameObject;
        EditorWindow.GetWindow<VRCSdkControlPanel>();
        await Task.Delay(1500);

        var nadeSystem = ModularNadeModule.RequireChild(avatar.transform, ModularNadeModule.ModuleName);
        var gesture = ModularNadeModule.RequireChild(avatar.transform, GestureObject);
        ModularRigUtility.EvaluateVrcConstraintsInEditMode(avatar.gameObject);
        await Task.Delay(250);
        ModularNadeModule.RecordProxyPoses(nadeSystem, gesture);
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene))
            throw new InvalidOperationException("Could not save stabilized scene " + target.ScenePath);
        Debug.Log("SELESTIA_NADE_TIER1_STABILIZED key=" + target.Key +
                  " scene=" + target.ScenePath);
    }

    private static void Install(Target target)
    {
        var scene = EditorSceneManager.OpenScene(target.ScenePath, OpenSceneMode.Single);
        var avatar = Avatar(scene, target.BlueprintId);

        RemoveExisting(avatar.transform.Find(ModularNadeModule.ModuleName));
        RemoveExisting(avatar.transform.Find(GestureObject));

        InstallModules(avatar, GesturePrefab, AvatarSettings(avatar));
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene))
            throw new InvalidOperationException("Could not save " + target.ScenePath);
        Debug.Log("SELESTIA_NADE_TIER1_INSTALLED key=" + target.Key +
                  " scene=" + target.ScenePath);
    }

    internal static void InstallModules(VRCAvatarDescriptor avatar, string gesturePrefab, VRCExpressionsMenu settings) =>
        ModularNadeModule.InstallModules(avatar, gesturePrefab, settings);

    private static void Validate(Target target)
    {
        var scene = EditorSceneManager.OpenScene(target.ScenePath, OpenSceneMode.Single);
        var avatar = Avatar(scene, target.BlueprintId);
        Validate(target, avatar);
    }

    private static void Validate(Target target, VRCAvatarDescriptor avatar)
    {
        ModularNadeModule.ValidateSource(avatar.transform, GestureObject, AvatarSettings(avatar), target.ScenePath);
        Debug.Log("SELESTIA_NADE_TIER1_VALID key=" + target.Key +
                  " scene=" + target.ScenePath +
                  " blueprint=" + avatar.GetComponent<PipelineManager>().blueprintId);
    }

    private static VRCAvatarDescriptor Avatar(Scene scene, string expectedBlueprintId)
    {
        var avatars = scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<VRCAvatarDescriptor>(true))
            .ToArray();
        if (avatars.Length != 1)
            throw new InvalidOperationException(scene.path + " must contain exactly one avatar descriptor.");
        var avatar = avatars[0];
        if (avatar.gameObject.name != "Selestia")
            throw new InvalidOperationException(scene.path + " has unexpected avatar root " + avatar.gameObject.name);
        var pipeline = avatar.GetComponent<PipelineManager>();
        if (!pipeline || pipeline.blueprintId != expectedBlueprintId)
            throw new InvalidOperationException(scene.path + " has unexpected blueprint " +
                                                (pipeline ? pipeline.blueprintId : "<missing>"));
        return avatar;
    }

    private static void RemoveExisting(Transform existing)
    {
        if (existing) UnityEngine.Object.DestroyImmediate(existing.gameObject);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
