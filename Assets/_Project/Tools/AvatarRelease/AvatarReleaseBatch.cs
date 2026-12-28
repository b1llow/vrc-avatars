using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

[Serializable]
public sealed class AvatarReleaseEntry
{
    public string key, scene, root, blueprintId, name, description, cover;
    public bool createNew, replaceCover;
}

[Serializable]
public sealed class AvatarReleaseManifest
{
    public string run, profile;
    public AvatarReleaseEntry[] targets;
}

public enum AvatarReleaseBatchMode
{
    Plan, Test, Publish, VerifyPending, Prepare
}

internal sealed class AvatarReleaseBatchOperations
{
    public Action<AvatarReleaseTarget> Inspect = AvatarReleasePipeline.Inspect;
    public Func<AvatarReleaseTarget, Task> Test = AvatarReleasePipeline.TestAsync;
    public Func<AvatarReleaseTarget, Task<bool>> Prepare = AvatarReleasePipeline.PrepareAsync;
    public Func<AvatarReleaseTarget, Action<AvatarReleaseAttempt>, Task<AvatarReleaseAttempt>> Publish = AvatarReleasePipeline.PublishAsync;
    public Func<AvatarReleaseTarget, AvatarReleaseAttempt, Task<AvatarReleaseAttempt>> Verify = AvatarReleasePipeline.VerifyAsync;
    public Func<AvatarReleaseTarget, string> Fingerprint = AvatarReleaseBatch.Fingerprint;
}

