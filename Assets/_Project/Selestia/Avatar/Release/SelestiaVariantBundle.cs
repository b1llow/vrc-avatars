using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Editor.Validation;
using VRC.SDKBase.Validation;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;

public static class SelestiaVariantBundle
{
    // Run immediately after SDK Build/BuildAndTest, before another Unity bundle is built.
    public static void Check(string key, string buildPath)
    {
        var definition = SelestiaAvatars.For(key);
        var garments = definition.Outfits.Select(fit => fit.Key).ToHashSet();
        if (!File.Exists(buildPath)) throw new FileNotFoundException("Missing SDK bundle", buildPath);
        string directory = SelestiaOutfitVariants.Output(key);
        Directory.CreateDirectory(directory);
        var evidence = new StringBuilder();
        var failures = new List<string>();
        evidence.AppendLine("Outfit: " + key);
        try
        {
            var report = BuildReport.GetLatestReport();
            if (!report || report.summary.platform != BuildTarget.StandaloneWindows64 || report.packedAssets.Length == 0)
                throw new InvalidDataException("Missing current Windows asset bundle BuildReport.");
            var packed = report.packedAssets.SelectMany(file => file.contents)
                .GroupBy(asset => (asset.sourceAssetPath ?? "").Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(asset => (long)asset.packedSize), StringComparer.OrdinalIgnoreCase);
            bool oversized = ValidationEditorHelpers.CheckIfAssetBundleFileTooLarge(ContentType.Avatar, buildPath, out int compressed, false);
            bool overExpanded = ValidationEditorHelpers.CheckIfUncompressedAssetBundleFileTooLarge(ContentType.Avatar, out int expanded, false);
            int downloadLimit = ValidationHelpers.GetAssetBundleSizeLimit(ContentType.Avatar, false);
            int unpackedLimit = ValidationHelpers.GetAssetBundleSizeLimit(ContentType.Avatar, false, false);
            evidence.AppendLine($"Windows bytes: {compressed}/{downloadLimit} compressed; {expanded}/{unpackedLimit} uncompressed");
            if (oversized || overExpanded || expanded <= 0 || compressed != new FileInfo(buildPath).Length)
                failures.Add("Windows download or uncompressed quota failed.");
            using (var stream = File.OpenRead(buildPath))
            using (var sha = SHA256.Create())
                evidence.AppendLine("Bundle SHA-256: " + BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant());

            var expectedFace = ExpectedFace(key);
            var bundle = AssetBundle.LoadFromFile(buildPath);
            if (!bundle) throw new InvalidDataException("Could not inspect the SDK asset bundle.");
            try
            {
                string prefab = bundle.GetAllAssetNames().Single(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
                evidence.AppendLine("Built prefab: " + prefab);
                if (!packed.ContainsKey(prefab))
                    failures.Add("BuildReport does not identify the prefab inside this avatar bundle.");
                var avatar = bundle.LoadAsset<GameObject>(prefab);
                if (!avatar) throw new InvalidDataException("Could not inspect the built avatar prefab.");
                evidence.AppendLine(SelestiaShadowLilyMipStreaming.ValidateBundle(avatar, key));
                ReportPerformance(avatar, evidence);
                if (avatar.GetComponent<VRCAvatarDescriptor>().expressionParameters.FindParameter(SelestiaHairSetup.Lavender) != null)
                {
                    SelestiaHairStyleMenuChecks.Check(avatar);
                    evidence.AppendLine("Hairstyle palette entry, color selection, return and saved color recall passed.");
                }
                CheckExportedFace(avatar, expectedFace, evidence);
                var retiredAssets = packed.Keys.Where(path => path.StartsWith("Assets/FacialTracking/", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (retiredAssets.Length != 0)
                    failures.Add("Retired facial-tracking assets in the bundle: " + string.Join(", ", retiredAssets));
                var renderers = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                // Selestia's hair accessory legitimately uses the stock costume atlas. The
                // shared base FBX may also contain stock clothing meshes as subassets.
                var stock = renderers.Where(r => r.name.StartsWith("Selestia_costume_", StringComparison.Ordinal) ||
                    r.name.StartsWith("Selestia_underwear_", StringComparison.Ordinal)).Select(r => r.name).ToArray();
                evidence.AppendLine("Stock outfit renderers: " + string.Join(", ", stock));
                if (definition.IncludesStock != (stock.Length > 0))
                    failures.Add("Stock clothing renderer presence does not match this variant.");
            }
            finally { bundle.Unload(true); }
            foreach (var vendor in SelestiaOutfitVariants.VendorFolders)
            {
                var owned = packed.Where(p => p.Key.StartsWith(vendor.Value, StringComparison.OrdinalIgnoreCase)).ToArray();
                evidence.AppendLine($"{vendor.Key}: {owned.Length} asset paths, {owned.Sum(p => p.Value)} packed bytes");
                if (garments.Contains(vendor.Key) && owned.Length == 0) failures.Add("Missing selected outfit assets: " + vendor.Key);
                if (!garments.Contains(vendor.Key) && owned.Length > 0)
                    failures.Add("Assets for another outfit: " + string.Join(", ", owned.Select(p => p.Key)));
            }
            if (!garments.Contains("NocturneClassmate") && packed.Keys.Any(p => p.StartsWith(SelestiaNocturneFit.Folder + "/Materials/", StringComparison.OrdinalIgnoreCase)))
                failures.Add("Private Nocturne materials are packaged in another outfit.");
            void CheckAssets(string folder, bool expected)
            {
                bool included = packed.Keys.Any(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
                if (included != expected) failures.Add((expected ? "Missing" : "Unexpected") + " asset folder in " + key + " bundle: " + folder);
            }
            CheckAssets("Assets/#LookVook/Fancy_Hair/", definition.Hairstyles.Contains(SelestiaHairstyle.Fancy));
            CheckAssets(SelestiaHushHair.Source + "/", definition.Hairstyles.Contains(SelestiaHairstyle.Hush));
            foreach (string path in new[] { "Assets/iNoRi/oishii_hada/", "Assets/!!!!Miu/ReaSkin/", "Assets/Miu/SexyH_skin/" })
                CheckAssets(path, definition.Has(AvatarModules.Skins));
            evidence.AppendLine("Packed source assets (bytes and source asset path):");
            foreach (var asset in packed.OrderByDescending(p => p.Value)) evidence.AppendLine(asset.Value + "\t" + asset.Key);
            if (failures.Count != 0) throw new InvalidDataException(string.Join("\n", failures));
            evidence.AppendLine("PASS");
        }
        catch (Exception error)
        {
            evidence.AppendLine("FAIL: " + error.Message);
            throw;
        }
        finally { File.WriteAllText(Path.Combine(directory, "bundle-audit.txt"), evidence.ToString()); }
    }

    private static string FaceReceipt(GameObject source, string key, out string sourceId, out bool tracking, out Mesh authored)
    {
        var scene = SelestiaOutfitVariants.ScenePath(key);
        var face = source.GetComponent<VRCAvatarDescriptor>().VisemeSkinnedMesh;
        var original = face ? face.sharedMesh : null;
        tracking = SelestiaFaceTracking.HasTriturboAddon(source);
        if (source.scene.path != scene || !original || AssetDatabase.GetAssetPath(original) != SelestiaFixedStockOutfit.StockModel)
            throw new InvalidDataException($"{key}'s scene face does not resolve to the stock Selestia FBX.");
        authored = original;
        if (tracking)
        {
            // The vendor stores the patched mesh in a build-time component override. Its
            // resolver validates that override against the same renderer used by the build.
            var resolver = Type.GetType("Triturbo.FaceTrackingFramework.ComponentMeshResolver, triturbo.ftframework.edtor", true);
            var effective = (Mesh)resolver.GetMethod("GetMesh").Invoke(null, new object[] { face });
            if (!effective || effective == original || SelestiaFaceAudit.TrackingShapes.Any(name => effective.GetBlendShapeIndex(name) < 0))
                throw new InvalidDataException($"{key} has an incomplete face mesh override.");
            authored = effective;
        }
        if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(authored, out string guid, out long localId))
            throw new InvalidDataException($"{key}'s authored face has no persistent source asset.");
        sourceId = guid + "/" + localId;
        // The scene dependency hash covers the source meshes and avatar components. Include the code
        // and settings that transform the mesh, independently of the SDK's temporary export settings.
        var names = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Select(a => a.name).ToHashSet();
        var modules = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && names.Contains(a.GetName().Name))
            .Select(a => a.ManifestModule.ModuleVersionId.ToString("N")).OrderBy(id => id, StringComparer.Ordinal);
        const string settings = "ProjectSettings/AvatarOptimizerSettings.asset";
        var environment = Hash128.Compute(string.Join("\n", modules) + "\n" + Application.unityVersion + "\n" +
            EditorUserBuildSettings.activeBuildTarget + "\n" +
            (File.Exists(settings) ? Convert.ToBase64String(File.ReadAllBytes(settings)) : "default"));
        return Path.Combine("Library", "SelestiaVariantFaces", key, AssetDatabase.GetAssetDependencyHash(scene) + "-" +
            environment + "-" + guid + "-" + localId + ".sha256");

    }

    internal static string ValidateFace(GameObject source, string key, VRCAvatarDescriptor compiled, IObjectRegistry registry, bool saveReceipt)
    {
        string receipt = FaceReceipt(source, key, out _, out bool tracking, out var authored);
        var mesh = compiled.VisemeSkinnedMesh?.sharedMesh;
        if (!mesh || AvatarPreviewBuild.SourceAsset(mesh, registry) != authored)
            throw new InvalidDataException($"The compiled viseme mesh does not resolve to the source mesh used by {key}.");
        string digest = FaceDigest(mesh, tracking);
        if (!saveReceipt) return digest;
        Directory.CreateDirectory(Path.GetDirectoryName(receipt));
        string temporary = Path.Combine(Path.GetDirectoryName(receipt), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, digest);
            if (File.Exists(receipt)) File.Replace(temporary, receipt, null);
            else File.Move(temporary, receipt);
        }
        finally { File.Delete(temporary); }
        return digest;
    }

    private static (string sourceId, string digest, bool tracking) ExpectedFace(string key)
    {
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
        try
        {
            var source = SelestiaOutfitVariants.Avatar(scene);
            string receipt = FaceReceipt(source, key, out string sourceId, out bool tracking, out _);
            string digest = File.Exists(receipt) ? File.ReadAllText(receipt) : null;
            if (digest?.Length == 64 && digest.All(Uri.IsHexDigit)) return (sourceId, digest, tracking);

            // Older tested.txt files have no face receipt. Rebuild from the saved source before loading the exported bundle.
            var stage = EditorSceneManager.NewPreviewScene();
            try
            {
                var context = AvatarPreviewBuild.CompilePreview(source, stage, out var clone);
                if (!context.Successful) throw new InvalidDataException("Could not verify the source face for " + key);
                digest = ValidateFace(source, key, clone.GetComponent<VRCAvatarDescriptor>(), context.ObjectRegistry, saveReceipt: true);
                return (sourceId, digest, tracking);
            }
            finally { EditorSceneManager.ClosePreviewScene(stage); }
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static void CheckExportedFace(GameObject avatar, (string sourceId, string digest, bool tracking) expected, StringBuilder evidence)
    {
        var mesh = avatar.GetComponent<VRCAvatarDescriptor>().VisemeSkinnedMesh.sharedMesh;
        string digest = FaceDigest(mesh, expected.tracking);
        if (digest != expected.digest)
            throw new InvalidDataException($"Exported face digest {digest} differs from the verified NDMF face {expected.digest}.");
        evidence.AppendLine($"Viseme mesh={mesh.name} vertices={mesh.vertexCount} blendShapes={mesh.blendShapeCount} " +
            $"sourceId={expected.sourceId} faceTracking={expected.tracking} geometrySHA256={digest}");
    }

    private static string FaceDigest(Mesh mesh, bool tracking)
    {
        var positions = mesh.vertices;
        var offsets = new Vector3[positions.Length];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(positions.Length);
        writer.Write(mesh.blendShapeCount);
        // Export may reorder vertices. Bind each facial offset to its neutral position before hashing.
        var shapes = new[] { "vrc.v_aa", "vrc.blink (3.0)", "mouth_ω" }.AsEnumerable();
        if (tracking) shapes = shapes.Concat(SelestiaFaceAudit.TrackingShapes);
        foreach (string name in shapes)
        {
            int shape = mesh.GetBlendShapeIndex(name);
            if (shape < 0 || mesh.GetBlendShapeFrameCount(shape) == 0)
                throw new InvalidDataException("Missing exported face morph " + name);
            int frame = mesh.GetBlendShapeFrameCount(shape) - 1;
            mesh.GetBlendShapeFrameVertices(shape, frame, offsets, null, null);
            if (!offsets.Any(v => v.sqrMagnitude > 0)) throw new InvalidDataException("Empty face morph " + name);
            writer.Write(name);
            writer.Write(mesh.GetBlendShapeFrameWeight(shape, frame));
            var indices = Enumerable.Range(0, positions.Length)
                .OrderBy(i => positions[i].x).ThenBy(i => positions[i].y).ThenBy(i => positions[i].z)
                .ThenBy(i => offsets[i].x).ThenBy(i => offsets[i].y).ThenBy(i => offsets[i].z);
            foreach (int i in indices)
            {
                Write(positions[i]);
                Write(offsets[i]);
            }
        }
        writer.Flush();
        stream.Position = 0;
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();

        void Write(Vector3 vector)
        {
            writer.Write(vector.x);
            writer.Write(vector.y);
            writer.Write(vector.z);
        }
    }

    public static int CountExportedFxLayers(GameObject avatar) => ExportedFxLayers(avatar).Length;

    private static string[] ExportedFxLayers(GameObject avatar)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var fx = descriptor.baseAnimationLayers.Single(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX);
        if (!fx.animatorController) throw new InvalidDataException("The built avatar is missing its FX controller.");
        var graph = PlayableGraph.Create("Count exported FX layers");
        try
        {
            var controller = AnimatorControllerPlayable.Create(graph, fx.animatorController);
            return Enumerable.Range(0, controller.GetLayerCount()).Select(i => controller.GetLayerName(i)).ToArray();
        }
        finally { graph.Destroy(); }
    }

    private static void ReportPerformance(GameObject avatar, StringBuilder evidence)
    {
        var stats = new AvatarPerformanceStats(false);
        AvatarPerformance.CalculatePerformanceStats(avatar.name, avatar, stats, false);
        var rank = stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall);
        evidence.AppendLine($"Windows SDK rank={rank} triangles={stats.polyCount} skinnedMeshes={stats.skinnedMeshCount} " +
            $"staticMeshes={stats.meshCount} materialSlots={stats.materialCount} bones={stats.boneCount} textureMB={stats.textureMegabytes}");
        evidence.AppendLine($"PhysBones={stats.physBone?.componentCount} affectedTransforms={stats.physBone?.transformCount} " +
            $"colliders={stats.physBone?.colliderCount} collisionChecks={stats.physBone?.collisionCheckCount} contacts={stats.contactCount}");
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        if (!descriptor || !descriptor.expressionParameters || !descriptor.expressionsMenu)
            throw new InvalidDataException("The built avatar is missing its expression parameters or menu.");
        // The SDK rebuilds FX after the preview. A failed gesture pass can leave a valid mesh and an
        // incomplete controller in the exported bundle, even when the preview passed.
        var layers = ExportedFxLayers(avatar);
        const string gesture = SelestiaDynamicExpressionSetup.GestureLayerPrefix;
        foreach (string name in new[] { gesture + "Left", gesture + "Right", SelestiaDynamicExpressionSetup.MouthTimingLayer,
                     SelestiaDynamicExpressionSetup.OwnershipLayer })
            if (!layers.Contains(name)) throw new InvalidDataException("Missing exported expression layer: " + name);
        evidence.AppendLine($"FX layers={layers.Length} expressionParameters={descriptor.expressionParameters.parameters.Length} " +
            $"syncedBits={descriptor.expressionParameters.CalcTotalCost()} rootMenuControls={descriptor.expressionsMenu.controls.Count} " +
            $"forwardedParameters={stats.forwardedParametersCount} faceTrackingOperations={stats.faceTrackingOperations}");
    }
}
