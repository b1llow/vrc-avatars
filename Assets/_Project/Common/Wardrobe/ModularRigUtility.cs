using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// Armature, blendshape, stock-part and prefab-override helpers for Modular Avatar outfits and modules.
internal static class ModularRigUtility
{
    internal const string EditorOnlyTag = "EditorOnly";

    // The avatar armature root that outfits merge into: the parent of the humanoid hips.
    internal static Transform Armature(GameObject avatar)
    {
        var animator = avatar.GetComponent<Animator>();
        var hips = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        if (!hips || !hips.parent) throw new InvalidOperationException("Missing humanoid armature on " + avatar.name);
        return hips.parent;
    }

    // Points the module's armature at the avatar. Vendor-authored lock modes are kept; a new component uses lockMode.
    internal static ModularAvatarMergeArmature AttachMergeArmature(GameObject module, Transform avatarArmature,
        ArmatureLockMode lockMode = ArmatureLockMode.BaseToMerge)
    {
        if (!module.TryGetComponent(out ModularAvatarMergeArmature merge))
        {
            merge = module.AddComponent<ModularAvatarMergeArmature>();
            merge.LockMode = lockMode;
        }
        merge.mergeTarget = new AvatarObjectReference(avatarArmature.gameObject);
        RecordPrefabModification(merge);
        return merge;
    }

    // Lets a garment follow body shape keys of the same name. Returns null when no listed shape applies.
    // Merging keeps the author's other bindings; replacing writes exactly the listed shapes.
    internal static ModularAvatarBlendshapeSync SyncBlendshapesToBody(SkinnedMeshRenderer garment, SkinnedMeshRenderer body,
        IEnumerable<string> shapeNames, bool requireOnBody = true, bool replaceBindings = false)
    {
        var names = shapeNames.Where(name => garment.sharedMesh && garment.sharedMesh.GetBlendShapeIndex(name) >= 0 &&
            (!requireOnBody || body.sharedMesh.GetBlendShapeIndex(name) >= 0)).ToArray();
        if (names.Length == 0) return null;
        if (!garment.TryGetComponent(out ModularAvatarBlendshapeSync sync))
            sync = garment.gameObject.AddComponent<ModularAvatarBlendshapeSync>();
        if (replaceBindings) sync.Bindings = new List<BlendshapeBinding>();
        foreach (string shape in names)
        {
            int index = sync.Bindings.FindIndex(b => b.Blendshape == shape &&
                (string.IsNullOrEmpty(b.LocalBlendshape) || b.LocalBlendshape == shape));
            var binding = index < 0 ? new BlendshapeBinding { Blendshape = shape, LocalBlendshape = shape } : sync.Bindings[index];
            binding.ReferenceMesh = new AvatarObjectReference(body.gameObject);
            if (!binding.RemapCurveIsValid)
            {
                binding.RemapCurveIsValid = true;
                binding.RemapCurve = AnimationCurve.Linear(0, 0, 100, 100);
            }
            if (index < 0) sync.Bindings.Add(binding);
            else sync.Bindings[index] = binding;
        }
        RecordPrefabModification(sync);
        return sync;
    }

    // A stock base-avatar mesh that an outfit replaces, such as ears or a tail. The leaf renderer is identified
    // strictly so that a vendor update cannot silently exclude another object.
    internal static GameObject StockPart(GameObject avatar, string childPath)
    {
        var part = avatar.transform.Find(childPath);
        if (!part || part.childCount != 0 || !part.GetComponent<SkinnedMeshRenderer>())
            throw new InvalidDataException("Cannot identify the stock mesh " + childPath + " on " + avatar.name);
        return part.gameObject;
    }

    // Excluded parts are inactive and EditorOnly, so the build strips them along with their bone weights.
    internal static bool SetStockPartExcluded(GameObject avatar, string childPath, bool excluded = true)
    {
        var part = StockPart(avatar, childPath);
        string tag = excluded ? EditorOnlyTag : "Untagged";
        if (part.activeSelf != excluded && part.CompareTag(tag)) return false;
        part.SetActive(!excluded);
        part.tag = tag;
        RecordPrefabModification(part);
        return true;
    }

    internal static bool IsStockPartExcluded(GameObject avatar, string childPath)
    {
        var part = StockPart(avatar, childPath);
        return !part.activeSelf && part.CompareTag(EditorOnlyTag);
    }

    internal static void ValidateStockPartExcluded(GameObject avatar, string childPath, bool excluded, string message)
    {
        var part = StockPart(avatar, childPath);
        if (part.activeSelf == excluded || !part.CompareTag(excluded ? EditorOnlyTag : "Untagged"))
            throw new InvalidDataException(message);
    }

