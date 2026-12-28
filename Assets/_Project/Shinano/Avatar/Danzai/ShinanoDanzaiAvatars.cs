using System.Collections.Generic;
using UnityEditor;
using static ShinanoHair.Style;
using static ShinanoAccessory;

// Every release, authoring root and build profile below reuses the same Shinano x Danzai fit.
internal static class ShinanoDanzaiAvatars
{
    internal const string Folder = ShinanoPaths.Avatars + "/Danzai";
    internal const string ScenePath = Folder + "/Shinano Danzai Necropolis.unity";
    internal const string AvatarName = "Shinano - Danzai Necropolis";
    internal const string Output = "Builds/ShinanoDanzai";
    internal const string NsfwScenePath = Folder + "/Shinano Danzai Necropolis NSFW.unity";
    internal const string NsfwAvatarName = AvatarName + " (NSFW)";
    internal const string NsfwOutput = "Builds/ShinanoDanzaiNSFW";
    internal const string OptimizedScenePath = Folder + "/Shinano Danzai Necropolis Optimized.unity";
    internal const string OpName = "Shinano - Danzai Necropolis Op";
    internal const string OptimizedName = "Shinano - Danzai Necropolis Optimized";
    internal const string OptimizedOutput = "Builds/ShinanoOptimized";

    private const string Bundle = "Shinano-Danzai-Necropolis";
    private const AvatarModules Standard = ShinanoBasePlugins.Standard;
    private static readonly IShinanoOutfit[] Clothes = { ShinanoDanzaiOutfit.Instance };
    private static readonly ShinanoHair.Style[] Hair = { Pop, Stock, Fancy };
    // The licensed Danzai templates use the original controller and all four palette pages.
    internal static readonly ShinanoHair.Style[] TemplateHair = { Pop, Stock, Hush, Fancy };
    private static readonly ShinanoAccessory[] Accessories = { PopHairGhosts, NostalgicRose };

    internal static readonly ShinanoAvatar Ordinary = new ShinanoAvatar("ShinanoDanzai",
        ScenePath, AvatarName, Output, Bundle,
        Clothes, Hair, Pop, Accessories, Standard);

    internal static readonly ShinanoAvatar Nsfw = new ShinanoAvatar("ShinanoDanzaiNSFW",
        NsfwScenePath, NsfwAvatarName, NsfwOutput,
        Bundle + "-NSFW", Clothes, Hair, Pop, Accessories, Standard | AvatarModules.Sps, Ordinary);

    // Keep the edited Op root alongside Ordinary. Only the dedicated copy runs the fixed wardrobe build pass.
    internal static readonly ShinanoAvatar Op = new ShinanoAvatar("ShinanoDanzaiOp",
        Ordinary.ScenePath, OpName, Ordinary.OutputDirectory + "/Op", Bundle + "-Op",
        Clothes, Hair, Pop, Accessories, Standard, profile: ShinanoProfile.HandEdited);

    internal static readonly ShinanoAvatar Optimized = new ShinanoAvatar("ShinanoOptimized",
        OptimizedScenePath, OptimizedName, OptimizedOutput, Bundle + "-Optimized",
        Clothes, new[] { Pop }, Pop, new[] { PopHairGhosts },
        AvatarModules.FaceTracking | AvatarModules.WindowsOptimization, Op, ShinanoProfile.Optimized);

    internal static readonly IReadOnlyList<ShinanoAvatar> All = new[] { Ordinary, Op, Nsfw, Optimized };

    [InitializeOnLoadMethod]
    private static void RegisterMipStreaming() =>
        ModularMipStreamingPlugin.RegisterParameterScope("Danzai Necropolis", "Necropolis/IsFaceMask", ModularFlightModule.Mode);
}
