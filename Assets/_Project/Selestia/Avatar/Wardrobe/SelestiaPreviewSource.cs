using System;
using System.IO;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;

// Read the requested saved avatar independently of whichever authoring scenes are open.
// The historical combined wardrobe is the source for wardrobe controls, fit diagnostics and icons.
internal sealed class SelestiaPreviewSource : IDisposable
{
    private readonly Scene scene;
    internal VRCAvatarDescriptor Descriptor { get; }

    internal SelestiaPreviewSource(string path = SelestiaWardrobe.ScenePath)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Missing Selestia scene " + path, path);
        scene = EditorSceneManager.OpenPreviewScene(path);
        try { Descriptor = SelestiaOutfitVariants.Avatar(scene).GetComponent<VRCAvatarDescriptor>(); }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
    }
}
