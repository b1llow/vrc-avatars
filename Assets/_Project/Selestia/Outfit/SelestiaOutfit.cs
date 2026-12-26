using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// A fitted prefab and its body adjustments, independent of any avatar or blueprint.
internal sealed class SelestiaOutfit
{
    // Validation rejects assets imported from a different garment.
    internal static readonly Dictionary<string, string> VendorFolders = new Dictionary<string, string>
    {
        { "SuccubusSister", "Assets/YaokiSubWork/SuccubusSister/" },
        { "NocturneClassmate", "Assets/BoutiqueSerina/B21_Nocturene_Classmate/" },
        { "DropDead", "Assets/EXTENSION CLOTHING/DROP DEAD/" },
        { "ShadowLily", "Assets/KNIVES DESIGN/ShadowLily/" },
        { "LilithVice", "Assets/'Edge Mode'/Lilith Vice/" },
        { "Chromium", "Assets/_Velvet Sky/Chromium/" },
        { "GeneiWaso", "Assets/EXTENSION CLOTHING/幻影和装 - 月華ノ蛇艶 Gekkano Jaen/" },
        { "VelvetCurse", "Assets/EDEN Oasis/23_Velvet_Curse/" },
        { "DanzaiSailor", "Assets/EXTENSION CLOTHING/断罪セーラー/" }
    };

    internal string Key { get; }

    internal SelestiaOutfit(string key)
    {
        if (key != "Original" && !VendorFolders.ContainsKey(key))
            throw new ArgumentException("Unknown Selestia garment " + key);
        Key = key;
    }

    internal string Folder => SelestiaPaths.Outfits + "/" + Key;
    internal string PrefabPath => Folder + "/" + Key + ".prefab";

    internal GameObject Attach(Transform parent)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (!prefab) throw new FileNotFoundException("Missing fitted garment " + Key, PrefabPath);
        var outfit = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        if (outfit.name != Key) throw new InvalidDataException("Unexpected fitted root in " + PrefabPath);
        return outfit;
    }

    internal void Fit(GameObject avatar)
    {
        if (Key == "Chromium") SelestiaChromiumFit.ApplyToScene(avatar, Folder);
        if (Key == "ShadowLily") SelestiaShadowLilyFit.Fit(avatar.transform.Find(Key));
    }
}
