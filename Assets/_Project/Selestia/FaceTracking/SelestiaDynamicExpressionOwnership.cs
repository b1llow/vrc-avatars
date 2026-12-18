using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Blendable = VRC.SDKBase.VRC_AnimatorLayerControl.BlendableLayer;
using LayerOrder = SelestiaResceryModule.LayerOrder;
using Tracking = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

public static partial class SelestiaDynamicExpressionSetup
{
    internal const string EyeTrackingEnabled = "FT/EyeTrackingEnabled";
    internal const string MouthTrackingEnabled = "FT/MouthTrackingEnabled";
    internal const string OwnershipLayer = "DE-Expression Ownership";
    internal const string EyeOwnershipLayer = "Expression Eye Ownership";

    private static void ConfigureOwnership(LayerOrder order, IEnumerable<AnimatorStateMachine> owned,
        bool hasFaceTracking, bool isFx)
    {
        var controller = order.Controller;
        var empty = Load<AnimationClip>(VendorPath + "/Animation/Empty空.anim");
        var inputs = hasFaceTracking
            ? new[] { SelestiaResceryModule.DynamicEnabled, EyeTrackingEnabled, MouthTrackingEnabled }
            : new[] { SelestiaResceryModule.DynamicEnabled };
        foreach (string input in inputs)
        {
            var existing = controller.parameters.SingleOrDefault(p => p.name == input);
            if (existing == null)
                controller.AppendParameter(input, AnimatorControllerParameterType.Bool, defaultBool: true);
            else if (existing.type != AnimatorControllerParameterType.Bool)
                throw new InvalidOperationException("Expected Bool animator parameter " + input);
        }

        // Weights suppress motion. States still execute behaviours at zero weight, so also
        // park the owning graphs to prevent their contact drivers and tracking requests from firing.
        var targets = owned.ToHashSet();
        foreach (var machine in targets)
        {
            var initial = machine.defaultState;
            foreach (var nested in Machines(machine))
                foreach (var transition in nested.anyStateTransitions)
                    RequireDynamic(transition, inputs);
            var inactive = OwnershipState(machine, InactiveState, empty);
            machine.defaultState = inactive;
            RequireDynamic(Immediate(inactive, initial), inputs);
            var exits = inputs.Select(name =>
            {
                var exit = machine.AppendAnyTransition(inactive);
                exit.duration = 0f;
                exit.hasExitTime = false;
                exit.canTransitionToSelf = false;
                RequireInactive(exit, name);
                return exit;
            }).ToArray();
            machine.anyStateTransitions = exits.Concat(machine.anyStateTransitions.Except(exits)).ToArray();
            EditorUtility.SetDirty(machine);
        }

        var gate = ReplaceLogicLayer(order, isFx ? OwnershipLayer : EyeOwnershipLayer);
        var off = OwnershipState(gate, InactiveState, isFx ? EffectsVisibility(false) : empty);
        var on = OwnershipState(gate, "Dynamic Expressions Active", isFx ? EffectsVisibility(true) : empty);
        gate.defaultState = off;
        RequireDynamic(Immediate(off, on), inputs);
        foreach (string input in inputs) RequireInactive(Immediate(on, off), input);

        var layers = controller.layers;
        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            if (!targets.Contains(layer.stateMachine)) continue;
            if (i == 0) throw new InvalidOperationException("Cannot suppress the playable base layer: " + layer.name);
            SetOwnershipWeight(off, isFx, i, 0f);
            // The vendor's Weight 0/1 states explicitly restore the stock hand weights on entry.
            // A second writer here would race those states on the frame the preference is restored.
            if (!isFx || (layer.stateMachine != order.RequiredDescriptor("Left Hand").stateMachine &&
                layer.stateMachine != order.RequiredDescriptor("Right Hand").stateMachine))
                SetOwnershipWeight(on, isFx, i, layer.defaultWeight);
        }
        if (isFx)
        {
            // Release any last contact gaze or chewing request. Triturbo converts this same
            // standard SDK behaviour into the request consumed by its native tracking router.
            var release = off.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
            release.trackingEyes = release.trackingMouth = Tracking.Tracking;
            var clear = off.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            foreach (string name in new[] { GestureLock, "DE-Eye Move off", "DE-Local UI",
                "DE-Local Chew UI 咀嚼", "DE-Local Pull&Poke Cheek UI 戳拉脸" })
                SetOnEntry(clear, name, 0f);
            var owner = off.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            owner.localOnly = true;
            foreach (string name in new[] { LeftGesture, RightGesture, AcceptedMouth }) SetOnEntry(owner, name, 0f);
        }
        EditorUtility.SetDirty(controller);
    }

    private static void RequireDynamic(AnimatorStateTransition transition, string[] inputs)
    {
        foreach (string name in inputs)
            transition.AppendCondition(name == SelestiaResceryModule.DynamicEnabled ? AnimatorConditionMode.If :
                AnimatorConditionMode.IfNot, 0f, name);
    }

    private static void RequireInactive(AnimatorStateTransition transition, string name)
    {
        transition.AppendCondition(name == SelestiaResceryModule.DynamicEnabled ? AnimatorConditionMode.IfNot :
            AnimatorConditionMode.If, 0f, name);
    }

    private static AnimatorState OwnershipState(AnimatorStateMachine machine, string name, AnimationClip clip)
    {
        var state = machine.AppendState(name);
        state.motion = clip;
        state.writeDefaultValues = true;
        return state;
    }

    private static AnimationClip EffectsVisibility(bool active)
    {
        var clip = new AnimationClip { name = active ? "Show dynamic expression effects" : "Hide dynamic expression effects", frameRate = 60f };
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(EffectsName, typeof(GameObject), "m_IsActive"),
            AnimationCurve.Constant(0, 1f / 60f, active ? 1f : 0f));
        return clip;
    }

    private static void SetOwnershipWeight(AnimatorState state, bool isFx, int index, float weight)
    {
        var control = state.AddStateMachineBehaviour<VRCAnimatorLayerControl>();
        control.playable = isFx ? Blendable.FX : Blendable.Additive;
        control.layer = index;
        control.goalWeight = weight;
        control.blendDuration = 0f;
    }
}
