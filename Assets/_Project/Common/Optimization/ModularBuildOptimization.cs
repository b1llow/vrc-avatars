using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using zhuozhi.MA2BTPro;

// Windows build optimizers shared by every avatar family: AAO (Avatar Optimizer), LAC (Avatar Compressor) and
// MA To BlendTree Pro. AAO and LAC are reached through reflection because their components, fields and preset enum are
// internal to the pinned packages, and their runtime assemblies are not referenced by this assembly.
// The primitives edit through SerializedObject and leave prefab-override recording to the caller. ApplyLacProfile and
// SetOptimizationCoverage edit saved scenes and record prefab-instance overrides themselves.
internal static class ModularBuildOptimization
{
    // NDMF plugin names, for ordering passes around the optimizers.
    internal const string AvatarOptimizerPlugin = "com.anatawa12.avatar-optimizer";
    internal const string TextureCompressorPlugin = "dev.limitex.avatar-compressor.texture";
    internal const string BlendTreeConverterPlugin = "com.zhuozhi.ma2btpro";

    internal const string TraceAndOptimizeTypeName =
        "Anatawa12.AvatarOptimizer.TraceAndOptimize, com.anatawa12.avatar-optimizer.runtime";
    internal const string MergeSkinnedMeshTypeName =
        "Anatawa12.AvatarOptimizer.MergeSkinnedMesh, com.anatawa12.avatar-optimizer.runtime";
    internal const string TextureCompressorTypeName =
        "dev.limitex.avatar.compressor.TextureCompressor, dev.limitex.avatar-compressor";

    // LAC CompressorPreset member names.
    internal const string HighQualityPreset = "HighQuality";
    internal const string QualityPreset = "Quality";

    // MA 1.19 emits reactive-component effect state machines under this layer prefix.
    internal const string ReactiveEffectPrefix = "MA/RC Effect: ";

    // LAC switches. Each member name is the TextureCompressor field that it sets.
    [Flags]
    internal enum LacOptions
    {
        None = 0,
        ProcessMainTextures = 1,
        ProcessNormalMaps = 2,
        ProcessEmissionMaps = 4,
        ProcessOtherTextures = 8,
        SkipUnknownUncompressedTextures = 16,
        BakeLilToonTextures = 32,
    }

    internal static Type TraceAndOptimizeType => Type.GetType(TraceAndOptimizeTypeName, true);
    internal static Type MergeSkinnedMeshType => Type.GetType(MergeSkinnedMeshTypeName, true);
    internal static Type TextureCompressorType => Type.GetType(TextureCompressorTypeName, true);

    // The avatar's AAO Trace And Optimize. A missing component is added when create is set; otherwise the result is null.
    internal static Component TraceAndOptimize(GameObject avatar, bool create = false) =>
        FindOrAdd(avatar, TraceAndOptimizeType, create);

    internal static Component RequireTraceAndOptimize(GameObject avatar)
    {
        var optimizer = TraceAndOptimize(avatar);
        if (!optimizer) throw new InvalidOperationException("Missing AAO Trace And Optimize on " + avatar.name);
        return optimizer;
    }

    // The avatar's LAC Texture Compressor. A missing component is added when create is set; otherwise the result is null.
    internal static Component TextureCompressor(GameObject avatar, bool create = false) =>
        FindOrAdd(avatar, TextureCompressorType, create);

    internal static Component RequireTextureCompressor(GameObject avatar)
    {
        var compressor = TextureCompressor(avatar);
        if (!compressor) throw new InvalidOperationException("Missing LAC Texture Compressor on " + avatar.name);
        return compressor;
    }

    // True when the avatar root carries MA To BlendTree Pro, AAO Trace And Optimize and LAC Texture Compressor.
    internal static bool HasWindowsOptimizers(GameObject avatar)
    {
        var compressor = TextureCompressorType;
        var optimizer = TraceAndOptimizeType;
        return avatar.TryGetComponent<MAToBlendTreePro>(out _) && avatar.TryGetComponent(optimizer, out _) &&
            avatar.TryGetComponent(compressor, out _);
    }

