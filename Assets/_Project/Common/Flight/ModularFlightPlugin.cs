using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using VRC.SDK3.Avatars.Components;
using Layer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;

[assembly: ExportsPlugin(typeof(ModularFlightPlugin))]

// Build-copy fixes for the shared flight rig of any avatar family.
public sealed class ModularFlightPlugin : Plugin<ModularFlightPlugin>
{
    public override string QualifiedName => "project.modular.flight";
    public override string DisplayName => "Modular flight rig";

    protected override void Configure()
    {
        // Later Resolving passes look the rig up by its current name; family plugins that do order themselves after
        // QualifiedName.
        InPhase(BuildPhase.Resolving).BeforePlugin("nadena.dev.modular-avatar")
            .Run("Upgrade the flight rig and selector", context => ModularFlightModule.UpgradeRig(context.AvatarRootTransform, false));
        InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar").BeforePlugin("com.zhuozhi.ma2btpro")
            .WithRequiredExtension(typeof(AnimatorServicesContext),
                sequence => sequence.Run("Release the broom riding posture", ReleasePosture));
    }

    // Runs after Modular Avatar has merged the rig's Base controller into the avatar's locomotion.
    private static void ReleasePosture(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var parameters = avatar?.expressionParameters;
        if (!parameters) return;

        var controllers = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers;
        if (parameters.FindParameter(ModularFlightModule.Mode) != null && controllers.TryGetValue(Layer.Base, out var locomotion))
        {
            var posture = locomotion.Layers.SingleOrDefault(layer => layer.Name == ModularFlightModule.PostureLayer);
            if (posture == null) return;
            // The SDK locomotion controller can be entirely WD OFF. Its empty handoff states must
            // release the humanoid muscles written while riding so the underlying locomotion/IK resumes.
            foreach (var state in posture.StateMachine.AllStates().Where(s =>
                         s.Name == ModularFlightModule.LocomotionLegs || s.Name == ModularFlightModule.ReturnFeet))
                state.WriteDefaultValues = true;
        }
    }
}
