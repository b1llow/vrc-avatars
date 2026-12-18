using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

// A failed composition must leave the previous scene's menu graph and controller intact.
internal sealed class SelestiaMenuUpdate : IDisposable
{
    private readonly string folder;
    private readonly Dictionary<string, byte[]> previous;
    private bool committed;

    internal SelestiaMenuUpdate(string folder)
    {
        this.folder = folder;
        ProjectPaths.EnsureFolder(folder);
        previous = Files().ToDictionary(path => path, File.ReadAllBytes);
        foreach (var path in previous.Keys)
            if (AssetDatabase.LoadAllAssetsAtPath(path).Any(asset => asset && EditorUtility.IsDirty(asset)))
                throw new InvalidOperationException("Save pending menu changes before regenerating " + path);
    }

    private IEnumerable<string> Files() => Directory.EnumerateFiles(folder)
        .Where(path => path.EndsWith(".asset", StringComparison.Ordinal) || path.EndsWith(".controller", StringComparison.Ordinal))
        .Select(path => path.Replace('\\', '/'));

    internal void Commit() => committed = true;

    public void Dispose()
    {
        if (committed) return;
        foreach (var path in Files().Except(previous.Keys).ToArray()) AssetDatabase.DeleteAsset(path);
        foreach (var pair in previous)
        {
            if (!File.Exists(pair.Key) || !File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value))
                File.WriteAllBytes(pair.Key, pair.Value);
            AssetDatabase.ImportAsset(pair.Key, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
