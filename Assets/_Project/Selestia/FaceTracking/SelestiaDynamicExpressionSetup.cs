using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;
using LayerOrder = SelestiaResceryModule.LayerOrder;

public static partial class SelestiaDynamicExpressionSetup
{
    internal const string VendorPath = "Assets/rescery/Dynamic expression/Selestia";
    private const string VendorFxPath = VendorPath + "/FX Add.controller";
    private const string VendorAdditivePath = VendorPath + "/Selestia Additive eye.controller";
    internal const string EffectsName = "Dynamic expression";
    internal const string ExpressionLayer = "DE-Dynamic Expressions";
    internal const string EyeLayer = "Facial eye";
    internal const string VendorEnabled = "DE-Dynamic expressions on";
    internal const string InactiveState = "Dynamic Expressions Inactive";
    internal const string GestureLock = "DE-Hit Hold";
    internal const string Pause = "DE-Pause";
    internal const string FixedFace = "DE-Off exp";
    internal const string LocalExpressionUI = "SA_LocalExpressionUI";
    private const string LegacyUIOff = "DE-UI off";
    internal const string LeftGesture = "SA_FaceGestureLeft";
    internal const string RightGesture = "SA_FaceGestureRight";
    internal const string GestureLayerPrefix = "Expression Gesture ";
    private const float GestureHoldSeconds = 0.15f;
    private const string HandSelector = "DE-L R C";
    private const string ScenePath = SelestiaPaths.MainScene;
    internal const string VendorMenuPath = VendorPath + "/Selestia Expression（中文）.asset";

    [MenuItem("Selestia/Install rescery Dynamic Expression 2.02")]
    public static void Install()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the installer in Edit Mode.");

