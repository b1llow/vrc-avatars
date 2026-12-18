using System;
using UnityEngine;

internal sealed partial class SelestiaFaceAudit
{
    // Triturbo distributes the combined stock eyelid curve onto the existing left and right morphs.
    internal static int[] FistShapeIndices(Mesh mesh)
    {
        int combined = mesh.GetBlendShapeIndex("eye_close");
        if (combined >= 0) return new[] { combined };
        int left = mesh.GetBlendShapeIndex("eye_close_L");
        int right = mesh.GetBlendShapeIndex("eye_close_R");
        if (left < 0 || right < 0) throw new InvalidOperationException("The face is missing the fist eyelid morphs.");
        return new[] { left, right };
    }

    internal static void SelectFaceHand(Rig rig, string selector)
    {
        foreach (string name in new[] { "DE-L C", "DE-R C", "DE-L R C" })
            rig.Bool(name, name == selector);
    }

    internal static bool ReleasedBothFistLayers(Rig rig)
    {
        return UsesOpenHandFace(rig) && rig.LayerState("FX", "DE-Fist Motion") == "Empty空" &&
            rig.LayerState("FX", "DE-ECA-Fist Motion") == "Empty空";
    }

    internal void TestDeselectedHand(Rig rig, string phase)
    {
        rig.Reset();
        rig.Int("TrackingType", 3);
        rig.Int("GestureLeft", 1);
        rig.Float("GestureLeftWeight", 1f);
        rig.Int("GestureRight", 5);
        SelectFaceHand(rig, "DE-L C");
        rig.Tick(60);
        Require(rig.FistClosure().min > 80f, phase + " the selected left fist first closes the lids");
        SelectFaceHand(rig, null);
        rig.Tick(60);
        Check(!rig.FxBool("DE-L C") && !rig.FxBool("DE-R C") && !rig.FxBool("DE-L R C") &&
            ReleasedBothFistLayers(rig) && rig.FistClosure().max < 1f,
            phase + " deselecting a still-clenched hand restores the smile and clears both fist overlays");
        rig.Int("GestureLeft", 2);
        bool openThroughout = true;
        foreach (float pressure in new[] { 0f, .5f, 1f })
        {
            rig.Float("GestureLeftWeight", pressure);
            for (int frame = 0; frame < 30; frame++)
            {
                rig.Tick(1);
                openThroughout &= ReleasedBothFistLayers(rig) && rig.FistClosure().max < 1f;
            }
        }
        Check(openThroughout, phase + " all-off open hand at trigger pressures 0, 0.5 and 1 keeps fist closure below one");
        SelectFaceHand(rig, "DE-R C");
        rig.Tick(60);
        Check(rig.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "5 Heart爱心眼",
            phase + " reselecting the right hand immediately applies its held heart gesture");
        rig.Int("GestureLeft", 1);
        rig.Int("GestureRight", 1);
        rig.Float("GestureRightWeight", 1f);
        SelectFaceHand(rig, "DE-L R C");
        rig.Tick(60);
        Check(rig.LayerState("FX", "DE-Fist Motion") == "闭眼Motion LR" && rig.FistClosure().min > 80f,
            phase + " reselecting both hands restores their matched fist overlay");
        SelectFaceHand(rig, null);
        rig.Tick(60);
        Check(ReleasedBothFistLayers(rig) && rig.FistClosure().max < 1f,
            phase + " deselecting both hands restores the smile");
    }
}
