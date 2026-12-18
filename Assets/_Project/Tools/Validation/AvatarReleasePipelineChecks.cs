using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDKBase.Editor.Api;

public static class AvatarReleasePipelineChecks
{
    const string ProjectManifest = "UserSettings/AvatarRelease/selestia.json";

    [MenuItem("Tools/Avatar Release/Run Local Regression Checks")]
    public static void Run()
    {
        CheckRemoteReceipt();
        CheckBatch().GetAwaiter().GetResult();
        Debug.Log("AVATAR_RELEASE_LOCAL_CHECKS_PASS");
    }

    [MenuItem("Selestia/Outfit Variants/Check Batch Plan")]
    public static void CheckSelestiaPlan()
    {
        var manifest = JsonConvert.DeserializeObject<AvatarReleaseManifest>(File.ReadAllText(ProjectManifest));
        Require(manifest.targets.Length == SelestiaOutfitVariants.Names.Count &&
                manifest.targets.Select(target => target.key).ToHashSet().SetEquals(SelestiaOutfitVariants.Names.Keys),
                "The project plan must cover each configured outfit exactly once.");
        var setup = EditorSceneManager.GetSceneManagerSetup();
        string state = Path.Combine("Builds/AvatarRelease", manifest.run, "state.json");
        string previous = File.Exists(state) ? File.ReadAllText(state) : null;
        for (int i = 0; i < 2; i++)
            AvatarReleaseBatch.RunAsync(ProjectManifest, AvatarReleaseBatchMode.Plan).GetAwaiter().GetResult();
        Require(previous == (File.Exists(state) ? File.ReadAllText(state) : null), "Planning changed the batch journal.");
        var after = EditorSceneManager.GetSceneManagerSetup();
        Require(setup.Select(s => (s.path, s.isLoaded, s.isActive)).SequenceEqual(
            after.Select(s => (s.path, s.isLoaded, s.isActive))), "Planning changed the open scenes.");
        Debug.Log("AVATAR_RELEASE_SELESTIA_PLAN_PASS " + manifest.targets.Length);
    }

    static void CheckJournalReplacement(string folder)
    {
        string state = Path.Combine(folder, "checkpoint.json");
        string tmp = state + ".tmp";
        File.WriteAllText(state, "previous");
        File.WriteAllText(tmp, "pending");
        int attempts = 0;
        AvatarReleaseBatch.ReplaceJournal(tmp, state, (source, destination, backup) =>
        {
            if (++attempts == 1) throw new IOException("Transient replacement failure.");
            File.Replace(source, destination, backup);
        });
        Require(attempts == 2 && File.ReadAllText(state) == "pending" && !File.Exists(tmp),
            "A transient file lock lost the checkpoint.");
        File.WriteAllText(tmp, "next");
        attempts = 0;
        try
        {
            AvatarReleaseBatch.ReplaceJournal(tmp, state, (source, destination, backup) =>
            {
                attempts++;
                File.WriteAllText(destination, "changed");
                throw new IOException("Concurrent checkpoint.");
            });
            throw new InvalidOperationException("A changed journal was overwritten.");
        }
        catch (IOException)
        {
            Require(attempts == 1 && File.ReadAllText(state) == "changed" && File.ReadAllText(tmp) == "next",
                "Retrying replaced a concurrent checkpoint.");
        }
    }