    // A stripped stock part leaves neither its renderer nor a renderer bound to its unique bone.
    internal static void AssertStockPartStrippedFromBundle(GameObject compiled, string rendererName, string boneName,
        StringBuilder log, string label)
    {
        if (compiled.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(renderer =>
                renderer.name == rendererName || renderer.bones.Any(bone => bone && bone.name == boneName)))
            throw new InvalidDataException("The bundle still contains " + label + ".");
        log.AppendLine("PASS " + label + " stripped from this outfit");
    }

    // Persists an edit on a prefab instance in the scene. Plain scene objects only become dirty.
    internal static void RecordPrefabModification(Object target)
    {
        EditorUtility.SetDirty(target);
        if (PrefabUtility.IsPartOfPrefabInstance(target)) PrefabUtility.RecordPrefabInstancePropertyModifications(target);
    }

    // Persists script edits throughout a prefab-instance hierarchy, including GameObject state such as activity.
    internal static void RecordPrefabInstanceTree(GameObject root, bool onlyDirty = false)
    {
        if (PrefabUtility.IsPartOfPrefabInstance(root)) PrefabUtility.RecordPrefabInstancePropertyModifications(root);
        foreach (var component in root.GetComponentsInChildren<Component>(true))
        {
            if (!component || !PrefabUtility.IsPartOfPrefabInstance(component) || onlyDirty && !EditorUtility.IsDirty(component))
                continue;
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            if (component is Transform) PrefabUtility.RecordPrefabInstancePropertyModifications(component.gameObject);
        }
    }

    // VRC constraints don't run in Edit Mode. Evaluate them once so that dependent transforms, such as bone proxies
    // that inherit a constrained pose, read their solved positions. With refreshOnly, only rebuild the groups.
    internal static void EvaluateVrcConstraintsInEditMode(GameObject avatar, bool refreshOnly = false)
    {
        var type = Type.GetType("VRC.Dynamics.VRCConstraintManager, VRC.Dynamics", true);
        var constraintType = Type.GetType("VRC.Dynamics.VRCConstraintBase, VRC.Dynamics", true);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var refresh = type.GetMethod("Sdk_ManuallyRefreshGroups", flags)
            ?? throw new MissingMethodException(type.FullName, "Sdk_ManuallyRefreshGroups");
        var constraints = avatar.GetComponentsInChildren(constraintType, true);
        var typedConstraints = Array.CreateInstance(constraintType, constraints.Length);
        for (int i = 0; i < constraints.Length; i++) typedConstraints.SetValue(constraints[i], i);
        if (refreshOnly)
        {
            refresh.Invoke(null, new object[] { typedConstraints });
            return;
        }

        var initialized = type.GetProperty("IsInitialized", flags);
        var canExecute = type.GetProperty("CanExecuteConstraintJobsInEditMode", flags);
        var initialize = type.GetMethod("Initialize", flags, null, Type.EmptyTypes, null);
        var update = type.GetMethod("UpdateConstraints", flags, null, Type.EmptyTypes, null);
        var postUpdate = type.GetMethod("PostUpdateConstraints", flags, null, Type.EmptyTypes, null);
        if (initialized == null || canExecute == null || initialize == null || update == null || postUpdate == null)
            throw new InvalidOperationException("The VRC constraint manager API is unavailable.");
        if (!(bool)initialized.GetValue(null)) initialize.Invoke(null, null);
        bool previous = (bool)canExecute.GetValue(null);
        try
        {
            canExecute.SetValue(null, true);
            refresh.Invoke(null, new object[] { typedConstraints });
            update.Invoke(null, null);
            postUpdate.Invoke(null, null);
        }
        finally
        {
            canExecute.SetValue(null, previous);
        }
    }

    // MA re-derives avatar-relative paths from the referenced objects after hierarchy edits made by scripts,
    // such as renames. Refresh them before saving so that the serialized fallback paths match.
    internal static int NormalizeObjectReferences(GameObject avatar, bool resolvePaths = false)
    {
        int changed = 0;
        foreach (var component in avatar.GetComponentsInChildren<AvatarTagComponent>(true))
        {
            using var serialized = new SerializedObject(component);
            using var property = serialized.GetIterator();
            bool modified = false;
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.Generic || property.type != nameof(AvatarObjectReference)) continue;
                var direct = property.FindPropertyRelative("targetObject");
                if (direct == null) continue;
                var reference = (AvatarObjectReference)property.boxedValue;
                var target = direct.objectReferenceValue as GameObject;
                // A fitted prefab may carry only a relative path to a bone or body outside its root.
                if (resolvePaths && (!target || !target.transform.IsChildOf(avatar.transform)))
                    target = reference.Get(component);
                if (!target || resolvePaths && !target.transform.IsChildOf(avatar.transform)) continue;
                var normalized = new AvatarObjectReference(target);
                if (direct.objectReferenceValue == target && reference.referencePath == normalized.referencePath) continue;
                property.boxedValue = normalized;
                modified = true;
            }
            if (!modified) continue;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            RecordPrefabModification(component);
            changed++;
        }
        return changed;
    }
}