    private static Component FindOrAdd(GameObject avatar, Type type, bool create)
    {
        if (avatar.TryGetComponent(type, out var component)) return component;
        return create ? avatar.AddComponent(type) : null;
    }

    // The conservative Windows profile. Missing optimizers are added.
    // AAO keeps animator layers, PhysBones, material slot order and unused objects, and never touches the preserved
    // objects (the exclusion list is replaced). MA To BlendTree Pro converts only MA's own and reactive layers.
    // LAC compresses with the HighQuality preset, skips normal, emission and other maps and lilToon baking, and leaves
    // textures under the excluded path prefixes unchanged (the path list is replaced).
    internal static void ApplyWindowsSettings(GameObject avatar, IReadOnlyList<GameObject> preserve,
        IReadOnlyList<string> excludedTexturePaths)
    {
        ConfigureConservativeTraceAndOptimize(TraceAndOptimize(avatar, true), preserve);
        EnsureReactiveConverter(avatar);
        var compressor = TextureCompressor(avatar, true);
        ApplyLacPreset(compressor, HighQualityPreset);
        SetLacOptions(compressor, LacOptions.None, LacOptions.BakeLilToonTextures | LacOptions.ProcessNormalMaps |
            LacOptions.ProcessOtherTextures | LacOptions.ProcessEmissionMaps);
        SetLacExcludedPaths(compressor, excludedTexturePaths);
        EditorUtility.SetDirty(compressor);
    }

    // Retains named gesture layers, individually switched PhysBones and menu-controlled objects.
    // The given objects replace AAO's existing exclusions.
    internal static void ConfigureConservativeTraceAndOptimize(Component optimizer, IReadOnlyList<GameObject> exclusions)
    {
        using var aao = new SerializedObject(optimizer);
        aao.FindProperty("optimizeAnimator").boolValue = false;
        aao.FindProperty("optimizePhysBone").boolValue = false;
        aao.FindProperty("allowShuffleMaterialSlots").boolValue = false;
        aao.FindProperty("removeUnusedObjects").boolValue = false;
        var excluded = aao.FindProperty("debugOptions.exclusions");
        excluded.arraySize = exclusions.Count;
        for (int i = 0; i < exclusions.Count; i++)
            excluded.GetArrayElementAtIndex(i).objectReferenceValue = exclusions[i];
        aao.ApplyModifiedPropertiesWithoutUndo();
    }

    internal static void SetRemoveUnusedObjects(Component optimizer, bool remove)
    {
        using var aao = new SerializedObject(optimizer);
        aao.FindProperty("removeUnusedObjects").boolValue = remove;
        aao.ApplyModifiedPropertiesWithoutUndo();
    }

    internal static void SetOptimizePhysBone(Component optimizer, bool optimize)
    {
        using var aao = new SerializedObject(optimizer);
        aao.FindProperty("optimizePhysBone").boolValue = optimize;
        aao.ApplyModifiedPropertiesWithoutUndo();
    }

    // Appends one object to AAO's exclusions unless it is already listed. Returns whether it was added.
    internal static bool AddTraceAndOptimizeExclusion(Component optimizer, GameObject excluded)
    {
        using var aao = new SerializedObject(optimizer);
        var exclusions = aao.FindProperty("debugOptions.exclusions");
        if (Elements(exclusions).Any(element => element.objectReferenceValue == excluded)) return false;
        exclusions.InsertArrayElementAtIndex(exclusions.arraySize);
        exclusions.GetArrayElementAtIndex(exclusions.arraySize - 1).objectReferenceValue = excluded;
        aao.ApplyModifiedPropertiesWithoutUndo();
        return true;
    }

