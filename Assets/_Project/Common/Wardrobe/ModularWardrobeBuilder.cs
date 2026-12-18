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
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// Clothing controls built from MA reactive components: Object Toggle for parts and undergarment fallbacks,
// Material Setter for palettes and Shape Changer for body fitting. The scene keeps each part's rest state,
// which is also the state MA restores when no rule applies.
internal sealed class ModularWardrobeBuilder
{
    internal const string ResetLayer = "Wear full outfit";
    internal readonly Transform Menu;
    internal readonly ModularAvatarParameters Parameters;
    // Optional. Physics switches and the full-outfit reset need FX layers.
    internal readonly AnimatorController Fx;
    private readonly Dictionary<string, ModularAvatarMenuItem> items = new();
    private readonly List<VRC_AvatarParameterDriver.Parameter> resetValues = new();

    internal ModularWardrobeBuilder(Transform menu, ModularAvatarParameters parameters, AnimatorController fx = null)
    {
        Menu = menu;
        Parameters = parameters;
        Fx = fx;
    }

    internal ModularAvatarMenuItem this[string label] => items[label];
    internal IReadOnlyList<VRC_AvatarParameterDriver.Parameter> ResetValues => resetValues;

    internal void Declare(string name, ParameterSyncType type, int initial, bool local = false, int bitWidth = 0)
    {
        Parameters.parameters.Add(new ParameterConfig
        {
            nameOrPrefix = name, syncType = type, saved = !local, localOnly = local, hasExplicitDefaultValue = true,
            defaultValue = initial, bitWidth = bitWidth
        });
        EditorUtility.SetDirty(Parameters);
        if (!Fx) return;
        Fx.AddParameter(new AnimatorControllerParameter
        {
            name = name, type = type == ParameterSyncType.Bool ? AnimatorControllerParameterType.Bool : AnimatorControllerParameterType.Int,
            defaultBool = initial != 0, defaultInt = initial
        });
    }

    internal void AddResetValue(string name, int value) => resetValues.Add(AnimatorBuildUtility.Set(name, value));

    internal void Register(string label, ModularAvatarMenuItem item) => items.Add(label, item);

    // A local button that puts every registered part and palette back to its reset value.
    internal ModularAvatarMenuItem AddResetButton(string name, string label, Texture2D icon = null)
    {
        Declare(name, ParameterSyncType.Bool, 0, local: true);
        var button = ModularMenuBuilder.Item(Menu, ModularMenuBuilder.Choice(label, name, 1, icon, Control.ControlType.Button));
        button.isSaved = button.isSynced = false;
        return button;
    }

    // A saved part switch. The rule fires while the part is in its non-rest state: it toggles the part's objects
    // and shows the fallbacks (such as undergarments) while the part is hidden. Later rules in the hierarchy win.
    internal ModularAvatarMenuItem AddPart(string label, string parameter, IReadOnlyList<GameObject> targets, bool initial,
        IEnumerable<GameObject> fallbacks = null, Texture2D icon = null, bool? reset = null, Transform parent = null)
    {
        Declare(parameter, ParameterSyncType.Bool, initial ? 1 : 0);
        AddResetValue(parameter, (reset ?? initial) ? 1 : 0);
        var item = ModularMenuBuilder.Item(parent ? parent : Menu, ModularMenuBuilder.Choice(label, parameter, 1, icon));
        foreach (var target in targets)
        {
            if (target.activeSelf == initial) continue;
            target.SetActive(initial);
            ModularRigUtility.RecordPrefabModification(target);
        }
        ObjectRule(item.gameObject, initial, targets.Select(target => (target, !initial))
            .Concat((fallbacks ?? Enumerable.Empty<GameObject>()).Select(fallback => (fallback, initial))));
        item.automaticValue = false;
        item.isDefault = initial;
        items.Add(label, item);
        return item;
    }

    // New palettes use the smallest selector. Existing menus may pin their published bit width.
    internal ModularAvatarMenuItem[] AddColors(string parameter, IEnumerable<KeyValuePair<string, Dictionary<Renderer, Material[]>>> palettes,
        bool resetColor, Texture2D icon = null, Func<int, Texture2D> colorIcon = null, string label = "配色", int? bitWidth = null)
    {
        var colors = palettes.ToArray();
        var slots = ModularPaletteBuilder.ChangingSlots(colors.Select(entry => entry.Value).ToArray(), parameter);
        int required = ModularMenuBuilder.RequiredIntBits(colors.Length);
        if (bitWidth > 0 && bitWidth < required) throw new ArgumentException("Too many palette entries for " + parameter);
        Declare(parameter, ParameterSyncType.Int, 0, bitWidth: bitWidth ?? required);
        if (resetColor) AddResetValue(parameter, 0);
        var parent = ModularMenuBuilder.Submenu(Menu, label, icon);
        return ModularPaletteBuilder.AddPalette(parent.transform, parameter, colors.Select(entry => entry.Key).ToArray(),
            slots, firstIsButton: false, icon: colorIcon);
    }

