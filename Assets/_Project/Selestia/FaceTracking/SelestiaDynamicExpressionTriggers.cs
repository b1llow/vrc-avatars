using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using LayerOrder = SelestiaResceryModule.LayerOrder;
using TrackingType = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

public static partial class SelestiaDynamicExpressionSetup
{
    internal const string MouthTimingLayer = "Mouth Contact Timing";
    internal const string AcceptedMouth = "SA_MouthOpenDepth";
    private const string MouthDepth = "DE-Bite-Chew_Float";
    private const string ChewEnabled = "DE-chew on";
    private const float OpenDepth = 0.20f;
    private const float ReleaseDepth = 0.15f;
    private const float ChewDepth = 0.70f;
    private const float EaseDepth = 0.60f;
    private const float ReleaseDelay = 0.10f;
    // The synced sample is zero at rest, the actual shallow opening, or one for a bite.
    // Decode between the ranges so network quantization cannot change the gesture.
    private const float OpenSignal = 0.075f;
    private const float BiteSignal = 0.85f;

    private static bool HasCondition(AnimatorStateTransition transition, string parameter, AnimatorConditionMode mode)
    {
        return transition.conditions.Any(c => c.parameter == parameter && c.mode == mode);
    }

    private static void RepairExpressionEyes(AnimatorControllerLayer[] purchased)
    {
        var installed = purchased.ToDictionary(layer => layer.name, layer => layer.stateMachine);
        // The menu uses three independent toggles. Turning off the selected hand can
        // leave all three false while a fist or wink is still playing.
        foreach (var (layer, rest) in new[] {
            (ExpressionLayer, "2 Smile睁眼笑"), ("DE-ECA", "ECA-2 Smile"),
            ("DE-Fist Motion", "Empty空"), ("DE-ECA-Fist Motion", "Empty空") })
        {
            var machine = installed[layer];
            var destination = machine.states.Single(child => child.state.name == rest).state;
            machine.defaultState = destination;
            ReleaseWhenNoHandSelected(machine, destination);
        }
    }

    private static void ReleaseWhenNoHandSelected(AnimatorStateMachine machine, AnimatorState rest)
    {
        var selectors = new[] { "DE-L C", "DE-R C", HandSelector };
        if (machine.anyStateTransitions.Any(t => t.destinationState == rest &&
            selectors.All(p => HasCondition(t, p, AnimatorConditionMode.IfNot)))) return;

        var release = machine.AppendAnyTransition(rest);
        release.hasExitTime = false;
        release.hasFixedDuration = true;
        release.duration = 0.25f;
        release.canTransitionToSelf = false;
        foreach (string selector in selectors) release.AppendCondition(AnimatorConditionMode.IfNot, 0f, selector);
        release.AppendCondition(AnimatorConditionMode.If, 0f, VendorEnabled);
        release.AppendCondition(AnimatorConditionMode.IfNot, 0f, "AFK");
        release.AppendCondition(AnimatorConditionMode.IfNot, 0f, GestureLock);
        EditorUtility.SetDirty(release);
        EditorUtility.SetDirty(machine);
    }

    private static void ConfigureTwoHandRelease(LayerOrder order)
    {
        foreach (var layer in order.Purchased.Where(l => l.name == ExpressionLayer || l.name == "DE-ECA"))
            ConfigureMismatchedHands(layer.stateMachine);

        var fist = order.RequiredPurchased("DE-Fist Motion").stateMachine;
        var bothReleased = fist.anyStateTransitions.SingleOrDefault(t => HasCondition(t, HandSelector, AnimatorConditionMode.If) &&
            HasCondition(t, LeftGesture, AnimatorConditionMode.NotEqual) && HasCondition(t, RightGesture, AnimatorConditionMode.NotEqual));
        if (bothReleased != null)
        {
            // Either fist opening must also release the separate squint overlay.
            var rightReleased = fist.AppendAnyTransition(bothReleased.destinationState);
            EditorUtility.CopySerialized(bothReleased, rightReleased);
            rightReleased.conditions = bothReleased.conditions.Where(c => c.parameter != LeftGesture).ToArray();
            bothReleased.conditions = bothReleased.conditions.Where(c => c.parameter != RightGesture).ToArray();
            EditorUtility.SetDirty(bothReleased);
            EditorUtility.SetDirty(rightReleased);
        }
    }

