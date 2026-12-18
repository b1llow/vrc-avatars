using System;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Layer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;

[assembly: ExportsPlugin(typeof(SelestiaExpressionControls))]

// Apply to the build copy, after Modular Avatar has merged the wardrobe and flight rig.
public sealed class SelestiaExpressionControls : Plugin<SelestiaExpressionControls>
{
    internal const string ManualAfk = "SA_ManualAFK";
    internal const string Brightness = "SA_Brightness";
    internal const string OriginalWearAll = "SELESTIA_WearAll";
    public override string QualifiedName => "selestia.avatar.expression-controls";
    public override string DisplayName => "Selestia expression controls";

    protected override void Configure()
    {
        // The flight rig keeps its shared name from here on, and the skin styles apply to the menu installed here.
        var resolving = InPhase(BuildPhase.Resolving).AfterPlugin("project.modular.flight")
            .BeforePlugin("project.modular.skins").BeforePlugin("nadena.dev.modular-avatar");
        resolving.Run("Resolve wardrobe menu parameters", SelestiaBuildMenus.PrepareMenuForBuild);
        resolving.Run("Install modular expression menus", SelestiaModularMenu.Prepare);
        var merged = InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar")
            .BeforePlugin("com.zhuozhi.ma2btpro");
        merged.Run("Remove empty Actions menu", SelestiaModularMenu.RemoveEmptyActions);
        merged.WithRequiredExtension(typeof(AnimatorServicesContext), sequence => sequence.Run(DisplayName, Apply));
        // Leaving AnimatorServices commits the merged controllers to the build copy.
        merged.Run("Release stale eyelid animations", RepairEyelids);
    }

    private static void RepairEyelids(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        if (avatar?.expressionParameters?.FindParameter(SelestiaDynamicExpressionSetup.LeftGesture) == null) return;

        var fx = (AnimatorController)avatar.baseAnimationLayers.Single(slot => slot.type == Layer.FX).animatorController;
        if (!context.IsTemporaryAsset(fx))
            throw new InvalidOperationException("Expected a build copy of the FX controller for logic motion repair.");
        SelestiaLogicMotions.Repair(fx);
    }

    private static void Apply(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var parameters = avatar?.expressionParameters;
        if (!parameters) return;

        var services = context.Extension<AnimatorServicesContext>();
        var controllers = services.ControllerContext.Controllers;
        // ModularFlightPlugin releases the broom riding posture in the same window.
        if (parameters.FindParameter(ManualAfk) != null)
            foreach (var type in new[] { Layer.Action, Layer.Base, Layer.FX })
                if (controllers.TryGetValue(type, out var controller)) AddManualAfk(controller);

        if (parameters.FindParameter(OriginalWearAll) != null)
        {
            var fx = controllers[Layer.FX];
            RestoreOriginalPoses(context.AvatarRootObject, services, fx);
            AddOriginalWearAll(fx);
        }

        if (parameters.FindParameter(SelestiaHairSetup.Lavender) != null &&
            parameters.FindParameter(SelestiaHairAccessories.Ribbon) != null)
            SelestiaHairAccessories.Apply(avatar, services, controllers[Layer.FX]);
        if (parameters.FindParameter(SelestiaHipSize.Parameter) != null)
            SelestiaHipSize.Apply(avatar.transform, services, controllers[Layer.FX]);

        var brightness = parameters.FindParameter(Brightness);
        if (brightness != null)
            AddBrightness(context.AvatarRootObject, services, controllers[Layer.FX], brightness.defaultValue);
    }

    private static void RestoreOriginalPoses(GameObject avatar, AnimatorServicesContext services, VirtualAnimatorController fx)
    {
        // The merged FX can retain values written by a hidden state when the original state has no motion.
        foreach (string name in new[] { "SELESTIA_costume", "Stocking", "Glove", "Top", "Shoes" })
        {
            var machine = fx.Layers.Single(layer => layer.Name == name).StateMachine;
            var original = machine.DefaultState;
            var pose = (original.Motion as VirtualClip)?.Clone() ?? VirtualClip.Create(name + " original outfit");
            var bindings = machine.AllStates().Select(state => state.Motion).OfType<VirtualClip>()
                .SelectMany(clip => clip.GetFloatCurveBindings()).Distinct();
            foreach (var binding in bindings)
            {
                if (pose.GetFloatCurve(binding) != null) continue;
                var target = services.ObjectPathRemapper.GetObjectForPath(binding.path);
                if (target == null) continue;
                var sceneBinding = binding;
                sceneBinding.path = AnimationUtility.CalculateTransformPath(target.transform, avatar.transform);
                if (AnimationUtility.GetFloatValue(avatar, sceneBinding, out float value))
                    pose.SetFloatCurve(binding, AnimationCurve.Constant(0, 1f / 60, value));
            }
            original.Motion = pose;
        }
    }

    private static void AddManualAfk(VirtualAnimatorController controller)
    {
        if (!controller.Parameters.ContainsKey("AFK")) return;
        controller.Parameters = controller.Parameters.SetItem(ManualAfk,
            new AnimatorControllerParameter { name = ManualAfk, type = AnimatorControllerParameterType.Bool });

        foreach (var state in controller.Layers.Where(l => l.StateMachine != null).SelectMany(l => l.StateMachine.AllStates()))
        {
            // The Action controller and flight rig already handle native AFK, including
            // tracking handback. Keep their transition order, other conditions and timing.
            for (int i = state.Transitions.Count - 1; i >= 0; i--)
            {
                var transition = state.Transitions[i];
                int conditionIndex = transition.Conditions.FindIndex(c => c.parameter == "AFK");
                if (conditionIndex < 0) continue;
                var condition = transition.Conditions[conditionIndex];
                condition.parameter = ManualAfk;
                if (condition.mode == AnimatorConditionMode.IfNot)
                    transition.Conditions = transition.Conditions.Add(condition);
                else if (condition.mode == AnimatorConditionMode.If)
                {
                    var manual = (VirtualStateTransition)transition.Clone();
                    manual.Conditions = manual.Conditions.SetItem(conditionIndex, condition);
                    state.Transitions = state.Transitions.Insert(i + 1, manual);
                }
            }
        }
    }

