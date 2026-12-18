using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SelestiaSetup
{
    [MenuItem("Selestia/Prepare Original Avatar Scene")]
    public static void Prepare()
    {
        const string scenePath = SelestiaPaths.MainScene;
        if (File.Exists(scenePath))
        {
            EditorSceneManager.OpenScene(scenePath);
            return;
        }
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/SELESTIA/Prefab/SELESTIA_lilToon.prefab");
        if (prefab == null) throw new Exception("Selestia lilToon prefab was not imported.");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        var avatar = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        avatar.name = "Selestia";
        avatar.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        var renderers = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var bounds = renderers.First(r => r.gameObject.activeInHierarchy).bounds;
        foreach (var r in renderers.Where(r => r.gameObject.activeInHierarchy)) bounds.Encapsulate(r.bounds);
        var camera = Camera.main;
        camera.transform.position = bounds.center + Vector3.forward * (bounds.size.y * 1.6f);
        camera.transform.LookAt(bounds.center);
        camera.fieldOfView = 30;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(0.23f, 0.25f, 0.30f);
        var light = UnityEngine.Object.FindFirstObjectByType<Light>();
        light.transform.rotation = Quaternion.Euler(35, 155, 0);
        light.intensity = 1.0f;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.65f, 0.65f, 0.65f);
        Selection.activeGameObject = avatar;
        if (SceneView.lastActiveSceneView != null)
            SceneView.lastActiveSceneView.LookAt(bounds.center, Quaternion.Euler(0, 180, 0), bounds.size.y * 0.65f);
        EditorSceneManager.SaveScene(scene, scenePath);
        AssetDatabase.SaveAssets();
        var report = new StringBuilder();
        report.AppendLine("Unity=" + Application.unityVersion);
        report.AppendLine("Scene=" + scenePath);
        report.AppendLine("Bounds=" + bounds);
        report.AppendLine("SkinnedRenderers=" + renderers.Length);
        var missing = avatar.GetComponentsInChildren<Transform>(true).Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
        report.AppendLine("MissingScripts=" + missing);
        foreach (var mat in renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct())
            report.AppendLine("Material=" + mat.name + "; Shader=" + (mat.shader == null ? "MISSING" : mat.shader.name));
        File.WriteAllText("Selestia-setup-report.txt", report.ToString());
        Debug.Log("SELESTIA_SETUP_COMPLETE\n" + report);
        EditorApplication.ExecuteMenuItem("VRChat SDK/Show Control Panel");
    }
}
