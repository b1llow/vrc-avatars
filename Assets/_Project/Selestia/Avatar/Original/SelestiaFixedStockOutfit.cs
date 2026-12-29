using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.modular_avatar.core.vertex_filters;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(SelestiaFixedStockOutfit))]

[RunsOnPlatforms(WellKnownPlatforms.VRChatAvatar30)]
public sealed class SelestiaFixedStockOutfit : Plugin<SelestiaFixedStockOutfit>
{
    internal const string ProfileMarker = "Selestia Windows Performance Profile";
    internal const string StockModel = "Assets/SELESTIA/FBX/SELESTIA.fbx";
    private const string StockMaterial = "Assets/SELESTIA/Materials/lilToon/Selestia_costume.mat";
    internal static readonly HashSet<string> Controls = new()
    {
        "SELESTIA_costume", "Stocking", "Glove", "Top", "Shoes", SelestiaExpressionControls.OriginalWearAll,
        SelestiaNostalgicRose.FabricParameter, SelestiaNostalgicRose.FlowerParameter
    };
    private sealed class BuildState
    {
        internal bool fixedOutfit;
    }

    protected override void Configure()
    {
        // The optional performance-edition plugin consumes its marker and uses root-relative stock mesh paths.
        InPhase(BuildPhase.Resolving).BeforePlugin("SelestiaPerformanceVariants").BeforePlugin("selestia.avatar.modular-build")
            .BeforePlugin("selestia.avatar.expression-controls").BeforePlugin("nadena.dev.modular-avatar").Run("Fix OriginalPoor clothing", Prepare);
        InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar").BeforePlugin("selestia.avatar.rescery")
            .BeforePlugin("selestia.avatar.expression-controls")
            .BeforePlugin("com.zhuozhi.ma2btpro").WithRequiredExtension(typeof(AnimatorServicesContext), sequence =>
                sequence.Run("Remove historical stock clothing switches", context =>
                {
                    if (!context.GetState<BuildState>().fixedOutfit) return;
                    var fx = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers[VRCAvatarDescriptor.AnimLayerType.FX];
                    fx.RemoveLayers(layer => Controls.Contains(layer.Name) || layer.Name == "Original Wear All");
                    fx.Parameters = fx.Parameters.RemoveRange(Controls);
                }));
    }

    private static void Prepare(BuildContext context)
    {
        var root = context.AvatarRootTransform;
        if (!root.Find(ProfileMarker) || SelestiaAvatars.WardrobeKey(root) != "Original") return;
        context.GetState<BuildState>().fixedOutfit = true;
        SelestiaStock.RestoreStockPaths(root.gameObject);
        var rose = root.Find(SelestiaNostalgicRose.MeshRoot);
        if (rose) Object.DestroyImmediate(rose.gameObject);
        var module = root.Find("Original");
        var clothingMenu = module ? module.Find("衣服") : null;
        if (clothingMenu)
        {
            Object.DestroyImmediate(clothingMenu.gameObject);
            var merge = module.GetComponents<ModularAvatarMergeAnimator>().SingleOrDefault(m => m.animator && m.animator.name == "Original Clothing");
            if (merge) Object.DestroyImmediate(merge);
        }
        // A previously generated OriginalPoor may still have its stock controls directly on the descriptor.
        var avatar = root.GetComponent<VRCAvatarDescriptor>();
        if (avatar.expressionsMenu.controls.Any(c => c.name == "衣服"))
        {
            var menu = Object.Instantiate(avatar.expressionsMenu);
            menu.controls.RemoveAll(c => c.name == "衣服");
            context.AssetSaver.SaveAsset(menu);
            avatar.expressionsMenu = menu;
        }
        var header = root.Find("Selestia Menu/衣服");
        if (header) Object.DestroyImmediate(header.gameObject);
        if (avatar.expressionParameters.parameters.Any(p => p != null && Controls.Contains(p.name)))
        {
            var parameters = Object.Instantiate(avatar.expressionParameters);
            parameters.parameters = parameters.parameters.Where(p => p == null || !Controls.Contains(p.name)).ToArray();
            context.AssetSaver.SaveAsset(parameters);
            avatar.expressionParameters = parameters;
        }
        // Freeze the prepared full outfit, including the original hidden alternate bra beneath the top.
        var body = root.Find("Selestia_body")?.GetComponent<SkinnedMeshRenderer>();
        var stocking = root.Find("Selestia_costume_stocking")?.GetComponent<SkinnedMeshRenderer>();
        var shoes = root.Find("Selestia_costume_shoes")?.GetComponent<SkinnedMeshRenderer>();
        if (!CanCut(body, stocking, shoes)) return;
        // The vendor authored the toe shrink mask. Both fixed, opaque stock meshes cover it. Require every
        // vertex in a triangle to be in the mask so adjoining skin at its boundary always remains in place.
        // Legacy stock FX still animates the shoe object until the Transforming pass. A separate
        // always-active owner makes this a compile-time mesh deletion even on those older scenes.
        var owner = new GameObject("Fixed stock footwear");
        owner.transform.SetParent(root, false);
        var cutter = owner.AddComponent<ModularAvatarMeshCutter>();
        cutter.Object = new AvatarObjectReference(body.gameObject);
        var filter = owner.AddComponent<VertexFilterByShapeComponent>();
        filter.Shapes = new List<string> { "Shrink_Toe" };
        filter.SelectionMode = VertexSelectionMode.AllVertices;
    }

    internal static bool CanCut(SkinnedMeshRenderer body, SkinnedMeshRenderer stocking, SkinnedMeshRenderer shoes)
    {
        bool IsStockMesh(SkinnedMeshRenderer skin) => skin && skin.sharedMesh && skin.sharedMesh.name == skin.name &&
            AssetDatabase.GetAssetPath(skin.sharedMesh) == StockModel;
        bool IsStockCover(SkinnedMeshRenderer skin)
        {
            if (!IsStockMesh(skin) || !skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMaterials.Length != 1) return false;
            var material = skin.sharedMaterial;
            return material && material.shader && AssetDatabase.GetAssetPath(material) == StockMaterial &&
                material.shader.name == "Hidden/lilToonOutline" && material.renderQueue == 2000 &&
                material.GetVector("_DissolveParams").x == 0 && material.GetFloat("_Invisible") == 0;
        }
        return IsStockMesh(body) && body.sharedMesh.GetBlendShapeIndex("Shrink_Toe") >= 0 && IsStockCover(stocking) && IsStockCover(shoes);
    }
}
