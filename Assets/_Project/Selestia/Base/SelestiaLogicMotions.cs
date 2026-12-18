using System;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class SelestiaLogicMotions
{
    internal const string IdleClipPath = SelestiaPaths.Base + "/SS_WearAll_Idle.anim";
    internal const string HairSelectionLayer = "Hair Selection";
    private static readonly string[] LogicLayers =
        { HairSelectionLayer, "Flight command reset", ModularWardrobeBuilder.ResetLayer, "Outfit pose priority" };

    public static int Repair(AnimatorController controller) => AnimatorBuildUtility.FillEmptyStates(controller, LogicLayers, () =>
    {
        var idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(IdleClipPath);
        if (!idle || !idle.empty)
            throw new InvalidOperationException("Expected a curve-free idle clip without events at " + IdleClipPath);
        return idle;
    });
}
