using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

// The Shinano base modules shared by every outfit: Avatar Settings with flight, NadeSystem and Fuka gestures, the
// Windows optimizers and the expression parameter fitting.
public static class ShinanoBasePlugins
{
    internal const string Prefab = "Assets/Shinano/Prefab/Shinano_kisekae.prefab";
    internal const string BodyRenderer = "Body_base";
    private const string Folder = ShinanoPaths.Base;
    private const string BaseTexturePath = "Assets/Shinano/";
    private const string MenuPath = Folder + "/Plugin Settings.asset";
    private const string MenuLabel = "Avatar Settings";
    private const string VariantParameters = Folder + "/Expression Parameters.asset";
    private const string CompactParameters = Folder + "/Compact Expression Parameters.asset";
    private const string NsfwParameters = Folder + "/NSFW Expression Parameters.asset";
    internal const string Gesture = "[CHS]F_ふかなでジェスチャー";
    private const string GesturePrefab =
        "Assets/FUKA/Addon/F_ふかなでジェスチャー/Prefab_Zh/Shinano/" + Gesture + ".prefab";

    internal const AvatarModules Standard = AvatarModules.Flight | AvatarModules.Nade | AvatarModules.Skins |
        AvatarModules.FaceTracking | AvatarModules.WindowsOptimization;

    public static void Apply(GameObject root) => Apply(root, Standard);

    internal static void Apply(GameObject root, AvatarModules modules)
    {
        if (!root.TryGetComponent<VRCAvatarDescriptor>(out var avatar))
            throw new InvalidOperationException("A Shinano avatar descriptor is required.");
        if (root.transform.Find(MenuLabel))
        {
            Validate(root, modules);
            return;
        }
        ProjectPaths.EnsureFolder(Folder);
        var settings = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(MenuPath);
        if (!settings)
        {
            settings = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            AssetDatabase.CreateAsset(settings, MenuPath);
        }
        var item = ModularMenuBuilder.AssetSubmenu(root.transform, MenuLabel, settings);
        item.gameObject.AddComponent<ModularAvatarMenuInstaller>();
        if (modules.HasFlag(AvatarModules.Flight))
            ModularFlightModule.InstallRig(avatar, settings, ModularFlightModule.SharedAssetFolder);
        if (modules.HasFlag(AvatarModules.Nade)) ModularNadeModule.InstallModules(avatar, GesturePrefab, settings);
        if (modules.HasFlag(AvatarModules.WindowsOptimization))
        {
            var preserve = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Select(renderer => renderer.gameObject)
                .Concat(ModularFlightModule.RigObjects(root.transform))
                .Distinct().ToArray();
            ModularBuildOptimization.ApplyWindowsSettings(root, preserve, new[] { BaseTexturePath });
            ApplyOrdinaryOptimizationSettings(root);
        }
        Validate(root, modules);
    }

    // The Avatar Settings submenu that the base modules, hair, skins and outfits install into.
    internal static VRCExpressionsMenu SettingsMenu(GameObject root)
    {
        var item = root.transform.Find(MenuLabel)?.GetComponent<ModularAvatarMenuItem>();
        if (!item || !item.Control.subMenu)
            throw new InvalidOperationException("Install Shinano's Avatar Settings menu on " + root.name + " first.");
        return item.Control.subMenu;
    }

    internal static void ApplyLacSettings(GameObject root, bool optimized)
    {
        ModularBuildOptimization.ApplyLacProfile(root,
            optimized ? ModularBuildOptimization.QualityPreset : ModularBuildOptimization.HighQualityPreset,
            ModularBuildOptimization.LacOptions.ProcessMainTextures | ModularBuildOptimization.LacOptions.ProcessNormalMaps |
            ModularBuildOptimization.LacOptions.ProcessEmissionMaps |
            ModularBuildOptimization.LacOptions.SkipUnknownUncompressedTextures);
    }

    // The full texture profile of an ordinary (SFW) avatar.
    internal static void ApplyOrdinaryOptimizationSettings(GameObject root)
    {
        ApplyLacSettings(root, false);
        SetOrdinaryCoverage(root, true);
    }

    // Only used while making a new NSFW scene from a copy of the ordinary scene.
    internal static void RestoreNewNsfwCopySettings(GameObject root)
    {
        SetOrdinaryCoverage(root, false);
    }

