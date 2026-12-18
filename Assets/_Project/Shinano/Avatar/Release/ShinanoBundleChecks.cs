using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using VRC;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase.Editor.Validation;
using VRC.SDKBase.Validation;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;

// Audits a Shinano Windows bundle: SDK size limits, the humanoid and menus, SPS sockets for NSFW builds and the
// outfit's own checks. The audit log and a copy of the bundle are written next to the destination.
internal static class ShinanoBundleChecks
{
    internal static void CheckBundle(string path, string destination, bool nsfw, Action<GameObject, StringBuilder> outfitChecks)
    {
        string directory = Path.GetDirectoryName(destination);
        Directory.CreateDirectory(directory);
        var log = new StringBuilder();
        try
        {
            var report = BuildReport.GetLatestReport();
            if (!report || report.summary.platform != BuildTarget.StandaloneWindows64 || report.packedAssets.Length == 0)
                throw new InvalidDataException("Missing Windows x64 bundle BuildReport.");
            bool tooLarge = ValidationEditorHelpers.CheckIfAssetBundleFileTooLarge(ContentType.Avatar, path, out int compressed, false);
            bool tooLargeExpanded = ValidationEditorHelpers.CheckIfUncompressedAssetBundleFileTooLarge(ContentType.Avatar, out int expanded, false);
            log.AppendLine($"Windows x64: {compressed} bytes compressed, {expanded} bytes expanded.");
            if (tooLarge || tooLargeExpanded || expanded <= 0 || compressed <= 0 || compressed != new FileInfo(path).Length)
                throw new InvalidDataException("Invalid Windows avatar size or SDK size limit exceeded.");

            var bundle = AssetBundle.LoadFromFile(path);
            if (!bundle) throw new InvalidDataException("Cannot open SDK asset bundle.");
            try
            {
                var prefab = bundle.GetAllAssetNames().Single(name => name.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
                var avatar = bundle.LoadAsset<GameObject>(prefab);
                if (!avatar) throw new InvalidDataException("Failed to load bundled avatar prefab.");
                log.AppendLine("Avatar: " + avatar.name + " (" + prefab + ")");
                var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
                if (!descriptor || !descriptor.expressionParameters || !descriptor.expressionsMenu)
                    throw new InvalidDataException("Missing avatar descriptor, expression parameters or menu.");
                CheckCoreStructure(avatar, descriptor, log);
                if (nsfw) ShinanoSpsChecks.CheckBundle(descriptor, log);
                else ShinanoSpsChecks.CheckAbsent(descriptor, log);
                outfitChecks?.Invoke(avatar, log);
                var stats = new AvatarPerformanceStats(false);
                AvatarPerformance.CalculatePerformanceStats(avatar.name, avatar, stats, false);
                log.AppendLine($"Windows rank={stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall)} " +
                    $"triangles={stats.polyCount} skinnedMeshes={stats.skinnedMeshCount} materials={stats.materialCount} bones={stats.boneCount}");
            }
            finally
            {
                bundle.Unload(true);
            }
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                log.AppendLine("SHA-256: " + BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant());
            if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(path), Path.GetFullPath(destination)))
            {
                var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(path, temporary);
                    if (File.Exists(destination)) File.Replace(temporary, destination, null);
                    else File.Move(temporary, destination);
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
            log.AppendLine("PASS");
        }
        catch (Exception e)
        {
            log.AppendLine("FAIL: " + e.Message);
            throw;
        }
        finally
        {
            File.WriteAllText(Path.Combine(directory, "bundle-audit.txt"), log.ToString());
        }
    }

    private static void CheckCoreStructure(GameObject avatar, VRCAvatarDescriptor descriptor, StringBuilder log)
    {
        var animator = avatar.GetComponent<Animator>();
        if (!animator || !animator.isHuman || !animator.GetBoneTransform(HumanBodyBones.Head) || !animator.GetBoneTransform(HumanBodyBones.Hips))
            throw new InvalidDataException("The built prefab has no valid humanoid skeleton.");

        bool IsActiveInPrefab(Transform node)
        {
            for (; node; node = node.parent)
                if (!node.gameObject.activeSelf) return false;
            return true;
        }

        var renderers = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(renderer => renderer.enabled && !renderer.forceRenderingOff && IsActiveInPrefab(renderer.transform))
            .ToArray();
        if (!renderers.Any(renderer => renderer.sharedMesh && renderer.sharedMesh.vertexCount > 0) ||
            renderers.Any(renderer => !renderer.sharedMesh))
            throw new InvalidDataException("The built prefab has a missing or empty visible skinned mesh.");
        if (renderers.SelectMany(renderer => renderer.sharedMaterials).Any(material =>
                material && (!material.shader || material.shader.name == "Hidden/InternalErrorShader")))
            throw new InvalidDataException("The built prefab has a broken shader.");

        var visited = new HashSet<VRCExpressionsMenu>();
        void Walk(VRCExpressionsMenu menu, string menuPath)
        {
            if (!menu || !visited.Add(menu)) return;
            if (menu.controls.Count > VRCExpressionsMenu.MAX_CONTROLS)
                throw new InvalidDataException("Too many controls on " + menuPath);
            foreach (var control in menu.controls)
                if (control.subMenu) Walk(control.subMenu, menuPath + "/" + control.name);
        }
        Walk(descriptor.expressionsMenu, "Menu");
        var bits = descriptor.expressionParameters.CalcTotalCost();
        if (bits > VRCExpressionParameters.MAX_PARAMETER_COST)
            throw new InvalidDataException($"Expression parameters exceed the VRChat budget ({bits} bits).");
        log.AppendLine($"VisibleRenderers={renderers.Length} Menus={visited.Count} SyncedBits={bits}");
    }
}