    // Adds an AAO Merge Skinned Mesh to target that merges the given renderers into target's SkinnedMeshRenderer.
    internal static Component AddMergeSkinnedMesh(GameObject target, IEnumerable<SkinnedMeshRenderer> sources,
        bool skipEnablementMismatchedRenderers = false)
    {
        var type = MergeSkinnedMeshType;
        var merge = target.AddComponent(type);
        // The argument selects AAO's default-behavior version; version 2 provides SourceSkinnedMeshRenderers.
        type.GetMethod("Initialize").Invoke(merge, new object[] { 2 });
        type.GetProperty("SkipEnablementMismatchedRenderers").SetValue(merge, skipEnablementMismatchedRenderers);
        var members = type.GetProperty("SourceSkinnedMeshRenderers").GetValue(merge);
        members.GetType().GetMethod("UnionWith").Invoke(members, new object[] { sources });
        return merge;
    }

    // Applies a LAC preset by its CompressorPreset member name. A preset sets the analysis and resolution settings;
    // the LacOptions switches and the exclusions keep their values.
    internal static void ApplyLacPreset(Component compressor, string preset)
    {
        var apply = compressor.GetType().GetMethod("ApplyPreset");
        apply.Invoke(compressor, new[] { Enum.Parse(apply.GetParameters()[0].ParameterType, preset) });
    }

    // Switches the options in enable on and those in disable off. Other options keep their values.
    internal static void SetLacOptions(Component compressor, LacOptions enable, LacOptions disable = LacOptions.None)
    {
        if ((enable & disable) != LacOptions.None)
            throw new ArgumentException("Cannot both enable and disable " + (enable & disable), nameof(disable));
        using var lac = new SerializedObject(compressor);
        foreach (LacOptions option in Enum.GetValues(typeof(LacOptions)))
        {
            if (option == LacOptions.None || ((enable | disable) & option) == LacOptions.None) continue;
            lac.FindProperty(option.ToString()).boolValue = (enable & option) != LacOptions.None;
        }
        lac.ApplyModifiedPropertiesWithoutUndo();
    }

    // Replaces the path prefixes whose textures LAC leaves unchanged.
    internal static void SetLacExcludedPaths(Component compressor, IReadOnlyList<string> paths)
    {
        using var lac = new SerializedObject(compressor);
        var excluded = lac.FindProperty("ExcludedPaths");
        excluded.arraySize = paths.Count;
        for (int i = 0; i < paths.Count; i++)
            excluded.GetArrayElementAtIndex(i).stringValue = paths[i];
        lac.ApplyModifiedPropertiesWithoutUndo();
    }

    // Adds path prefixes and textures that LAC leaves unchanged. Entries already listed are kept once.
    internal static void AddLacExclusions(Component compressor, IEnumerable<string> paths, IEnumerable<Texture2D> textures)
    {
        using var lac = new SerializedObject(compressor);
        var excludedPaths = lac.FindProperty("ExcludedPaths");
        foreach (var path in paths ?? Enumerable.Empty<string>())
        {
            if (!Elements(excludedPaths).Any(element => element.stringValue == path))
                Append(excludedPaths).stringValue = path;
        }
        var excludedTextures = lac.FindProperty("ExcludedTextures");
        foreach (var texture in textures ?? Enumerable.Empty<Texture2D>())
        {
            if (!Elements(excludedTextures).Any(element => element.objectReferenceValue == texture))
                Append(excludedTextures).objectReferenceValue = texture;
        }
        lac.ApplyModifiedPropertiesWithoutUndo();
    }

    // Removes every LAC exclusion: excluded paths, excluded textures and frozen textures marked Skip.
    // Frozen textures with a divisor or format override stay.
    internal static void ClearLacExclusions(Component compressor)
    {
        using var lac = new SerializedObject(compressor);
        lac.FindProperty("ExcludedPaths").ClearArray();
        lac.FindProperty("ExcludedTextures").ClearArray();
        var frozen = lac.FindProperty("FrozenTextures");
        for (int i = frozen.arraySize - 1; i >= 0; i--)
        {
            if (frozen.GetArrayElementAtIndex(i).FindPropertyRelative("Skip").boolValue)
                frozen.DeleteArrayElementAtIndex(i);
        }
        lac.ApplyModifiedPropertiesWithoutUndo();
    }

