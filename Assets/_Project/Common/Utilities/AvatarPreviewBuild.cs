using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.ndmf;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Build only disposable clones. A caller that needs NDMF diagnostics can inspect the returned context.
internal static class AvatarPreviewBuild
{
    internal static BuildContext CompilePreview(GameObject source, Scene stage, out GameObject clone,
        Dictionary<Renderer, Renderer> rendererCopies = null, string assetRoot = null)
    {
        clone = Object.Instantiate(source, new InstantiateParameters { scene = stage });
        if (rendererCopies != null)
        {
            // Instantiate preserves component order. Keep the components themselves as MA can move and rename them.
            var authored = source.GetComponentsInChildren<Renderer>(true);
            var copies = clone.GetComponentsInChildren<Renderer>(true);
            if (copies.Length != authored.Length) throw new InvalidOperationException("Cloning changed the renderer list.");
            for (int i = 0; i < authored.Length; i++) rendererCopies.Add(authored[i], copies[i]);
        }
        return Process(clone, assetRoot);
    }

    internal static void RequireCompiled(GameObject clone)
    {
        var context = Process(clone, null);
        if (!context.Successful)
            throw new InvalidDataException("NDMF failed for " + clone.name + ": " + string.Join("\n",
                context.ErrorReport.Errors.Select(entry => entry.TheError)
                    .Where(error => error.Severity >= ErrorSeverity.Error).Select(error => error.ToMessage())));
    }

    private static BuildContext Process(GameObject clone, string assetRoot)
    {
        using (new OverrideTemporaryDirectoryScope(assetRoot))
            return AvatarProcessor.ProcessAvatar(clone, nadena.dev.ndmf.platform.AmbientPlatform.CurrentPlatform);
    }

    internal static Object SourceAsset(Object asset, IObjectRegistry registry)
    {
        return asset ? registry?.GetReference(asset, create: false)?.Object ?? asset : null;
    }
}
