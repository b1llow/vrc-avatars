using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Object = UnityEngine.Object;
using static SelestiaBoothInteractive;

internal static class SelestiaGeneiWasoFit
{
    private const string Source = "Assets/EXTENSION CLOTHING/幻影和装 - 月華ノ蛇艶 Gekkano Jaen/For Selestia";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var outfit = Attach(avatar, "GeneiWaso", Source + "/蛇艶 - Jaen.prefab");
        var skinned = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(renderer => !WithinGimmick(renderer.transform, outfit.transform));
        var parts = Parts(skinned, renderer => renderer.name.StartsWith("Kamikazari", StringComparison.Ordinal)
            ? "发饰" : renderer.name);
        var palettes = Palettes(outfit, PaletteFiles(Source));
        IsolateGeneiFace(outfit, folder);
        var module = Configure(outfit, folder, 7, parts, palettes);
        AddGeneiPoseGuard(module.Fx);
        RouteAuthorMenus(module, outfit);
        return outfit;
    }

    private static bool WithinGimmick(Transform child, Transform outfit)
    {
        for (Transform current = child; current != outfit && current != null; current = current.parent)
            if (current.name == "Gekkano Jaen Gimmick") return true;
        return false;
    }

    private static void IsolateGeneiFace(GameObject outfit, string folder)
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
        merge.animator = controller;
        PrefabUtility.RecordPrefabInstancePropertyModifications(merge);
    }

    private static void AddGeneiPoseGuard(AnimatorController fx)
    {
        const string pose = "GekkanoJaen_Pose";
        AnimatorBuildUtility.EnsureParameter(fx, pose, AnimatorControllerParameterType.Int);
        AnimatorBuildUtility.EnsureParameter(fx, ModularFlightModule.Mode, AnimatorControllerParameterType.Int);
        foreach (var flag in new[] { "AFK", SelestiaExpressionControls.ManualAfk, "InStation" })
            AnimatorBuildUtility.EnsureParameter(fx, flag, AnimatorControllerParameterType.Bool);
        var machine = AnimatorBuildUtility.AddLayer(fx, "Outfit pose priority");
        var ready = AnimatorBuildUtility.AddState(machine, "Ready");
        var cancel = AnimatorBuildUtility.AddState(machine, "Release outfit pose");
        machine.defaultState = ready;
        var driver = cancel.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = new List<VRC_AvatarParameterDriver.Parameter> { AnimatorBuildUtility.Set(pose, 0) };
        foreach (var flag in new[] { ModularFlightModule.Mode, "AFK", SelestiaExpressionControls.ManualAfk, "InStation" })
        {
            var transition = AnimatorBuildUtility.When(ready.AddTransition(cancel), AnimatorConditionMode.Greater, 0, pose);
            transition.AddCondition(flag == ModularFlightModule.Mode ? AnimatorConditionMode.Greater : AnimatorConditionMode.If, 0, flag);
        }
        AnimatorBuildUtility.When(cancel.AddTransition(ready), AnimatorConditionMode.Equals, 0, pose);
        SelestiaLogicMotions.Repair(fx);
        EditorUtility.SetDirty(fx);
    }
}
