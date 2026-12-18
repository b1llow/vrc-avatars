using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

internal static class SelestiaNocturneFit
{
    public const string RootName = "NocturneClassmate";
    internal const string Folder = SelestiaPaths.Outfits + "/NocturneClassmate";
    public const string Source = "Assets/BoutiqueSerina/B21_Nocturene_Classmate";
    public static readonly string[] Keys = { "Hat", "Earring", "Outer", "Top", "Skirt", "Stocking", "Shoes", "Bag", "Bra", "Panty" };
    public static readonly string[] RendererNames = { "UV1_Hat", "UV1_Earring", "UV3_Outer", "UV3_Top", "UV4_Skirt", "UV5_Stocking", "UV6_Shoes", "UV7_Bag", "UV2_Bra", "UV2_Panty" };
    public static readonly string[] Colors = { "Default", "Black", "White", "Ivory", "Beige", "Brown", "WarmGray", "CoolGray", "Pink", "Blue" };
    public static readonly string[] ColorLabels = { "默认", "黑色", "白色", "象牙色", "米色", "棕色", "暖灰", "冷灰", "粉色", "蓝色" };
    internal static readonly string[] Labels = { "帽子", "耳饰", "外套", "上衣", "裙子", "丝袜", "鞋子", "包", "胸罩", "内裤" };
    private static readonly HashSet<string> RepairedMaterialNames = new HashSet<string> { "UV7_Black", "UV7_CoolGray", "UV7_White" };

    public static bool DefaultPart(string key)
    {
        if (!Keys.Contains(key)) throw new ArgumentException("Unknown Nocturne part: " + key, nameof(key));
        return key != "Bra";
    }

    public static string ColorPrefabPath(string color)
    {
        if (!Colors.Contains(color)) throw new ArgumentException("Unknown Nocturne color: " + color, nameof(color));
        return Source + "/Prefab/Selestia/Selestia_" + color + ".prefab";
    }

    /// <summary>Material arrays from the author's actual prefab; keys are the exact renderer names.</summary>
    public static Dictionary<string, Material[]> GetColorMaterials(string color)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ColorPrefabPath(color));
        if (prefab == null) throw new InvalidOperationException("Missing Nocturne color prefab: " + color);
        var renderers = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        return RendererNames.ToDictionary(name => name,
            name => renderers.Single(r => r.name == name).sharedMaterials.Select(MaterialFor).ToArray());
    }

    public static Dictionary<string, Material[]> GetColorMaterials(int colorIndex)
    {
        if (colorIndex < 0 || colorIndex >= Colors.Length) throw new ArgumentOutOfRangeException(nameof(colorIndex));
        return GetColorMaterials(Colors[colorIndex]);
    }

    /// <summary>Maps the three author materials with missing bag textures to private repaired copies.</summary>
    public static Material MaterialFor(Material material)
    {
        if (material == null) throw new InvalidOperationException("A Nocturne material is missing.");
        string sourcePath = AssetDatabase.GetAssetPath(material);
        if (!RepairedMaterialNames.Contains(material.name) || !sourcePath.StartsWith(Source + "/Material/UV7/", StringComparison.Ordinal))
            return material;
        ProjectPaths.EnsureFolder(Folder + "/Materials");
        string path = Folder + "/Materials/" + material.name + ".mat";
        var repaired = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (repaired == null)
        {
            if (!AssetDatabase.CopyAsset(sourcePath, path)) throw new InvalidOperationException("Could not copy bag material: " + sourcePath);
            repaired = AssetDatabase.LoadAssetAtPath<Material>(path);
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(Source + "/Texture/BaseColor/UV7/UV7_White.png");
        if (texture == null) throw new InvalidOperationException("Missing author's UV7_White bag texture.");
        // The aliases are serialized even when lilToon does not expose them as shader properties.
        // Change only their texture references; retain every tint, shader setting, scale and offset.
        foreach (string property in new[] { "_MainTex", "_BaseMap", "_BaseColorMap" })
            SetSavedTexture(repaired, property, texture);
        EditorUtility.SetDirty(repaired);
        return repaired;
    }

    private static void SetSavedTexture(Material material, string propertyName, Texture texture)
    {
        var serialized = new SerializedObject(material);
        var textures = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
        SerializedProperty entry = null;
        for (int i = 0; i < textures.arraySize; i++)
        {
            var candidate = textures.GetArrayElementAtIndex(i);
            if (candidate.FindPropertyRelative("first").stringValue == propertyName) { entry = candidate; break; }
        }
        if (entry == null)
        {
            int index = textures.arraySize;
            textures.InsertArrayElementAtIndex(index);
            entry = textures.GetArrayElementAtIndex(index);
            entry.FindPropertyRelative("first").stringValue = propertyName;
            entry.FindPropertyRelative("second.m_Scale").vector2Value = Vector2.one;
            entry.FindPropertyRelative("second.m_Offset").vector2Value = Vector2.zero;
        }
        entry.FindPropertyRelative("second.m_Texture").objectReferenceValue = texture;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    internal static Texture2D Icon(string name) => AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "/Icons/" + name + ".png");
}