    private static void ConfigureMismatchedHands(AnimatorStateMachine main)
    {
        bool IsReleased(AnimatorStateTransition t, string hand) => t.conditions.Any(c =>
            c.parameter == hand && c.mode == AnimatorConditionMode.Equals && c.threshold == 0f);
        var idle = main.anyStateTransitions.Single(t => IsReleased(t, LeftGesture) && IsReleased(t, RightGesture));
        // Animator conditions compare a parameter to a literal. Cover each valid left
        // value so every unequal pair can release the last matching pose.
        for (int gesture = 0; gesture < 8; gesture++)
        {
            if (main.anyStateTransitions.Any(t => t.destinationState == idle.destinationState &&
                HasCondition(t, HandSelector, AnimatorConditionMode.If) && t.conditions.Any(c =>
                    c.parameter == RightGesture && c.mode == AnimatorConditionMode.NotEqual && c.threshold == gesture))) continue;
            var release = main.AppendAnyTransition(idle.destinationState);
            EditorUtility.CopySerialized(idle, release);
            var conditions = release.conditions;
            for (int i = 0; i < conditions.Length; i++)
            {
                if (conditions[i].parameter == LeftGesture || conditions[i].parameter == RightGesture)
                    conditions[i].threshold = gesture;
                if (conditions[i].parameter == RightGesture) conditions[i].mode = AnimatorConditionMode.NotEqual;
            }
            release.conditions = conditions;
            release.AppendCondition(AnimatorConditionMode.IfNot, 0f, "AFK");
            EditorUtility.SetDirty(release);
        }
    }

    private static void ConfigureNaturalRest(AnimatorControllerLayer[] purchased, AnimatorControllerLayer[] hands)
    {
        // These stock hand layers are still evaluated at zero weight. Their raw gesture
        // states must not take eye movement away when somebody picks up an object.
        foreach (var hand in hands)
        foreach (var entry in hand.stateMachine.states)
        {
            foreach (var control in entry.state.behaviours.OfType<VRCAnimatorTrackingControl>())
            {
                if (control.trackingEyes == TrackingType.NoChange) continue;
                control.trackingEyes = TrackingType.NoChange;
                EditorUtility.SetDirty(control);
            }
        }

        foreach (var layer in purchased.Where(l => l.name == ExpressionLayer || l.name == "DE-ECA"))
        {
            var machine = layer.stateMachine;
            bool isFace = layer.name == ExpressionLayer;
            var idle = machine.states.Single(s => s.state.name == (isFace ? "0 Idle待机表情" : "ECA-0 Idle")).state;
            var smile = machine.states.Single(s => s.state.name == (isFace ? "2 Smile睁眼笑" : "ECA-2 Smile")).state;
            // Use the authored smile and its companion eye animation on every rest route.
            // Selecting the expression never changes the wearer's actual hand parameters.
            foreach (var transition in machine.anyStateTransitions.Concat(machine.states.SelectMany(s => s.state.transitions))
                .Where(t => t.destinationState == idle))
            {
                transition.destinationState = smile;
                EditorUtility.SetDirty(transition);
            }
            // The vendor routes every chair to its AFK state and locks the face on entry.
            // Only real AFK (or the vendor's suspended mode) should enter that state.
            var away = machine.states.Single(s => s.state.name == "AFK空").state;
            machine.anyStateTransitions = machine.anyStateTransitions.Where(t => t.destinationState != away ||
                !HasCondition(t, "InStation", AnimatorConditionMode.If)).ToArray();
            foreach (var transition in away.transitions.Concat(machine.anyStateTransitions))
            {
                if (!HasCondition(transition, "InStation", AnimatorConditionMode.IfNot)) continue;
                transition.conditions = transition.conditions.Where(c => c.parameter != "InStation").ToArray();
                EditorUtility.SetDirty(transition);
            }
            EditorUtility.SetDirty(machine);
        }
    }

    private static AnimatorStateMachine ConfigureMouthContact(LayerOrder order)
    {
        var timing = AddMouthContactTiming(order);
        var machine = order.RequiredPurchased("DE-Chew Override").stateMachine;
        var states = machine.states.Select(s => s.state).ToDictionary(s => s.name);
        var reset = states["Reset"];
        var open = states["Open Mouth Motion 张嘴"];
        var bite = states["Chewing starts to override 咀嚼开始覆盖"];
        var loop = states["Chewing Loop  咀嚼循环"];
        machine.anyStateTransitions = machine.anyStateTransitions.Where(t => t.destinationState != open).ToArray();

        var release = machine.anyStateTransitions.SingleOrDefault(t => t.destinationState == reset &&
            !HasCondition(t, ChewEnabled, AnimatorConditionMode.IfNot)) ?? machine.AppendAnyTransition(reset);
        release.conditions = Array.Empty<AnimatorCondition>();
        release.hasExitTime = false;
        release.hasFixedDuration = true;
        release.duration = 0.12f;
        release.canTransitionToSelf = false;
        release.AppendCondition(AnimatorConditionMode.Less, OpenSignal, AcceptedMouth);
        EditorUtility.SetDirty(release);

        MouthTransition(reset, bite, AnimatorConditionMode.Greater, BiteSignal);
        MouthTransition(open, bite, AnimatorConditionMode.Greater, BiteSignal);
        foreach (var from in new[] { reset, bite, loop })
        {
            var shallow = MouthTransition(from, open, AnimatorConditionMode.Less, BiteSignal);
            shallow.AppendCondition(AnimatorConditionMode.Greater, OpenSignal, AcceptedMouth);
        }
        open.timeParameter = AcceptedMouth;
        open.timeParameterActive = true;
        EditorUtility.SetDirty(open);
        string indicator = open.behaviours.OfType<VRCAvatarParameterDriver>().Single().parameters.Single().name;
        var driver = reset.behaviours.OfType<VRCAvatarParameterDriver>().SingleOrDefault() ??
            reset.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        SetOnEntry(driver, indicator, 0f);
        EditorUtility.SetDirty(reset);
        EditorUtility.SetDirty(machine);
        return timing;
    }

