using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

public static class AvatarReleaseCommandLine
{
    private const string Waiting = "AvatarRelease.WaitForCompilation";
    private static double readyAfter;
    internal static bool RightsConfirmed { get; private set; }

    // -executeMethod returns immediately. Unity's event loop must pump the SDK and async continuations.
    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Use RunAsync in an open Editor.");
        var args = Environment.GetCommandLineArgs();
        if (Has(args, "-quit"))
        {
            Debug.LogError("AVATAR_RELEASE_CLI_ERROR Omit -quit. The release command exits when its task completes.");
            EditorApplication.Exit(2);
            return;
        }
        // On a clean checkout some importers request another compilation after -executeMethod.
        // Keep only the preflight pending across a domain reload. Never replay an in-flight build.
        SessionState.SetFloat(Waiting, (float)EditorApplication.timeSinceStartup + 300);
        WaitForImport();
    }

    [InitializeOnLoadMethod]
    private static void WaitForImport()
    {
        if (!Application.isBatchMode || SessionState.GetFloat(Waiting, 0) == 0) return;
        readyAfter = EditorApplication.timeSinceStartup + 1;
        EditorApplication.update -= StartWhenReady;
        EditorApplication.update += StartWhenReady;
    }

    private static void StartWhenReady()
    {
        double now = EditorApplication.timeSinceStartup;
        if (EditorApplication.isCompiling || EditorApplication.isUpdating) readyAfter = now + 1;
        bool timeout = now > SessionState.GetFloat(Waiting, 0);
        if (!timeout && now < readyAfter) return;
        EditorApplication.update -= StartWhenReady;
        SessionState.EraseFloat(Waiting);
        if (timeout || EditorUtility.scriptCompilationFailed)
        {
            Debug.LogError("AVATAR_RELEASE_CLI_ERROR " + (timeout ? "Timed out waiting for import." : "Compilation failed."));
            EditorApplication.Exit(1);
            return;
        }
        Execute(Environment.GetCommandLineArgs());
    }

    private static async void Execute(string[] args)
    {
        int exitCode = 1;
        // A headless queue can close a scene while NDMF is still building its interactive render proxies.
        // Use the transient suspension counter when installed. The generic CLI also runs without NDMF.
        var previewDepth = Type.GetType("nadena.dev.ndmf.preview.NDMFPreview, nadena.dev.ndmf")?
            .GetProperty("DisablePreviewDepth");
        int? priorDepth = null;
        try
        {
            string path = Path.GetFullPath(Required(args, "-avatarReleaseManifest"));
            string modeName = Required(args, "-avatarReleaseMode");
            if (!Enum.GetNames(typeof(AvatarReleaseBatchMode)).Contains(modeName, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Choose Plan, Prepare, Test, Publish or VerifyPending.");
            var mode = (AvatarReleaseBatchMode)Enum.Parse(typeof(AvatarReleaseBatchMode), modeName, true);
            bool buildTests = Has(args, "-avatarReleaseBuildTests");
            if (buildTests && (mode != AvatarReleaseBatchMode.Prepare || Has(args, "-avatarReleaseConfirmRights")))
                throw new ArgumentException("Build tests only support Prepare without publishing.");
            RightsConfirmed = mode == AvatarReleaseBatchMode.Publish && Has(args, "-avatarReleaseConfirmRights");
            if (mode == AvatarReleaseBatchMode.Publish) AvatarReleasePipeline.RequireHeadlessPublishSupport();
            if (previewDepth?.GetValue(null) is int depth)
            {
                priorDepth = depth;
                previewDepth.SetValue(null, depth + 1);
            }
            Debug.Log("AVATAR_RELEASE_CLI_BEGIN " + mode);
            if (buildTests) await RunBuildTests(path);
            else await AvatarReleaseBatch.RunAsync(path, mode);
            Debug.Log("AVATAR_RELEASE_CLI_COMPLETE " + mode);
            exitCode = 0;
        }
        catch (Exception ex)
        {
            Debug.LogError("AVATAR_RELEASE_CLI_ERROR " + ex);
        }
        finally
        {
            RightsConfirmed = false;
            try
            {
                if (priorDepth.HasValue) previewDepth.SetValue(null, priorDepth.Value);
            }
            finally { EditorApplication.Exit(exitCode); }
        }
    }

    // One fresh, single-target manifest per case. Keep the Editor and imported Library warm,
    // but isolate failures and build journals from the normal resumable release queue.
    private static async Task RunBuildTests(string directory)
    {
        var cases = Directory.GetFiles(directory, "*.json").OrderBy(p => p, StringComparer.Ordinal).ToArray();
        if (cases.Length == 0) throw new InvalidDataException("No build tests selected.");
        string state = Path.Combine(directory, "state");
        if (Directory.Exists(state)) throw new InvalidDataException("Use a fresh build test directory.");
        var operations = new AvatarReleaseBatchOperations { Prepare = AvatarReleasePipeline.BuildTestAsync };
        int failed = 0;
        foreach (string manifest in cases)
        {
            string key = Path.GetFileNameWithoutExtension(manifest);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Debug.Log($"AVATAR_BUILD_TEST_BEGIN {key}");
            try
            {
                await AvatarReleaseBatch.ExecuteAsync(manifest, AvatarReleaseBatchMode.Prepare, state, operations);
                Debug.Log($"AVATAR_BUILD_TEST_PASS {key} {watch.ElapsedMilliseconds}");
            }
            catch (Exception ex)
            {
                failed++;
                Debug.LogWarning($"AVATAR_BUILD_TEST_FAIL {key} {watch.ElapsedMilliseconds}\n{ex}");
            }
        }
        if (failed > 0) throw new InvalidOperationException($"{failed} of {cases.Length} avatar builds failed.");
    }

    private static bool Has(string[] args, string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);

    private static string Required(string[] args, string flag)
    {
        int index = Array.FindIndex(args, s => string.Equals(s, flag, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 == args.Length || args[index + 1].StartsWith("-", StringComparison.Ordinal) ||
            args.Count(s => string.Equals(s, flag, StringComparison.OrdinalIgnoreCase)) != 1)
            throw new ArgumentException("Supply exactly one value for " + flag);
        return args[index + 1];
    }
}
