using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDKBase;
using Object = UnityEngine.Object;

// Shared outfit fixes reused across avatars that wear the same BOOTH garments.
internal static class BoothOutfitHelpers
{
    // Eight supplied ShadowLily metal colors point to a missing author cubemap. The other metal colors use this one.
    internal static void RepairShadowLilyReflections(
        Dictionary<string, Dictionary<Renderer, Material[]>> palettes, string folder)
    {
        var replacements = new Dictionary<Material, Material>();
        const string sourceFolder = "Assets/KNIVES DESIGN/ShadowLily/_Material_/Jewel_Metal/";
        var reference = AssetDatabase.LoadAssetAtPath<Material>(sourceFolder + "Metal.mat");
        var reflection = reference ? reference.GetTexture("_ReflectionCubeTex") : null;
        if (!reflection) throw new InvalidOperationException("ShadowLily's reference metal reflection is missing");
        Material Repair(Material material)
        {
            if (!material || !AssetDatabase.GetAssetPath(material).StartsWith(sourceFolder + "Metal", StringComparison.Ordinal)
                || !material.HasProperty("_ReflectionCubeTex") || material.GetTexture("_ReflectionCubeTex")) return material;
            if (replacements.TryGetValue(material, out var copy)) return copy;
            string path = folder + "/ShadowLily " + material.name + ".mat";
            copy = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!copy)
            {
                copy = new Material(material) { name = material.name };
                copy.SetTexture("_ReflectionCubeTex", reflection);
                AssetDatabase.CreateAsset(copy, path);
            }
            else if (!copy.GetTexture("_ReflectionCubeTex"))
            {
                copy.SetTexture("_ReflectionCubeTex", reflection);
                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssetIfDirty(copy);
            }
            replacements.Add(material, copy);
            return copy;
        }
        foreach (var renderer in palettes.First().Value.Keys)
        {
            var current = renderer.sharedMaterials;
            var fixedSlots = current.Select(Repair).ToArray();
            if (current.SequenceEqual(fixedSlots)) continue;
            renderer.sharedMaterials = fixedSlots;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }
        foreach (var set in palettes.Values)
            foreach (var renderer in set.Keys.ToArray())
                set[renderer] = set[renderer].Select(Repair).ToArray();
    }

    // The vendor skirt's locked parent constraints move by a few floating-point steps on their first
    // SDK editor update. Resolve their one-source translation in the assembled avatar's coordinate space.
    internal static void NormalizeLockedParentConstraints(Transform outfit)
    {
        foreach (var constraint in outfit.GetComponentsInChildren<VRCParentConstraint>())
        {
            if (!constraint.isActiveAndEnabled || !constraint.IsActive || !constraint.Locked || constraint.SourceCount != 1 ||
                constraint.SolveInLocalSpace || constraint.FreezeToWorld || constraint.SmoothingFactor != 0 ||
                !constraint.AffectsPositionX || !constraint.AffectsPositionY || !constraint.AffectsPositionZ) continue;
            var source = constraint.GetSource(0);
            var target = constraint.GetEffectiveTargetTransform();
            if (!source.SourceTransform || source.Weight != 1 || !target || !target.parent || !target.IsChildOf(outfit)) continue;
            var sourcePose = float4x4.TRS(source.SourceTransform.position, source.SourceTransform.rotation, new float3(1));
            var parentInverse = math.inverse((float4x4)target.parent.localToWorldMatrix);
            var relativePose = math.mul(parentInverse, sourcePose);
            var sourceTarget = math.transform(relativePose, source.ParentPositionOffset);
            // The SDK applies source and global weights separately. Combining the two changes float rounding.
            var position = math.lerp(math.transform(parentInverse, float3.zero), sourceTarget, source.Weight);
            Vector3 rest = math.lerp((float3)constraint.PositionAtRest, position, constraint.GlobalWeight);
            // Authoring normalization only absorbs sub-micrometre rounding in the otherwise identical pose.
            if (!((target.localPosition - rest).sqrMagnitude <= 1e-12f) || target.localPosition.Equals(rest)) continue;
            target.localPosition = rest;
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }
    }

    internal static bool WithinGeneiWasoGimmick(Transform child, Transform outfit)
    {
        for (Transform current = child; current != outfit && current != null; current = current.parent)
            if (current.name == "Gekkano Jaen Gimmick") return true;
        return false;
    }

    internal static void IsolateGeneiWasoFace(GameObject outfit, string folder)
    {
        var merge = outfit.GetComponentsInChildren<ModularAvatarMergeAnimator>(true)
            .Single(component => component.animator && component.animator.name == "PoseActionLayer");
        var path = folder + "/Kimono poses.controller";
        if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(merge.animator), path))
            throw new IOException("Could not create the kimono's private pose controller");
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        var clips = new Dictionary<AnimationClip, AnimationClip>();
        foreach (var state in controller.layers.SelectMany(layer => layer.stateMachine.states).Select(child => child.state))
        {
            foreach (var tracking in state.behaviours.OfType<VRCAnimatorTrackingControl>())
            {
                tracking.trackingEyes = tracking.trackingMouth = VRC_AnimatorTrackingControl.TrackingType.NoChange;
                EditorUtility.SetDirty(tracking);
            }
            if (!(state.motion is AnimationClip clip) || !clip.name.StartsWith("Pose_", StringComparison.Ordinal)) continue;
            if (!clips.TryGetValue(clip, out var copy))
            {
                copy = Object.Instantiate(clip);
                copy.name = clip.name;
                foreach (var binding in AnimationUtility.GetCurveBindings(copy))
                {
                    var property = binding.propertyName;
                    if (binding.type == typeof(Animator) && (property.StartsWith("Left Eye ", StringComparison.Ordinal)
                        || property.StartsWith("Right Eye ", StringComparison.Ordinal) || property.StartsWith("Jaw ", StringComparison.Ordinal)))
                        AnimationUtility.SetEditorCurve(copy, binding, null);
                }
                AssetDatabase.AddObjectToAsset(copy, controller);
                clips.Add(clip, copy);
            }
            state.motion = copy;
            EditorUtility.SetDirty(state);
        }
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssetIfDirty(controller);
        merge.animator = controller;
        PrefabUtility.RecordPrefabInstancePropertyModifications(merge);
    }

    internal static void AddGeneiWasoPoseGuard(AnimatorController fx, bool includeManualAfk)
    {
        const string pose = "GekkanoJaen_Pose";
        const string manualAfk = "SA_ManualAFK";
        var boolFlags = includeManualAfk
            ? new[] { "AFK", manualAfk, "InStation" }
            : new[] { "AFK", "InStation" };
        AnimatorBuildUtility.EnsureParameter(fx, pose, AnimatorControllerParameterType.Int);
        AnimatorBuildUtility.EnsureParameter(fx, ModularFlightModule.Mode, AnimatorControllerParameterType.Int);
        foreach (var flag in boolFlags)
            AnimatorBuildUtility.EnsureParameter(fx, flag, AnimatorControllerParameterType.Bool);
        var machine = AnimatorBuildUtility.AddLayer(fx, "Outfit pose priority");
        var ready = AnimatorBuildUtility.AddState(machine, "Ready");
        var cancel = AnimatorBuildUtility.AddState(machine, "Release outfit pose");
        machine.defaultState = ready;
        var driver = cancel.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = new List<VRC_AvatarParameterDriver.Parameter> { AnimatorBuildUtility.Set(pose, 0) };
        var guardFlags = new List<string> { ModularFlightModule.Mode };
        guardFlags.AddRange(boolFlags);
        foreach (var flag in guardFlags)
        {
            var transition = AnimatorBuildUtility.When(ready.AddTransition(cancel), AnimatorConditionMode.Greater, 0, pose);
            transition.AddCondition(flag == ModularFlightModule.Mode ? AnimatorConditionMode.Greater : AnimatorConditionMode.If, 0, flag);
        }
        AnimatorBuildUtility.When(cancel.AddTransition(ready), AnimatorConditionMode.Equals, 0, pose);
        EditorUtility.SetDirty(fx);
    }
}
