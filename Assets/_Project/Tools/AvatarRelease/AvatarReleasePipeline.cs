using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.Api;

public sealed class AvatarReleaseTarget
{
    public string Key, ScenePath, RootName, BlueprintId, Name, Description, CoverPath;
    public string ExpectedAuthorId;
    public string[] ContentWarnings = Array.Empty<string>();
    public bool CreateNew, ReplaceCover;
    public Action<GameObject> ValidateSource;
    public Action<string> ValidateBundle;
    public Action<Texture2D> ValidateThumbnail;
    public Action<AvatarReleaseAttempt> AfterVerified;
    internal AvatarReleaseBundleCache Cache;
    internal IReadOnlyList<string> AdditionalBuildAssets;
}

[Serializable]
public sealed class AvatarReleaseAttempt
{
    public string BlueprintId, AuthorId, SuccessId, PreviousWindowsUrl, PreviousImageUrl;
    // Unused. Batch journals are read strictly, so older journals that recorded these still load.
    public string SourceFingerprint, UnboundFingerprint;
    public int PreviousVersion, VerifiedVersion;
}

public static class AvatarReleasePipeline
{
    private const string Windows = "standalonewindows";
    public const string HeadlessRightsStatement = "By clicking OK, I certify that I have the necessary rights to upload this content and that it will not infringe on any third-party legal or intellectual property rights.";
    private const string BatchConsentProperty = "ConfirmBatchUploadRights";
    public static bool IsBusy { get; private set; }

    internal sealed class ReusableBuilder
    {
        internal readonly Func<GameObject, string, Task<string>> Build;
        internal readonly Func<GameObject, string, int> Validate;
        internal readonly Func<GameObject, VRCAvatar, string, CancellationToken, string, Task> Upload;

        private ReusableBuilder(Func<GameObject, string, Task<string>> build, Func<GameObject, string, int> validate,
            Func<GameObject, VRCAvatar, string, CancellationToken, string, Task> upload)
        {
            Build = build;
            Validate = validate;
            Upload = upload;
        }

        internal static ReusableBuilder Bind(object builder)
        {
            var build = (Func<GameObject, string, Task<string>>)Delegate.CreateDelegate(
                typeof(Func<GameObject, string, Task<string>>), builder, "BuildForVerifiedUpload", false, false);
            var upload = (Func<GameObject, VRCAvatar, string, CancellationToken, string, Task>)Delegate.CreateDelegate(
                typeof(Func<GameObject, VRCAvatar, string, CancellationToken, string, Task>),
                builder, "BuildAndUpload", false, false);
            var method = builder.GetType().GetMethod("ValidateVerifiedUpload", BindingFlags.Public | BindingFlags.Static |
                BindingFlags.FlattenHierarchy, null, new[] { typeof(GameObject), typeof(string) }, null);
            if (build == null || upload == null || method?.ReturnType != typeof(int)) return null;
            var validate = (Func<GameObject, string, int>)method.CreateDelegate(typeof(Func<GameObject, string, int>));
            return new ReusableBuilder(build, validate, upload);
        }
    }

