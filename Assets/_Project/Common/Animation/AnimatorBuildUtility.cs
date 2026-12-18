using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Avatars.Components;
using VRC.Dynamics;
using VRC.SDKBase;
using Object = UnityEngine.Object;

// Write Defaults On animator construction for generated FX controllers.
internal static class AnimatorBuildUtility
{
    internal const string IsLocal = "IsLocal";

    // A controller owns its nested states, behaviours and clips. Replace its serialized graph together
    // while keeping the destination metadata, so other prefabs continue to resolve the same asset.
    internal static AnimatorController CopyController(string source, string destination)
    {
        if (File.Exists(destination))
        {
            if (!AssetDatabase.LoadAssetAtPath<AnimatorController>(destination) ||
                AssetDatabase.LoadAllAssetsAtPath(destination).Any(asset => asset && EditorUtility.IsDirty(asset)))
                throw new InvalidOperationException("Cannot replace a different or unsaved controller at " + destination);
            File.Copy(source, destination, true);
            AssetDatabase.ImportAsset(destination, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        }
        else if (!AssetDatabase.CopyAsset(source, destination))
            throw new IOException("Could not copy the controller from " + source + " to " + destination);
        return AssetDatabase.LoadAssetAtPath<AnimatorController>(destination)
            ?? throw new InvalidDataException("Could not load the copied controller: " + destination);
    }

    // MA2BT can use a Float in the compiled Animator for a Bool or Int in the expression menu.
    // Each playable owns its own types and defaults. Some FX internals are driven by animation curves.
    internal static void SetInput(AnimatorControllerPlayable controller, AnimatorControllerParameter input, float value)
    {
        switch (input.type)
        {
            case AnimatorControllerParameterType.Float: controller.SetFloat(input.name, value); break;
            case AnimatorControllerParameterType.Int: controller.SetInteger(input.name, Mathf.RoundToInt(value)); break;
            case AnimatorControllerParameterType.Bool: controller.SetBool(input.name, value > 0.5f); break;
            default: throw new InvalidOperationException("Unexpected expression Animator type for " + input.name);
        }
    }

    internal static void ApplyDefaults(AnimatorControllerPlayable controller, VRCExpressionParameters expressions,
        IReadOnlyDictionary<string, AnimatorControllerParameter> inputs = null)
    {
        if (!expressions) return;
        inputs ??= Enumerable.Range(0, controller.GetParameterCount()).Select(controller.GetParameter).ToDictionary(p => p.name);
        foreach (var parameter in expressions.parameters)
        {
            if (parameter == null || string.IsNullOrEmpty(parameter.name) ||
                !inputs.TryGetValue(parameter.name, out var input) || controller.IsParameterControlledByCurve(input.name)) continue;
            SetInput(controller, input, parameter.defaultValue);
        }
    }

    internal static AnimatorStateMachine AddLayer(AnimatorController fx, string name, float weight = 1f)
    {
        fx.AddLayer(name);
        var layers = fx.layers;
        layers[layers.Length - 1].defaultWeight = weight;
        fx.layers = layers;
        return layers[layers.Length - 1].stateMachine;
    }

    // A new controller asset starts with one empty base layer. Name it instead of leaving an unused layer.
    internal static AnimatorStateMachine UseBaseLayer(AnimatorController fx, string name, float weight = 1f)
    {
        var layers = fx.layers;
        layers[0].name = name;
        layers[0].defaultWeight = weight;
        fx.layers = layers;
        return layers[0].stateMachine;
    }

    internal static AnimatorState AddState(AnimatorStateMachine machine, string name, Motion motion = null)
    {
        var state = machine.AddState(name);
        state.writeDefaultValues = true;
        state.motion = motion;
        return state;
    }

    internal static AnimatorStateTransition Instant(AnimatorStateTransition transition)
    {
        transition.hasExitTime = false;
        transition.hasFixedDuration = true;
        transition.duration = 0f;
        transition.canTransitionToSelf = false;
        return transition;
    }

    internal static AnimatorStateTransition When(AnimatorStateTransition transition, AnimatorConditionMode mode, float threshold,
        string parameter)
    {
        Instant(transition).AddCondition(mode, threshold, parameter);
        return transition;
    }

    internal static void EnsureParameter(AnimatorController fx, string name, AnimatorControllerParameterType type)
    {
        var existing = fx.parameters.FirstOrDefault(p => p.name == name);
        if (existing == null) fx.AddParameter(name, type);
        else if (existing.type != type) throw new InvalidOperationException("Unexpected animator parameter type: " + name);
    }

    // One Write Defaults On state per Int value, entered from Any State. Value zero is the default state.
    internal static AnimatorState[] AddIntSelector(AnimatorStateMachine machine, string parameter, IReadOnlyList<string> names,
        IReadOnlyList<Motion> motions = null)
    {
        var states = new AnimatorState[names.Count];
        for (int value = 0; value < names.Count; value++)
        {
            states[value] = AddState(machine, names[value], motions?[value]);
            if (value == 0) machine.defaultState = states[value];
            When(machine.AddAnyStateTransition(states[value]), AnimatorConditionMode.Equals, value, parameter);
        }
        return states;
    }

    internal static VRC_AvatarParameterDriver.Parameter Set(string name, float value) =>
        new VRC_AvatarParameterDriver.Parameter { name = name, value = value, type = VRC_AvatarParameterDriver.ChangeType.Set };

    // A transient submenu request: opening an entry sets the request locally, which a state converts into the
    // synchronized assignments. Leaving the menu returns the request, and this layer, to idle.
    internal static AnimatorState AddSelectionChoice(AnimatorStateMachine machine, AnimatorState idle, string stateName,
        string requestParameter, int requestValue, IEnumerable<VRC_AvatarParameterDriver.Parameter> assignments)
    {
        var state = AddState(machine, stateName);
        var enter = When(machine.AddAnyStateTransition(state), AnimatorConditionMode.Equals, requestValue, requestParameter);
        enter.AddCondition(AnimatorConditionMode.If, 0, IsLocal);
        var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = assignments.ToList();
        When(state.AddTransition(idle), AnimatorConditionMode.Equals, 0, requestParameter);
        return state;
    }

    // A layer that maps request values firstRequestValue.. to target values 0.., for example submenu entries
    // that select the hairstyle whose palette they show.
    internal static AnimatorStateMachine AddSubmenuSelectionLayer(AnimatorController fx, string layerName, string idleState,
        string requestParameter, string targetParameter, IReadOnlyList<string> stateNames, int firstRequestValue = 1)
    {
        EnsureParameter(fx, requestParameter, AnimatorControllerParameterType.Int);
        EnsureParameter(fx, targetParameter, AnimatorControllerParameterType.Int);
        EnsureParameter(fx, IsLocal, AnimatorControllerParameterType.Bool);
        var machine = AddLayer(fx, layerName);
        var idle = AddState(machine, idleState);
        machine.defaultState = idle;
        for (int i = 0; i < stateNames.Count; i++)
            AddSelectionChoice(machine, idle, stateNames[i], requestParameter, i + firstRequestValue, new[] { Set(targetParameter, i) });
        return machine;
    }

    // A constant float curve held for one frame, as used by visibility and toggle clips.
    internal static void SetConstant(AnimationClip clip, Transform avatarRoot, Transform target, Type type, string property, bool on)
    {
        string path = AnimationUtility.CalculateTransformPath(target, avatarRoot);
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property),
            AnimationCurve.Constant(0f, 1f / 60f, on ? 1f : 0f));
    }

    // Shows or hides a hairstyle or accessory module. MA can relocate PhysBones and colliders to the merged
    // skeleton outside the module, so their enabled state is animated directly as well.
    internal static void AddModuleVisibility(AnimationClip clip, Transform avatarRoot, GameObject module, bool shown)
    {
        SetConstant(clip, avatarRoot, module.transform, typeof(GameObject), "m_IsActive", shown);
        foreach (var physics in module.GetComponentsInChildren<Behaviour>(true))
            if (physics is VRCPhysBoneBase || physics is VRCPhysBoneColliderBase)
                SetConstant(clip, avatarRoot, physics.transform, physics.GetType(), "m_Enabled", shown && physics.enabled);
    }

    // Shows or hides renderers that stay in the hierarchy, such as stock hair kept for its native animations.
    internal static void AddRendererVisibility(AnimationClip clip, Transform avatarRoot, IEnumerable<Renderer> renderers, bool shown)
    {
        foreach (var renderer in renderers)
            SetConstant(clip, avatarRoot, renderer.transform, renderer.GetType(), "m_Enabled", shown);
    }

    internal static AnimationClip AddClip(Object owner, string name)
    {
        var clip = new AnimationClip { name = name };
        AssetDatabase.AddObjectToAsset(clip, owner);
        return clip;
    }

    // States of a machine and of its nested machines.
    internal static IEnumerable<AnimatorState> States(AnimatorStateMachine machine) =>
        machine.states.Select(child => child.state)
            .Concat(machine.stateMachines.SelectMany(child => States(child.stateMachine)));

    // A null motion in a Write Defaults Off FX state can mute animated properties below it. Give the
    // listed logic layers' empty WD Off states a curve-free clip instead.
    internal static int FillEmptyStates(AnimatorController controller, IReadOnlyCollection<string> layerNames, Func<AnimationClip> idle)
    {
        var states = controller.layers
            .Where(layer => layerNames.Contains(layer.name))
            .SelectMany(layer => States(layer.stateMachine))
            .Where(state => !state.writeDefaultValues && !state.motion)
            .ToArray();
        if (states.Length == 0) return 0;
        var motion = idle();
        if (!motion || !motion.empty) throw new InvalidOperationException("Expected a curve-free idle clip without events.");
        foreach (var state in states)
        {
            state.motion = motion;
            EditorUtility.SetDirty(state);
        }
        EditorUtility.SetDirty(controller);
        return states.Length;
    }
}