    // A garment-local fit can have two non-neutral states (for example, a jacket over a skirt).
    internal void AddShape(string label, SkinnedMeshRenderer renderer, string shape, float off, float on)
    {
        var item = items[label];
        AddShapeRule(item, renderer, shape, on);
        AddShapeRule(item, renderer, shape, off, inverted: true);
        renderer.SetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(shape), item.isDefault ? on : off);
        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
    }

    // Shared body fits use only a worn rule. An inactive part must not override another worn part.
    internal static void AddShapeRule(ModularAvatarMenuItem item, SkinnedMeshRenderer renderer, string shape, float value,
        bool inverted = false)
    {
        if (renderer.sharedMesh.GetBlendShapeIndex(shape) < 0)
            throw new InvalidOperationException("Missing outfit fitting shape: " + renderer.name + "/" + shape);
        var owner = ModularMenuBuilder.EnsureChild(item.transform, inverted ? "Bare shapes" : "Worn shapes");
        if (!owner.TryGetComponent(out ModularAvatarShapeChanger changer))
            changer = owner.gameObject.AddComponent<ModularAvatarShapeChanger>();
        changer.Inverted = inverted;
        changer.Shapes.Add(new ChangedShape
        {
            Object = new AvatarObjectReference(renderer.gameObject), ShapeName = shape,
            ChangeType = ShapeChangeType.Set, Value = value
        });
    }

    // MA Object Toggle drives GameObject activity. Physics on a shared transform needs component-enabled curves.
    internal void AddPhysicsSwitch(string label, IReadOnlyDictionary<EditorCurveBinding, (bool off, bool on)> bindings)
    {
        if (bindings.Count == 0) return;
        var item = items[label];
        string parameter = item.Control.parameter.name;
        var machine = AnimatorBuildUtility.AddLayer(RequireFx(), label + " physics");
        foreach (bool enabled in new[] { false, true })
        {
            var state = machine.AddState(enabled ? "On" : "Off");
            var clip = AnimatorBuildUtility.AddClip(Fx, state.name + " " + label + " physics");
            foreach (var target in bindings)
                AnimationUtility.SetEditorCurve(clip, target.Key, AnimationCurve.Constant(0, 1f / 60f, (enabled ? target.Value.on : target.Value.off) ? 1 : 0));
            state.motion = clip;
            state.writeDefaultValues = true;
            if (item.isDefault == enabled) machine.defaultState = state;
            Enter(machine, state, parameter, enabled);
        }
    }

    // The reset button's layer. Its driver writes every reset value locally, and synchronization follows.
    internal VRCAvatarParameterDriver FinishReset(string reset, string layerName = ResetLayer)
    {
        var machine = AnimatorBuildUtility.AddLayer(RequireFx(), layerName);
        var idle = machine.AddState("Ready");
        var wear = machine.AddState("Wear");
        machine.defaultState = idle;
        idle.writeDefaultValues = wear.writeDefaultValues = true;
        var driver = wear.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = resetValues;
        Enter(machine, wear, reset, true);
        Enter(machine, idle, reset, false);
        EditorUtility.SetDirty(Fx);
        return driver;
    }

    // A reactive object rule. Not inverted, it applies while its menu item is selected and its ancestors are
    // active; inverted, it applies otherwise.
    internal static ModularAvatarObjectToggle ObjectRule(GameObject owner, bool inverted, IEnumerable<(GameObject Target, bool Active)> targets)
    {
        var rule = owner.AddComponent<ModularAvatarObjectToggle>();
        rule.Inverted = inverted;
        rule.Objects = targets.Select(t => new ToggledObject { Object = new AvatarObjectReference(t.Target), Active = t.Active }).ToList();
        EditorUtility.SetDirty(rule);
        return rule;
    }

    internal static bool RuleMatches(ModularAvatarObjectToggle rule, bool inverted, IEnumerable<(GameObject Target, bool Active)> targets) =>
        rule && rule.Inverted == inverted && rule.Objects.Select(o => (o.Object.Get(rule), o.Active)).SequenceEqual(targets);

    private AnimatorController RequireFx() => Fx ? Fx : throw new InvalidOperationException("This wardrobe has no FX controller.");

    private static void Enter(AnimatorStateMachine machine, AnimatorState state, string parameter, bool value)
    {
        var transition = machine.AddAnyStateTransition(state);
        transition.hasExitTime = false;
        transition.duration = 0;
        transition.canTransitionToSelf = false;
        transition.AddCondition(value ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, parameter);
    }

    // A saved part switch that is on by default. While it is off, its targets take their listed states, such as
    // hiding a garment and showing the undergarment below it.
    internal static ModularAvatarMenuItem AddWearToggle(Transform parent, ModularAvatarParameters parameters, string label,
        string parameter, IEnumerable<(GameObject Target, bool Active)> targets)
    {
        var item = ModularMenuBuilder.Item(parent, ModularMenuBuilder.Choice(label, parameter, 1));
        item.isDefault = true;
        parameters.parameters.Add(ModularMenuBuilder.SavedBool(parameter, true));
        ObjectRule(item.gameObject, true, targets);
        return item;
    }

    internal static void ValidateWearToggle(Transform parent, ModularAvatarParameters parameters, string path, string parameter,
        IEnumerable<(GameObject Target, bool Active)> targets)
    {
        var item = parent.Find(path)?.GetComponent<ModularAvatarMenuItem>();
        var rules = item ? item.GetComponents<ModularAvatarObjectToggle>() : Array.Empty<ModularAvatarObjectToggle>();
        var declarations = parameters ? parameters.parameters.Where(p => p.nameOrPrefix == parameter).ToArray()
            : Array.Empty<ParameterConfig>();
        var declared = declarations.Length == 1 ? declarations[0] : default;
        if (!item || item.Control.type != Control.ControlType.Toggle || item.Control.parameter?.name != parameter ||
            item.Control.value != 1 || !item.isDefault || declarations.Length != 1 || !declared.saved || declared.localOnly ||
            declared.syncType != ParameterSyncType.Bool || !declared.hasExplicitDefaultValue || declared.defaultValue != 1 ||
            rules.Length != 1 || !RuleMatches(rules[0], true, targets))
            throw new InvalidDataException("Incomplete clothing part: " + path);
    }
}