        var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(ScenePath);
        if (!scene.isLoaded) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
        if (scene.isDirty) throw new InvalidOperationException("Save the avatar scene before installing rescery.");
        var avatar = scene.GetRootGameObjects().Single(root => root.name == "Selestia").GetComponent<VRCAvatarDescriptor>();
        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        const string action = "Install dynamic expressions";
        Undo.SetCurrentGroupName(action);
        try
        {
            AttachTo(avatar, recordUndo: true);
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("Could not save the avatar scene.");
            Undo.CollapseUndoOperations(group);
        }
        catch
        {
            Undo.RevertAllDownToGroup(group);
            throw;
        }
    }

    internal static void AttachTo(VRCAvatarDescriptor avatar, bool recordUndo)
    {
        const string action = "Install dynamic expressions";
        var fx = VendorFx();
        var additive = VendorAdditive();
        var prefab = Load<GameObject>(VendorPath + "/Dynamic expression.prefab");
        var effects = avatar.transform.Find(EffectsName)?.gameObject;
        if (effects == null)
        {
            effects = (GameObject)PrefabUtility.InstantiatePrefab(prefab, avatar.transform);
            if (recordUndo) Undo.RegisterCreatedObjectUndo(effects, action);
            effects.name = EffectsName;
        }
        else if (recordUndo) Undo.RegisterFullObjectHierarchyUndo(effects, action);
        if (recordUndo) Undo.RecordObject(avatar, action);
        ConnectConstraint(effects, avatar.transform, "Constraint(Head)", "Armature/Hips/Spine/Chest/Neck/Head");
        ConnectConstraint(effects, avatar.transform, "Constraint(Breast_L.001)", "Armature/Hips/Spine/Chest/Breast_L/Breast_L.001");
        ConnectConstraint(effects, avatar.transform, "Constraint(Breast_R.001)", "Armature/Hips/Spine/Chest/Breast_R/Breast_R.001");
        VendorMerge(effects, VRCAvatarDescriptor.AnimLayerType.FX, fx, recordUndo);
        VendorMerge(effects, VRCAvatarDescriptor.AnimLayerType.Additive, additive, recordUndo);
        ConfigureAvatarDefaults(avatar);
    }

    internal static bool HasResceryModule(VRCAvatarDescriptor avatar)
    {
        var effects = avatar.transform.Find(EffectsName);
        if (!effects) return false;
        var merges = effects.GetComponents<ModularAvatarMergeAnimator>();
        bool Uses(VRCAvatarDescriptor.AnimLayerType type, string path) =>
            merges.Any(merge => merge.layerType == type && merge.animator && AssetDatabase.GetAssetPath(merge.animator) == path);
        return Uses(VRCAvatarDescriptor.AnimLayerType.FX, VendorFxPath) && Uses(VRCAvatarDescriptor.AnimLayerType.Additive, VendorAdditivePath);
    }

    internal static AnimatorController VendorFx() => Load<AnimatorController>(VendorFxPath);
    internal static AnimatorController VendorAdditive() => Load<AnimatorController>(VendorAdditivePath);

    internal static ModularAvatarMergeAnimator VendorMerge(GameObject effects, VRCAvatarDescriptor.AnimLayerType type, AnimatorController source, bool recordUndo = false)
    {
        var merge = effects.GetComponents<ModularAvatarMergeAnimator>().SingleOrDefault(m => m.animator == source);
        if (!merge) merge = recordUndo ? Undo.AddComponent<ModularAvatarMergeAnimator>(effects) : effects.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = source;
        merge.layerType = type;
        merge.pathMode = MergeAnimatorPathMode.Absolute;
        merge.matchAvatarWriteDefaults = true;
        merge.deleteAttachedAnimator = false;
        if (recordUndo) PrefabUtility.RecordPrefabInstancePropertyModifications(merge);
        return merge;
    }

    private static void ConfigureAvatarDefaults(VRCAvatarDescriptor avatar)
    {
        // The vendor prefab enables its HUD. Hide it on this instance until the
        // wearer's local toggle enables it, including before the first FX evaluation.
        var ui = avatar.transform.Find(EffectsName + "/表情UI/Aim").gameObject;
        if (ui.activeSelf)
        {
            ui.SetActive(false);
            PrefabUtility.RecordPrefabInstancePropertyModifications(ui);
            EditorUtility.SetDirty(ui);
        }
    }

    private static T Load<T>(string path) where T : Object
    {
        var asset = AssetDatabase.LoadAssetAtPath<T>(path);
        if (asset == null) throw new InvalidOperationException("Missing asset: " + path);
        return asset;
    }

    private static IEnumerable<AnimatorStateMachine> Machines(AnimatorStateMachine root)
    {
        yield return root;
        foreach (var child in root.stateMachines)
            foreach (var machine in Machines(child.stateMachine))
                yield return machine;
    }

    private static void ConnectConstraint(GameObject effects, Transform avatar, string anchor, string bonePath)
    {
        var constraint = effects.transform.Find(anchor)?.GetComponent<ParentConstraint>();
        var bone = avatar.Find(bonePath);
        if (constraint == null || constraint.sourceCount != 1 || bone == null)
            throw new InvalidOperationException("Could not connect rescery constraint: " + anchor);
        constraint.SetSource(0, new ConstraintSource { sourceTransform = bone, weight = 1f });
        PrefabUtility.RecordPrefabInstancePropertyModifications(constraint);
    }

    internal static void ConfigureMergedControllers(LayerOrder fxOrder, LayerOrder additiveOrder, bool hasFaceTracking = false)
    {
        var fx = fxOrder.Controller;
        var purchasedFx = fxOrder.Purchased;
        additiveOrder.RequiredPurchased(EyeLayer);
        var stockHands = new[] { fxOrder.RequiredDescriptor("Left Hand"), fxOrder.RequiredDescriptor("Right Hand") };
        // rescery owns touch expressions. Keep the stock layer indices for external references.
        var layers = fx.layers;
        foreach (string name in new[] { "NadeNade_Head", "NadeNade_UpperArm_L", "NadeNade_UpperArm_R", "Cheek_L_Stretch", "Cheek_R_Stretch" })
            layers[fxOrder.FinalIndex(fxOrder.RequiredDescriptor(name))].defaultWeight = 0f;
        fx.layers = layers;
        var defaults = fx.parameters;
        defaults.Single(p => p.name == VendorEnabled).defaultBool = true;
        fx.parameters = defaults;
        var gestureFilters = ConfigureGestureInputs(fxOrder);
        ConfigureTwoHandRelease(fxOrder);
        var mouthTiming = ConfigureMouthContact(fxOrder);
        ConfigureExpressionOptions(fxOrder);
        ConfigureNaturalRest(purchasedFx, stockHands);
        RepairExpressionEyes(purchasedFx);

        var hands = fxOrder.RequiredPurchased(HandSelector).stateMachine;
        // Let saved right-hand and two-hand selections dispatch before the left-hand driver runs.
        var select = hands.AppendState("Select hand");
        select.motion = Load<AnimationClip>(VendorPath + "/Animation/Empty空.anim");
        select.writeDefaultValues = true;
        var fallback = Immediate(select, hands.defaultState);
        fallback.AppendCondition(AnimatorConditionMode.IfNot, 0f, "DE-R C");
        fallback.AppendCondition(AnimatorConditionMode.IfNot, 0f, HandSelector);
        hands.defaultState = select;
        foreach (var driver in hands.states.SelectMany(s => s.state.behaviours).OfType<VRCAvatarParameterDriver>())
        {
            driver.localOnly = true;
            EditorUtility.SetDirty(driver);
        }

        foreach (var layer in purchasedFx.Where(l => l.name == "DE-Eye Contact" || l.name == "DE-Chest Contact" || l.name == "DE-Pat Contact"))
        {
            var machine = layer.stateMachine;
            machine.anyStateTransitions = machine.anyStateTransitions
                .Where(t => !t.conditions.Any(c => IsStockTouchToggle(c.parameter))).ToArray();
            foreach (var driver in machine.states.SelectMany(s => s.state.behaviours).OfType<VRCAvatarParameterDriver>())
                if (driver.parameters.RemoveAll(p => IsStockTouchToggle(p.name)) > 0) EditorUtility.SetDirty(driver);
            EditorUtility.SetDirty(machine);
        }
        ConfigureOwnership(fxOrder, purchasedFx.Concat(stockHands).Select(layer => layer.stateMachine)
            .Concat(gestureFilters).Append(mouthTiming), hasFaceTracking, true);
        ConfigureOwnership(additiveOrder, additiveOrder.Purchased.Select(layer => layer.stateMachine),
            hasFaceTracking, false);
        EditorUtility.SetDirty(fx);
    }

    private static AnimatorStateMachine[] ConfigureGestureInputs(LayerOrder order)
    {
        var fx = order.Controller;
        var clock = Load<AnimationClip>(VendorPath + "/Animation/Empty空.anim");
        if (clock.length <= 0f) throw new InvalidOperationException("Missing gesture timer duration.");
        if (!fx.parameters.Any(p => p.name == "IsLocal")) fx.AppendParameter("IsLocal", AnimatorControllerParameterType.Bool);
        var filters = new[] { AddGestureFilter(order, "Left", LeftGesture, clock), AddGestureFilter(order, "Right", RightGesture, clock) };
        foreach (var layer in order.Purchased)
        foreach (var machine in Machines(layer.stateMachine))
        foreach (var transition in machine.anyStateTransitions.Concat(machine.states.SelectMany(s => s.state.transitions)))
        {
            var conditions = transition.conditions;
            if (!conditions.Any(c => c.parameter == "GestureLeft" || c.parameter == "GestureRight")) continue;
            for (int i = 0; i < conditions.Length; i++)
            {
                if (conditions[i].parameter == "GestureLeft") conditions[i].parameter = LeftGesture;
                if (conditions[i].parameter == "GestureRight") conditions[i].parameter = RightGesture;
            }
            transition.conditions = conditions;
            transition.canTransitionToSelf = false;
            EditorUtility.SetDirty(transition);
        }
        return filters;
    }

    private static AnimatorStateMachine AddGestureFilter(LayerOrder order, string hand, string accepted, AnimationClip clock)
    {
        var fx = order.Controller;
        string layerName = GestureLayerPrefix + hand;
        string input = "Gesture" + hand;
        if (!fx.parameters.Any(p => p.name == accepted)) fx.AppendParameter(accepted, AnimatorControllerParameterType.Int);
        var machine = ReplaceLogicLayer(order, layerName);
        var wait = machine.AppendState("Wait");
        var commit = machine.AppendState("Accept gesture");
        // These always-on logic layers use the controller's Write Defaults convention
        // and a clip with no bindings, so they leave lower facial and outfit curves alone.
        wait.writeDefaultValues = commit.writeDefaultValues = true;
        wait.motion = commit.motion = clock;
        machine.defaultState = wait;
        var driver = commit.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        if (!driver) throw new InvalidOperationException("Unity could not create the parameter driver for " + layerName +
            ". Check the script compilation log before rebuilding.");
        driver.localOnly = true;
        driver.parameters.Add(new VRC.SDKBase.VRC_AvatarParameterDriver.Parameter
        {
            type = VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Copy, source = input, name = accepted
        });
        Immediate(commit, wait).AppendCondition(AnimatorConditionMode.If, 0f, "IsLocal");

        for (int gesture = 0; gesture < 8; gesture++)
        {
            var pending = machine.AppendState("Hold " + gesture);
            pending.writeDefaultValues = true;
            pending.motion = clock;
            var start = Immediate(wait, pending);
            start.AppendCondition(AnimatorConditionMode.If, 0f, "IsLocal");
            start.AppendCondition(AnimatorConditionMode.Equals, gesture, input);
            start.AppendCondition(AnimatorConditionMode.NotEqual, gesture, accepted);
            // A different input cancels the entire dwell, including on the deadline frame.
            Immediate(pending, wait).AppendCondition(AnimatorConditionMode.NotEqual, gesture, input);
            var accept = Immediate(pending, commit);
            accept.hasExitTime = true;
            accept.exitTime = GestureHoldSeconds / clock.length;
            accept.AppendCondition(AnimatorConditionMode.Equals, gesture, input);
        }
        return machine;
    }

    private static AnimatorStateTransition Immediate(AnimatorState from, AnimatorState to)
    {
        var transition = from.AppendTransition(to);
        transition.hasExitTime = false;
        transition.duration = 0f;
        return transition;
    }

    private static bool RetiredExpressionOption(string name) => name == FixedFace || name == Pause;

    private static void ConfigureExpressionOptions(LayerOrder order)
    {
        var fx = order.Controller;
        var uiMachine = order.RequiredPurchased("DE-UI Off").stateMachine;
        var shown = uiMachine.states.Single(s => s.state.name == "UI on").state;
        var hidden = uiMachine.states.Single(s => s.state.name == "UI off").state;
        if (!fx.parameters.Any(p => p.name == LocalExpressionUI))
            fx.AppendParameter(LocalExpressionUI, AnimatorControllerParameterType.Bool);
        foreach (var transition in uiMachine.anyStateTransitions)
        {
            var conditions = transition.conditions;
            int legacy = Array.FindIndex(conditions, c => c.parameter == LegacyUIOff);
            if (legacy >= 0)
            {
                conditions[legacy].parameter = LocalExpressionUI;
                conditions[legacy].mode = transition.destinationState == shown ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot;
                transition.conditions = conditions;
                EditorUtility.SetDirty(transition);
            }
            if (transition.destinationState == shown && !HasCondition(transition, "IsLocal", AnimatorConditionMode.If))
            {
                transition.AppendCondition(AnimatorConditionMode.If, 0f, "IsLocal");
                EditorUtility.SetDirty(transition);
            }
        }
        if (!uiMachine.anyStateTransitions.Any(t => t.destinationState == hidden && HasCondition(t, "IsLocal", AnimatorConditionMode.IfNot)))
        {
            var remote = uiMachine.AppendAnyTransition(hidden);
            remote.hasExitTime = false;
            remote.duration = 0f;
            remote.canTransitionToSelf = false;
            remote.AppendCondition(AnimatorConditionMode.IfNot, 0f, "IsLocal");
            EditorUtility.SetDirty(remote);
        }
        uiMachine.defaultState = hidden;
        EditorUtility.SetDirty(uiMachine);

        // Every face publishes its own indicator on entry. The old layer-weight
        // initializer wrote zero afterwards when the resting face was already playing.
        var enableExpressions = order.RequiredPurchased("DE-Expression Layer Control").stateMachine
            .states.Single(s => s.state.name == "Weight 1").state;
        foreach (var driver in enableExpressions.behaviours.OfType<VRCAvatarParameterDriver>())
            if (driver.parameters.RemoveAll(p => p.name == "DE-Local UI") > 0) EditorUtility.SetDirty(driver);

        var animatorParameters = fx.parameters.Where(p => p.name != LegacyUIOff).ToArray();
        animatorParameters.Single(p => p.name == "DE-Local UI").defaultInt = 2;
        foreach (var option in animatorParameters.Where(p => RetiredExpressionOption(p.name) || p.name == LocalExpressionUI))
            option.defaultBool = false;
        fx.parameters = animatorParameters;
        foreach (var layer in order.Purchased)
        foreach (var machine in Machines(layer.stateMachine))
        foreach (var driver in machine.behaviours.Concat(machine.states.SelectMany(s => s.state.behaviours)).OfType<VRCAvatarParameterDriver>())
            if (driver.parameters.RemoveAll(p => RetiredExpressionOption(p.name)) > 0) EditorUtility.SetDirty(driver);
    }

    private static bool IsStockTouchToggle(string name) => name == "NadeNade_Head_toggle" || name == "NadeNade_Arm_toggle";

    private static void SetOnEntry(VRCAvatarParameterDriver driver, string name, float value)
    {
        var operation = driver.parameters.SingleOrDefault(p => p.name == name);
        if (operation == null)
        {
            operation = new VRC.SDKBase.VRC_AvatarParameterDriver.Parameter { name = name };
            driver.parameters.Add(operation);
        }
        operation.type = VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set;
        operation.value = value;
        EditorUtility.SetDirty(driver);
    }

    private static AnimatorStateMachine ReplaceLogicLayer(LayerOrder order, string name)
    {
        var controller = order.Controller;
        var machine = new AnimatorStateMachine { name = name };
        var previous = order.OptionalDescriptor(name);
        if (previous == null)
        {
            var layer = new AnimatorControllerLayer { name = name, defaultWeight = 1f, stateMachine = machine };
            controller.layers = controller.layers.Append(layer).ToArray();
        }
        else
        {
            // Preserve external layer-control and sync indices while refreshing our generated logic.
            var layers = controller.layers;
            layers[order.FinalIndex(previous)].stateMachine = machine;
            controller.layers = layers;
        }
        return machine;
    }
}
