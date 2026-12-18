using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

internal static class SelestiaHipSize
{
    internal const string Parameter = "SA_HipSize";
    internal const string SizeShape = "Selestia_HipSize";
    // Preserve this existing authored shape on clothing and bodies that supply their own fit.
    internal const string FittedSizeShape = "Selestia_ChromiumHipSize";
    internal const string Label = "臀围";
    internal const float DefaultSize = 1f;

    internal static void RemoveLegacyControl(GameObject avatar)
    {
        var owner = avatar.transform.Find("Chromium/" + Label);
        if (owner && owner.GetComponent<ModularAvatarParameters>()?.parameters.Any(
                p => p.nameOrPrefix == "SV_Chromium_HipSize") == true)
            Object.DestroyImmediate(owner.gameObject);
    }

    // New and previously prepared Selestia scenes use the same parameter and garment fit.
    // Only the disposable build copy receives components and generated meshes.
    internal static void Prepare(BuildContext context, VRCExpressionsMenu settings)
    {
        var root = context.AvatarRootTransform;
        var body = root.Find("Selestia_body")?.GetComponent<SkinnedMeshRenderer>();
        if (!body || !body.sharedMesh || body.sharedMesh.GetBlendShapeIndex("Shrink_Hips") < 0 ||
            body.sharedMesh.GetBlendShapeIndex("Foot_hill") < 0 || root.GetComponent<Animator>()?.isHuman != true) return;
        RemoveLegacyControl(root.gameObject);
        var item = ModularMenuBuilder.Item(root, new Control
        {
            name = Label, type = Control.ControlType.RadialPuppet,
            subParameters = new[] { new Control.Parameter { name = Parameter } }
        });
        item.gameObject.AddComponent<ModularAvatarParameters>().parameters.Add(new ParameterConfig
        {
            nameOrPrefix = Parameter, syncType = ParameterSyncType.Float, saved = true,
            hasExplicitDefaultValue = true, defaultValue = DefaultSize, representation = ParameterRepresentation.Unsigned
        });
        item.gameObject.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = settings;

        // Fitted prefabs own a clothing menu. Discover them without a dependency on a vendor catalogue.
        var wardrobe = root.Cast<Transform>().Where(t => t.Find("衣服")?.GetComponent<ModularAvatarMenuItem>())
            .Concat(SelestiaStock.StockGarments(root));
        foreach (var skin in wardrobe.SelectMany(t => t.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                     .Append(body).Distinct())
        {
            if (IsAccessory(skin.name) || !skin.sharedMesh || ShapeFor(skin.sharedMesh) != null) continue;
            var original = skin.sharedMesh;
            Func<Vector3, Vector3> offset = skin == body ? HipOffset : GarmentOffset;
            var rest = SelestiaBodyFit.BakedPositions(root, skin);
            if (!rest.Any(v => offset(v).sqrMagnitude >= 1e-12f)) continue;
            var bindposes = original.bindposes;
            var bones = skin.bones;
            if (bones.Length == 0 || bones.Length != bindposes.Length) continue;
            var matrices = bones.Select((bone, i) => bone
                ? root.worldToLocalMatrix * bone.localToWorldMatrix * bindposes[i] : Matrix4x4.zero).ToArray();
            var fitted = Object.Instantiate(original);
            fitted.name = original.name;
            if (!SelestiaBodyFit.AddFitFrame(fitted, SizeShape, offset, rest, original, matrices))
            {
                Object.DestroyImmediate(fitted);
                continue;
            }
            ObjectRegistry.RegisterReplacedObject(original, fitted);
            context.AssetSaver.SaveAsset(fitted);
            skin.sharedMesh = fitted;
            skin.SetBlendShapeWeight(fitted.GetBlendShapeIndex(SizeShape), 0);
        }
    }

    // These outfit modules also contain props or anatomy which can cross the hip region at rest.
    // Keep their authored meshes, skinning and attachments while the surrounding garment adjusts.
    private static bool IsAccessory(string name) => name is
        "Chromium_Outer_BackBag" or "Chromium_Outer_Bag" or
        "Landsel" or "hitogata" or "Snake" or
        "E#1_Tail" or "E#1_Wing" or "SuccubusTail" or "SuccubusWing";

    internal static Vector3 HipOffset(Vector3 p)
    {
        // Work in metres in the standing avatar's space. Carry the change down through the
        // gluteal fold and outer upper thigh, tapering back to the waist and lower thigh.
        float fromThigh = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.515f, .675f, p.y));
        float toWaist = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.755f, .845f, p.y));
        float depth = p.z - .022f;
        float rear = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-.080f, .065f, depth));
        return new Vector3(-.24f * p.x, 0, -Mathf.Lerp(.10f, .32f, rear) * depth) * (fromThigh * toWaist);
    }

    // Keep close-fitting layers registered with the body. Outer garments still show the
    // selected size at the hip, fading out before reaching loose fabric beyond the body.
    private static Vector3 GarmentOffset(Vector3 p)
    {
        float radius = new Vector2(p.x / .17f, (p.z - .022f) / .15f).magnitude;
        return HipOffset(p) * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1.10f, 1.70f, radius)));
    }

    internal static string ShapeFor(Mesh mesh) => mesh.GetBlendShapeIndex(SizeShape) >= 0 ? SizeShape :
        mesh.GetBlendShapeIndex(FittedSizeShape) >= 0 ? FittedSizeShape : null;

    internal static void Apply(Transform avatar, AnimatorServicesContext services, VirtualAnimatorController fx)
    {
        var clip = VirtualClip.Create("Selestia hip size");
        var body = avatar.Find("Selestia_body")?.GetComponent<SkinnedMeshRenderer>();
        if (!body || !body.sharedMesh || ShapeFor(body.sharedMesh) == null)
            throw new InvalidOperationException("Missing Selestia body hip size blendshape.");
        foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            string shape = renderer.sharedMesh ? ShapeFor(renderer.sharedMesh) : null;
            if (shape == null) continue;
            string target = services.ObjectPathRemapper.GetVirtualPathForObject(renderer.gameObject);
            clip.SetFloatCurve(target, typeof(SkinnedMeshRenderer), "blendShape." + shape,
                AnimationCurve.Linear(0, 100, 1, 0));
        }
        fx.Parameters = fx.Parameters.SetItem(Parameter, new AnimatorControllerParameter
            { name = Parameter, type = AnimatorControllerParameterType.Float, defaultFloat = DefaultSize });
        var layer = fx.AddLayer(LayerPriority.Default, "Selestia hip size");
        layer.DefaultWeight = 1;
        var state = layer.StateMachine.AddState("Hip size", clip);
        state.TimeParameter = Parameter;
        state.WriteDefaultValues = true;
        layer.StateMachine.DefaultState = state;
    }
}
