using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

// Keep scene references stable across checkouts. The source model and its patch must agree.
internal static class FittedFaceMesh
{
    internal static ScriptableObject Metadata(string path) =>
        AssetDatabase.LoadAllAssetsAtPath(path).OfType<ScriptableObject>()
            .SingleOrDefault(item => item.GetType().Name == "MeshAssetMetadata");

    internal static Mesh Load(string path, Mesh original)
    {
        if (!original) throw new InvalidDataException("The base avatar has no face mesh.");
        var assets = AssetDatabase.LoadAllAssetsAtPath(path);
        var mesh = assets.OfType<Mesh>().SingleOrDefault(item => item.name == original.name);
        var metadata = Metadata(path);
        if (!mesh || mesh.vertexCount != original.vertexCount || !metadata)
            throw new InvalidDataException("Missing or incompatible face patch. Check Git LFS and the Triturbo add-on for " + path);
        using var info = new SerializedObject(metadata);
        var source = AssetDatabase.GetAssetPath(original);
        if (source != path)
        {
            using var sha = SHA256.Create();
            using var input = File.OpenRead(source);
            string digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            if (!string.Equals(info.FindProperty("m_Sha256")?.stringValue, digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The fitted face mesh does not match the imported model: " + source);
        }
        return mesh;
    }
}
