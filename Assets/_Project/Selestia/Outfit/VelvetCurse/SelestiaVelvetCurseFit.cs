using System;
using System.Linq;
using UnityEngine;
using static SelestiaBoothClassic;

internal static class SelestiaVelvetCurseFit
{
    private const string Velvet = "Assets/EDEN Oasis/23_Velvet_Curse/Prefab/Selestia/Selestia_";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var colors = Words("黑色 白色 粉色 紫色 浅蓝");
        var paths = Words("Black White Pink Purple LightBlue").Select(n => Velvet + n + ".prefab").ToArray();
        var meshNames = Words("Dress Hat GarterBelt Warmer_Arms Panties Stocking Shoes Umbrella");
        var labels = Words("连衣裙 帽子 吊袜带 袖套 内裤 丝袜 鞋子 洋伞");
        var shoes = "鞋子";
        var garment = new Garment(avatar, "VelvetCurse", paths, meshNames, labels);
        var umbrella = garment.Renderers["Umbrella"];
        var marker = new GameObject("Fold Umbrella");
        marker.transform.SetParent(garment.Outfit.transform, false);
        int shape = umbrella.sharedMesh.GetBlendShapeIndex("Fold_Umbrella");
        if (shape < 0) throw new InvalidOperationException("Velvet Curse umbrella folding shape is missing.");
        marker.SetActive(umbrella.GetBlendShapeWeight(shape) > 50f);
        garment.Parts.Add("收伞", new[] { marker });
        var module = garment.Configure(folder, colors);
        module.AddShape("收伞", umbrella, "Fold_Umbrella", 0, 100);
        module.FitBody(shoes, garment.Body, "Foot_hill");
        return garment.Outfit;
    }
}