public static class AvatarReleaseBatch
{
    public const string LocalManifest = "UserSettings/AvatarReleaseBatch.json";
    private const string StateRoot = "Builds/AvatarRelease";
    private static readonly Dictionary<string, Func<AvatarReleaseEntry, AvatarReleaseTarget>> Profiles =
        new Dictionary<string, Func<AvatarReleaseEntry, AvatarReleaseTarget>>(StringComparer.Ordinal)
        {
            ["prepared"] = e => new AvatarReleaseTarget
            {
                Key = e.key, ScenePath = e.scene, RootName = e.root, BlueprintId = e.blueprintId,
                Name = e.name, Description = e.description, CoverPath = e.cover,
                CreateNew = e.createNew, ReplaceCover = e.replaceCover
            }
        };
    private static readonly JsonSerializerSettings JsonSettings =
        new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error };
    private static readonly Dictionary<string, string> MovedScenes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static bool busy;

    private sealed class EntryState
    {
        public string key, scene, root, blueprintId, testedFingerprint;
        public AvatarReleaseAttempt attempt;
        public bool verified, preparedForUpload;
    }

    private sealed class RunState
    {
        public string manifestHash;
        public EntryState[] targets;
    }

    public static void RegisterProfile(string name, Func<AvatarReleaseEntry, AvatarReleaseTarget> factory)
    {
        Profiles.Add(name, factory ?? throw new ArgumentNullException(nameof(factory)));
    }

    // The owning profiles identify moved scenes. Never guess from a filename or a blueprint.
    internal static void RegisterSceneMove(string previous, string current) => MovedScenes.Add(previous, current);

    private static string SceneIdentity(string path) =>
        path != null && MovedScenes.TryGetValue(path, out string current) ? current : path;

    private static string CurrentScene(string path)
    {
        string current = SceneIdentity(path);
        if (path != current && File.Exists(path))
            throw new InvalidDataException("An old scene still exists at " + path + ". Check it before using " + current);
        return current;
    }

    [MenuItem("Tools/Avatar Release/1. Plan Batch")]
    private static void Plan() => RunMenu(AvatarReleaseBatchMode.Plan);
    [MenuItem("Tools/Avatar Release/2. Test Batch Locally")]
    private static void Test() => RunMenu(AvatarReleaseBatchMode.Test);
    [MenuItem("Tools/Avatar Release/2. Prepare Batch for Publish")]
    private static void Prepare() => RunMenu(AvatarReleaseBatchMode.Prepare);
    [MenuItem("Tools/Avatar Release/3. Publish or Resume Batch")]
    private static void Publish() => RunMenu(AvatarReleaseBatchMode.Publish);
    [MenuItem("Tools/Avatar Release/Verify Pending Uploads Only")]
    private static void Verify() => RunMenu(AvatarReleaseBatchMode.VerifyPending);

    private static async void RunMenu(AvatarReleaseBatchMode mode)
    {
        try { await RunAsync(LocalManifest, mode); }
        catch (Exception ex) { Debug.LogException(ex); }
    }

    public static Task RunAsync(string manifestPath, AvatarReleaseBatchMode mode) =>
        ExecuteAsync(manifestPath, mode, StateRoot, new AvatarReleaseBatchOperations());

    public static Task<string[]> PlanAsync(string manifestPath) =>
        ExecuteAsync(manifestPath, AvatarReleaseBatchMode.Plan, StateRoot, new AvatarReleaseBatchOperations());

    internal static async Task<string[]> ExecuteAsync(string manifestPath, AvatarReleaseBatchMode mode,
        string stateRoot, AvatarReleaseBatchOperations operations)
    {
        if (busy) throw new InvalidOperationException("Another avatar release batch is running.");
        if (!Enum.IsDefined(typeof(AvatarReleaseBatchMode), mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        busy = true;
        try
        {
            if (!File.Exists(manifestPath)) throw new FileNotFoundException("Supply the avatar release manifest.", manifestPath);
            var manifest = Read<AvatarReleaseManifest>(manifestPath);
            CheckToken(manifest.run, "run");
            if (manifest.targets == null || manifest.targets.Length == 0)
                throw new InvalidDataException("Select at least one avatar.");
            if (!Profiles.TryGetValue(manifest.profile ?? "", out var resolve))
                throw new InvalidDataException("Unknown avatar release profile: " + manifest.profile);

            // Preserve the digest of the original manifest. Resolve moved scenes only on the in-memory copy.
            var digest = Hash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(manifest)));
            var targets = new List<AvatarReleaseTarget>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in manifest.targets)
            {
                if (string.IsNullOrWhiteSpace(entry?.key) || entry.key.Any(char.IsControl))
                    throw new InvalidDataException("Supply a nonempty avatar key without control characters.");
                entry.scene = CurrentScene(entry.scene);
                var target = resolve(entry);
                AvatarReleasePipeline.ValidateTarget(target);
                if (target.Key != entry.key || !keys.Add(entry.key) ||
                    (!target.CreateNew && !ids.Add(target.BlueprintId)) ||
                    targets.Any(t => SameRoot(t.ScenePath, t.RootName, target.ScenePath, target.RootName)))
                    throw new InvalidDataException("Conflicting avatar key, blueprint or scene root: " + entry.key);
                target.Cache = new AvatarReleaseBundleCache(Path.Combine(stateRoot, manifest.run), targets.Count);
                targets.Add(target);
            }

            var statePath = Path.Combine(stateRoot, manifest.run, "state.json");
            var state = File.Exists(statePath) ? Read<RunState>(statePath) : new RunState
            {
                manifestHash = digest,
                targets = targets.Select(t => new EntryState
                {
                    key = t.Key, scene = t.ScenePath, root = t.RootName, blueprintId = t.BlueprintId
                }).ToArray()
            };
            if (state.manifestHash != digest || state.targets == null || state.targets.Length != targets.Count ||
                state.targets.Where((e, i) => e == null || e.key != targets[i].Key || CurrentScene(e.scene) != targets[i].ScenePath ||
                    e.root != targets[i].RootName || e.blueprintId != targets[i].BlueprintId).Any())
                throw new InvalidDataException("This run belongs to a different manifest. Restore its manifest to resume.");
            if (mode == AvatarReleaseBatchMode.Publish)
                CheckOtherRuns(stateRoot, statePath, targets);

            bool preparing = mode == AvatarReleaseBatchMode.Prepare || mode == AvatarReleaseBatchMode.Test;
            var summary = new string[targets.Count];
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                var entry = state.targets[i];
                string status = entry.verified ? $"REMOTE_VERIFIED {entry.attempt.BlueprintId} v{entry.attempt.VerifiedVersion}" :
                    entry.attempt != null ? "UPLOAD_PENDING" : entry.preparedForUpload ? "PREPARED" :
                    entry.testedFingerprint != null ? "LOCALLY_TESTED" : "UNTESTED";
                summary[i] = $"AVATAR_BATCH {manifest.run} {target.Key} {status} {target.ScenePath} {target.Name} " +
                    (target.CreateNew ? "CREATE PRIVATE" : target.BlueprintId) +
                    (target.ReplaceCover || target.CreateNew ? " replace cover" : " preserve cover");
                Debug.Log(summary[i]);
                if (entry.verified || mode == AvatarReleaseBatchMode.VerifyPending) continue;
                if (entry.attempt != null)
                {
                    if (preparing)
                        throw new InvalidOperationException("Resolve pending upload before rebuilding " + target.Key);
                    continue;
                }
                operations.Inspect(target);
            }

            for (int i = 0; i < targets.Count && mode != AvatarReleaseBatchMode.Plan; i++)
            {
                var target = targets[i];
                var entry = state.targets[i];
                if (entry.verified) continue;
                try
                {
                    if (preparing)
                    {
                        entry.testedFingerprint = null;
                        entry.preparedForUpload = false;
                        Save(statePath, state);
                        if (mode == AvatarReleaseBatchMode.Prepare)
                            entry.preparedForUpload = await operations.Prepare(target);
                        else
                            await operations.Test(target);
                        entry.testedFingerprint = operations.Fingerprint(target);
                        Save(statePath, state);
                        string evidence = entry.preparedForUpload ? "PUBLISH_BUILD_VERIFIED" : "LOCAL_VERIFIED";
                        Debug.Log($"AVATAR_BATCH {manifest.run} {target.Key} {evidence}");
                        continue;
                    }
                    if (entry.attempt != null)
                        entry.attempt = await operations.Verify(target, entry.attempt);
                    else if (mode == AvatarReleaseBatchMode.VerifyPending) continue;
                    else
                    {
                        entry.attempt = await operations.Publish(target, attempt =>
                        {
                            entry.attempt = attempt;
                            Save(statePath, state);
                        });
                    }
                    entry.verified = true;
                    Save(statePath, state);
                    Debug.Log($"AVATAR_BATCH {manifest.run} {target.Key} REMOTE_VERIFIED {entry.attempt.BlueprintId} v{entry.attempt.VerifiedVersion}");
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Batch {manifest.run} stopped at {target.Key} during {mode}.", ex);
                }
            }
            Debug.Log($"AVATAR_BATCH {manifest.run} {mode} COMPLETE");
            return summary;
        }
        finally { busy = false; }
    }

    internal static void CheckPendingBatch(AvatarReleaseTarget target) =>
        CheckOtherRuns(StateRoot, null, new List<AvatarReleaseTarget> { target });

    private static void CheckOtherRuns(string root, string current, List<AvatarReleaseTarget> targets)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.GetDirectories(root))
        {
            string path = Path.Combine(dir, "state.json");
            if (!File.Exists(path) || current != null && string.Equals(Path.GetFullPath(path),
                    Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)) continue;
            var other = Read<RunState>(path);
            foreach (var e in other.targets.Where(e => !e.verified && e.attempt != null))
            {
                // Compare identities only. A leftover file for an unrelated avatar cannot block this batch.
                string scene = SceneIdentity(e.scene);
                if (targets.Any(t => SameRoot(scene, e.root, t.ScenePath, t.RootName) ||
                    (!t.CreateNew && (t.BlueprintId == e.blueprintId || t.BlueprintId == e.attempt.BlueprintId))))
                    throw new InvalidOperationException("Resolve the pending upload in " + path + " before publishing " + e.key);
            }
        }
    }

    private static bool SameRoot(string scene, string root, string otherScene, string otherRoot) =>
        string.Equals(scene, otherScene, StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(otherRoot) || root == otherRoot);

    // Assets installed only on the build clone are not dependencies of the serialized scene.
    internal static Hash128 SceneHash(string path, IReadOnlyList<string> additionalAssets)
    {
        var hash = AssetDatabase.GetAssetDependencyHash(path);
        if (additionalAssets != null)
            foreach (string asset in additionalAssets) hash.Append(AssetDatabase.GetAssetDependencyHash(asset).ToString());
        return hash;
    }

    internal static string Fingerprint(AvatarReleaseTarget target)
    {
        var scene = SceneHash(target.ScenePath, target.AdditionalBuildAssets);
        string cover = string.IsNullOrEmpty(target.CoverPath) ? "" : Hash(File.ReadAllBytes(target.CoverPath));
        return scene + "|" + cover;
    }

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(bytes));
    }

    private static void CheckToken(string value, string field)
    {
        if (value == null || !Regex.IsMatch(value, @"\A[a-zA-Z0-9_-]{1,80}\z") ||
            Regex.IsMatch(value, @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase))
            throw new InvalidDataException("Invalid avatar release " + field + ": " + value);
    }

    private static T Read<T>(string path) where T : class =>
        JsonConvert.DeserializeObject<T>(File.ReadAllText(path), JsonSettings) ??
        throw new InvalidDataException("Expected a JSON object in " + path);

    private static void Save(string path, RunState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonConvert.SerializeObject(state, Formatting.Indented));
        if (File.Exists(path)) ReplaceJournal(tmp, path, File.Replace);
        else File.Move(tmp, path);
    }

    internal static void ReplaceJournal(string tmp, string path, Action<string, string, string> replace)
    {
        // On Windows the old journal can be briefly locked after a long SDK build.
        // Retry only the atomic replace. Never replay the SDK call or discard a checkpoint.
        byte[] previous = File.ReadAllBytes(path);
        byte[] pending = File.ReadAllBytes(tmp);
        for (int retry = 0; ; retry++)
        {
            try
            {
                replace(tmp, path, null);
                return;
            }
            catch (IOException) when (retry < 4)
            {
                System.Threading.Thread.Sleep(50 << retry);
                if (!File.ReadAllBytes(path).SequenceEqual(previous) || !File.ReadAllBytes(tmp).SequenceEqual(pending))
                    throw;
            }
        }
    }
}
