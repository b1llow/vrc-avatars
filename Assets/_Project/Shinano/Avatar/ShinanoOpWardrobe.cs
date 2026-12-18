using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

internal static class ShinanoOpWardrobe
{
    internal const string LegBand = "Leg Band L";
    internal const string Outfit = "Optimized Outfit";
    internal const string Hair = "Optimized Hair";

    // Called on the Optimized build clone before Modular Avatar processes its installers and armatures.
    internal static SkinnedMeshRenderer Apply(GameObject avatar)
    {
        var root = avatar.transform;
        var profile = ShinanoDanzaiAvatars.Optimized;
        var outfit = Require(root, profile.Outfits.Single().RootName);
        var hair = Require(root, "SHINANO_HAIR");
        var body = Require(root, "Body_base").GetComponent<SkinnedMeshRenderer>();
        var heels = Require(outfit, "Highheel").GetComponent<SkinnedMeshRenderer>();
        int toe = body.sharedMesh.GetBlendShapeIndex("Toe_highheels");
        if (toe < 0) throw new InvalidOperationException("Missing Shinano's heel pose on Body_base.");
        body.SetBlendShapeWeight(toe, Worn(heels) ? 100f : 0f);

        // Base modules, both flight rig names, the outfit's menus and the stock parts the fixed wardrobe hides.
        foreach (var name in new[]
        {
            ModularSkinModule.MenuName, ShinanoHair.Menu, ShinanoHair.PaletteModule, ShinanoDanzaiOutfit.Menu, ShinanoDanzaiOutfit.PartsMenu, "Avatar Settings",
            ShinanoHair.Labels[2], ShinanoHair.Labels[3], ShinanoNostalgicRose.MeshRoot, ModularFlightModule.RigName,
            ModularFlightModule.LegacyRigName, ModularNadeModule.ModuleName, "[CHS]F_ふかなでジェスチャー", "Other_sofa", "Other_tail", "Other_ear"
        }.Concat(ShinanoHair.StockMeshes).Concat(new[]
        {
            ShinanoOutfitContext.StockUndergarmentName(true), ShinanoOutfitContext.StockUndergarmentName(false)
        }))
        {
            var module = root.Find(name);
            if (module) Object.DestroyImmediate(module.gameObject);
        }

        // The vendor FX turns off the face mask on entering its default state.
        var mask = outfit.Find("Face Mask");
        if (mask) Object.DestroyImmediate(mask.gameObject);

        // Both animal ear props are off in the original outfit's default animator state.
        Object.DestroyImmediate(Require(outfit, "Gimmicks").gameObject);

        StripWearableControls(outfit);
        StripWearableControls(hair);
        var legBand = Require(outfit, LegBand).GetComponent<SkinnedMeshRenderer>();
        if (!Worn(legBand)) throw new InvalidOperationException("Missing Shinano's worn left leg band.");
        ModularBuildOptimization.AddTraceAndOptimizeExclusion(ModularBuildOptimization.RequireTraceAndOptimize(avatar),
            legBand.gameObject);
        var garments = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        Combine(root, Outfit, garments.Where(part => part != legBand && Worn(part)).ToArray());
        Combine(root, Hair, hair.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(Worn).ToArray());
        return legBand;
    }

    private static Transform Require(Transform parent, string path)
    {
        var result = parent.Find(path);
        if (!result) throw new InvalidOperationException("Missing " + path + " under " + parent.name);
        return result;
    }

    private static bool Worn(SkinnedMeshRenderer renderer)
    {
        if (!renderer || !renderer.sharedMesh || !renderer.enabled || renderer.forceRenderingOff) return false;
        for (var node = renderer.transform; node; node = node.parent)
        {
            if (node.GetComponent<VRCAvatarDescriptor>()) return true;
            if (!node.gameObject.activeSelf || node.CompareTag("EditorOnly")) return false;
        }
        return false;
    }

    private static void StripWearableControls(Transform part)
    {
        foreach (var component in part.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (component is ModularAvatarMenuInstaller || component is ModularAvatarMenuItem ||
                component is ModularAvatarParameters || component is ModularAvatarMergeAnimator ||
                component is ModularAvatarObjectToggle || component is ModularAvatarMaterialSetter ||
                component is ModularAvatarShapeChanger)
                Object.DestroyImmediate(component);
        }
    }

    private static void Combine(Transform root, string name, SkinnedMeshRenderer[] sources)
    {
        if (sources.Length == 0) throw new InvalidOperationException("No visible source meshes for " + name);
        var target = new GameObject(name);
        target.transform.SetParent(root, false);
        var renderer = target.AddComponent<SkinnedMeshRenderer>();
        renderer.rootBone = root.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips);
        renderer.probeAnchor = sources[0].probeAnchor;
        renderer.updateWhenOffscreen = sources.Any(source => source.updateWhenOffscreen);
        ModularBuildOptimization.AddMergeSkinnedMesh(target, sources);
    }
}
