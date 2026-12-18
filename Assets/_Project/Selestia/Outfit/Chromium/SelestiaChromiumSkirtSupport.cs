using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;

internal static class SelestiaChromiumSkirtSupport
{
    private enum PositionAxis
    {
        World, Depth, Width
    }

    internal static void Apply(GameObject avatar, SkinnedMeshRenderer skirt, VRCPhysBone[] simulations)
    {
        var animator = avatar.GetComponent<Animator>();
        var root = simulations[0].rootTransform;
        if (!root || simulations.Any(bone => bone.rootTransform != root))
            throw new InvalidOperationException("Both Chromium skirt simulations must drive the same pleat chains.");

        var branches = root.Cast<Transform>().Where(t => t.name.StartsWith("Cr_Skirt.", StringComparison.Ordinal))
            .OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
        if (branches.Length != 17) throw new InvalidOperationException("Unexpected Chromium pleat layout.");

        // The asymmetric opening and its pendant belt are original parts of the skirt.
        var strap = skirt.bones.Single(t => t && t.name == "Cr_BeltFront_1");
        foreach (bool left in new[] { true, false })
        {
            string side = left ? "L" : "R";
            var thigh = animator.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
            var knee = animator.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
            if (!thigh || !knee) throw new InvalidOperationException("Missing Chromium leg " + side);
            foreach (var name in new[] { "Chromium Skirt Support " + side, "Chromium Skirt Support " + side + " Rest" })
            {
                var obsolete = thigh.parent.Find(name);
                if (obsolete) Object.DestroyImmediate(obsolete.gameObject);
            }
            // All offsets are measured in the standing avatar's space, independently of FBX axes.
            var pivot = avatar.transform.InverseTransformPoint(thigh.position);
            pivot.y = .805f;
            pivot.z = .035f;
            var position = avatar.transform.TransformPoint(pivot);
            var rest = Child(thigh.parent, "Chromium Pleat Rest " + side);
            rest.SetPositionAndRotation(position, avatar.transform.rotation);
            var measure = Child(thigh.parent, "Chromium Knee Reference " + side);
            // Measure the rising knee in pelvis space. A small forward contribution starts
            // the lift during a step. The independent lateral signal opens neighbouring
            // pleats together in a wide stance without transmitting the thigh's twist.
            measure.SetPositionAndRotation(knee.position, avatar.transform.rotation * Quaternion.Euler(-76, 0, 0));
            var height = Child(measure, "Knee Position");
            height.localPosition = Vector3.zero;
            Position(height, knee, PositionAxis.World);
            var neutral = Child(measure, "Rest");
            float length = Vector3.Distance(thigh.position, knee.position);
            var front = Guide(root, height, neutral, rest, "Chromium Front Pleats " + side, .67f * length, .08f, true);
            var lateral = Guide(root, height, neutral, rest, "Chromium Side Pleats " + side, 2.30f * length, .65f, true);
            var rear = Guide(root, height, neutral, rest, "Chromium Rear Pleats " + side, 3.50f * length, .65f, false);
            // Each holder has multiple branches. The original PhysBone's Ignore multi-child
            // setting leaves the holder free to follow the leg while each pleat still simulates.
            foreach (int i in left ? new[] { 0, 1, 2 } : new[] { 3, 4, 5 }) Attach(branches[i], front);
            foreach (int i in left ? new[] { 15, 16 } : new[] { 6, 7, 8 }) Attach(branches[i], lateral);
            foreach (int i in left ? new[] { 13, 14 } : new[] { 9, 10 }) Attach(branches[i], rear);
            if (left) Attach(strap, front);
        }
        foreach (var simulation in simulations)
        {
            // The belt has a separate factory simulation. It follows the cloth at the clasp.
            if (!simulation.ignoreTransforms.Contains(strap)) simulation.ignoreTransforms.Add(strap);
            simulation.isAnimated = true;
            ModularRigUtility.RecordPrefabModification(simulation);
        }

        // Register the new guide constraints with the SDK's constraint groups.
        ModularRigUtility.EvaluateVrcConstraintsInEditMode(avatar, refreshOnly: true);

        var bounds = skirt.localBounds;
        foreach (float x in new[] { -.22f, .22f })
            bounds.Encapsulate(skirt.transform.InverseTransformPoint(avatar.transform.TransformPoint(new Vector3(x, .85f, .30f))));
        skirt.localBounds = bounds;
        ModularRigUtility.RecordPrefabModification(skirt);
    }

