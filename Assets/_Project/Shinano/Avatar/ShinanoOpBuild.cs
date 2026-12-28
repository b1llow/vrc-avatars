using nadena.dev.ndmf;
using UnityEngine;

[assembly: ExportsPlugin(typeof(ShinanoOpBuild))]

[RunsOnPlatforms(WellKnownPlatforms.VRChatAvatar30)]
public sealed class ShinanoOpBuild : Plugin<ShinanoOpBuild>
{
    public override string QualifiedName => "shinano.danzai.optimized";
    public override string DisplayName => "Shinano Optimized";
    // An avatar child with this name enables the profile on its build clone.
    internal const string Marker = "Shinano Optimized performance profile";

    private sealed class Profile
    {
        public bool enabled;
        // AAO can rename this renderer when it folds the outfit's parent transform.
        public SkinnedMeshRenderer legBand;
    }

    protected override void Configure()
    {
        // Strips the Skins menu before skin styling would add unused materials for it.
        InPhase(BuildPhase.Resolving).BeforePlugin("project.modular.skins").BeforePlugin("nadena.dev.modular-avatar")
            .Run("Prepare the Danzai wardrobe", context =>
            {
                var root = context.AvatarRootTransform;
                var marker = root.Find(Marker);
                if (!marker)
                {
                    // Do not rewrite the bound scenes or create a controller in the licensed input tree.
                    if (root.Find(ShinanoDanzaiOutfit.Instance.RootName) &&
                        root.Find(ShinanoHair.Labels[(int)ShinanoHair.Style.Hush]))
                    {
                        var definition = ShinanoDanzaiAvatars.Ordinary;
                        ShinanoHair.UpgradeTemplateClone(context.AvatarRootObject, definition.Hairstyles, definition.DefaultHair);
                    }
                    return;
                }
                var profile = context.GetState<Profile>();
                profile.enabled = true;
                Object.DestroyImmediate(marker.gameObject);
                profile.legBand = ShinanoOpWardrobe.Apply(context.AvatarRootObject);
            });
        InPhase(BuildPhase.Optimizing).BeforePlugin("com.anatawa12.avatar-optimizer")
            .Run("Budget hair and outfit dynamics", context =>
            {
                if (context.GetState<Profile>().enabled) ShinanoOpDynamics.Configure(context.AvatarRootObject);
            });
        InPhase(BuildPhase.Optimizing).AfterPlugin("com.anatawa12.avatar-optimizer")
            .Run("Reduce the fixed wardrobe for Windows", context =>
            {
                var profile = context.GetState<Profile>();
                if (!profile.enabled) return;
                ShinanoOpDynamics.LimitBones(context.AvatarRootObject);
                ShinanoOpGeometry.Reduce(context.AvatarRootObject, profile.legBand);
            });
    }
}