    private static void SetOrdinaryCoverage(GameObject root, bool full)
    {
        // The NSFW body atlas is project content outside the excluded vendor folder.
        if (full) ModularBuildOptimization.SetOptimizationCoverage(root, true);
        else ModularBuildOptimization.SetOptimizationCoverage(root, false, new[] { BaseTexturePath }, new[] { NsfwAtlas() });
    }

    private static Texture2D NsfwAtlas()
    {
        var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(ShinanoPaths.NsfwAtlas);
        if (!atlas) throw new InvalidOperationException("Missing the BOOTH 6115373 Shinano body atlas at " + ShinanoPaths.NsfwAtlas);
        return atlas;
    }

    // NSFW builds leave the vendor textures and the BOOTH 6115373 body atlas uncompressed.
    internal static void ValidateNsfwCoverage(GameObject root)
    {
        var compressor = ModularBuildOptimization.RequireTextureCompressor(root);
        if (!ModularBuildOptimization.LacExcludes(compressor, new[] { BaseTexturePath }, new[] { NsfwAtlas() }))
            throw new InvalidOperationException(root.name + "'s texture compressor must exclude " + BaseTexturePath +
                                                " and " + ShinanoPaths.NsfwAtlas);
    }

    internal static bool UpdateOptimizationPreserveList(GameObject root)
    {
        var optimizer = ModularBuildOptimization.TraceAndOptimize(root);
        if (!optimizer) return false;
        var preserve = root.GetComponentsInChildren<Renderer>(true)
            .Where(renderer => renderer is SkinnedMeshRenderer || renderer is ParticleSystemRenderer)
            .Select(renderer => renderer.gameObject)
            .Concat(ModularFlightModule.RigObjects(root.transform))
            .Distinct().ToArray();
        bool changed = false;
        foreach (var obj in preserve)
            changed |= ModularBuildOptimization.AddTraceAndOptimizeExclusion(optimizer, obj);
        if (changed) ModularRigUtility.RecordPrefabModification(optimizer);
        return changed;
    }

    internal static bool FitParameters(GameObject root, AvatarModules modules, bool compact = false)
    {
        bool nsfw = modules.HasFlag(AvatarModules.Sps);
        if (nsfw && compact)
            throw new InvalidOperationException("Compact expression parameters cannot be used with SPS.");
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        var source = descriptor.expressionParameters;
        string path = nsfw ? NsfwParameters : compact ? CompactParameters : VariantParameters;
        var parameters = AssetDatabase.LoadAssetAtPath<VRCExpressionParameters>(path);
        if (!parameters)
        {
            parameters = UnityEngine.Object.Instantiate(source);
            AssetDatabase.CreateAsset(parameters, path);
        }
        bool changed = source != parameters;
        if (changed)
        {
            descriptor.expressionParameters = parameters;
            PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
        }
        // F_Parts uses 0 for neutral and 1–8 for the original eight facial effects.
        var facialParts = parameters.FindParameter("F_Parts");
        if (facialParts == null || facialParts.valueType != VRCExpressionParameters.ValueType.Int || !facialParts.networkSynced)
            throw new InvalidOperationException("Missing Shinano facial effect selector.");
        // Both NSFW and compact profiles drop the two unused demo axes from network sync (16 bits saved).
        bool unsyncDemo = nsfw || compact;
        var demoAxes = DemoAxes(parameters);
        var emote = parameters.FindParameter("VRCEmote");
        if (emote == null || emote.valueType != VRCExpressionParameters.ValueType.Int || !emote.networkSynced)
            throw new InvalidOperationException("Missing Shinano emote selector.");
        // Shinano's action controller and the SDK action controller use emote values 0–17.
        if (facialParts.bitWidth != 4 || emote.bitWidth != 5 ||
            demoAxes.Any(axis => unsyncDemo ? axis.networkSynced : !axis.networkSynced || axis.bitWidth != 7))
        {
            facialParts.bitWidth = 4;
            emote.bitWidth = 5;
            foreach (var axis in demoAxes)
            {
                axis.networkSynced = !unsyncDemo;
                if (!unsyncDemo) axis.bitWidth = 7;
            }
            EditorUtility.SetDirty(parameters);
            AssetDatabase.SaveAssetIfDirty(parameters);
            changed = true;
        }
        // Flight has three modes, NadeSystem has sixteen indexed audio slots.
        bool flightChanged = modules.HasFlag(AvatarModules.Flight) &&
            ModularFlightModule.FitModeWidth(ModularFlightModule.RequireRig(root.transform));
        bool soundChanged = modules.HasFlag(AvatarModules.Nade) &&
            SetIntWidth(ModularNadeModule.RequireChild(root.transform, ModularNadeModule.ModuleName),
            ModularNadeModule.HandsSound, ModularNadeModule.SoundBits);
        return changed || flightChanged || soundChanged;
    }

