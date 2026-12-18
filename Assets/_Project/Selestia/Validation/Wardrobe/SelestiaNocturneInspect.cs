using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using nadena.dev.modular_avatar.core;

public static class SelestiaNocturneInspect
{
    public const string Prefabs = "Assets/BoutiqueSerina/B21_Nocturene_Classmate/Prefab/Selestia/";
    [MenuItem("Selestia/Inspect Nocturne")]
    public static void Inspect()
    {
        var report = new StringBuilder();
        foreach (var color in new[] { "Default", "Black", "White", "Ivory", "Beige", "Brown", "WarmGray", "CoolGray", "Pink", "Blue" }) {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + "Selestia_" + color + ".prefab");
            if (prefab == null) throw new Exception("Missing prefab " + color);
            report.AppendLine("COLOR " + color + " root=" + prefab.name);
            foreach (var r in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
                report.AppendLine("MESH " + AnimationUtility.CalculateTransformPath(r.transform, prefab.transform)
                    + " activeSelf=" + r.gameObject.activeSelf + " enabled=" + r.enabled + " triangles=" + r.sharedMesh.triangles.Length / 3
                    + " mats=" + string.Join("|",r.sharedMaterials.Select(m=>m == null ? "NULL" : m.name))
                    + " shapes=" + string.Join("|", Enumerable.Range(0,r.sharedMesh.blendShapeCount).Select(i=>r.sharedMesh.GetBlendShapeName(i)+":"+r.GetBlendShapeWeight(i))));
            }
            if (color != "Default") continue;
            foreach (var c in prefab.GetComponentsInChildren<Component>(true).Where(c=>c!=null && !(c is Transform) && !(c is Renderer))) {
                report.AppendLine("COMPONENT " + AnimationUtility.CalculateTransformPath(c.transform,prefab.transform) + " " + c.GetType().FullName);
                if (c is ModularAvatarShapeChanger || c is ModularAvatarMergeArmature || c is ModularAvatarMeshSettings) report.AppendLine(EditorJsonUtility.ToJson(c,true));
            }
        }
        using var preview = new SelestiaPreviewSource();
        var avatar = preview.Descriptor.gameObject;
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        report.AppendLine("BODY SHAPES " + string.Join("|", Enumerable.Range(0,body.sharedMesh.blendShapeCount).Select(i=>body.sharedMesh.GetBlendShapeName(i)+":"+body.GetBlendShapeWeight(i))));
        File.WriteAllText("Nocturne-inspection.txt",report.ToString());
        Debug.Log("NOCTURNE_INSPECTION_COMPLETE");
    }
}