    private static void Attach(Transform branch, Transform guide)
    {
        // Bone Proxy inserts the holder on the build clone and preserves the vendor bind pose.
        if (!branch.TryGetComponent(out ModularAvatarBoneProxy proxy))
            proxy = branch.gameObject.AddComponent<ModularAvatarBoneProxy>();
        proxy.attachmentMode = BoneProxyAttachmentMode.AsChildKeepWorldPose;
        proxy.target = guide;
        ModularRigUtility.RecordPrefabModification(proxy);
    }

    private static void Position(Transform target, Transform source, PositionAxis axis, Transform neutral = null, float weight = 1)
    {
        if (!target.TryGetComponent(out VRCPositionConstraint follow))
            follow = target.gameObject.AddComponent<VRCPositionConstraint>();
        follow.Sources.Clear();
        follow.Sources.Add(new VRCConstraintSource(source, weight, Vector3.zero, Vector3.zero));
        if (neutral) follow.Sources.Add(new VRCConstraintSource(neutral, 1 - weight, Vector3.zero, Vector3.zero));
        follow.SolveInLocalSpace = axis != PositionAxis.World;
        follow.PositionAtRest = target.localPosition;
        follow.PositionOffset = Vector3.zero;
        follow.AffectsPositionX = axis != PositionAxis.Depth;
        follow.AffectsPositionY = axis == PositionAxis.World;
        follow.AffectsPositionZ = axis != PositionAxis.Width;
        follow.IsActive = follow.Locked = true;
        ModularRigUtility.RecordPrefabModification(follow);
    }

    private static Transform Guide(Transform parent, Transform height, Transform neutral, Transform rest,
        string name, float distance, float spread, bool lift)
    {
        var target = Child(rest, name + " Target");
        target.position = rest.position - rest.up * distance;
        if (lift) Position(target, height, PositionAxis.Depth);
        var tip = Child(target, "Pleat Width");
        tip.localPosition = Vector3.zero;
        Position(tip, height, PositionAxis.Width, neutral, spread);

        var guide = Child(parent, name);
        guide.SetPositionAndRotation(rest.position, rest.rotation);
        if (guide.TryGetComponent(out VRCRotationConstraint old)) Object.DestroyImmediate(old);
        if (!guide.TryGetComponent(out VRCAimConstraint follow))
            follow = guide.gameObject.AddComponent<VRCAimConstraint>();
        follow.Sources.Clear();
        follow.Sources.Add(new VRCConstraintSource(tip, 1, Vector3.zero, Vector3.zero));
        follow.AimAxis = Vector3.down;
        follow.UpAxis = follow.WorldUpVector = Vector3.right;
        follow.WorldUp = VRCConstraintBase.WorldUpType.ObjectRotationUp;
        follow.WorldUpTransform = rest;
        follow.AffectsRotationX = follow.AffectsRotationY = follow.AffectsRotationZ = true;
        follow.GlobalWeight = 1;
        follow.IsActive = follow.Locked = true;
        ModularRigUtility.RecordPrefabModification(follow);
        return guide;
    }

    private static Transform Child(Transform parent, string name)
    {
        var child = parent.Find(name);
        if (child) return child;
        child = new GameObject(name).transform;
        child.SetParent(parent, false);
        return child;
    }
}
