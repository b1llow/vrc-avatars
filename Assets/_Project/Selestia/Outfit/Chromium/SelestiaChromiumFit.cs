using System;
using System.Collections.Generic;
using static SelestiaBoothClassic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;

internal static class SelestiaChromiumFit
{
    internal const string FitShape = "Selestia_ChromiumSkirtFit";
    internal const string SizeShape = SelestiaHipSize.FittedSizeShape;
    private const string NativeHipMask = "Shrink_Hips";

    private const string Chromium = "Assets/_Velvet Sky/Chromium/Selestia/Prefab/Chromium_Selestia";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var colors = Words("白黑 白黑二 白色 绗缝紫 全息紫 黑白 黑粉 黑蓝 黑色");
        var paths = NumberedPaths(Chromium, colors.Length);
        var meshNames = Words("Top Bodysuit Skirt Outer Sailor Leg_belt Belt Sleeves Glove stocking boots ear").Select(n => "Chromium_" + n).ToArray();
        var labels = Words("上衣 连体衣 裙子 外套 水手领 腿带 腰带 袖套 手套 丝袜 靴子 耳饰");
        var garment = new Garment(avatar, "Chromium", paths, meshNames, labels);
        var renderers = garment.Renderers;
        var parts = garment.Parts;
        var without = Load(Chromium + "(WithoutOuter).prefab").GetComponentsInChildren<SkinnedMeshRenderer>(true);
        parts["外套"] = without.Where(s => !s.gameObject.activeSelf && renderers[s.name].gameObject.activeSelf)
            .Select(s => renderers[s.name].gameObject).ToArray();
        if (parts["外套"].Length != 3 || !parts["外套"].Contains(renderers["Chromium_Outer"].gameObject))
            throw new InvalidOperationException("Chromium outerwear objects differ from the three author overrides.");

        Material[] Materials(SkinnedMeshRenderer author, SkinnedMeshRenderer target)
        {
            var materials = author.sharedMaterials;
            // Five Chromium palettes put their earring material after an empty slot on the same single submesh.
            if (author.name == "Chromium_ear" && author.sharedMesh == target.sharedMesh
                && author.sharedMesh.subMeshCount == 1 && materials.Length == 2 && !materials[0] && materials[1])
                return new[] { materials[1] };
            return materials;
        }

