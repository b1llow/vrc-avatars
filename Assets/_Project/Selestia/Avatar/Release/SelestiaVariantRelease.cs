using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;

public static class SelestiaVariantRelease
{
    private const string SelectionFile = "UserSettings/SelestiaSelectedOutfit.txt";
    private static bool busy;

    private static string Selected() => File.Exists(SelectionFile) ? File.ReadAllText(SelectionFile).Trim() : "SuccubusSister";

    [MenuItem("Selestia/Outfit Variants/Prepare and Test Selected")]
    private static void TestSelected() => Test(Selected(), true);

    [MenuItem("Selestia/Outfit Variants/Test Prepared Scene")]
    private static void RetestSelected() => Test(Selected());

    [MenuItem("Selestia/Outfit Variants/Publish Tested Selection")]
    private static void PublishSelected() => Publish(Selected());

    [MenuItem("Selestia/Main Avatar/Test Windows Update")]
    private static void TestMainUpdate() => Test("Original", keepCover: true);

    [MenuItem("Selestia/Main Avatar/Publish Tested Windows Update")]
    private static void PublishMainUpdate() => Publish("Original", keepCover: true, verifyPublishBuild: true);

    [InitializeOnLoadMethod]
    private static void RegisterBatchProfile()
    {
        AvatarReleaseBatch.RegisterProfile("selestia", CreateBatchTarget);
        foreach (var avatar in SelestiaAvatars.All)
            AvatarReleaseBatch.RegisterSceneMove(ProjectPaths.Root + "/Avatars/Selestia/" + avatar.Key + "/" + avatar.Key + ".unity",
                avatar.ScenePath);
    }

    private static string FileFor(string key, string name) => Path.Combine(SelestiaOutfitVariants.Output(key), name);
    private static string Cover(string key) => FileFor(key, "cover.png");

    private sealed class SingleUpload
    {
        public bool createNew, keepCover;
        public string blueprintId;
        public AvatarReleaseAttempt attempt;
    }

    private static string PendingFile(string key) => FileFor(key, "pending-release.json");

    private static void Log(string key, string message)
    {
        Directory.CreateDirectory(SelestiaOutfitVariants.Output(key));
        File.AppendAllText(FileFor(key, "release.log"), DateTime.UtcNow.ToString("u") + " " + message + Environment.NewLine);
        Debug.Log("SELESTIA_VARIANT " + key + " " + message);
    }

    private static void CheckKey(string key)
    {
        if (string.IsNullOrEmpty(key) || !SelestiaOutfitVariants.Names.ContainsKey(key))
            throw new ArgumentException("Unknown Selestia outfit: " + key);
    }

    private static readonly string[] BuildAssets = SelestiaNostalgicRose.FabricPaths.Concat(SelestiaNostalgicRose.FlowerPaths)
        .Append(SelestiaFancyHair.Controller).Append(SelestiaFancyHair.Entry).ToArray();

    internal static Hash128 SceneHash(string key) => AvatarReleaseBatch.SceneHash(SelestiaOutfitVariants.ScenePath(key), BuildAssets);

