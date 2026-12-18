using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(ModularNadeBuildPlugin))]

// The purchased RedNightWorks NadeSystem merges a Write Defaults Off audio layer and syncs an 8-bit hand volume.
// Every avatar that carries it needs Write Defaults On and a 3-bit unsigned volume, so the build copy gets both
// changes and the vendor prefab and controller stay exactly as imported.
public class ModularNadeBuildPlugin : Plugin<ModularNadeBuildPlugin>
{
    // NDMF keys its plugin settings and other plugins' ordering constraints by this name, so it keeps the name it
    // had before the plugin served every avatar.
    public override string QualifiedName => "selestia.avatar.nade-system";
    public override string DisplayName => "NadeSystem settings";

    private sealed class Modules
    {
        internal readonly List<ModularAvatarMergeAnimator> Merges = new List<ModularAvatarMergeAnimator>();
        internal bool Merged;
    }

    protected override void Configure()
    {
        // Identify the vendor controller before any pass commits virtual controllers and replaces merge.animator.
        // Family plugins that commit controllers in Resolving order themselves after QualifiedName.
        InPhase(BuildPhase.Resolving).BeforePlugin("nadena.dev.modular-avatar")
            .Run("Compress the NadeSystem hand volume", CompressVolume);
        InPhase(BuildPhase.Transforming).BeforePlugin("nadena.dev.modular-avatar")
            .WithRequiredExtension(typeof(AnimatorServicesContext), sequence =>
                sequence.Run("Enable NadeSystem audio Write Defaults", EnableWriteDefaults));
        InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar").BeforePlugin("com.zhuozhi.ma2btpro")
            .WithRequiredExtension(typeof(AnimatorServicesContext), sequence =>
                sequence.Run("Verify merged NadeSystem settings", VerifyMerged));
    }

    // Accept the vendor's default 8-bit setting and the compressed setting written by earlier tooling.
    internal static bool IsExpectedVolume(ParameterConfig parameter) =>
        !parameter.isPrefix && string.IsNullOrEmpty(parameter.remapTo) && !parameter.internalParameter &&
        parameter.syncType == ParameterSyncType.Float && !parameter.localOnly &&
        (parameter.bitWidth == 0 && parameter.representation == ParameterRepresentation.Default ||
         parameter.bitWidth == ModularNadeModule.VolumeBits &&
         parameter.representation == ParameterRepresentation.Unsigned);

    private static void CompressVolume(BuildContext context)
    {
        var modules = context.GetState<Modules>();
        foreach (var parameters in context.AvatarRootObject.GetComponentsInChildren<ModularAvatarParameters>(true))
        {
            var indexes = parameters.parameters
                .Select((parameter, index) => (parameter, index))
                .Where(entry => entry.parameter.nameOrPrefix == ModularNadeModule.HandsVolume)
                .Select(entry => entry.index)
                .ToArray();
            if (indexes.Length == 0) continue;
            string owner = parameters.gameObject.name;
            if (indexes.Length != 1)
                throw new InvalidOperationException(owner + " declares " + ModularNadeModule.HandsVolume +
                                                    " more than once.");
            var merges = parameters.GetComponents<ModularAvatarMergeAnimator>()
                .Where(component => SourceGuid(component.animator) == ModularNadeModule.ControllerGuid)
                .ToArray();
            if (merges.Length != 1)
                throw new InvalidOperationException(owner + " must merge the purchased NadeSystem FX controller once.");
            var merge = merges[0];
            if (merge.layerType != VRCAvatarDescriptor.AnimLayerType.FX ||
                merge.mergeAnimatorMode != MergeAnimatorMode.Append || merge.matchAvatarWriteDefaults)
                throw new InvalidOperationException(owner + " must append the NadeSystem FX controller without " +
                                                    "matching the avatar's Write Defaults.");
            var volume = parameters.parameters[indexes[0]];
            if (!IsExpectedVolume(volume))
                throw new InvalidOperationException(owner + " has an unexpected " +
                                                    ModularNadeModule.HandsVolume + " setting.");
            volume.bitWidth = ModularNadeModule.VolumeBits;
            volume.representation = ParameterRepresentation.Unsigned;
            parameters.parameters[indexes[0]] = volume;
            modules.Merges.Add(merge);
        }
    }

    private static void EnableWriteDefaults(BuildContext context)
    {
        var modules = context.GetState<Modules>();
        var controllers = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers;
        // EditorOnly objects and optimized build profiles can remove NadeSystem before this pass.
        foreach (var merge in modules.Merges.Where(component => component))
        {
            var writeDefaultsOff = controllers[merge].Layers
                .Where(layer => layer.StateMachine != null)
                .SelectMany(layer => layer.StateMachine.AllStates().Select(state => (layer, state)))
                .Where(entry => !entry.state.WriteDefaultValues)
                .ToArray();
            if (writeDefaultsOff.Length > 1 || writeDefaultsOff.Any(entry =>
                    entry.layer.Name != ModularNadeModule.AudioScalingLayer ||
                    entry.state.Name != ModularNadeModule.AudioScalingState))
                throw new InvalidOperationException("Unexpected NadeSystem Write Defaults Off states: " +
                                                    string.Join(", ", writeDefaultsOff.Select(entry =>
                                                        entry.layer.Name + "/" + entry.state.Name)));
            foreach (var entry in writeDefaultsOff)
                entry.state.WriteDefaultValues = true;
            modules.Merged = true;
        }
    }

    private static void VerifyMerged(BuildContext context)
    {
        if (!context.GetState<Modules>().Merged) return;
        var fx = context.Extension<AnimatorServicesContext>().ControllerContext
            .Controllers[VRCAvatarDescriptor.AnimLayerType.FX];
        var states = fx.Layers
            .Where(layer => layer.Name == ModularNadeModule.AudioScalingLayer && layer.StateMachine != null)
            .SelectMany(layer => layer.StateMachine.AllStates())
            .ToArray();
        if (states.Length == 0 || states.Any(state => !state.WriteDefaultValues))
            throw new InvalidOperationException("The merged FX controller lost NadeSystem's Write Defaults On audio layer.");
        ModularNadeModule.RequireCompiled(context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>().expressionParameters, context.AvatarRootObject.name);
    }

    private static string SourceGuid(Object asset)
    {
        if (!asset) return null;
        var original = ObjectRegistry.GetReference(asset)?.Object;
        return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(original ? original : asset, out string guid, out long _)
            ? guid
            : null;
    }
}
