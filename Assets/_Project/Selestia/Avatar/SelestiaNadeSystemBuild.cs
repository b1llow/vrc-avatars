// Only the shared implementation is exported to NDMF. Existing editor integrations may still name this type.
[System.Obsolete("Use ModularNadeBuildPlugin.")]
public sealed class SelestiaNadeSystemBuild : ModularNadeBuildPlugin
{
    internal const string ControllerGuid = ModularNadeModule.ControllerGuid;
    internal const string AudioScalingLayer = ModularNadeModule.AudioScalingLayer;
}