    private static void AddOriginalWearAll(VirtualAnimatorController fx)
    {
        fx.Parameters = fx.Parameters.SetItem(OriginalWearAll, new AnimatorControllerParameter
            { name = OriginalWearAll, type = AnimatorControllerParameterType.Bool });
        var layer = fx.AddLayer(LayerPriority.Default, "Original Wear All");
        layer.DefaultWeight = 1;
        var motion = VirtualClip.Create("Original Wear All");
        var idle = layer.StateMachine.AddState("Idle", motion);
        var apply = layer.StateMachine.AddState("Apply", motion);
        idle.WriteDefaultValues = true;
        apply.WriteDefaultValues = true;
        layer.StateMachine.DefaultState = idle;

        var driver = ScriptableObject.CreateInstance<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = new[] {
            (name: "SS_Outfit", value: 0), (name: "SELESTIA_costume", value: 0),
            (name: "Stocking", value: 1), (name: "Glove", value: 1), (name: "Top", value: 1),
            (name: "Shoes", value: 1)
        }.Select(setting => new VRC_AvatarParameterDriver.Parameter {
            name = setting.name, value = setting.value, type = VRC_AvatarParameterDriver.ChangeType.Set
        }).ToList();
        apply.Behaviours = apply.Behaviours.Add(driver);

        var press = VirtualStateTransition.Create();
        press.SetDestination(apply);
        press.ExitTime = null;
        press.Duration = 0;
        press.HasFixedDuration = true;
        press.Conditions = ImmutableList.Create(new AnimatorCondition { parameter = OriginalWearAll, mode = AnimatorConditionMode.If });
        idle.Transitions = idle.Transitions.Add(press);

        var release = VirtualStateTransition.Create();
        release.SetDestination(idle);
        release.ExitTime = null;
        release.Duration = 0;
        release.HasFixedDuration = true;
        release.Conditions = ImmutableList.Create(new AnimatorCondition { parameter = OriginalWearAll, mode = AnimatorConditionMode.IfNot });
        apply.Transitions = apply.Transitions.Add(release);
    }

    private static void AddBrightness(GameObject avatar, AnimatorServicesContext services,
        VirtualAnimatorController fx, float defaultBrightness)
    {
        var clip = VirtualClip.Create("Avatar brightness");
        // This runs after Modular Avatar, so Material Setter rules (skin styles, palettes) are already effect clips here.
        var swappedMaterials = services.AnimationIndex.ClipsWithObjectCurves.SelectMany(animation =>
            animation.GetObjectCurveBindings().Where(b => b.propertyName.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal))
                .SelectMany(b => animation.GetObjectCurve(b).Select(key => (b.path, material: key.value as Material))))
            .ToLookup(entry => entry.path, entry => entry.material);
        foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
        {
            string path = services.ObjectPathRemapper.GetVirtualPathForObject(renderer.gameObject);
            var materials = renderer.sharedMaterials.Concat(swappedMaterials[path]).Where(m => m).Distinct().ToArray();
            if (materials.Length == 0) continue;

            void Bind(string property, float low, float original, float high)
            {
                const float midpoint = .5f;
                float down = (original - low) / midpoint;
                float up = (high - original) / (1 - midpoint);
                var curve = new AnimationCurve(new Keyframe(0, low, down, down),
                    new Keyframe(midpoint, original, down, up), new Keyframe(1, high, up, up));
                clip.SetFloatCurve(path, renderer.GetType(), "material." + property, curve);
            }

            // All lilToon material slots (including the ten Nocturne palettes) share
            // these light limits. A renderer property block survives a material swap.
            var toon = materials.FirstOrDefault(m => m.HasProperty("_LightMinLimit") && m.HasProperty("_LightMaxLimit"));
            if (toon)
            {
                float min = toon.GetFloat("_LightMinLimit"), max = toon.GetFloat("_LightMaxLimit");
                Bind("_LightMinLimit", min * .2f, min, max * 1.65f);
                Bind("_LightMaxLimit", max * .2f, max, max * 1.65f);
            }
            // Light limits alone have little effect near the midpoint in a bright room.
            // Scale the authored tint only if every slot and every palette agrees on it.
            if (!materials.All(m => m.HasProperty("_Color"))) continue;
            var color = materials[0].GetColor("_Color");
            if (materials.Any(m => !m.GetColor("_Color").Equals(color))) continue;
            float dark = toon ? .6f : .2f, bright = toon ? 1.3f : 1.65f;
            Bind("_Color.r", color.r * dark, color.r, color.r * bright);
            Bind("_Color.g", color.g * dark, color.g, color.g * bright);
            Bind("_Color.b", color.b * dark, color.b, color.b * bright);
            Bind("_Color.a", color.a, color.a, color.a);
        }

        fx.Parameters = fx.Parameters.SetItem(Brightness, new AnimatorControllerParameter
            { name = Brightness, type = AnimatorControllerParameterType.Float, defaultFloat = defaultBrightness });
        var layer = fx.AddLayer(LayerPriority.Default, "Avatar brightness");
        layer.DefaultWeight = 1;
        var state = layer.StateMachine.AddState("Brightness", clip);
        state.WriteDefaultValues = true;
        state.TimeParameter = Brightness;
        layer.StateMachine.DefaultState = state;
    }
}
