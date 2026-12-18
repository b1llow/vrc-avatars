using UnityEditor;
using UnityEngine;

internal static class SelestiaSuccubusSisterFit
{
    internal const string Folder = SelestiaPaths.Outfits + "/SuccubusSister";
    public static readonly string[] Keys = { "Hat", "Horn", "Up", "Bikini", "InnerStrip", "DressMain", "DressAcc", "Glove", "Shoes", "Wing", "Tail" };
    internal static readonly string[] Meshes = { "SuccubusSisterHat", "SuccubusHorn", "SuccubusSisterUp", "SuccubusSisterBikini", "SuccubusSisterInnerStrip", "SuccubusSisterDressMain", "SuccubusSisterDressAcc", "SuccubusSisterGlove", "SuccubusSisterShoes", "SuccubusWing", "SuccubusTail" };
    internal static readonly string[] Labels = { "帽子", "角", "上衣", "内搭", "内搭饰带", "裙摆", "裙饰", "手套", "长靴", "翅膀", "尾巴" };

    internal static Texture2D Icon(string name) => AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "/Icons/" + name + ".png");
}
