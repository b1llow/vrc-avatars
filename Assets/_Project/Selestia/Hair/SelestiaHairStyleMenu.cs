using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf.animator;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

internal static class SelestiaHairStyleMenu
{
    internal const string Open = "SH_OpenStyle";
    internal const string FancyMemory = "SH_LastFancy";
    internal const string HushMemory = "SH_LastHush";
    internal const string Layer = "Open hairstyle palette";
    internal static readonly string[] Styles =
        { SelestiaHairAccessories.StockStyle, SelestiaFancyHair.Root, SelestiaHushHair.Root };
    private static readonly string[] Memories = { null, FancyMemory, HushMemory };
    private static readonly int[] First = { 0, 1, SelestiaHushHair.FirstColor };
    private static readonly int[] Last =
        { 0, SelestiaFancyHair.Colors, SelestiaHushHair.FirstColor + SelestiaHushHair.Colors.Length - 1 };

    // SubMenu parameters return to zero on Back. Use a separate, unsaved request and change
    // the existing synchronized palette only when the wearer enters a different hairstyle.
    internal static void Bind(Transform hair)
    {
        var parameters = hair.gameObject.AddComponent<ModularAvatarParameters>().parameters;
        Add(Open, 2, false, 0);
        for (int style = 0; style < Styles.Length; style++)
        {
            var entry = hair.Find(Styles[style]);
            if (!entry) continue;
            var item = entry.GetComponent<ModularAvatarMenuItem>();
            item.Control.parameter = new VRCExpressionsMenu.Control.Parameter { name = Open };
            item.Control.value = style + 1;
            if (style != 0) Add(Memories[style], 6, true, First[style]);
        }
        void Add(string name, int bits, bool saved, int initial)
        {
            parameters.Add(new ParameterConfig { nameOrPrefix = name, syncType = ParameterSyncType.Int,
                bitWidth = bits, localOnly = true, saved = saved, hasExplicitDefaultValue = true, defaultValue = initial });
        }
    }

    internal static void Apply(VRCAvatarDescriptor avatar, VirtualAnimatorController fx)
    {
        if (avatar.expressionParameters.FindParameter(Open) == null ||
            avatar.expressionParameters.FindParameter(SelestiaFancyHair.Color) == null) return;
        var available = new[] { true, avatar.expressionParameters.FindParameter(FancyMemory) != null,
            avatar.expressionParameters.FindParameter(HushMemory) != null };
        void AddInt(string name, int initial) => fx.Parameters = fx.Parameters.SetItem(name,
            new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Int, defaultInt = initial });
        AddInt(Open, 0);
        for (int style = 1; style < Styles.Length; style++)
            if (available[style]) AddInt(Memories[style], First[style]);
        var layer = fx.AddLayer(LayerPriority.Default, Layer);
        layer.DefaultWeight = 1;
        var machine = layer.StateMachine;
        var empty = VirtualClip.Create(Layer);
        var idle = machine.AddState("Ready", empty);
        idle.WriteDefaultValues = true;
        machine.DefaultState = idle;
        for (int target = 0; target < Styles.Length; target++)
        {
            if (!available[target]) continue;
            // A legacy saved value can point to an absent module or beyond the supported range.
            // Treat it as having no remembered source color, while still opening the selected style.
            for (int source = 0; source <= Styles.Length; source++)
            {
                var state = machine.AddState("Open " + Styles[target] + " from " + source, empty);
                state.WriteDefaultValues = true;
                var when = new List<AnimatorCondition> {
                    Condition(AnimatorBuildUtility.IsLocal, AnimatorConditionMode.If), Condition(Open, AnimatorConditionMode.Equals, target + 1)
                };
                if (source == 0) when.Add(Condition(SelestiaFancyHair.Color, AnimatorConditionMode.Equals, 0));
                else
                {
                    when.Add(Condition(SelestiaFancyHair.Color, AnimatorConditionMode.Greater, Last[source - 1]));
                    if (source < Styles.Length)
                        when.Add(Condition(SelestiaFancyHair.Color, AnimatorConditionMode.Less, Last[source] + 1));
                }
                Transition(idle, state, when);
                Transition(state, idle, new[] { Condition(Open, AnimatorConditionMode.NotEqual, target + 1) });
                if (source == target) continue;
                var driver = ScriptableObject.CreateInstance<VRCAvatarParameterDriver>();
                driver.localOnly = true;
                driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>();
                if (source > 0 && source < Styles.Length && available[source])
                    driver.parameters.Add(Copy(SelestiaFancyHair.Color, Memories[source]));
                driver.parameters.Add(target == 0
                    ? AnimatorBuildUtility.Set(SelestiaFancyHair.Color, 0)
                    : Copy(Memories[target], SelestiaFancyHair.Color));
                state.Behaviours = state.Behaviours.Add(driver);
            }
        }
    }

    private static VRC_AvatarParameterDriver.Parameter Copy(string source, string target) =>
        new VRC_AvatarParameterDriver.Parameter { source = source, name = target, type = VRC_AvatarParameterDriver.ChangeType.Copy };

    private static AnimatorCondition Condition(string name, AnimatorConditionMode mode, int value = 0) =>
        new AnimatorCondition { parameter = name, mode = mode, threshold = value };

    private static void Transition(VirtualState from, VirtualState to, IEnumerable<AnimatorCondition> when)
    {
        var edge = VirtualStateTransition.Create();
        edge.SetDestination(to);
        edge.ExitTime = null;
        edge.Duration = 0;
        edge.Conditions = when.ToImmutableList();
        from.Transitions = from.Transitions.Add(edge);
    }
}