    private static string Fingerprint(string key)
    {
        using var sha = SHA256.Create();
        return SceneHash(key) + "|" +
            Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(Cover(key))));
    }

    public static void PrepareUpdateCover(string key)
    {
        CheckKey(key);
        RequireIdle();
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
        try
        {
            SelestiaReleaseChecks.ValidateAndCover(SelestiaOutfitVariants.Avatar(scene), key, Cover(key), saveFaceReceipt: true);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static void RequireIdle()
    {
        if (busy || AvatarReleasePipeline.IsBusy)
            throw new InvalidOperationException("Another avatar release operation is active.");
    }

    private static void CheckIdentity(string key, string blueprintId, bool create)
    {
        if ((key == "Original") != (blueprintId == SelestiaOutfitVariants.MainId) ||
            key == "Original" && create)
            throw new InvalidOperationException("Unexpected main avatar identity for " + key);
        string path = FileFor(key, "identity.txt");
        if (!create && File.Exists(path) && File.ReadAllText(path).Trim() != blueprintId)
            throw new InvalidOperationException("Recorded outfit blueprint differs from the release target for " + key);
    }

    private static void CheckFreshIdentity(string key)
    {
        if (File.Exists(FileFor(key, "identity.txt")))
            throw new InvalidOperationException("Recover the recorded blueprint before creating " + key);
    }

    // Project conventions belong to this profile. The SDK runner also supports independent prepared scenes.
    public static AvatarReleaseTarget CreateBatchTarget(AvatarReleaseEntry entry)
    {
        CheckKey(entry.key);
        string key = entry.key;
        string scene = SelestiaOutfitVariants.ScenePath(key);
        string name = SelestiaOutfitVariants.Names[key];
        if ((!string.IsNullOrEmpty(entry.scene) && entry.scene != scene) ||
            (!string.IsNullOrEmpty(entry.name) && entry.name != name) ||
            (!string.IsNullOrEmpty(entry.root) && entry.root != "Selestia") ||
            (!string.IsNullOrEmpty(entry.cover) && !string.Equals(Path.GetFullPath(entry.cover), Cover(key), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Scene, avatar root, name or cover conflicts with the Selestia profile for " + key);
        CheckIdentity(key, entry.blueprintId, entry.createNew);
        var target = MakeTarget(key, entry.blueprintId, entry.createNew, entry.replaceCover, entry.description);
        var validate = target.ValidateSource;
        target.ValidateSource = avatar =>
        {
            if (File.Exists(PendingFile(key)))
                throw new InvalidOperationException("Resolve the pending single-avatar upload for " + key);
            validate(avatar);
        };
        return target;
    }

    private static AvatarReleaseTarget MakeTarget(string key, string blueprintId, bool create, bool replaceCover, string description)
    {
        string cover = Cover(key);
        double? thumbnailError = null;
        return new AvatarReleaseTarget
        {
            Key = key,
            ScenePath = SelestiaOutfitVariants.ScenePath(key),
            AdditionalBuildAssets = BuildAssets,
            RootName = "Selestia",
            BlueprintId = blueprintId,
            ExpectedAuthorId = AvatarReleaseBindings.RequireOwner(key, blueprintId, create),
            CreateNew = create,
            Name = SelestiaOutfitVariants.Names[key],
            Description = string.IsNullOrEmpty(description) ? "Private Selestia wardrobe" : description,
            ReplaceCover = replaceCover,
            CoverPath = create || replaceCover || File.Exists(cover) ? cover : null,
            ValidateSource = avatar =>
            {
                if (create) CheckFreshIdentity(key);
                if (SelestiaNadeTier1.IsTierOne(key))
                    SelestiaNadeTier1.ValidateForRelease(key, avatar);
                SelestiaReleaseChecks.ValidateAndCover(avatar, key, FileFor(key, "tested-preview.png"), saveFaceReceipt: true);
            },
            ValidateBundle = path => SelestiaVariantBundle.Check(key, path),
            ValidateThumbnail = thumbnail =>
            {
                if (File.Exists(cover))
                    thumbnailError = CheckThumbnail(key, thumbnail);
                Directory.CreateDirectory(SelestiaOutfitVariants.Output(key));
                File.WriteAllBytes(FileFor(key, "remote-thumbnail.png"), thumbnail.EncodeToPNG());
            },
            AfterVerified = attempt =>
            {
                File.WriteAllText(FileFor(key, "identity.txt"), attempt.BlueprintId);
                string evidence = "REMOTE_VERIFIED " + attempt.BlueprintId + " private Windows v" + attempt.VerifiedVersion;
                if (thumbnailError.HasValue)
                    evidence += " thumbnailError=" + thumbnailError.Value.ToString("F5", CultureInfo.InvariantCulture);
                File.WriteAllText(FileFor(key, "remote.txt"), evidence);
                Log(key, evidence);
            }
        };
    }

    private static AvatarReleaseTarget SingleTarget(string key, bool keepCover)
    {
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
        string blueprintId;
        try
        {
            blueprintId = SelestiaOutfitVariants.Avatar(scene).GetComponent<PipelineManager>().blueprintId;
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
        bool create = string.IsNullOrEmpty(blueprintId);
        if (create) CheckFreshIdentity(key);
        CheckIdentity(key, blueprintId, create);
        if (keepCover && !File.Exists(Cover(key)))
            throw new FileNotFoundException("Missing existing outfit cover.", Cover(key));
        return MakeTarget(key, blueprintId, create, !keepCover, null);
    }

    public static async void Test(string key, bool regenerate = false, bool keepCover = false) =>
        await TestAsync(key, regenerate, keepCover);

    public static async Task<bool> TestAsync(string key, bool regenerate = false, bool keepCover = false)
    {
        CheckKey(key);
        RequireIdle();
        busy = true;
        try
        {
            if (File.Exists(PendingFile(key)))
                throw new InvalidOperationException("Resolve the pending upload before rebuilding " + key);
            Log(key, "LOCAL_BEGIN");
            if (regenerate || !File.Exists(SelestiaOutfitVariants.ScenePath(key)))
                SelestiaOutfitVariants.Prepare(key);
            var target = SingleTarget(key, keepCover);
            var scene = EditorSceneManager.OpenPreviewScene(target.ScenePath);
            try
            {
                string preview = keepCover ? FileFor(key, "tested-preview.png") : Cover(key);
                SelestiaReleaseChecks.ValidateAndCover(SelestiaOutfitVariants.Avatar(scene), key, preview, saveFaceReceipt: true);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
            Log(key, "COVER_READY");
            target.ValidateSource = null;
            await AvatarReleasePipeline.TestAsync(target);
            File.WriteAllText(FileFor(key, "tested.txt"), Fingerprint(key));
            Log(key, "LOCAL_VERIFIED");
            return true;
        }
        catch (Exception ex)
        {
            Log(key, "LOCAL_ERROR " + ex);
            return false;
        }
        finally
        {
            busy = false;
        }
    }

    public static async void Publish(string key, bool keepCover = false, bool verifyPublishBuild = false) =>
        await PublishAsync(key, keepCover, verifyPublishBuild);

    public static async Task<bool> PublishAsync(string key, bool keepCover = false, bool verifyPublishBuild = false)
    {
        CheckKey(key);
        RequireIdle();
        busy = true;
        try
        {
            string pending = PendingFile(key);
            if (File.Exists(pending))
            {
                var receipt = JsonConvert.DeserializeObject<SingleUpload>(File.ReadAllText(pending));
                if (receipt?.attempt == null || receipt.keepCover != keepCover)
                    throw new InvalidOperationException("Use the original release settings to verify the pending upload.");
                var retry = MakeTarget(key, receipt.blueprintId, receipt.createNew, !keepCover, null);
                CheckIdentity(key, retry.BlueprintId, retry.CreateNew);
                await AvatarReleasePipeline.VerifyAsync(retry, receipt.attempt);
                File.Delete(pending);
                return true;
            }
            if (key == "Original")
                foreach (string legacy in new[] { "SuccubusSister", "NocturneClassmate" })
                    if (!File.Exists(FileFor(legacy, "remote.txt")))
                        throw new InvalidOperationException("Publish legacy outfit first: " + legacy);
            var target = SingleTarget(key, keepCover);
            AvatarReleaseBatch.CheckPendingBatch(target);
            if (keepCover && target.CreateNew)
                throw new InvalidOperationException("An existing avatar is required to keep its published cover.");
            if (verifyPublishBuild)
            {
                if (target.CreateNew || !File.Exists(Cover(key)))
                    throw new InvalidOperationException("This update requires an existing avatar and cover.");
                Log(key, "LOCAL_BEGIN");
            }
            else if (File.Exists(FileFor(key, "tested.txt")) && File.ReadAllText(FileFor(key, "tested.txt")) == Fingerprint(key))
            {
                // The local build already validated this exact scene and cover.
                target.ValidateSource = null;
            }
            target.ValidateBundle = path =>
            {
                SelestiaVariantBundle.Check(key, path);
                File.WriteAllText(FileFor(key, "tested.txt"), Fingerprint(key));
                Log(key, "LOCAL_VERIFIED");
            };
            var current = new SingleUpload
            {
                createNew = target.CreateNew, keepCover = keepCover, blueprintId = target.BlueprintId
            };
            Log(key, "UPLOAD_BEGIN");
            await AvatarReleasePipeline.PublishAsync(target, attempt =>
            {
                current.attempt = attempt;
                string temporary = pending + ".tmp";
                File.WriteAllText(temporary, JsonConvert.SerializeObject(current, Formatting.Indented));
                if (File.Exists(pending)) File.Replace(temporary, pending, null);
                else File.Move(temporary, pending);
                if (!string.IsNullOrEmpty(attempt.BlueprintId))
                    File.WriteAllText(FileFor(key, "identity.txt"), attempt.BlueprintId);
            });
            File.Delete(pending);
            return true;
        }
        catch (Exception ex)
        {
            Log(key, "UPLOAD_ERROR " + ex);
            return false;
        }
        finally
        {
            busy = false;
        }
    }

    private static double CheckThumbnail(string key, Texture2D thumbnail)
    {
        double distance = AvatarReleasePipeline.CoverError(Cover(key), thumbnail);
        var alternatives = SelestiaOutfitVariants.Names.Keys.Where(k => k != key && File.Exists(Cover(k)));
        if (distance > 0.065 || alternatives.Any(k => AvatarReleasePipeline.CoverError(Cover(k), thumbnail) + 0.0003 < distance))
            throw new InvalidOperationException("The published thumbnail does not match the outfit cover for " + key);
        return distance;
    }

}