    public static void ValidateTarget(AvatarReleaseTarget target)
    {
        if (target == null || string.IsNullOrWhiteSpace(target.Key) || string.IsNullOrWhiteSpace(target.Name))
            throw new ArgumentException("An avatar key and remote name are required.");
        string scene = target.ScenePath;
        if (string.IsNullOrEmpty(scene) || !scene.StartsWith("Assets/", StringComparison.Ordinal) ||
            !scene.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) || scene.Contains("\\") ||
            scene.Split('/').Any(part => part == "." || part == ".." || part.Length == 0) ||
            !File.Exists(scene))
            throw new ArgumentException("Expected a prepared Unity scene under Assets: " + scene);
        if (target.CreateNew ? !string.IsNullOrEmpty(target.BlueprintId) : !IsBlueprint(target.BlueprintId))
            throw new ArgumentException("Choose an existing avtr_ blueprint or explicitly request creation for " + target.Key);
        if ((target.CreateNew || target.ReplaceCover || !string.IsNullOrEmpty(target.CoverPath)) && !File.Exists(target.CoverPath))
            throw new FileNotFoundException("Avatar cover is missing for " + target.Key, target.CoverPath);
    }

    private static bool IsBlueprint(string id) => id != null && id.StartsWith("avtr_", StringComparison.Ordinal) &&
        Guid.TryParseExact(id.Substring(5), "D", out var guid) && guid != Guid.Empty;

    public static void Inspect(AvatarReleaseTarget target)
    {
        ValidateTarget(target);
        var scene = EditorSceneManager.OpenPreviewScene(target.ScenePath);
        try { RequireIdentity(FindRoot(scene, target), target.BlueprintId); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static PipelineManager FindRoot(Scene scene, AvatarReleaseTarget target)
    {
        var roots = scene.GetRootGameObjects().Where(root => root.GetComponent<VRCAvatarDescriptor>() &&
            (string.IsNullOrEmpty(target.RootName) || root.name == target.RootName)).ToArray();
        if (roots.Length != 1 || !roots[0].TryGetComponent<PipelineManager>(out var manager))
            throw new InvalidOperationException("Expected one matching avatar root with a PipelineManager in " + target.ScenePath);
        return manager;
    }

    private static void RequireIdentity(PipelineManager manager, string id)
    {
        if (!manager || (manager.blueprintId ?? "") != (id ?? ""))
            throw new InvalidOperationException("The scene blueprint differs from the requested avatar.");
    }

    private static void RequireWindows()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
            EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            throw new InvalidOperationException($"Expected an idle Win64 editor. Target={EditorUserBuildSettings.activeBuildTarget}, " +
                                                $"compiling={EditorApplication.isCompiling}, play={EditorApplication.isPlayingOrWillChangePlaymode}.");
    }

    public static bool HasUnsavedEdits(Scene scene) => AuthoringScenes.HasUnsavedEdits(scene);

    public static bool IsEditorPreview(Scene scene) => AuthoringScenes.IsEditorPreview(scene);

    public static bool HasOtherAuthoringScenes(Scene active)
    {
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var scene = SceneManager.GetSceneAt(i);
            if (scene != active && !IsEditorPreview(scene)) return true;
        }
        return false;
    }

    private static PipelineManager Open(AvatarReleaseTarget target)
    {
        RequireWindows();
        var scene = SceneManager.GetActiveScene();
        if (scene.path != target.ScenePath || HasOtherAuthoringScenes(scene))
        {
            // Opening the target closes every other scene. Never discard unsaved edits.
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (!IsEditorPreview(SceneManager.GetSceneAt(i)) && HasUnsavedEdits(SceneManager.GetSceneAt(i)))
                    throw new InvalidOperationException("Save open scene edits before opening " + target.ScenePath);
            scene = EditorSceneManager.OpenScene(target.ScenePath);
        }
        return FindRoot(scene, target);
    }

    private static void SaveIdentity(PipelineManager manager)
    {
        EditorUtility.SetDirty(manager);
        if (PrefabUtility.IsPartOfPrefabInstance(manager))
            PrefabUtility.RecordPrefabInstancePropertyModifications(manager);
        var scene = manager.gameObject.scene;
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene))
            throw new IOException("Could not persist the blueprint in " + scene.path);
    }

    private static void PrepareLocalBuild(PipelineManager manager, bool fresh)
    {
        // The SDK exporter stamps these values on the source descriptor and saves the scene before bundling.
        // Do that before pinning the test input, including the first build after a Unity or SDK upgrade.
        var descriptor = manager.GetComponent<VRCAvatarDescriptor>();
        bool versionsChanged = descriptor.unityVersion != Application.unityVersion || descriptor.sdkVersion != VRC.Tools.SdkVersion;
        if (!versionsChanged && !(fresh && Application.isBatchMode))
            return;
        descriptor.unityVersion = Application.unityVersion;
        descriptor.sdkVersion = VRC.Tools.SdkVersion;
        EditorUtility.SetDirty(descriptor);
        if (PrefabUtility.IsPartOfPrefabInstance(descriptor))
            PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
        SaveIdentity(manager);
        AssetDatabase.ImportAsset(manager.gameObject.scene.path, ImportAssetOptions.ForceSynchronousImport);
    }

    internal static async Task<IVRCSdkAvatarBuilderApi> Builder(GameObject avatar)
    {
        if (Application.isBatchMode) EditorWindow.GetWindow<VRCSdkControlPanel>();
        else
        {
            Selection.activeGameObject = avatar;
            EditorApplication.ExecuteMenuItem("VRChat SDK/Show Control Panel");
        }
        await Task.Delay(1250);
        for (int i = 0; i < 240; i++)
        {
            if (VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder) && builder != null)
            {
                if (builder.BuildState == SdkBuildState.Building || builder.UploadState == SdkUploadState.Uploading)
                    throw new InvalidOperationException("The SDK already has a build or upload in progress.");
                // SelectAvatar starts an async UI refresh with a null visual root in batch mode.
                // The SDK build and upload methods receive the explicitly checked scene object.
                if (!Application.isBatchMode)
                {
                    // The dropdown can retain a destroyed descriptor after a scene change.
                    try { builder.SelectAvatar(avatar); }
                    catch (MissingReferenceException) { }
                }
                return builder;
            }
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Open the VRChat SDK Builder tab for this project.");
    }

    private static void Begin()
    {
        if (IsBusy) throw new InvalidOperationException("Another avatar release operation is active.");
        IsBusy = true;
    }

    // Optional public extension of the embedded SDK. Stock SDK installations still support local builds and the GUI.
    private static PropertyInfo BatchConsentInput() =>
        typeof(VRCCopyrightAgreement).GetProperty(BatchConsentProperty, BindingFlags.Public | BindingFlags.Static);

    public static void RequireHeadlessPublishSupport()
    {
        if (!Application.isBatchMode || !AvatarReleaseCommandLine.RightsConfirmed ||
            !Environment.GetCommandLineArgs().Contains("-avatarReleaseConfirmRights", StringComparer.Ordinal))
            throw new InvalidOperationException("Headless publishing requires the current CLI Publish invocation to confirm upload rights.");
        var input = BatchConsentInput();
        if (input?.PropertyType != typeof(Func<PipelineManager, string, string, bool>) ||
            input.GetGetMethod() == null || input.GetSetMethod() == null)
            throw new NotSupportedException("The SDK lacks the batch-copyright-input.patch hook for headless publishing. Close Unity and run python -m Tools.VpmPackages.restore.");
        if (input.GetValue(null) != null)
            throw new InvalidOperationException("Another SDK batch rights confirmation is active.");
        if (VRCCopyrightAgreement.AgreementText != HeadlessRightsStatement)
            throw new InvalidOperationException("The SDK rights statement changed. Review its current text before publishing.");
    }

    private static void Audit(AvatarReleaseTarget target, string bundle)
    {
        if (string.IsNullOrEmpty(bundle) || !File.Exists(bundle) || new FileInfo(bundle).Length == 0)
            throw new InvalidDataException("The VRChat SDK did not produce a Windows avatar bundle.");
        target.ValidateBundle?.Invoke(bundle);
    }

    // Test installs the SDK's client test bundle. Prepare audits a publish-mode build for subsequent use.
    public static Task TestAsync(AvatarReleaseTarget target) => RunLocalAsync(target, false);
    public static Task<bool> PrepareAsync(AvatarReleaseTarget target) => RunLocalAsync(target, true);
    internal static Task<bool> BuildTestAsync(AvatarReleaseTarget target) => RunLocalAsync(target, true, true);

    private static ReusableBuilder ReusableSdk(AvatarReleaseTarget target, IVRCSdkAvatarBuilderApi builder) =>
        target.Cache == null || target.CreateNew ? null : ReusableBuilder.Bind(builder);

    private static AvatarReleaseCachedBundle OpenAuditedBundle(AvatarReleaseTarget target, GameObject avatar,
        string fingerprint, ReusableBuilder sdk)
    {
        if (sdk == null) return null;
        var bundle = target.Cache.TryOpen(target, fingerprint);
        if (bundle == null) return null;
        try
        {
            if (sdk.Validate(avatar, bundle.Directory) <= 0) throw new InvalidDataException("Invalid SDK build size.");
            return bundle;
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException || ex is DirectoryNotFoundException)
        {
            bundle.Dispose();
            Debug.LogWarning("AVATAR_RELEASE_CACHE_REJECTED " + target.Key + " " + ex.Message);
            return null;
        }
        catch
        {
            bundle.Dispose();
            throw;
        }
    }

    private static async Task<bool> RunLocalAsync(AvatarReleaseTarget target, bool prepare, bool buildTest = false)
    {
        Begin();
        try
        {
            ValidateTarget(target);
            var manager = Open(target);
            RequireIdentity(manager, target.BlueprintId);
            PrepareLocalBuild(manager, target.CreateNew);
            var avatar = manager.gameObject;
            target.ValidateSource?.Invoke(avatar);
            var builder = await Builder(avatar);
            RequireWindows();
            RequireIdentity(manager, target.BlueprintId);
            if (prepare)
            {
                var sdk = ReusableSdk(target, builder);
                if (buildTest && sdk == null)
                    throw new InvalidOperationException("Build tests require a bound avatar and the verified-avatar-build SDK patch.");
                if (sdk != null)
                {
                    // The fingerprint only describes the saved scene. Unsaved edits are built but never cached.
                    bool cacheable = !HasUnsavedEdits(avatar.scene);
                    string fingerprint = AvatarReleaseBatch.Fingerprint(target);
                    using (var found = cacheable && !buildTest ? OpenAuditedBundle(target, avatar, fingerprint, sdk) : null)
                    {
                        if (found != null)
                        {
                            Debug.Log("AVATAR_RELEASE_PREPARE_REUSED " + target.Key);
                            return true;
                        }
                    }
                    string environment = AvatarReleaseBundleCache.EnvironmentFingerprint();
                    string staging = target.Cache.CreateStagingDirectory();
                    try
                    {
                        string built = await sdk.Build(avatar, staging);
                        string expected = Path.GetFullPath(Path.Combine(staging, "avatar.vrca"));
                        if (string.IsNullOrEmpty(built) || Path.GetFullPath(built) != expected)
                            throw new InvalidDataException("The SDK returned an unexpected publish bundle path.");
                        Audit(target, built);
                        if (sdk.Validate(avatar, staging) <= 0) throw new InvalidDataException("Invalid SDK build size.");
                        if (buildTest)
                        {
                            Debug.Log($"AVATAR_BUILD_TEST_BYTES {target.Key} {new FileInfo(built).Length}");
                            return true; // The finally block discards the package. CI never creates a release cache.
                        }
                        string changed = !cacheable ? "unsaved input" :
                            HasUnsavedEdits(avatar.scene) ? "unsaved changes during build" :
                            fingerprint != AvatarReleaseBatch.Fingerprint(target) ? "scene or cover changed" :
                            environment != AvatarReleaseBundleCache.EnvironmentFingerprint() ? "build environment changed" : null;
                        if (changed == null)
                        {
                            target.Cache.Store(target, fingerprint, staging);
                            Debug.Log("AVATAR_RELEASE_PREPARE_BUILT " + target.Key);
                        }
                        else Debug.Log("AVATAR_RELEASE_PREPARE_UNCACHED " + target.Key + " " + changed);
                        return true;
                    }
                    finally { target.Cache.DiscardStagingDirectory(staging); }
                }
                Debug.Log("AVATAR_RELEASE_PREPARE_LOCAL_TEST " + target.Key);
            }
            string original = manager.blueprintId;
            string path = null;
            void Built(object sender, string bundle) => path = bundle;
            builder.OnSdkBuildSuccess += Built;
            try { await builder.BuildAndTest(avatar); }
            finally
            {
                builder.OnSdkBuildSuccess -= Built;
                // BuildAndTest self-assigns an ID on an unbound scene. Never reuse it for publishing.
                if (manager && manager.blueprintId != original)
                {
                    manager.blueprintId = original;
                    SaveIdentity(manager);
                }
            }
            Audit(target, path);
            return false;
        }
        finally { IsBusy = false; }
    }

    public static async Task<AvatarReleaseAttempt> PublishAsync(AvatarReleaseTarget target, Action<AvatarReleaseAttempt> checkpoint)
    {
        Begin();
        try
        {
            if (checkpoint == null) throw new ArgumentNullException(nameof(checkpoint));
            if (Application.isBatchMode) RequireHeadlessPublishSupport();
            ValidateTarget(target);
            var manager = Open(target);
            RequireIdentity(manager, target.BlueprintId);
            var avatar = manager.gameObject;
            target.ValidateSource?.Invoke(avatar);
            var builder = await Builder(avatar);
            RequireWindows();
            RequireIdentity(manager, target.BlueprintId);
            // Unsaved edits are uploaded by a fresh build. Only a saved scene can match a prepared bundle.
            bool saved = !HasUnsavedEdits(avatar.scene);
            string fingerprint = AvatarReleaseBatch.Fingerprint(target);
            await AvatarReleaseAuthentication.EnsureAsync();
            if (!APIUser.IsLoggedIn || APIUser.CurrentUser == null || !APIUser.CurrentUser.canPublishAvatars)
                throw new InvalidOperationException("Sign into a VRChat SDK account with avatar publishing access.");
            string author = APIUser.CurrentUser.id;
            if (!string.IsNullOrEmpty(target.ExpectedAuthorId) && target.ExpectedAuthorId != author)
                throw new InvalidOperationException("Sign into the SDK account assigned to this avatar scene.");
            var metadata = target.CreateNew
                ? new VRCAvatar { Name = target.Name, Description = target.Description ?? "", ReleaseStatus = "private", Tags = target.ContentWarnings.ToList() }
                : await VRCApi.GetAvatar(target.BlueprintId, true);
            if (!target.CreateNew && (metadata.ID != target.BlueprintId || metadata.Name != target.Name ||
                metadata.AuthorId != author || metadata.ReleaseStatus != "private" || metadata.PendingUpload))
                throw new InvalidOperationException("The requested existing private avatar does not match its remote record.");
            var attempt = new AvatarReleaseAttempt
            {
                BlueprintId = target.BlueprintId, AuthorId = author, PreviousVersion = target.CreateNew ? -1 : metadata.Version,
                PreviousWindowsUrl = metadata.GetLatestAssetUrlForPlatform(Windows), PreviousImageUrl = metadata.ImageUrl
            };

            void CheckTarget(string blueprint)
            {
                RequireWindows();
                RequireIdentity(manager, blueprint);
                if (avatar.scene.path != target.ScenePath || APIUser.CurrentUser?.id != author)
                    throw new InvalidOperationException("The avatar scene or SDK account changed during this release.");
            }
            var reusable = ReusableSdk(target, builder);
            using var cached = saved ? OpenAuditedBundle(target, avatar, fingerprint, reusable) : null;
            // A matching receipt binds the Prepare-time audit to the exact leased bytes. The latest Unity
            // BuildReport here might describe another avatar in the batch.
            bool audited = cached != null;
            void Building(object sender, object sdkTarget)
            {
                if (sdkTarget as GameObject != avatar) throw new InvalidOperationException("Unexpected SDK build target.");
                if (!target.CreateNew) return;
                if (!IsBlueprint(manager.blueprintId)) throw new InvalidOperationException("The SDK did not reserve an avatar ID.");
                attempt.BlueprintId = manager.blueprintId;
                checkpoint(attempt);
                CheckTarget(attempt.BlueprintId);
                // Persist the newly reserved identity before any bundle is sent.
                SaveIdentity(manager);
            }
            void Built(object sender, string bundle)
            {
                CheckTarget(attempt.BlueprintId);
                Audit(target, bundle);
                audited = true;
            }
            void Uploading(object sender, EventArgs args)
            {
                if (!audited) throw new InvalidOperationException("The SDK bundle was not audited before upload.");
                CheckTarget(attempt.BlueprintId);
                checkpoint(attempt);
            }
            void Uploaded(object sender, string id)
            {
                RequireIdentity(manager, id);
                if (id != attempt.BlueprintId) throw new InvalidOperationException("Unexpected SDK upload success ID.");
                attempt.SuccessId = id;
                checkpoint(attempt);
            }

            CheckTarget(target.BlueprintId);
            bool ConfirmRights(PipelineManager candidate, string id, string text) =>
                Application.isBatchMode && AvatarReleaseCommandLine.RightsConfirmed && candidate == manager && manager &&
                avatar.scene.path == target.ScenePath && APIUser.CurrentUser?.id == author && text == HeadlessRightsStatement &&
                IsBlueprint(id) && id == manager.blueprintId && (target.CreateNew || id == target.BlueprintId);
            var consentInput = Application.isBatchMode ? BatchConsentInput() : null;
            consentInput?.SetValue(null, (Func<PipelineManager, string, string, bool>)ConfirmRights);
            builder.OnSdkBuildStart += Building;
            builder.OnSdkBuildSuccess += Built;
            builder.OnSdkUploadStart += Uploading;
            builder.OnSdkUploadSuccess += Uploaded;
            try
            {
                // The SDK reserves a remote record for new avatars before raising its first build event.
                if (target.CreateNew) checkpoint(attempt);
                string thumbnail = target.CreateNew || target.ReplaceCover ? target.CoverPath : null;
                Debug.Log((cached == null ? "AVATAR_RELEASE_PUBLISH_BUILD " : "AVATAR_RELEASE_PUBLISH_REUSED ") + target.Key);
                await UploadOrBuildAsync(reusable, cached?.Directory, avatar, metadata, thumbnail,
                    () => builder.BuildAndUpload(avatar, metadata, thumbnail));
            }
            finally
            {
                consentInput?.SetValue(null, null);
                builder.OnSdkBuildStart -= Building;
                builder.OnSdkBuildSuccess -= Built;
                builder.OnSdkUploadStart -= Uploading;
                builder.OnSdkUploadSuccess -= Uploaded;
                if (target.CreateNew && manager)
                {
                    // A rejected build may make the SDK clear its reservation again.
                    bool unrecordedId = IsBlueprint(manager.blueprintId) && string.IsNullOrEmpty(attempt.BlueprintId);
                    if (unrecordedId)
                    {
                        attempt.BlueprintId = manager.blueprintId;
                        checkpoint(attempt);
                    }
                    if (unrecordedId || manager.blueprintId != attempt.BlueprintId)
                        SaveIdentity(manager);
                }
            }
            return await Verify(target, attempt);
        }
        finally { IsBusy = false; }
    }

    // Once the SDK starts a cached upload, any exception must flow to the journal's recovery path.
    internal static Task UploadOrBuildAsync(ReusableBuilder sdk, string directory, GameObject avatar,
        VRCAvatar metadata, string thumbnailPath, Func<Task> buildAndUpload) =>
        directory == null ? buildAndUpload() : sdk.Upload(avatar, metadata, thumbnailPath, CancellationToken.None, directory);

    public static async Task<AvatarReleaseAttempt> VerifyAsync(AvatarReleaseTarget target, AvatarReleaseAttempt attempt)
    {
        Begin();
        try
        {
            ValidateTarget(target);
            return await Verify(target, attempt);
        }
        finally { IsBusy = false; }
    }

    private static void RequireReceipt(AvatarReleaseTarget target, AvatarReleaseAttempt attempt)
    {
        if (attempt == null || !IsBlueprint(attempt.BlueprintId) || attempt.SuccessId != attempt.BlueprintId ||
            string.IsNullOrEmpty(attempt.AuthorId) || (!target.CreateNew && attempt.BlueprintId != target.BlueprintId) ||
            (target.CreateNew ? attempt.PreviousVersion != -1 : attempt.PreviousVersion < 0))
            throw new InvalidOperationException("Missing matching SDK success evidence. Reconcile the pending attempt before retrying.");
    }

    internal static void ValidateRemote(AvatarReleaseTarget target, AvatarReleaseAttempt attempt, VRCAvatar remote)
    {
        RequireReceipt(target, attempt);
        string windowsUrl = remote.GetLatestAssetUrlForPlatform(Windows);
        if (remote.ID != attempt.BlueprintId || remote.AuthorId != attempt.AuthorId || remote.Name != target.Name ||
            remote.ReleaseStatus != "private" || remote.PendingUpload || remote.Version <= attempt.PreviousVersion ||
            string.IsNullOrEmpty(windowsUrl) || windowsUrl == attempt.PreviousWindowsUrl || string.IsNullOrEmpty(remote.ThumbnailImageUrl) ||
            (!target.CreateNew && !target.ReplaceCover && remote.ImageUrl != attempt.PreviousImageUrl))
            throw new InvalidOperationException("Remote identity, private visibility, Windows revision, package or thumbnail differs.");
    }

    // VRChat crops new covers to 800 x 600 before the service creates the compressed thumbnail.
    public static double CoverError(string path, Texture2D thumbnail)
    {
        var local = new Texture2D(2, 2, TextureFormat.RGB24, false);
        try
        {
            if (!local.LoadImage(File.ReadAllBytes(path)) || !thumbnail)
                throw new InvalidDataException("Could not decode the avatar cover or remote thumbnail.");
            float aspect = (float)local.width / local.height;
            const float cropAspect = 800f / 600f;
            float width = Mathf.Min(1f, cropAspect / aspect);
            float height = Mathf.Min(1f, aspect / cropAspect);
            double error = 0;
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                {
                    float u = (x + 0.5f) / 32, v = (y + 0.5f) / 32;
                    var original = local.GetPixelBilinear(0.5f + (u - 0.5f) * width, 0.5f + (v - 0.5f) * height);
                    var delta = original - thumbnail.GetPixelBilinear(u, v);
                    error += Mathf.Abs(delta.r) + Mathf.Abs(delta.g) + Mathf.Abs(delta.b);
                }
            return error / (32 * 32 * 3);
        }
        finally { UnityEngine.Object.DestroyImmediate(local); }
    }

    private static async Task<AvatarReleaseAttempt> Verify(AvatarReleaseTarget target, AvatarReleaseAttempt attempt)
    {
        RequireReceipt(target, attempt);
        await AvatarReleaseAuthentication.EnsureAsync();
        if (!APIUser.IsLoggedIn || APIUser.CurrentUser?.id != attempt.AuthorId)
            throw new InvalidOperationException("Verify using the SDK account recorded for this upload.");
        for (int i = 0; ; i++)
        {
            try
            {
                var remote = await VRCApi.GetAvatar(attempt.BlueprintId, true);
                ValidateRemote(target, attempt, remote);
                if (target.ValidateThumbnail != null || target.CreateNew || target.ReplaceCover)
                {
                    var thumbnail = await VRCApi.GetImage(remote.ThumbnailImageUrl, true);
                    try
                    {
                        if (target.ValidateThumbnail != null) target.ValidateThumbnail(thumbnail);
                        else if (CoverError(target.CoverPath, thumbnail) > 0.065)
                            throw new InvalidDataException("The published thumbnail differs from the selected cover.");
                    }
                    finally { if (thumbnail) UnityEngine.Object.DestroyImmediate(thumbnail); }
                }
                attempt.VerifiedVersion = remote.Version;
                break;
            }
            catch (Exception) when (i < 11) { await Task.Delay(2000); }
        }
        if (target.CreateNew || target.AfterVerified != null)
        {
            var manager = Open(target);
            if (target.CreateNew && string.IsNullOrEmpty(manager.blueprintId))
            {
                manager.blueprintId = attempt.BlueprintId;
                SaveIdentity(manager);
            }
            RequireIdentity(manager, attempt.BlueprintId);
            target.AfterVerified?.Invoke(attempt);
        }
        return attempt;
    }
}
