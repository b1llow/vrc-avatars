using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

internal static class ShinanoFaceTracking
{
    private const string Addon = "Assets/Triturbo/Shinano_FT/";
    private const string MeshPath = ShinanoPaths.Root + "/FaceTracking/Shinano_FT_mesh_1.4.0.asset";
    private const string Module = "Face Tracking";
    // General-purpose presets. At 110 bits before tracking, the two HD presets exceed the SDK budget.
    private static readonly string[] Prefabs =
    {
        Addon + "Prefab/Face Tracking Menu Installer.prefab",
        Addon + "Prefab/Presets/Eye Tracking SD.prefab",
        Addon + "Prefab/Presets/Mouth Tracking HD.prefab"
    };

    internal static bool Install(GameObject avatar)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        if (avatar.transform.Find(Module))
        {
            bool updated = ConfigureEyelids(descriptor, true);
            Validate(avatar);
            return updated;
        }

        var prefabs = Prefabs.Select(path => AssetDatabase.LoadAssetAtPath<GameObject>(path)
            ?? throw new FileNotFoundException("Missing Shinano face tracking preset.", path)).ToArray();
        var face = descriptor.VisemeSkinnedMesh;
        var patched = FittedFaceMesh.Load(MeshPath, face.sharedMesh);
        if (!HasTrackingShapes(patched)) throw new InvalidDataException("Incomplete Shinano face mesh: " + MeshPath);

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        try
        {
            var module = new GameObject(Module);
            Undo.RegisterCreatedObjectUndo(module, "Install Shinano face tracking");
            module.transform.SetParent(avatar.transform, false);
            foreach (var prefab in prefabs) PrefabUtility.InstantiatePrefab(prefab, module.transform);
            Undo.RecordObject(face, "Apply Shinano face mesh");
            face.sharedMesh = patched;
            PrefabUtility.RecordPrefabInstancePropertyModifications(face);
            ConfigureEyelids(descriptor, true);
            Validate(avatar);
            Undo.CollapseUndoOperations(group);
            return true;
        }
        catch
        {
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
            throw;
        }
    }

    internal static bool IsInstalled(GameObject avatar)
    {
        var face = avatar.GetComponent<VRCAvatarDescriptor>().VisemeSkinnedMesh;
        return avatar.transform.Find(Module) || face && face.sharedMesh && HasTrackingShapes(face.sharedMesh);
    }

    private static bool HasTrackingShapes(Mesh mesh) => mesh.GetBlendShapeIndex("EyeClosedLeft") >= 0 &&
        mesh.GetBlendShapeIndex("EyeClosedRight") >= 0 && mesh.GetBlendShapeIndex("JawOpen") >= 0;

    // The tracking controller returns eye control to VRChat when switched off.
    // Bind blink, look-up and look-down by name because BlendShare can reorder shape indices.
    private static bool ConfigureEyelids(VRCAvatarDescriptor descriptor, bool apply)
    {
        var original = PrefabUtility.GetCorrespondingObjectFromSource(descriptor).customEyeLookSettings;
        var face = descriptor.VisemeSkinnedMesh;
        var indices = original.eyelidsBlendshapes.Select(index => face.sharedMesh.GetBlendShapeIndex(
            original.eyelidsSkinnedMesh.sharedMesh.GetBlendShapeName(index))).ToArray();
        if (indices.Length != 3 || indices.Any(index => index < 0))
            throw new InvalidDataException("The patched mesh is missing a stock Shinano eyelid shape.");
        var eyes = descriptor.customEyeLookSettings;
        if (eyes.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes && eyes.eyelidsSkinnedMesh == face &&
            eyes.eyelidsBlendshapes != null && eyes.eyelidsBlendshapes.SequenceEqual(indices)) return false;
        if (!apply) throw new InvalidDataException("The Shinano blink and look-up/down bindings need to be restored.");
        Undo.RecordObject(descriptor, "Restore Shinano eyelids when eye tracking is off");
        eyes.eyelidType = VRCAvatarDescriptor.EyelidType.Blendshapes;
        eyes.eyelidsSkinnedMesh = face;
        eyes.eyelidsBlendshapes = indices;
        descriptor.customEyeLookSettings = eyes;
        PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
        return true;
    }

    internal static void Validate(GameObject avatar)
    {
        var module = avatar.transform.Find(Module);
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var face = descriptor.VisemeSkinnedMesh;
        if (!module || !module.gameObject.activeSelf || !face || !face.sharedMesh ||
            AssetDatabase.GetAssetPath(face.sharedMesh) != MeshPath || !HasTrackingShapes(face.sharedMesh) ||
            !module.Cast<Transform>().Where(child => child.gameObject.activeSelf)
                .Select(child => PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child.gameObject))
                .OrderBy(path => path, StringComparer.Ordinal)
                .SequenceEqual(Prefabs.OrderBy(path => path, StringComparer.Ordinal)))
            throw new InvalidDataException("The Shinano tracking mesh, menu or eye/mouth controller is incomplete.");
        ConfigureEyelids(descriptor, false);
    }
}
