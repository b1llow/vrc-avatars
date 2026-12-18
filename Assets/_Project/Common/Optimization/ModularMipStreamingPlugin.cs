using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(ModularMipStreamingPlugin))]

// Enables mipmap streaming on every mipmapped texture that a renderer or an animation of the compiled avatar uses,
// after AAO and LAC have produced the final textures. Only builds selected by a registered scope are changed.
[RunsOnPlatforms(WellKnownPlatforms.VRChatAvatar30)]
internal sealed class ModularMipStreamingPlugin : Plugin<ModularMipStreamingPlugin>
{
    private static readonly List<Func<BuildContext, string>> Scopes = new List<Func<BuildContext, string>>();

    // The plugin first shipped as the Selestia outfit-variant pass. NDMF identifies it, and stores its disabled state,
    // by this name.
    public override string QualifiedName => "SelestiaShadowLilyMipStreaming";

    protected override void Configure()
    {
        InPhase(BuildPhase.Optimizing)
            .AfterPlugin(ModularBuildOptimization.TextureCompressorPlugin)
            .AfterPlugin(ModularBuildOptimization.AvatarOptimizerPlugin)
            .WithRequiredExtensions(new[] { typeof(AnimatorServicesContext) },
                sequence => sequence.Run("Enable wardrobe texture streaming", FixCompiledAvatar));
    }

    // Adds a rule that selects builds. A rule returns the key that names the build in logs, or null to pass.
    // Rules are tried in registration order and the first key wins. Register from an [InitializeOnLoadMethod].
    internal static void RegisterScope(Func<BuildContext, string> scope)
    {
        if (scope == null) throw new ArgumentNullException(nameof(scope));
        if (!Scopes.Contains(scope)) Scopes.Add(scope);
    }

    // Selects builds whose compiled expression parameters contain every listed parameter.
    internal static void RegisterParameterScope(string key, params string[] requiredParameters)
    {
        if (string.IsNullOrEmpty(key) || requiredParameters.Length == 0)
            throw new ArgumentException("A parameter scope needs a key and at least one parameter.");
        RegisterScope(context => HasParameters(context.AvatarRootObject, requiredParameters) ? key : null);
    }

    // The key of the first registered scope that selects this build, or null.
    internal static string ScopeKey(BuildContext context)
    {
        foreach (var scope in Scopes)
        {
            string key = scope(context);
            if (key != null) return key;
        }
        return null;
    }

    private static bool HasParameters(GameObject avatar, IEnumerable<string> names)
    {
        if (!avatar.TryGetComponent<VRCAvatarDescriptor>(out var descriptor)) return false;
        var parameters = descriptor.expressionParameters;
        return parameters && names.All(name => parameters.FindParameter(name) != null);
    }

    private static bool NeedsStreaming(Texture texture)
    {
        return texture && texture.mipmapCount > 1 && HasDisabledStreaming(texture);
    }

    private static bool IsEngineResource(Object asset)
    {
        return AssetDatabase.GetAssetPath(asset) is "Resources/unity_builtin_extra" or "Library/unity default resources";
    }

    private static bool HasDisabledStreaming(Texture texture)
    {
        using var serialized = new SerializedObject(texture);
        return serialized.FindProperty("m_StreamingMipmaps")?.boolValue == false;
    }

