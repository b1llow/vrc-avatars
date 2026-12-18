using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

internal sealed class AvatarReleaseCachedBundle : IDisposable
{
    public string Directory { get; }
    public string Environment { get; }
    private readonly FileStream bundle;

    public AvatarReleaseCachedBundle(string directory, string environment, FileStream bundle)
    {
        Directory = directory;
        Environment = environment;
        this.bundle = bundle;
    }

    public void Dispose() => bundle.Dispose();
}

internal sealed class AvatarReleaseBundleCache
{
    private sealed class Receipt
    {
        public int format;
        public string generation, key, scene, root, blueprint, fingerprint, environment, sha256;
    }

    private const int Format = 1;
    private readonly string directory;
    private string staging;
    private string Current => Path.Combine(directory, "current.json");

    public AvatarReleaseBundleCache(string runDirectory, int targetIndex)
    {
        directory = Path.GetFullPath(Path.Combine(runDirectory, "bundles", targetIndex.ToString(CultureInfo.InvariantCulture)));
    }

    public string CreateStagingDirectory()
    {
        if (staging != null) throw new InvalidOperationException("A bundle is already being prepared here.");
        staging = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        return staging;
    }

    public void DiscardStagingDirectory(string path)
    {
        if (path == null || path != staging) return;
        staging = null;
        RemoveGeneration(Path.GetFileName(path));
    }

    public void Store(AvatarReleaseTarget target, string fingerprint, string stagingDirectory)
    {
        if (staging == null || stagingDirectory != staging || target.CreateNew)
            throw new InvalidOperationException("Expected a prepared bundle for the current existing avatar.");
        using var bundle = File.OpenRead(Path.Combine(staging, "avatar.vrca"));
        var receipt = new Receipt
        {
            format = Format, generation = Path.GetFileName(staging), key = target.Key, scene = target.ScenePath,
            root = target.RootName, blueprint = target.BlueprintId, fingerprint = fingerprint,
            environment = EnvironmentFingerprint(), sha256 = Digest(bundle)
        };
        // Publish the pointer last. An interrupted replacement leaves either generation independently readable.
        string previous = ReadReceipt()?.generation;
        string temporary = Current + "." + receipt.generation + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(receipt, Formatting.Indented));
        if (File.Exists(Current)) File.Replace(temporary, Current, null);
        else File.Move(temporary, Current);
        staging = null;
        if (previous != receipt.generation) RemoveGeneration(previous);
    }

    public AvatarReleaseCachedBundle TryOpen(AvatarReleaseTarget target, string fingerprint)
    {
        if (target.CreateNew) return null;
        var receipt = ReadReceipt();
        if (receipt == null || receipt.format != Format || !Guid.TryParseExact(receipt.generation, "N", out _) ||
            receipt.key != target.Key || receipt.scene != target.ScenePath || receipt.root != target.RootName ||
            receipt.blueprint != target.BlueprintId || receipt.fingerprint != fingerprint ||
            receipt.environment != EnvironmentFingerprint()) return null;
        string generation = Path.Combine(directory, receipt.generation);
        FileStream bundle = null;
        try
        {
            bundle = File.OpenRead(Path.Combine(generation, "avatar.vrca"));
            if (receipt.sha256 != Digest(bundle)) return null;
            var result = new AvatarReleaseCachedBundle(generation, receipt.environment, bundle);
            bundle = null; // The caller holds the read lock through SDK upload.
            return result;
        }
        catch (IOException) { return null; }
        finally { bundle?.Dispose(); }
    }

    private Receipt ReadReceipt()
    {
        if (!File.Exists(Current)) return null;
        try { return JsonConvert.DeserializeObject<Receipt>(File.ReadAllText(Current)); }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }

    private void RemoveGeneration(string generation)
    {
        if (!Guid.TryParseExact(generation, "N", out _)) return;
        string path = Path.Combine(directory, generation);
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (IOException ex) { Debug.LogWarning("Could not remove the old avatar bundle: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { Debug.LogWarning("Could not remove the old avatar bundle: " + ex.Message); }
    }

    internal static string EnvironmentFingerprint()
    {
        var data = new StringBuilder();
        data.AppendLine(Application.unityVersion).AppendLine(EditorUserBuildSettings.activeBuildTarget.ToString())
            .AppendLine(QualitySettings.GetQualityLevel().ToString(CultureInfo.InvariantCulture))
            .AppendLine(SystemInfo.graphicsDeviceType.ToString());
        // Include build callbacks and project validators even when the scene never references their scripts.
        var files = Directory.EnumerateFiles("Library/ScriptAssemblies", "*.dll")
            .Concat(Directory.EnumerateFiles("ProjectSettings", "*", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles("Packages", "*.json"))
            .OrderBy(path => path, StringComparer.Ordinal);
        foreach (string path in files)
        {
            if (path.Replace('\\', '/') == "ProjectSettings/GraphicsSettings.asset" &&
                File.ReadLines(path).FirstOrDefault()?.StartsWith("%YAML", StringComparison.Ordinal) == true)
            {
                // The avatar exporter overrides these four fog settings for every build and restores them in memory.
                // Unity may flush the override to disk before it flushes the restoration.
                string settings = Regex.Replace(File.ReadAllText(path),
                    @"(?m)^(  m_Fog(?:Stripping|KeepLinear|KeepExp|KeepExp2):) [0-9]+", "$1 SDK");
                data.Append(path).Append('|').AppendLine(settings);
                continue;
            }
            using var file = File.OpenRead(path);
            data.Append(path).Append('|').AppendLine(Digest(file));
        }
        foreach (var plugin in PluginImporter.GetAllImporters().OrderBy(p => p.assetPath, StringComparer.Ordinal))
            data.Append(plugin.assetPath).Append('|').AppendLine(AssetDatabase.GetAssetDependencyHash(plugin.assetPath).ToString());
        using var encoded = new MemoryStream(Encoding.UTF8.GetBytes(data.ToString()));
        return Digest(encoded);
    }

    private static string Digest(Stream stream)
    {
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(stream));
    }
}
