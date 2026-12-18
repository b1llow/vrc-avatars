using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

internal static class SelestiaFaceTracking
{
    internal const string Definition = "Assets/Triturbo/Selestia_FT/Addon/FaceTrackingAddonDefinition.asset";
    internal const string MeshPath = SelestiaPaths.Root + "/FaceTracking/Selestia_FT_mesh_1.0.1.asset";

    // Triturbo binds the mesh at build time. The saved Body renderer keeps its unpatched FBX.
    internal static bool UsesFittedMesh(VRCAvatarDescriptor avatar)
    {
        foreach (var component in avatar.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!component || !component.enabled ||
                component.GetType().FullName != "Triturbo.FaceTrackingFramework.Runtime.ComponentPropertyOverrides") continue;
            using var serialized = new SerializedObject(component);
            if (serialized.FindProperty("m_Target.targetObject")?.objectReferenceValue != avatar.VisemeSkinnedMesh) continue;
            var overrides = serialized.FindProperty("m_Overrides");
            for (int i = 0; i < overrides.arraySize; i++)
            {
                var entry = overrides.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative("propertyPath").stringValue != "m_Mesh") continue;
                var mesh = entry.FindPropertyRelative("objectReference").objectReferenceValue as Mesh;
                return mesh && AssetDatabase.GetAssetPath(mesh) == MeshPath;
            }
        }
        return false;
    }

    internal static bool HasTriturboAddon(GameObject avatar)
    {
        const string prefabs = "Assets/Triturbo/Selestia_FT/New Prefabs/";
        var installed = avatar.GetComponentsInChildren<Transform>(true)
            .Where(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject))
            .Select(t => PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject))
            .Where(path => path.StartsWith(prefabs, StringComparison.Ordinal)).ToArray();
        if (installed.Length == 0) return false;
        var expected = new[] { "Eye Tracking", "Mouth Tracking", "Face Tracking Settings" };
        if (installed.Length != expected.Length || expected.Any(name => !installed.Contains(prefabs + name + ".prefab")))
            throw new InvalidDataException("Expected one each of the Selestia eye, mouth and settings prefabs.");
        return true;
    }

    // Load the installer from its definition so the project has no compile-time dependency.
    internal static bool InstallOn(GameObject avatar, string key)
    {
        if (!File.Exists(Definition)) throw new FileNotFoundException("Import the Selestia face tracking add-on.", Definition);
        var config = AssetDatabase.LoadAssetAtPath<ScriptableObject>(Definition);
        if (!config) throw new InvalidOperationException("Import the Triturbo Face Tracking Framework and BlendShare before installing the Selestia add-on.");
        if (EditorApplication.isPlayingOrWillChangePlaymode || !avatar || !avatar.scene.IsValid() ||
            EditorSceneManager.IsPreviewScene(avatar.scene))
            throw new InvalidOperationException("Install the Selestia add-on on a scene instance in Edit Mode.");

        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        if (!descriptor || !descriptor.VisemeSkinnedMesh)
            throw new InvalidDataException(key + " has no avatar descriptor with a face renderer.");

        var assembly = config.GetType().Assembly;
        string prefix = config.GetType().Namespace + ".";
        var service = assembly.GetType(prefix + "InstallerMeshService", true);
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
        var inspect = service.GetMethod("Inspect");
        var matching = service.GetMethod("MatchingRows", hidden);
        var assign = service.GetMethod("AssignResolved", hidden);
        var scan = assembly.GetType(prefix + "PrefabUpgradeService", true).GetMethod("ScanAddon");
        var apply = assembly.GetType(prefix + "UnifiedFaceTrackingInstaller", true)
            .GetMethod("ApplyInstallation", BindingFlags.Static | BindingFlags.NonPublic);
        if (inspect == null || matching == null || assign == null || scan == null || apply == null)
            throw new MissingMethodException("The installed Triturbo framework has an incompatible installer API.");

        object Inspect() => inspect.Invoke(null, new object[] { descriptor, config, false, null });
        var plan = Inspect();
        var planType = plan.GetType();
        var state = planType.GetField("State");
        var targets = (IEnumerable<SkinnedMeshRenderer>)planType.GetProperty("TargetRenderers").GetValue(plan);
        if (!targets.Contains(descriptor.VisemeSkinnedMesh))
        {
            var warnings = (IEnumerable<string>)planType.GetField("Warnings").GetValue(plan);
            throw new InvalidDataException(key + " has no matching face mesh patch. " +
                state.GetValue(plan) + " " + string.Join(" ", warnings));
        }

        var prefabs = scan.Invoke(null, new[] { avatar, config, planType.GetField("Installation").GetValue(plan) });
        var prefabType = prefabs.GetType();
        if (state.GetValue(plan).ToString() == "UpToDate" &&
            (bool)prefabType.GetProperty("HasTargets").GetValue(prefabs) &&
            !(bool)prefabType.GetProperty("NeedsUpgrade").GetValue(prefabs) &&
            HasTriturboAddon(avatar) && UsesFittedMesh(descriptor))
            return false;

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        try
        {
            // Resolve the checked-in patch using the installer's own source hash and patch checks.
            // AssignResolved creates a ComponentPropertyOverrides entry without editing the source mesh.
            if (!UsesFittedMesh(descriptor))
            {
                var metadata = FittedFaceMesh.Metadata(MeshPath);
                if (!metadata || ((Array)matching.Invoke(null, new object[] { plan, metadata })).Length != targets.Count() ||
                    (bool)assign.Invoke(null, new object[] { plan, metadata }))
                    throw new InvalidDataException("The imported model and face tracking patch do not match: " + MeshPath);
                plan = Inspect();
                prefabs = scan.Invoke(null, new[] { avatar, config, planType.GetField("Installation").GetValue(plan) });
            }
            apply.Invoke(null, new[] { plan, prefabs, false });
            Undo.FlushUndoRecordObjects();
            if (state.GetValue(Inspect()).ToString() != "UpToDate" ||
                !HasTriturboAddon(avatar) || !UsesFittedMesh(descriptor))
                throw new InvalidDataException(key + " is missing a required prefab or its face mesh patch.");
            EditorSceneManager.MarkSceneDirty(avatar.scene);
            Undo.CollapseUndoOperations(group);
            return true;
        }
        catch
        {
            Undo.RevertAllDownToGroup(group);
            throw;
        }
    }
}
