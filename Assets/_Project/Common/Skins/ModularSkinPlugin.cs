using nadena.dev.ndmf;

[assembly: ExportsPlugin(typeof(ModularSkinPlugin))]

// Applies the skin selector's styles to the build copy as MA Material Setter rules. Reactive components must exist
// before Modular Avatar's Transforming phase evaluates them, so this runs in Resolving.
internal sealed class ModularSkinPlugin : Plugin<ModularSkinPlugin>
{
    public override string QualifiedName => "project.modular.skins";
    public override string DisplayName => "Modular skins";

    protected override void Configure()
    {
        // Plugins that install or strip the Skins menu on the build copy order themselves before QualifiedName.
        InPhase(BuildPhase.Resolving)
            .BeforePlugin("nadena.dev.modular-avatar")
            .Run("Apply skin styles as Material Setters", ModularSkinModule.AddMaterialSetters);
    }
}