        var module = garment.Configure(folder, colors, Materials);
        ApplyOuterFit(avatar, garment.Outfit, module, renderers);
        Apply(avatar, module);
        return garment.Outfit;
    }

    private static void ApplyOuterFit(GameObject avatar, GameObject outfit, SelestiaVariantClothes module, Dictionary<string, SkinnedMeshRenderer> dressed)
    {
        var without = Load(Chromium + "(WithoutOuter).prefab");
        foreach (var other in without.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var active = dressed[other.name];
            for (int i = 0; i < active.sharedMesh.blendShapeCount; i++)
            {
                float withOuter = active.GetBlendShapeWeight(i);
                float withoutOuter = other.GetBlendShapeWeight(i);
                if (!Mathf.Approximately(withOuter, withoutOuter))
                    module.AddShape("外套", active, active.sharedMesh.GetBlendShapeName(i), withoutOuter, withOuter);
            }
        }
        var physics = new Dictionary<EditorCurveBinding, (bool off, bool on)>();
        foreach (var fitted in outfit.GetComponentsInChildren<Behaviour>(true)
                     .Where(component => component is VRCPhysBone || component is VRCPhysBoneCollider))
        {
            string relative = AnimationUtility.CalculateTransformPath(fitted.transform, outfit.transform);
            var other = without.transform.Find(relative)?.GetComponent(fitted.GetType()) as Behaviour;
            if (!other) throw new InvalidOperationException("Missing Chromium physics component in the no-outer preset: " + relative);
            if (other.enabled == fitted.enabled) continue;
            string path = AnimationUtility.CalculateTransformPath(fitted.transform, avatar.transform);
            var binding = EditorCurveBinding.FloatCurve(path, fitted.GetType(), "m_Enabled");
            physics.Add(binding, (other.enabled, fitted.enabled));
        }
        module.AddPhysicsSwitch("外套", physics);
    }

    private static void Apply(GameObject avatar, SelestiaVariantClothes module)
    {
        var skirt = avatar.transform.Find("Chromium/Chromium_Skirt").GetComponent<SkinnedMeshRenderer>();
        FitRenderer(avatar.transform, skirt, module.Folder, (FitShape, SkirtOffset), (SizeShape, SkirtSizeOffset));
        module.AddShape("裙子", skirt, FitShape, 0, 100);
    }

    // The outfit prefab and the shared base are instantiated independently. Install the matching
    // body morph on this scene instance, keeping the common body and the purchased meshes intact.
    internal static void ApplyToScene(GameObject avatar, string folder)
    {
        var outfit = avatar.transform.Find("Chromium");
        var skirt = outfit.Find("Chromium_Skirt").GetComponent<SkinnedMeshRenderer>();
        var suit = outfit.Find("Chromium_Bodysuit").GetComponent<SkinnedMeshRenderer>();
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        ProjectPaths.EnsureFolder(folder);
        int mask = body.sharedMesh.GetBlendShapeIndex(NativeHipMask);
        if (mask < 0) throw new InvalidOperationException("The original Selestia hip mask is missing.");
        body.SetBlendShapeWeight(mask, 0);

        // Older prepared Chromium scenes have two rules each for the body mask and fitted suit.
        // Retain their skirt clearance and the vendor's independent outerwear rules.
        foreach (var changer in outfit.GetComponentsInChildren<ModularAvatarShapeChanger>(true))
        {
            int removed = changer.Shapes.RemoveAll(rule =>
                rule.ShapeName == NativeHipMask && rule.Object.Get(changer) == body.gameObject ||
                rule.ShapeName == FitShape && rule.Object.Get(changer) == suit.gameObject);
            if (removed > 0) ModularRigUtility.RecordPrefabModification(changer);
        }

        FitRenderer(avatar.transform, body, folder, (SizeShape, SelestiaHipSize.HipOffset));
        FitRenderer(avatar.transform, suit, folder, (SizeShape, SelestiaHipSize.HipOffset));
        FitRenderer(avatar.transform, skirt, folder, (FitShape, SkirtOffset), (SizeShape, SkirtSizeOffset));
        var hipCollider = outfit.Find("Physics/Collider/Hips").GetComponent<VRCPhysBoneCollider>();
        var skirtPhysics = outfit.GetComponentsInChildren<VRCPhysBone>(true)
            .Where(bone => bone.name == "Skirt" || bone.name == "SkirtWithJacket").ToArray();
        if (!hipCollider || skirtPhysics.Length != 2)
            throw new InvalidOperationException("Could not find both Chromium skirt simulations and the hip collider.");
        foreach (var bone in skirtPhysics)
        {
            // The broad pelvis capsule already intersects the standing pleat joints.
            bone.colliders.RemoveAll(collider => collider == hipCollider);
            // The factory thigh capsules already cover the legs. The front pleat joints
            // stand 11–19 mm outside them; a 28 mm skirt radius lifts the panel at rest.
            bone.radius = .005f;
            // The coat FX selects the PhysBone components on these two carriers.
            bone.gameObject.SetActive(true);
            ModularRigUtility.RecordPrefabModification(bone.gameObject);
            ModularRigUtility.RecordPrefabModification(bone);
        }
        SelestiaChromiumSkirtSupport.Apply(avatar, skirt, skirtPhysics);
        body.SetBlendShapeWeight(body.sharedMesh.GetBlendShapeIndex(NativeHipMask), 0);
        skirt.SetBlendShapeWeight(skirt.sharedMesh.GetBlendShapeIndex(FitShape), skirt.gameObject.activeSelf ? 100 : 0);
        ModularRigUtility.RecordPrefabModification(body);
        ModularRigUtility.RecordPrefabModification(skirt);
    }

    private static float Ramp(float min, float max, float value) =>
        Mathf.SmoothStep(0, 1, Mathf.InverseLerp(min, max, value));

    private static Vector3 SkirtSizeOffset(Vector3 point)
    {
        // Carry the side and rear outline down to the hem. Leave the fastened waist fixed
        // and keep the forward pleats clear of the thighs at the small end of the dial.
        Vector3 radial = new Vector3(point.x, 0, point.z - .022f).normalized;
        float panel = 1 - Ramp(.630f, .797f, point.y);
        float rear = 1 - Ramp(-.013f, .085f, point.z);
        float front = Ramp(.022f, .090f, point.z);
        var offset = new Vector3(-Mathf.Lerp(.031f, .014f, front) * radial.x, 0,
            -Mathf.Lerp(.003f, .022f, rear) * radial.z);
        return Vector3.Lerp(offset, Vector3.right * .025f, SlitRegion(radial)) * panel;
    }

    private static Vector3 SkirtOffset(Vector3 point)
    {
        // The extra room increases continuously from the waist down to the edge of the pleats.
        Vector3 radial = new Vector3(point.x, 0, point.z - .022f).normalized;
        float drop = Mathf.Clamp01((.790f - point.y) / .160f);
        float waist = 1 - Ramp(.803f, .825f, point.y);
        float allowance = .006f * waist + .017f * drop;
        var offset = radial * allowance;
        // Keep the front pleats hanging near the original side profile. The extra flare
        // belongs at the sides and rear where the hips need it.
        float front = Ramp(-.04f, .32f, radial.z);
        offset.z = Mathf.Lerp(offset.z, radial.z * .003f * waist, front);
        offset = Vector3.Lerp(offset, Vector3.left * allowance, SlitRegion(radial));
        // The deepest folds sit directly above the thighs. Give those folds clearance
        // while retaining the front crests, the hem profile and both edges of the slit.
        float thigh = 1 - Ramp(.015f, .047f, Mathf.Abs(Mathf.Abs(point.x) - .044f));
        float fold = Ramp(.045f, .067f, point.z) * (1 - Ramp(.081f, .103f, point.z));
        offset.z += .0085f * thigh * fold * (1 - Ramp(.675f, .754f, point.y));
        return offset;
    }

    private static float SlitRegion(Vector3 radial)
    {
        // Both cut edges and the clasp occupy the same front-left sector. Translate them
        // together at each height so changing size preserves the original opening.
        return Ramp(.51f, .78f, -radial.x) * Ramp(-.43f, -.16f, radial.z);
    }

    private static Mesh SourceMesh(SkinnedMeshRenderer skin)
    {
        for (var source = skin; source; source = PrefabUtility.GetCorrespondingObjectFromSource(source))
        {
            var mesh = source.sharedMesh;
            if (mesh && mesh.GetBlendShapeIndex(FitShape) < 0 && mesh.GetBlendShapeIndex(SizeShape) < 0)
                return mesh;
        }
        throw new InvalidOperationException("Could not locate the original Chromium fitting source for " + skin.name);
    }

    private static void FitRenderer(Transform avatar, SkinnedMeshRenderer skin, string folder,
        params (string name, Func<Vector3, Vector3> offset)[] shapes)
    {
        string path = folder + "/" + skin.name + " Fitted.asset";
        var original = SourceMesh(skin);
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        var previous = skin.sharedMesh;
        var previousBones = skin.bones;
        var weights = Enumerable.Range(0, original.blendShapeCount).Select(i =>
        {
            int index = previous.GetBlendShapeIndex(original.GetBlendShapeName(i));
            return index >= 0 ? skin.GetBlendShapeWeight(index) : 0;
        }).ToArray();
        // A fitted mesh is a project input. Reusing it must not rewrite an asset shared by other scenes.
        if (existing && shapes.All(shape => existing.GetBlendShapeIndex(shape.name) >= 0))
        {
            skin.sharedMesh = existing;
            if (previousBones.Length > original.bindposeCount)
                skin.bones = previousBones.Take(original.bindposeCount).ToArray();
            for (int i = 0; i < weights.Length; i++) skin.SetBlendShapeWeight(i, weights[i]);
            foreach (var shape in shapes) skin.SetBlendShapeWeight(existing.GetBlendShapeIndex(shape.name), 0);
            ModularRigUtility.RecordPrefabModification(skin);
            return;
        }
        var fitted = Object.Instantiate(original);
        fitted.name = original.name;
        try
        {
            skin.sharedMesh = original;
            // A previously fitted skirt has two extra support bones after the vendor's table.
            if (previousBones.Length != original.bindposeCount)
                skin.bones = previousBones.Take(original.bindposeCount).ToArray();
            for (int i = 0; i < weights.Length; i++) skin.SetBlendShapeWeight(i, weights[i]);
            var rest = SelestiaBodyFit.BakedPositions(avatar, skin);
            var bindposes = original.bindposes;
            var matrices = skin.bones.Select((bone, i) => bone
                ? avatar.worldToLocalMatrix * bone.localToWorldMatrix * bindposes[i] : Matrix4x4.zero).ToArray();
            foreach (var shape in shapes)
                SelestiaBodyFit.AddFitFrame(fitted, shape.name, shape.offset, rest, original, matrices);
            if (existing)
            {
                EditorUtility.CopySerialized(fitted, existing);
                EditorUtility.SetDirty(existing);
            }
            else
            {
                AssetDatabase.CreateAsset(fitted, path);
                existing = fitted;
            }
        }
        finally
        {
            skin.sharedMesh = previous;
            skin.bones = previousBones;
            if (!EditorUtility.IsPersistent(fitted)) Object.DestroyImmediate(fitted);
        }
        skin.sharedMesh = existing;
        if (previousBones.Length > original.bindposeCount)
            skin.bones = previousBones.Take(original.bindposeCount).ToArray();
        for (int i = 0; i < weights.Length; i++) skin.SetBlendShapeWeight(i, weights[i]);
        foreach (var shape in shapes)
            skin.SetBlendShapeWeight(existing.GetBlendShapeIndex(shape.name), 0);
        ModularRigUtility.RecordPrefabModification(skin);
    }
}