    // True when LAC excludes every given path prefix and texture.
    internal static bool LacExcludes(Component compressor, IEnumerable<string> paths, IEnumerable<Texture2D> textures)
    {
        using var lac = new SerializedObject(compressor);
        var excludedPaths = Elements(lac.FindProperty("ExcludedPaths")).Select(element => element.stringValue).ToArray();
        var excludedTextures = Elements(lac.FindProperty("ExcludedTextures"))
            .Select(element => element.objectReferenceValue).ToArray();
        return (paths ?? Enumerable.Empty<string>()).All(path => excludedPaths.Any(excluded => excluded == path)) &&
            (textures ?? Enumerable.Empty<Texture2D>()).All(texture => excludedTextures.Any(excluded => excluded == texture));
    }

    // Applies a preset and then the given switches to the avatar's existing compressor, recording the
    // prefab-instance override. Returns the compressor.
    internal static Component ApplyLacProfile(GameObject avatar, string preset, LacOptions enable,
        LacOptions disable = LacOptions.None)
    {
        var compressor = RequireTextureCompressor(avatar);
        ApplyLacPreset(compressor, preset);
        SetLacOptions(compressor, enable, disable);
        ModularRigUtility.RecordPrefabModification(compressor);
        return compressor;
    }

    // Full coverage lets LAC process other textures with no exclusions and lets AAO remove unused objects.
    // Otherwise LAC skips other textures and additionally excludes the protected paths and textures, and AAO keeps
    // every object. The protected lists are used only without full coverage. Both components must exist; the
    // prefab-instance overrides are recorded.
    internal static void SetOptimizationCoverage(GameObject avatar, bool full, IEnumerable<string> protectedPaths = null,
        IEnumerable<Texture2D> protectedTextures = null)
    {
        var compressor = RequireTextureCompressor(avatar);
        var optimizer = RequireTraceAndOptimize(avatar);
        if (full)
        {
            SetLacOptions(compressor, LacOptions.ProcessOtherTextures);
            ClearLacExclusions(compressor);
        }
        else
        {
            SetLacOptions(compressor, LacOptions.None, LacOptions.ProcessOtherTextures);
            AddLacExclusions(compressor, protectedPaths, protectedTextures);
        }
        SetRemoveUnusedObjects(optimizer, full);
        ModularRigUtility.RecordPrefabModification(compressor);
        ModularRigUtility.RecordPrefabModification(optimizer);
    }

    // Adds or reuses MA To BlendTree Pro on the avatar root, limited to the layers MA generates.
    internal static MAToBlendTreePro EnsureReactiveConverter(GameObject avatar)
    {
        if (!avatar.TryGetComponent<MAToBlendTreePro>(out var converter))
            converter = avatar.AddComponent<MAToBlendTreePro>();
        converter.scanAllLayers = false;
        ConfigureReactiveConverter(converter);
        EditorUtility.SetDirty(converter);
        return converter;
    }

    // MA 1.19 emits effect state machines under this prefix. Base and Apply contain MA's own blend trees.
    internal static void ConfigureReactiveConverter(MAToBlendTreePro converter)
    {
        if (!converter.maResponsivePrefixes.Contains(ReactiveEffectPrefix)) converter.maResponsivePrefixes.Add(ReactiveEffectPrefix);
    }

    private static IEnumerable<SerializedProperty> Elements(SerializedProperty array) =>
        Enumerable.Range(0, array.arraySize).Select(array.GetArrayElementAtIndex);

    private static SerializedProperty Append(SerializedProperty array)
    {
        int index = array.arraySize;
        array.arraySize = index + 1;
        return array.GetArrayElementAtIndex(index);
    }
}
