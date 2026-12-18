using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

public static class SelestiaFaceTrackingInspect
{
    public static void Run()
    {
        using var preview = new SelestiaPreviewSource(SelestiaPaths.MainScene);
        var avatar = preview.Descriptor;
        var report = new StringBuilder();
        report.AppendLine("Descriptor=" + EditorJsonUtility.ToJson(avatar, true));
        foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer.sharedMesh == null) continue;
            string path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
            if (!path.Contains("Selestia") && renderer.sharedMesh.blendShapeCount < 30) continue;
            report.AppendLine("MESH " + path + " " + renderer.sharedMesh.blendShapeCount);
            for (int i = 0; i < renderer.sharedMesh.blendShapeCount; i++)
                report.AppendLine("SHAPE " + path + " | " + renderer.sharedMesh.GetBlendShapeName(i) + " | " + renderer.GetBlendShapeWeight(i));
        }
        var animator = avatar.GetComponent<Animator>();
        foreach (var bone in new[] { HumanBodyBones.LeftEye, HumanBodyBones.RightEye, HumanBodyBones.Jaw, HumanBodyBones.Head })
        {
            var t = animator.GetBoneTransform(bone);
            if (t != null) report.AppendLine("BONE " + bone + " | " + AnimationUtility.CalculateTransformPath(t, avatar.transform) + " | " + t.localRotation + " | " + t.localEulerAngles);
        }
        var fx = (AnimatorController)avatar.baseAnimationLayers.Single(x => x.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
        foreach(var layer in fx.layers) report.AppendLine("LAYER " + layer.name + " weight=" + layer.defaultWeight + " states=" + string.Join(",",layer.stateMachine.states.Select(x => x.state.name)));
        File.WriteAllText("Selestia-face-inspection.txt", report.ToString());
        Debug.Log("SELESTIA_FACE_INSPECTION_COMPLETE");
    }
}
