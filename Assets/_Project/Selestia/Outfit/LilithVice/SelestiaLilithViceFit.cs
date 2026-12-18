using System;
using System.Linq;
using UnityEngine;
using static SelestiaBoothClassic;

internal static class SelestiaLilithViceFit
{
    private const string Lilith = "Assets/'Edge Mode'/Lilith Vice/Selestia/Prefab/Lilith Vice Selestia";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var colors = new[] { "黑色", "白色花纹", "黑光花纹", "黑白花纹", "粉白", "酒红" };
        var paths = NumberedPaths(Lilith, colors.Length);
        var meshNames = Words("Succubus_Top Succubus_Bottoms Stocking Highheel Arm_Sleeve Frill_Headband Frill_Leg Horn Harness_1_Chest Harness_3_Waist Harness_4_Leg Neck_Collar Ribbon_Frill Ribbon_Neck Ribbon_Waist Tail Wing").Select(n => "E#1_" + n).ToArray();
        var labels = Words("上衣 下装 丝袜 高跟鞋 袖套 荷叶发带 腿环 角 胸带 腰带 腿带 项圈 荷叶缎带 领结 腰部缎带 尾巴 翅膀");
        var shoes = "高跟鞋";
        var garment = new Garment(avatar, "LilithVice", paths, meshNames, labels);
        var module = garment.Configure(folder, colors);
        module.FitBody(shoes, garment.Body, "Foot_hill");
        return garment.Outfit;
    }
}