    static async Task CheckBatch()
    {
        string path = Path.Combine(Path.GetTempPath(), "AvatarReleaseChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            CheckJournalReplacement(path);
            string manifestFile = Path.Combine(path, "plan.json");
            string stateRoot = Path.Combine(path, "journals");
            var calls = new List<string>();
            var local = new List<string>();
            bool interrupted = true;
            var operations = new AvatarReleaseBatchOperations
            {
                Inspect = target => { },
                Fingerprint = target => "prepared-" + target.Key,
                Test = target =>
                {
                    local.Add("test " + target.Key);
                    return Task.CompletedTask;
                },
                Prepare = target =>
                {
                    local.Add("prepare " + target.Key);
                    return Task.FromResult(target.Key != "third"); // Third uses the stock SDK local-test fallback.
                },
                Publish = (target, checkpoint) =>
                {
                    calls.Add("publish " + target.Key);
                    var attempt = new AvatarReleaseAttempt
                    {
                        BlueprintId = target.BlueprintId, AuthorId = "fixture", PreviousVersion = 4
                    };
                    checkpoint(attempt);
                    attempt.SuccessId = target.BlueprintId;
                    checkpoint(attempt);
                    if (interrupted && target.Key == "second")
                        throw new IOException("Simulated disconnect after upload acknowledgement.");
                    attempt.VerifiedVersion = 5;
                    return Task.FromResult(attempt);
                },
                Verify = (target, attempt) =>
                {
                    calls.Add("verify " + target.Key);
                    Require(attempt.SuccessId == target.BlueprintId && attempt.PreviousVersion == 4,
                        "The pending attempt lost its persisted SDK evidence.");
                    attempt.VerifiedVersion = 5;
                    return Task.FromResult(attempt);
                }
            };
            Task<string[]> RunBatch(AvatarReleaseBatchMode mode) =>
                AvatarReleaseBatch.ExecuteAsync(manifestFile, mode, stateRoot, operations);
            string scene = Directory.EnumerateFiles("Assets", "*.unity", SearchOption.AllDirectories)
                .First().Replace(Path.DirectorySeparatorChar, '/');
            AvatarReleaseEntry Entry(string key)
            {
                return new AvatarReleaseEntry
                {
                    key = key, scene = scene, root = key,
                    name = "Fixture " + key, blueprintId = "avtr_" + Guid.NewGuid().ToString("D")
                };
            }
            var first = Entry("first");
            var second = Entry("second");
            var third = Entry("third");
            const string previousScene = ProjectPaths.Root + "/Avatars/Selestia/Original/Original.unity";
            string currentScene = SelestiaOutfitVariants.ScenePath("Original");
            second.scene = previousScene;
            var manifest = new AvatarReleaseManifest { run = "checks", profile = "prepared" };
            void Write(params AvatarReleaseEntry[] targets)
            {
                manifest.targets = targets;
                File.WriteAllText(manifestFile, JsonConvert.SerializeObject(manifest));
            }
            Write();
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Plan), "empty batch");
            string id = second.blueprintId;
            second.blueprintId = null;
            Write(second);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Plan), "an unpinned update");
            second.createNew = true;
            Write(second);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Plan), "creation without a cover");
            second.cover = Path.Combine(path, "fixture-cover.png");
            File.WriteAllBytes(second.cover, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+iRZkAAAAASUVORK5CYII="));
            Write(second);
            await RunBatch(AvatarReleaseBatchMode.Plan);
            second.blueprintId = id;
            Write(second);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Plan), "creation with an existing identity");
            second.createNew = false;
            second.cover = null;
            second.blueprintId = first.blueprintId;
            Write(first, second);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Plan), "two writes to one blueprint");
            second.blueprintId = id;
            Write(first, second, third);
            var explicitFlags = await RunBatch(AvatarReleaseBatchMode.Plan);
            File.WriteAllText(manifestFile, JsonConvert.SerializeObject(manifest,
                new JsonSerializerSettings { DefaultValueHandling = DefaultValueHandling.Ignore }));
            var omittedFlags = await RunBatch(AvatarReleaseBatchMode.Plan);
            Require(explicitFlags.SequenceEqual(omittedFlags) && omittedFlags.All(row => row.EndsWith(" preserve cover")),
                "Omitting false creation and cover flags must preserve the same ordered update plan.");
            Require(!Directory.Exists(stateRoot) || !Directory.EnumerateFiles(stateRoot, "*", SearchOption.AllDirectories).Any(),
                "Planning left a journal behind.");
            await RunBatch(AvatarReleaseBatchMode.Prepare);
            var plan = await RunBatch(AvatarReleaseBatchMode.Plan);
            Require(plan[0].Contains(" PREPARED ") && plan[1].Contains(" PREPARED ") && plan[2].Contains(" LOCALLY_TESTED "),
                "The plan lost the difference between a publish-mode build and a local-test fallback.");
            await RunBatch(AvatarReleaseBatchMode.Test);
            Require((await RunBatch(AvatarReleaseBatchMode.Plan)).All(row => row.Contains(" LOCALLY_TESTED ")),
                "A local test left stale publish-mode evidence in the plan.");
            Require(local.SequenceEqual(new[] { "prepare first", "prepare second", "prepare third", "test first", "test second", "test third" }),
                "Prepare and Test dispatched the wrong local operation.");
            await RunBatch(AvatarReleaseBatchMode.Prepare);
            Require(calls.Count == 0, "A local build started an upload.");
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Publish), "simulated interrupted upload");
            Require(calls.SequenceEqual(new[] { "publish first", "publish second" }), "Publish continued past the failure.");
            // Simulate a journal written before the move. Planning must neither resend nor rewrite the pending entry.
            string journal = Path.Combine(stateRoot, manifest.run, "state.json");
            string prior = File.ReadAllText(journal).Replace(currentScene, previousScene);
            File.WriteAllText(journal, prior);
            var resumed = await RunBatch(AvatarReleaseBatchMode.Plan);
            Require(resumed[1].Contains(" UPLOAD_PENDING " + currentScene) && File.ReadAllText(journal) == prior,
                "Planning a moved scene lost or rewrote its pending state.");
            int beforeBlocked = local.Count;
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Prepare), "preparing an unresolved upload");
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Test), "retesting an unresolved upload");
            Require(local.Count == beforeBlocked, "A pending upload allowed a local rebuild.");
            interrupted = false;
            manifest.run = "moved-root";
            var sameRoot = Entry("second");
            sameRoot.scene = currentScene;
            Write(sameRoot);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Publish), "reusing a pending scene after a move");
            manifest.run = "attempt-two";
            Write(second);
            await RunBatch(AvatarReleaseBatchMode.Test);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Publish), "a second run for an unresolved avatar");
            Require(calls.Count == 2, "Another run sent the unresolved avatar a second time.");
            manifest.run = "checks";
            Write(first, second, third);
            await RunBatch(AvatarReleaseBatchMode.VerifyPending);
            Require(calls.SequenceEqual(new[] { "publish first", "publish second", "verify second" }),
                "Reconciling the unfinished upload sent another avatar.");
            await RunBatch(AvatarReleaseBatchMode.Publish);
            await RunBatch(AvatarReleaseBatchMode.Publish);
            int afterVerified = local.Count;
            await RunBatch(AvatarReleaseBatchMode.Prepare);
            await RunBatch(AvatarReleaseBatchMode.Test);
            Require(local.Count == afterVerified, "A verified target was built again.");
            Require(calls.SequenceEqual(new[] { "publish first", "publish second", "verify second", "publish third" }),
                "Resuming failed to publish exactly the remaining target.");
            first.blueprintId = "avtr_" + Guid.NewGuid().ToString("D");
            Write(first, second, third);
            await Reject(() => RunBatch(AvatarReleaseBatchMode.Publish), "retargeted journal");
            Require(calls.Count == 4, "Changing a journal's target made another SDK call.");
            manifest.run = "untested";
            Write(Entry("fourth"));
            await RunBatch(AvatarReleaseBatchMode.Publish);
            Require(calls.Count == 5 && calls[4] == "publish fourth", "Publishing required a prior local test.");
            await CheckBundleCache(path);
        }
        finally
        {
            Directory.Delete(path, true);
        }
    }

    private sealed class RecordingBuilder
    {
        public int uploads;
        public byte[] received;
        public bool fail;

        public Task<string> BuildForVerifiedUpload(GameObject target, string directory) =>
            throw new InvalidOperationException("The cache consumer requested another build.");

        public static int ValidateVerifiedUpload(GameObject target, string directory) => 1;

        public Task BuildAndUpload(GameObject target, VRCAvatar avatar, string thumbnail, CancellationToken cancellationToken,
            string directory)
        {
            uploads++;
            received = File.ReadAllBytes(Path.Combine(directory, "avatar.vrca"));
            return fail ? Task.FromException(new IOException("Fixture transfer stopped.")) : Task.CompletedTask;
        }
    }

    private static async Task CheckBundleCache(string path)
    {
        var target = new AvatarReleaseTarget
        {
            Key = "cache-check", RootName = "Avatar", ScenePath = "Assets/Avatar.unity",
            BlueprintId = "avtr_" + Guid.NewGuid().ToString("D")
        };
        const string fingerprint = "checked source and cover";
        var cache = new AvatarReleaseBundleCache(Path.Combine(path, "cache-check"), 0);
        byte[] original = { 8, 21, 15, 7 };
        string generation = cache.CreateStagingDirectory();
        string bundle = Path.Combine(generation, "avatar.vrca");
        File.WriteAllBytes(bundle, original);
        cache.Store(target, fingerprint, generation);

        var builder = new RecordingBuilder();
        var sdk = AvatarReleasePipeline.ReusableBuilder.Bind(builder);
        Require(sdk != null && AvatarReleasePipeline.ReusableBuilder.Bind(new object()) == null,
            "The adapter did not distinguish the reusable SDK from a stock SDK.");
        int builds = 0;
        Task BuildAndUpload()
        {
            builds++;
            return Task.CompletedTask;
        }
        async Task Dispatch()
        {
            using var lease = cache.TryOpen(target, fingerprint);
            await AvatarReleasePipeline.UploadOrBuildAsync(sdk, lease?.Directory, null, default, null, BuildAndUpload);
        }
        void RequireMiss(string value, string reason)
        {
            using var lease = cache.TryOpen(target, value);
            Require(lease == null, reason);
        }

        // An abandoned replacement leaves the previous completed generation available.
        string uncommitted = cache.CreateStagingDirectory();
        File.WriteAllBytes(Path.Combine(uncommitted, "avatar.vrca"), new byte[] { 5 });
        cache.DiscardStagingDirectory(uncommitted);
        await Dispatch();
        Require(builds == 0 && builder.uploads == 1 && original.SequenceEqual(builder.received),
            "A cache hit did not send the original bytes.");
        using (var lease = cache.TryOpen(target, fingerprint))
        {
            Require(lease != null, "Missing cached generation.");
            bool pinned = false;
            try { using var writer = File.Open(bundle, FileMode.Open, FileAccess.Write, FileShare.None); }
            catch (IOException) { pinned = true; }
            Require(pinned, "An open upload lease allowed the bundle to be overwritten.");
        }
        builder.fail = true;
        await Reject(Dispatch, "cached transport failure");
        Require(builds == 0 && builder.uploads == 2, "Failure during cached upload triggered a second transfer.");
        builder.fail = false;
        RequireMiss("different source", "The cache accepted a changed scene fingerprint.");
        string id = target.BlueprintId;
        target.BlueprintId = "avtr_" + Guid.NewGuid().ToString("D");
        RequireMiss(fingerprint, "The cache accepted the wrong blueprint.");
        target.BlueprintId = id;
        target.CreateNew = true;
        RequireMiss(fingerprint, "A first-time avatar creation reused an existing blueprint's package.");
        target.CreateNew = false;
        File.WriteAllBytes(bundle, new byte[] { 8, 21, 15, 6 }); // Same length, different SHA-256.
        await Dispatch();
        Require(builds == 1 && builder.uploads == 2, "A modified bundle reached the cached upload path.");
        File.Delete(bundle);
        RequireMiss(fingerprint, "The cache opened a missing bundle.");
        File.WriteAllBytes(bundle, original);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(generation), "current.json"), "{");
        RequireMiss(fingerprint, "A malformed cache receipt allowed reuse.");
    }

    static void CheckRemoteReceipt()
    {
        string id = "avtr_" + Guid.NewGuid().ToString("D");
        var target = new AvatarReleaseTarget { BlueprintId = id, Name = "Fixture" };
        var attempt = new AvatarReleaseAttempt
        {
            BlueprintId = id, SuccessId = id, AuthorId = "fixture", PreviousVersion = 4,
            PreviousWindowsUrl = "previous-bundle", PreviousImageUrl = "original-image"
        };
        var package = new VRCUnityPackage { Platform = "standalonewindows", UnityVersion = "6000.0.67f1", AssetUrl = "new-bundle" };
        var remote = new VRCAvatar
        {
            ID = id, AuthorId = "fixture", Name = target.Name, ReleaseStatus = "private", Version = 5,
            ImageUrl = "original-image", ThumbnailImageUrl = "thumbnail", UnityPackages = new List<VRCUnityPackage> { package }
        };
        AvatarReleasePipeline.ValidateRemote(target, attempt, remote);
        void Rejected(VRCAvatar candidate, string reason)
        {
            try { AvatarReleasePipeline.ValidateRemote(target, attempt, candidate); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Accepted invalid receipt: " + reason);
        }
        var invalid = remote; invalid.ID = "another-avatar"; Rejected(invalid, "identity");
        invalid = remote; invalid.AuthorId = "other"; Rejected(invalid, "owner");
        invalid = remote; invalid.Name = "Other"; Rejected(invalid, "name");
        invalid = remote; invalid.ReleaseStatus = "public"; Rejected(invalid, "visibility");
        invalid = remote; invalid.PendingUpload = true; Rejected(invalid, "pending upload");
        invalid = remote; invalid.Version = 4; Rejected(invalid, "unchanged revision");
        invalid = remote; invalid.ImageUrl = "different-image"; Rejected(invalid, "replaced original cover");
        invalid = remote; invalid.ThumbnailImageUrl = null; Rejected(invalid, "missing thumbnail");
        invalid = remote; invalid.UnityPackages = new List<VRCUnityPackage>(); Rejected(invalid, "missing Windows package");
        package.AssetUrl = attempt.PreviousWindowsUrl;
        invalid.UnityPackages.Add(package);
        Rejected(invalid, "only metadata changed");
        attempt.SuccessId = null;
        Rejected(remote, "missing SDK success evidence");
    }

    static async Task Reject(Func<Task> operation, string reason)
    {
        try { await operation(); }
        catch (Exception) { return; }
        throw new InvalidOperationException("Expected the pipeline to reject " + reason);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