    internal static void ValidateParameters(GameObject root, bool nsfw, bool compact = false)
    {
        if (nsfw && compact)
            throw new InvalidOperationException("Compact expression parameters cannot be used with SPS.");
        var parameters = root.GetComponent<VRCAvatarDescriptor>().expressionParameters;
        string expected = nsfw ? NsfwParameters : compact ? CompactParameters : VariantParameters;
        bool unsyncDemo = nsfw || compact;
        if (AssetDatabase.GetAssetPath(parameters) != expected ||
            parameters.FindParameter("F_Parts")?.bitWidth != 4 || parameters.FindParameter("VRCEmote")?.bitWidth != 5 ||
            DemoAxes(parameters).Any(axis => axis.networkSynced == unsyncDemo || !unsyncDemo && axis.bitWidth != 7))
            throw new InvalidOperationException("The Shinano variant has the wrong expression asset or demo axis sync settings.");
    }

    private static VRCExpressionParameters.Parameter[] DemoAxes(VRCExpressionParameters parameters)
    {
        var axes = new[] { "VRCFaceBlendH", "VRCFaceBlendV" }.Select(parameters.FindParameter).ToArray();
        if (axes.Any(axis => axis == null || axis.valueType != VRCExpressionParameters.ValueType.Float))
            throw new InvalidOperationException("Unexpected Shinano face axis configuration.");
        return axes;
    }

    private static bool SetIntWidth(Transform owner, string name, int width)
    {
        var module = owner.GetComponent<ModularAvatarParameters>();
        if (!module || module.parameters.Count(p => p.nameOrPrefix == name && !p.localOnly) != 1)
            throw new InvalidOperationException("Expected one synchronized integer for " + name);
        return ModularMenuBuilder.SetParameterWidth(module, name, ParameterSyncType.Int, width);
    }

    public static void Validate(GameObject root) => Validate(root, Standard);

    internal static void Validate(GameObject root, AvatarModules modules)
    {
        var settings = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(MenuPath);
        var settingsTransform = root.transform.Find(MenuLabel);
        if (!settings || !settingsTransform ||
            settingsTransform.GetComponent<ModularAvatarMenuItem>().Control.subMenu != settings)
            throw new InvalidOperationException("Incomplete Shinano avatar settings modules.");
        if (modules.HasFlag(AvatarModules.Flight)) ModularFlightModule.ValidateRig(root, settings);
        if (modules.HasFlag(AvatarModules.Nade))
            ModularNadeModule.ValidateSource(root.transform, Gesture, settings, root.name, GesturePrefab);
        if (modules.HasFlag(AvatarModules.WindowsOptimization) && !ModularBuildOptimization.HasWindowsOptimizers(root))
            throw new InvalidOperationException("A Windows build optimizer is missing.");
    }

    public static void ValidateCompiled(GameObject root) => ValidateCompiled(root, Standard);

    internal static void ValidateCompiled(GameObject root, AvatarModules modules)
    {
        var avatar = root.GetComponent<VRCAvatarDescriptor>();
        if (modules.HasFlag(AvatarModules.Flight))
        {
            var settings = ModularMenuBuilder.FindSubmenu(avatar.expressionsMenu, MenuLabel);
            ModularFlightModule.RequireFlightMenu(settings);
            if (avatar.expressionParameters.FindParameter(ModularFlightModule.Mode)?.bitWidth != ModularFlightModule.ModeBits)
                throw new InvalidOperationException("The compiled avatar lost the two-bit flight mode parameter.");
        }
        if (modules.HasFlag(AvatarModules.Nade)) ModularNadeModule.ValidateCompiled(avatar, MenuLabel);
    }
}
