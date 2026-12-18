using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using Object = UnityEngine.Object;

// The cover generator and the wardrobe regressions sample the same constrained garment geometry.
internal static class SelestiaGarmentDynamics
{
    internal static readonly string[] Names = { "UV1_Hat", "UV1_Earring", "UV3_Outer", "UV3_Top", "UV4_Skirt", "UV5_Stocking", "UV6_Shoes", "UV7_Bag", "UV2_Bra", "UV2_Panty" };

    internal static SkinnedMeshRenderer Renderer(GameObject root, string name) => root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == name);
    internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    internal static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);

    internal static Dictionary<string, Vector3[]> CaptureGeometry(GameObject root)
    {
        var result = new Dictionary<string, Vector3[]>();
        foreach (string name in Names)
        {
            var renderer = Renderer(root, name); var mesh = new Mesh { indexFormat = renderer.sharedMesh.indexFormat };
            try
            {
                renderer.BakeMesh(mesh, false);
                var matrix = root.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                result[name] = mesh.vertices.Select(v => matrix.MultiplyPoint3x4(v)).ToArray();
            }
            finally { Object.DestroyImmediate(mesh); }
        }
        return result;
    }
    internal static int ReportStretch(GameObject root, Dictionary<string, Vector3[]> rest, StringBuilder report, string label)
    {
        var actual = CaptureGeometry(root);
        int skirtLongEdges = 0;
        foreach (string name in Names)
        {
            var r = Renderer(root, name); var reference = rest[name]; var vertices = actual[name];
            var ratios = new List<float>(); int longEdges = 0; float maxAbsolute = 0;
            for (int submesh = 0; submesh < r.sharedMesh.subMeshCount; submesh++)
            {
                if (r.sharedMesh.GetTopology(submesh) != MeshTopology.Triangles) continue;
                var indices = r.sharedMesh.GetIndices(submesh);
                for (int i = 0; i + 2 < indices.Length; i += 3)
                    for (int edge = 0; edge < 3; edge++)
                    {
                        int a = indices[i + edge], b = indices[i + (edge + 1) % 3];
                        if (a >= reference.Length || b >= reference.Length || !Finite(vertices[a]) || !Finite(vertices[b])) continue;
                        float original = Vector3.Distance(reference[a], reference[b]);
                        float current = Vector3.Distance(vertices[a], vertices[b]);
                        maxAbsolute = Mathf.Max(maxAbsolute, current - original);
                        if (original > 0.004f) ratios.Add(current / original);
                        if (current > original + 0.05f) longEdges++;
                    }
            }
            ratios.Sort();
            if (name == "UV4_Skirt") skirtLongEdges = longEdges;
            report.AppendLine("EDGE_STRETCH " + label + "/" + name + ": nonFiniteVertices=" + vertices.Count(v => !Finite(v))
                + "; edgeDeltaMaxMeters=" + maxAbsolute.ToString("G6") + "; edgesLengthenedOver5cm=" + longEdges
                + "; ratioP99=" + (ratios.Count == 0 ? "n/a" : ratios[(int)((ratios.Count - 1) * .99)].ToString("G6"))
                + "; ratioMax=" + (ratios.Count == 0 ? "n/a" : ratios[ratios.Count - 1].ToString("G6")));
        }
        return skirtLongEdges;
    }

    // The SDK scheduler is global. Isolate registered constraints and both manager singletons,
    // then restore original registration and scene transforms even if initialization fails.
    internal sealed class SdkDynamicsScope : IDisposable
    {
        static readonly Type ConstraintManagerType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("VRC.Dynamics.VRCConstraintManager", false)).First(t => t != null);
        const BindingFlags ManagerFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        static bool ConstraintEditMode
        {
            get => (bool)ConstraintManagerType.GetProperty("CanExecuteConstraintJobsInEditMode", ManagerFlags).GetValue(null);
            set => ConstraintManagerType.GetProperty("CanExecuteConstraintJobsInEditMode", ManagerFlags).SetValue(null, value);
        }
        static object ConstraintCall(string method, params object[] args)
        {
            var target = ConstraintManagerType.GetMethods(ManagerFlags).Single(m => m.Name == method && m.GetParameters().Length == args.Length);
            return target.Invoke(null, args);
        }
        readonly GameObject clone;
        readonly bool oldEditMode, oldDisableTiming;
        readonly float oldDebugTime;
        readonly PhysBoneManager oldPb;
        readonly ContactManager oldContacts;
        readonly List<VRCConstraintBase> originalConstraints = new List<VRCConstraintBase>();
        readonly List<VRCConstraintBase> cloneConstraints = new List<VRCConstraintBase>();
        readonly Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> originalTransforms = new Dictionary<Transform, (Vector3, Quaternion, Vector3)>();
        GameObject managerObject; PhysBoneManager manager; bool disposed;
        public SdkDynamicsScope(GameObject avatar, bool physics, StringBuilder report)
        {
            clone = avatar;
            oldEditMode = ConstraintEditMode;
            oldDisableTiming = PhysBoneManager.DisableTiming; oldDebugTime = PhysBoneManager.DebugTimeElapsed;
            oldPb = PhysBoneManager.Inst; oldContacts = ContactManager.Inst;
            try
            {
                VRCDynamicsScheduler.FinalizeJob(); ConstraintCall("Initialize");
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>().Where(t => t.gameObject.scene.IsValid() && t != clone.transform && !t.IsChildOf(clone.transform)))
                    originalTransforms[t] = (t.localPosition, t.localRotation, t.localScale);
                var registered = ConstraintManagerType.GetMethod("IsConstraintRegistered", ManagerFlags);
                if (registered == null) throw new MissingMethodException("VRCConstraintManager.IsConstraintRegistered");
                foreach (var c in Resources.FindObjectsOfTypeAll<VRCConstraintBase>().Where(c => c.gameObject.scene.IsValid() && !c.transform.IsChildOf(clone.transform)))
                    if ((bool)registered.Invoke(null, new object[] { c })) { originalConstraints.Add(c); ConstraintCall("UnregisterConstraint", c); }
                ContactManager.Inst = null; PhysBoneManager.Inst = null;
                ConstraintEditMode = true;
                if (physics)
                {
                    EnablePhysics(clone.GetComponentsInChildren<VRCPhysBoneBase>(true),
                        clone.GetComponentsInChildren<VRCPhysBoneColliderBase>(true));
                }
                var awake = typeof(VRCConstraintBase).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic);
                var start = typeof(VRCConstraintBase).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (awake == null || start == null) throw new MissingMethodException("VRCConstraintBase Awake/Start");
                foreach (var c in clone.GetComponentsInChildren<VRCConstraintBase>(true))
                {
                    cloneConstraints.Add(c); awake.Invoke(c, null); start.Invoke(c, null);
                    // SDK runtime uses (Locked || Application.isPlaying). Author constraints have
                    // Locked=false, so edit-mode jobs otherwise silently return without solving.
                    // Set only the disposable clone; do not ActivateConstraint/rebake offsets.
                    bool authorLocked = c.Locked; c.Locked = true; c.ApplyConfigurationChanges();
                    report.AppendLine("CONSTRAINT_INIT " + AnimationUtility.CalculateTransformPath(c.transform, clone.transform)
                        + "; enabled=" + c.enabled + "; active=" + c.gameObject.activeInHierarchy + "; authorLocked=" + authorLocked + "; editModeRuntimeLock=true");
                }
                Step(); // Establish SDK chain rest state before the first FX evaluation.
                report.AppendLine("SDK_SCOPE constraints=" + cloneConstraints.Count + "; initializedActivePhysBones=" + (physics ? clone.GetComponentsInChildren<VRCPhysBoneBase>(true).Count(p => p.isActiveAndEnabled) : 0)
                    + "; temporarilyIsolatedOriginalConstraints=" + originalConstraints.Count + "; contactsDisabled=true");
            }
            catch { Dispose(); throw; }
        }
        public void EnablePhysics(IEnumerable<VRCPhysBoneBase> bones, IEnumerable<VRCPhysBoneColliderBase> colliders)
        {
            if (manager) throw new InvalidOperationException("A preview physics manager is already active.");
            managerObject = new GameObject("Isolated Preview PhysBone Manager") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(managerObject, clone.scene);
            manager = managerObject.AddComponent<PhysBoneManager>();
            manager.IsSDK = true;
            PhysBoneManager.Inst = manager;
            manager.Init();
            PhysBoneManager.DisableTiming = true;
            PhysBoneManager.DebugTimeElapsed = 1f / 60f;
            foreach (var collider in colliders.Where(c => c && c.isActiveAndEnabled).Distinct()) manager.AddCollider(collider);
            foreach (var pb in bones.Where(p => p.isActiveAndEnabled)) pb.Init();
        }

        public void Step()
        {
            // MA can put merged bones below activation proxies that remain inactive until the FX
            // graph evaluates. Initialize every constraint in the rest pose, then register those
            // that actually became active; do not mistake an empty update for a successful solve.
            foreach (var c in cloneConstraints)
                if (c != null && c.isActiveAndEnabled && !(bool)ConstraintCall("IsConstraintRegistered", c))
                    ConstraintCall("RegisterConstraint", c);
            VRCDynamicsScheduler.UpdateConstraints(true);
        }
        public void ReportState(StringBuilder report)
        {
            int active = 0, registered = 0;
            foreach (var c in cloneConstraints.Where(c => c != null && c.name.StartsWith("Skirt_", StringComparison.Ordinal)))
            {
                bool isRegistered = (bool)ConstraintCall("IsConstraintRegistered", c);
                if (c.isActiveAndEnabled) active++;
                if (isRegistered) registered++;
                report.AppendLine("CONSTRAINT_EVALUATED " + AnimationUtility.CalculateTransformPath(c.transform, clone.transform)
                    + "; enabled=" + c.enabled + "; active=" + c.gameObject.activeInHierarchy + "; registered=" + isRegistered
                    + "; localPosition=" + c.transform.localPosition.ToString("G6") + "; localEulerAngles=" + c.transform.localEulerAngles.ToString("G6"));
            }
            report.AppendLine("SDK_ACTIVE constraints=" + active + "; registered=" + registered + "; expected=12");
            if (active != 12 || registered != 12) throw new InvalidOperationException("The 12 Nocturne constraints did not become active and registered; this is not a valid dynamics test.");
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            try
            {
                VRCDynamicsScheduler.FinalizeJob();
                foreach (var c in cloneConstraints) if (c != null) ConstraintCall("UnregisterConstraint", c);
                if (clone != null) Object.DestroyImmediate(clone);
                if (manager != null) manager.Dispose();
                if (managerObject != null) Object.DestroyImmediate(managerObject);
            }
            finally
            {
                PhysBoneManager.Inst = oldPb; ContactManager.Inst = oldContacts;
                PhysBoneManager.DisableTiming = oldDisableTiming; PhysBoneManager.DebugTimeElapsed = oldDebugTime;
                try
                {
                    ConstraintEditMode = oldEditMode;
                    foreach (var c in originalConstraints) if (c != null) ConstraintCall("RegisterConstraint", c);
                }
                finally
                {
                    foreach (var pair in originalTransforms)
                    {
                        var transform = pair.Key;
                        if (transform == null) continue;
                        var pose = pair.Value;
                        // Reassigning an unchanged rotation can normalize its serialized quaternion.
                        if (!transform.localPosition.Equals(pose.position)) transform.localPosition = pose.position;
                        if (!transform.localRotation.Equals(pose.rotation)) transform.localRotation = pose.rotation;
                        if (!transform.localScale.Equals(pose.scale)) transform.localScale = pose.scale;
                    }
                }
            }
        }
    }
}