    private static AnimatorStateTransition MouthTransition(AnimatorState from, AnimatorState to, AnimatorConditionMode mode, float depth)
    {
        var transition = from.transitions.SingleOrDefault(t => t.destinationState == to) ?? from.AppendTransition(to);
        transition.conditions = Array.Empty<AnimatorCondition>();
        transition.hasExitTime = false;
        transition.hasFixedDuration = true;
        transition.duration = 0.15f;
        transition.AppendCondition(AnimatorConditionMode.If, 0f, ChewEnabled);
        transition.AppendCondition(mode, depth, AcceptedMouth);
        EditorUtility.SetDirty(transition);
        return transition;
    }

    private static AnimatorStateMachine AddMouthContactTiming(LayerOrder order)
    {
        var fx = order.Controller;
        var clock = Load<AnimationClip>(VendorPath + "/Animation/Empty空.anim");
        if (!fx.parameters.Any(p => p.name == AcceptedMouth)) fx.AppendParameter(AcceptedMouth, AnimatorControllerParameterType.Float);
        var machine = ReplaceLogicLayer(order, MouthTimingLayer);

        AnimatorState State(string name)
        {
            var state = machine.AppendState(name);
            state.writeDefaultValues = true;
            state.motion = clock;
            return state;
        }
        var idle = State("Released");
        var bite = State("Deep contact");
        var shallow = State("Sample opening");
        var resample = State("Update opening");
        var holdOpen = State("Hold opening for release");
        var holdBite = State("Hold bite for release");
        machine.defaultState = idle;

        VRCAvatarParameterDriver OwnerDriver(AnimatorState state)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            return driver;
        }
        SetOnEntry(OwnerDriver(idle), AcceptedMouth, 0f);
        SetOnEntry(OwnerDriver(bite), AcceptedMouth, 1f);
        var off = machine.AppendAnyTransition(idle);
        off.hasExitTime = false;
        off.duration = 0f;
        off.canTransitionToSelf = false;
        off.AppendCondition(AnimatorConditionMode.IfNot, 0, ChewEnabled);
        foreach (var start in new[] { bite, shallow })
        {
            var enter = Immediate(idle, start);
            enter.AppendCondition(AnimatorConditionMode.If, 0, "IsLocal");
            enter.AppendCondition(AnimatorConditionMode.If, 0, ChewEnabled);
            enter.AppendCondition(AnimatorConditionMode.Greater, start == bite ? ChewDepth : OpenDepth, MouthDepth);
        }
        void After(AnimatorState from, AnimatorState to, float seconds)
        {
            var timed = Immediate(from, to);
            timed.hasExitTime = true;
            timed.exitTime = seconds / clock.length;
        }
        // Sample continuously only during shallow contact. Both hold states retain the
        // previous sample, including its analog mouth shape, through a brief dropout.
        foreach (var sample in new[] { shallow, resample })
        {
            OwnerDriver(sample).parameters.Add(new VRC.SDKBase.VRC_AvatarParameterDriver.Parameter
            {
                type = VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Copy, source = MouthDepth, name = AcceptedMouth
            });
            Immediate(sample, holdOpen).AppendCondition(AnimatorConditionMode.Less, ReleaseDepth, MouthDepth);
            Immediate(sample, bite).AppendCondition(AnimatorConditionMode.Greater, ChewDepth, MouthDepth);
            After(sample, sample == shallow ? resample : shallow, 1f / 30f);
        }
        Immediate(bite, holdBite).AppendCondition(AnimatorConditionMode.Less, ReleaseDepth, MouthDepth);
        Immediate(bite, shallow).AppendCondition(AnimatorConditionMode.Less, EaseDepth, MouthDepth);
        Immediate(holdOpen, bite).AppendCondition(AnimatorConditionMode.Greater, ChewDepth, MouthDepth);
        Immediate(holdOpen, shallow).AppendCondition(AnimatorConditionMode.Greater, ReleaseDepth, MouthDepth);
        var ease = Immediate(holdBite, shallow);
        ease.AppendCondition(AnimatorConditionMode.Greater, ReleaseDepth, MouthDepth);
        ease.AppendCondition(AnimatorConditionMode.Less, EaseDepth, MouthDepth);
        Immediate(holdBite, bite).AppendCondition(AnimatorConditionMode.Greater, ReleaseDepth, MouthDepth);
        After(holdOpen, idle, ReleaseDelay);
        After(holdBite, idle, ReleaseDelay);
        EditorUtility.SetDirty(machine);
        return machine;
    }
}
