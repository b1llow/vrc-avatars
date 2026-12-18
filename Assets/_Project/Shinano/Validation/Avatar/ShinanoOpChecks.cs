using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Validation.Performance.Stats;

public static class ShinanoOpChecks
{
    public const string ScenePath = ShinanoDanzaiAvatars.OptimizedScenePath;
    public const string OpName = ShinanoDanzaiAvatars.OpName;
    public const string Name = ShinanoDanzaiAvatars.OptimizedName;
    public const string Output = ShinanoDanzaiAvatars.OptimizedOutput;
    public const string Marker = ShinanoOpBuild.Marker;

    // Keep the existing editor entry points for callers that open the Optimized scene by name.
    public static void Open() => ShinanoOptimizedSetup.Open();
    public static void Enable() => ShinanoOptimizedSetup.Enable();
    public static GameObject Root() => ShinanoOptimizedSetup.Root();

    [MenuItem("Tools/Shinano Danzai/Optimized/Inspect hand-edited Op reference bundle")]
    public static void InspectPrevious() => ShinanoOptimizedBundle.InspectBundle(LocalBundle(OpName), "previous-local", false);

    [MenuItem("Tools/Shinano Danzai/Optimized/Inspect installed Windows bundle")]
    public static void InspectInstalled() => ShinanoOptimizedBundle.InspectBundle(LocalBundle(Name), "windows", true);

    private static string LocalBundle(string avatarName) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", "VRChat", "VRChat", "Avatars", avatarName + ".vrca");

    [MenuItem("Tools/Shinano Danzai/Optimized/Build and test on Windows")]
    public static async void BuildAndTest()
    {
        try
        {
            await BuildAndTestAsync();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    public static async Task<string> BuildAndTestAsync()
    {
        ProjectPaths.RequireSavedScenes(false);
        if (SceneManager.GetActiveScene().path != ScenePath)
            EditorSceneManager.OpenScene(ScenePath);
        Directory.CreateDirectory(Output);
        var status = Path.Combine(Output, "windows-test.txt");
        File.WriteAllText(status, "Building");
        try
        {
            var root = Root();
            if (!root.transform.Find(Marker)) throw new InvalidOperationException("Enable the Optimized profile first.");
            string blueprint = root.GetComponent<PipelineManager>().blueprintId ?? string.Empty;
            var cover = Path.Combine(Output, "source.png");
            File.WriteAllBytes(cover, AvatarPreviewCapture.CaptureOutfitCover(root, ShinanoBasePlugins.BodyRenderer));
            await AvatarReleasePipeline.TestAsync(new AvatarReleaseTarget
            {
                Key = ShinanoDanzaiAvatars.Optimized.Key, RootName = Name, Name = Name, ScenePath = ScenePath,
                CreateNew = string.IsNullOrEmpty(blueprint), BlueprintId = blueprint, CoverPath = cover,
                ValidateBundle = path =>
                {
                    ShinanoOptimizedBundle.InspectBundle(path, "windows", true);
                    File.Copy(path, Path.Combine(Output, Name + ".vrca"), true);
                }
            });
            File.WriteAllText(status, "PASS Windows Build & Test");
            return "SHINANO_OPTIMIZED_LOCAL_VERIFIED";
        }
        catch (Exception e)
        {
            File.WriteAllText(status, e.ToString());
            throw;
        }
    }

    [MenuItem("Tools/Shinano Danzai/Optimized/Inspect compiled avatar")]
    public static void Inspect()
    {
        var root = Root();
        Directory.CreateDirectory(Output);
        var stage = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        try
        {
            var clone = UnityEngine.Object.Instantiate(root);
            SceneManager.MoveGameObjectToScene(clone, stage);
            clone.name = root.name;
            WriteReport(clone, "source");
            var context = nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(clone, nadena.dev.ndmf.platform.AmbientPlatform.CurrentPlatform);
            if (!context.Successful) throw new InvalidDataException("NDMF failed to compile the Optimized avatar.");
            WriteReport(clone, "compiled");
        }
        finally { EditorSceneManager.CloseScene(stage, true); }
    }

    public static AvatarPerformanceStats WriteReport(GameObject avatar, string label) =>
        ShinanoOptimizedBundle.WriteReport(avatar, label);

    public static int Triangles(Mesh mesh) => ShinanoOpGeometry.Triangles(mesh);
}
