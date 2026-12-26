using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

// Own content lives under Assets/_Project. The other Assets folders are imported vendor content and stay unmodified.
internal static class ProjectPaths
{
    internal const string Root = "Assets/_Project";
    internal const string Common = Root + "/Common";

    // Creates every missing folder along an asset path such as Assets/_Project/Common/Flight.
    internal static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        int slash = path.LastIndexOf('/');
        if (slash < 0) throw new ArgumentException("Expected an asset folder: " + path, nameof(path));
        string parent = path.Substring(0, slash);
        EnsureFolder(parent);
        if (Directory.Exists(path))
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            if (AssetDatabase.IsValidFolder(path)) return;
        }
        AssetDatabase.CreateFolder(parent, path.Substring(slash + 1));
    }

    internal static void RequireSavedScenes(bool requirePaths, string action = "regenerating wardrobe modules")
    {
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded || AuthoringScenes.IsEditorPreview(scene)) continue;
            if (AuthoringScenes.HasUnsavedEdits(scene) || requirePaths && string.IsNullOrEmpty(scene.path))
                throw new InvalidOperationException("Save the open scenes before " + action + ": " + scene.name);
        }
    }

    // Replaces a scene asset with a prepared copy. The destination keeps its GUID, so references and the
    // blueprint-bearing scene identity survive. Other open authoring scenes stay loaded.
    internal static void PublishScene(string source, string destination, bool activate, string action = "regenerating wardrobe modules")
    {
        // Asset imports can run user and SDK callbacks while the scene is being generated.
        RequireSavedScenes(false, action);
        var previous = SceneManager.GetSceneByPath(destination);
        var active = SceneManager.GetActiveScene();
        bool wasOpen = previous.IsValid() && previous.isLoaded;
        bool wasActive = wasOpen && previous == active;
        var anchor = default(Scene);
        string candidate = destination + "." + Guid.NewGuid().ToString("N") + "~";
        string backup = candidate + ".backup~";
        bool created = false;
        try
        {
            if (File.Exists(destination))
            {
                // Atomic replacement preserves the scene GUID. Unity cannot SaveScene over another open scene.
                File.Copy(source, candidate);
                File.Replace(candidate, destination, backup);
                AssetDatabase.ImportAsset(destination, ImportAssetOptions.ForceSynchronousImport);
            }
            else if (!(created = AssetDatabase.CopyAsset(source, destination)))
                throw new IOException("Could not publish the prepared scene: " + destination);

            if (wasOpen || activate)
            {
                // Keep other authoring scenes alive. A temporary scene allows replacing the only open scene, too.
                if (wasOpen)
                {
                    if (AuthoringScenes.HasUnsavedEdits(previous, backup))
                        throw new InvalidOperationException("Save the open scenes before " + action + ": " + previous.name);
                    anchor = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    if (!EditorSceneManager.CloseScene(previous, true)) throw new IOException("Could not reload " + destination);
                }
                var published = EditorSceneManager.OpenScene(destination, OpenSceneMode.Additive);
                if (activate || wasActive) SceneManager.SetActiveScene(published);
                else if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active);
            }
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch
        {
            if (File.Exists(backup))
            {
                File.Replace(backup, destination, null);
                AssetDatabase.ImportAsset(destination, ImportAssetOptions.ForceSynchronousImport);
            }
            else if (created) AssetDatabase.DeleteAsset(destination);
            if (wasOpen && !SceneManager.GetSceneByPath(destination).isLoaded)
            {
                var restored = EditorSceneManager.OpenScene(destination, OpenSceneMode.Additive);
                if (wasActive) SceneManager.SetActiveScene(restored);
            }
            throw;
        }
        finally
        {
            if (anchor.IsValid() && anchor.isLoaded) EditorSceneManager.CloseScene(anchor, true);
            if (File.Exists(candidate)) File.Delete(candidate);
        }
    }
}