    private static void FixCompiledAvatar(BuildContext context)
    {
        string key = ScopeKey(context);
        if (key == null) return;

        var root = context.AvatarRootObject;
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        var index = context.Extension<AnimatorServicesContext>().AnimationIndex;
        var animated = index.GetPPtrReferencedObjects.ToArray();
        var materials = renderers.SelectMany(r => r.sharedMaterials).Concat(animated.OfType<Material>())
            .Where(m => m && m.shader).Distinct().ToArray();
        var materialMap = new Dictionary<Material, Material>();
        var textureMap = new Dictionary<Texture, Texture>();

        // A cloned material can cause Unity to embed even its built-in particle texture in the bundle.
        // Always make our own streaming copy when the source texture or material belongs to the engine.
        bool CanEdit(Object asset) => !IsEngineResource(asset) && context.IsTemporaryAsset(asset);

        Texture StreamingTexture(Texture original)
        {
            if (textureMap.TryGetValue(original, out var known))
                return known;
            var texture = CanEdit(original) ? original : Object.Instantiate(original);
            texture.name = original.name;
            using var serialized = new SerializedObject(texture);
            serialized.FindProperty("m_StreamingMipmaps").boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            if (NeedsStreaming(texture))
                throw new InvalidOperationException("Could not enable mip streaming on " + original.name);
            if (texture != original)
            {
                ObjectRegistry.RegisterReplacedObject(original, texture);
                context.AssetSaver.SaveAsset(texture);
            }
            textureMap.Add(original, texture);
            return texture;
        }

        foreach (var material in materials)
        {
            var slots = material.GetTexturePropertyNameIDs().Where(id => NeedsStreaming(material.GetTexture(id))).ToArray();
            if (slots.Length == 0) continue;
            var destination = CanEdit(material) ? material : new Material(material) { name = material.name };
            foreach (int id in slots)
                destination.SetTexture(id, StreamingTexture(material.GetTexture(id)));
            if (destination != material)
            {
                ObjectRegistry.RegisterReplacedObject(material, destination);
                context.AssetSaver.SaveAsset(destination);
                materialMap.Add(material, destination);
            }
        }

        foreach (var renderer in renderers)
        {
            var slots = renderer.sharedMaterials;
            if (slots.Any(m => m && materialMap.ContainsKey(m)))
                renderer.sharedMaterials = slots.Select(m => m && materialMap.TryGetValue(m, out var changed) ? changed : m).ToArray();
        }
        foreach (var texture in animated.OfType<Texture>().Where(NeedsStreaming))
            StreamingTexture(texture);
        if (materialMap.Count > 0 || textureMap.Count > 0)
            index.RewriteObjectCurves(asset =>
            {
                if (asset is Material mat && materialMap.TryGetValue(mat, out var material)) return material;
                if (asset is Texture tex && textureMap.TryGetValue(tex, out var texture)) return texture;
                return asset;
            });
        Debug.Log($"{key} mip streaming: fixed {textureMap.Count} unique textures across renderer and animation materials.");
    }

    // Checks an avatar loaded from the built bundle. It must contain at least one animation-only material swap and
    // one mipmapped project texture, and every mipmapped project texture must stream. Returns the PASS line.
    internal static string ValidateBundle(GameObject avatar, string key)
    {
        var dependencies = EditorUtility.CollectDependencies(new Object[] { avatar });
        var clips = dependencies.OfType<AnimationClip>().Distinct().ToArray();
        var animated = new HashSet<Object>();
        foreach (var clip in clips)
        {
            // The player build can strip editor curves. These are the object references used at runtime.
            using var serialized = new SerializedObject(clip);
            var references = serialized.FindProperty("m_ClipBindingConstant.pptrCurveMapping");
            if (references == null || !references.isArray)
                throw new InvalidOperationException("Could not inspect exported animation references for " + clip.name);
            for (int i = 0; i < references.arraySize; i++)
            {
                var value = references.GetArrayElementAtIndex(i).objectReferenceValue;
                if (value is Material || value is Texture)
                    animated.Add(value);
            }
        }

        var direct = avatar.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
            .Where(m => m && m.shader).ToHashSet();
        var swaps = animated.OfType<Material>().Where(m => m && m.shader).Except(direct).ToArray();
        if (swaps.Length == 0)
            throw new InvalidOperationException($"No animated material swaps were found in the {key} Windows bundle.");
        var textures = direct.Concat(swaps).SelectMany(m => m.GetTexturePropertyNameIDs().Select(m.GetTexture))
            .Concat(animated.OfType<Texture>()).Where(t => t && t.mipmapCount > 1).Distinct()
            .Where(t => !IsEngineResource(t))
            .ToArray();
        if (textures.Length == 0)
            throw new InvalidOperationException($"No mipmapped textures were found in the {key} Windows bundle.");
        var failed = textures.Where(HasDisabledStreaming).Select(t => t.name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        if (failed.Length > 0)
            throw new InvalidOperationException("Mip streaming is disabled on " + string.Join(", ", failed));
        return $"PASS {key} Windows bundle mip streaming: {direct.Count} renderer materials, {swaps.Length} animation-only materials " +
            $"across {clips.Length} clips, {textures.Length} unique mipmapped textures.";
    }
}
