using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

// Compiles every scene that carries the RedNightWorks NadeSystem and fingerprints what NDMF produces, so the
// build-time NadeSystem pass can be compared against the output of the previously edited vendor files.
public static class SelestiaNadeSystemChecks
{
    private const string ReportPath = "Selestia-nade-validation.txt";

    private static StringBuilder report;
    private static int failures;

    // Optimized starts from an edited Nade-equipped source and strips the module from its build copy.
    private static IEnumerable<(string Path, string Root)> Targets()
    {
        yield return (SelestiaOutfitVariants.Main, SelestiaAvatars.For("Original").RootName);
        foreach (var item in SelestiaAvatars.All.Where(item => item.Has(AvatarModules.Nade)))
            yield return (item.ScenePath, item.RootName);
        foreach (var item in ShinanoDanzaiAvatars.All.Where(item => item.Has(AvatarModules.Nade) ||
                     item.CopyFrom?.Has(AvatarModules.Nade) == true))
            yield return (item.ScenePath, item.RootName);
    }

    [MenuItem("Selestia/Validate NadeSystem Build")]
    public static void Verify()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the NadeSystem check in Edit Mode.");
        report = new StringBuilder("Selestia NadeSystem build " +
                                   DateTime.UtcNow.ToString("u", CultureInfo.InvariantCulture) + "\n");
        failures = 0;
        int avatars = 0;
        try
        {
            Attempt("purchased NadeSystem prefab and controller are unmodified", ModularNadeModule.ValidateVendorFiles);
            var targets = Targets().ToArray();
            foreach (var group in targets.GroupBy(item => item.Path))
            {
                string path = group.Key;
                var scene = EditorSceneManager.OpenPreviewScene(path);
                try
                {
                    var roots = scene.GetRootGameObjects()
                        .SelectMany(root => root.GetComponentsInChildren<VRCAvatarDescriptor>(true))
                        .Select(descriptor => descriptor.gameObject)
                        .Where(root => root.transform.Cast<Transform>().Any(child => child.name == ModularNadeModule.ModuleName))
                        .ToArray();
                    var expected = group.Select(item => item.Root).OrderBy(name => name, StringComparer.Ordinal);
                    Check(expected.SequenceEqual(roots.Select(root => root.name).OrderBy(name => name, StringComparer.Ordinal)),
                        "Expected NadeSystem roots in " + path + ": " + string.Join(", ", expected) +
                        ". Found: " + string.Join(", ", roots.Select(root => root.name)));
                    foreach (var root in roots)
                    {
                        avatars++;
                        Inspect(path, root);
                    }
                }
                finally
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                    EditorUtility.UnloadUnusedAssetsImmediate();
                }
            }
            Check(avatars == targets.Length, "Expected " + targets.Length + " NadeSystem avatars, found " + avatars);
        }
        catch (Exception ex)
        {
            failures++;
            report.AppendLine("EXCEPTION " + ex);
        }
        finally
        {
            report.AppendLine(failures == 0
                ? "SELESTIA_NADE_BUILD_PASS avatars=" + avatars
                : "SELESTIA_NADE_BUILD_FAIL avatars=" + avatars + " failures=" + failures);
            File.WriteAllText(ReportPath, report.ToString());
        }
        if (failures != 0)
            throw new InvalidOperationException("NadeSystem build validation failed. See " + ReportPath);
        Debug.Log("SELESTIA_NADE_BUILD_PASS avatars=" + avatars);
    }

    private static void Inspect(string path, GameObject root)
    {
        string label = Label(path, root.name);
        var shinano = ShinanoDanzaiAvatars.All.SingleOrDefault(item => item.ScenePath == path && item.RootName == root.name);
        bool optimized = shinano?.Profile == ShinanoProfile.Optimized;
        bool prepared = shinano?.Profile == ShinanoProfile.Standard;
        if (optimized != (root.transform.Find(ShinanoOpBuild.Marker) != null))
            throw new InvalidDataException("Unexpected performance profile on " + label);
        string key = Path.GetFileNameWithoutExtension(path);
        bool tierOne = SelestiaNadeTier1.IsTierOne(key) && path == SelestiaOutfitVariants.ScenePath(key);
        if (tierOne || prepared)
        {
            Attempt("source " + label, () =>
            {
                if (tierOne) SelestiaNadeTier1.ValidateForRelease(key, root);
                else ShinanoAvatarComposer.CheckSource(shinano, root);
            });
        }

        // The legacy Triturbo quantizer attaches sub-assets directly to BuildContext.AssetContainer.
        // An in-memory NDMF pass has no such container. Isolate each build and delete its assets after inspection.
        string assetRoot = shinano == null ? null : ProjectPaths.Root + "/NadePreview-" + Guid.NewGuid().ToString("N");
        var stage = EditorSceneManager.NewPreviewScene();
        GameObject clone = null;
        try
        {
            Attempt("compiled " + label, () =>
            {
                var context = AvatarPreviewBuild.CompilePreview(root, stage, out clone, assetRoot: assetRoot);
                var descriptor = clone.GetComponent<VRCAvatarDescriptor>();
                var parameters = descriptor.expressionParameters;
                var fx = descriptor.baseAnimationLayers
                    .Where(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX)
                    .Select(layer => layer.animatorController as AnimatorController)
                    .SingleOrDefault();
                string fingerprint = Fingerprint(label, context, parameters, fx);
                report.AppendLine(fingerprint);
                Debug.Log(fingerprint);
                if (context.ErrorReport.Errors.Any(entry => entry.TheError.Severity >= ErrorSeverity.Error))
                    throw new InvalidDataException("NDMF reported a build error for " + label);
                if (parameters.CalcTotalCost() > VRCExpressionParameters.MAX_PARAMETER_COST)
                    throw new InvalidDataException("Synced parameter budget exceeded on " + label);
                if (optimized)
                {
                    if (parameters.FindParameter(ModularNadeModule.HandsVolume) != null)
                        throw new InvalidOperationException(label + " Optimized build kept " + ModularNadeModule.HandsVolume);
                }
                else
                {
                    ModularNadeModule.RequireCompiled(parameters, label);
                }
                if (prepared) ShinanoBasePlugins.ValidateCompiled(clone, shinano.Modules);
            });
        }
        finally
        {
            if (clone) Object.DestroyImmediate(clone);
            if (stage.IsValid()) EditorSceneManager.ClosePreviewScene(stage);
            if (assetRoot != null && AssetDatabase.IsValidFolder(assetRoot) && !AssetDatabase.DeleteAsset(assetRoot))
                throw new IOException("Could not clean up " + assetRoot);
            EditorUtility.UnloadUnusedAssetsImmediate();
        }
    }

    private static string Fingerprint(string label, BuildContext context, VRCExpressionParameters parameters,
        AnimatorController fx)
    {
        var volume = parameters.FindParameter(ModularNadeModule.HandsVolume);
        string volumeText = volume == null
            ? "absent"
            : string.Join("/", volume.bitWidth.ToString(CultureInfo.InvariantCulture),
                volume.flippedRepresentation.ToString(), Number(volume.defaultValue),
                volume.networkSynced ? "synced" : "local");
        var states = fx ? ModularNadeModule.StatePaths(fx).ToArray() : Array.Empty<KeyValuePair<string, AnimatorState>>();
        var scaling = states.Where(entry => entry.Value.name == ModularNadeModule.AudioScalingState).ToArray();
        string audioScaling = scaling.Length == 0 ? "absent"
            : scaling.All(entry => entry.Value.writeDefaultValues) ? "on" : "off";
        var errors = context.ErrorReport.Errors
            .Where(error => error.TheError.Severity >= ErrorSeverity.Error)
            .Select(error => (error.Plugin?.QualifiedName ?? "?") + "/" + (error.PassName ?? "?") + ":" +
                             (error.TheError is SimpleError simple ? simple.TitleKey : error.TheError.GetType().Name))
            .OrderBy(error => error, StringComparer.Ordinal)
            .ToArray();
        return "NADE " + label +
               " bits=" + parameters.CalcTotalCost().ToString(CultureInfo.InvariantCulture) +
               " volume=" + volumeText +
               " params=" + Digest(parameters.parameters.Select(ParameterRow)) +
               " fx=" + (fx ? Digest(FxRows(fx, states)) : "absent") +
               " fxWdOff=" + states.Count(entry => !entry.Value.writeDefaultValues).ToString(CultureInfo.InvariantCulture) +
               " audioScaling=" + audioScaling +
               " errors=" + (errors.Length == 0 ? "none" : string.Join(",", errors));
    }

    private static string ParameterRow(VRCExpressionParameters.Parameter parameter) =>
        string.Join("|", parameter.name, parameter.valueType.ToString(),
            parameter.bitWidth.ToString(CultureInfo.InvariantCulture), parameter.flippedRepresentation.ToString(),
            Number(parameter.defaultValue), parameter.saved.ToString(), parameter.networkSynced.ToString(),
            parameter.useCustomLerpDuration.ToString(), Number(parameter.customLerpDuration));

    private static IEnumerable<string> FxRows(AnimatorController fx, KeyValuePair<string, AnimatorState>[] states)
    {
        foreach (var layer in fx.layers)
            yield return "L|" + layer.name + "|" + layer.blendingMode + "|" + Number(layer.defaultWeight);
        foreach (var entry in states)
        {
            var motion = entry.Value.motion;
            yield return "S|" + entry.Key + "|" + entry.Value.writeDefaultValues + "|" +
                         (motion ? motion.GetType().Name + ":" + motion.name : "none");
        }
    }

    private static string Label(string path, string root) =>
        AssetDatabase.AssetPathToGUID(path) + ":" + Path.GetFileName(path) + " | " + root;

    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Digest(IEnumerable<string> rows)
    {
        using (var sha = SHA256.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", rows)));
            return string.Concat(hash.Take(8).Select(part => part.ToString("x2", CultureInfo.InvariantCulture)));
        }
    }

    private static void Attempt(string message, Action action)
    {
        try
        {
            action();
            Check(true, message);
        }
        catch (Exception ex)
        {
            Check(false, message + ": " + ex);
            Debug.LogError(message + ": " + ex.Message);
        }
    }

    private static void Check(bool pass, string message)
    {
        if (!pass) failures++;
        report.AppendLine((pass ? "PASS " : "FAIL ") + message);
    }
}
