using System;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

// Convert a displacement in avatar space into a blendshape in the renderer's bind pose.
internal static class SelestiaBodyFit
{
    internal static Vector3[] BakedPositions(Transform avatar, SkinnedMeshRenderer skin)
    {
        var baked = new Mesh();
        try
        {
            skin.BakeMesh(baked);
            var verts = baked.vertices;
            var toAvatar = avatar.worldToLocalMatrix * skin.transform.localToWorldMatrix;
            for (int i = 0; i < verts.Length; i++) verts[i] = toAvatar.MultiplyPoint3x4(verts[i]);
            return verts;
        }
        finally { Object.DestroyImmediate(baked); }
    }

    internal static bool AddFitFrame(Mesh fitted, string shape, Func<Vector3, Vector3> offset,
        Vector3[] rest, Mesh original, Matrix4x4[] matrices)
    {
        var influences = original.GetAllBoneWeights();
        var counts = original.GetBonesPerVertex();
        var deltas = new Vector3[rest.Length];
        var normals = original.normals;
        var normalDeltas = new Vector3[rest.Length];
        var tangents = original.tangents;
        var tangentDeltas = new Vector3[rest.Length];
        int end = 0;
        for (int i = 0; i < rest.Length; i++)
        {
            int start = end;
            end += counts[i];
            Vector3 adjustment = offset(rest[i]);
            if (adjustment.sqrMagnitude < 1e-12f) continue;

            var toAvatar = Matrix4x4.zero;
            for (int j = start; j < end; j++)
            {
                var weight = influences[j];
                var matrix = matrices[weight.boneIndex];
                for (int row = 0; row < 3; row++)
                for (int col = 0; col < 3; col++)
                    toAvatar[row, col] += weight.weight * matrix[row, col];
            }
            toAvatar.m33 = 1;
            var toMesh = toAvatar.inverse;
            deltas[i] = toMesh.MultiplyVector(adjustment);

            // Transport the author's split normals and tangents through the same deformation.
            const float epsilon = .0005f;
            var jacobian = Matrix4x4.identity;
            for (int axis = 0; axis < 3; axis++)
            {
                var direction = Vector3.zero;
                direction[axis] = epsilon;
                var derivative = (offset(rest[i] + direction) - offset(rest[i] - direction)) / (2 * epsilon);
                for (int row = 0; row < 3; row++) jacobian[row, axis] += derivative[row];
            }
            var localDeformation = toMesh * jacobian * toAvatar;
            if (normals.Length == rest.Length)
                normalDeltas[i] = localDeformation.inverse.transpose.MultiplyVector(normals[i]).normalized - normals[i];
            if (tangents.Length == rest.Length)
            {
                Vector3 tangent = tangents[i];
                tangentDeltas[i] = localDeformation.MultiplyVector(tangent).normalized - tangent;
            }
        }
        if (!deltas.Any(delta => delta.sqrMagnitude > 0)) return false;
        fitted.AddBlendShapeFrame(shape, 100, deltas, normalDeltas, tangentDeltas);
        return true;
    }
}
