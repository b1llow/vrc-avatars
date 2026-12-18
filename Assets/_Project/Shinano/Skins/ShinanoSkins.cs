using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

internal static class ShinanoSkins
{
    private const string NativeMaterials = "Assets/Shinano/Material/";
    private const string StockBody = NativeMaterials + "Shinano_body.mat";
    internal const string NsfwBody = ShinanoPaths.Skins + "/Shinano_body_6115373.mat";

    internal static bool Install(GameObject avatar, bool nsfw)
    {
        bool changed = false;
        if (nsfw)
        {
            var target = NsfwBodyMaterial();
            var body = avatar.transform.Find("Body_base")?.GetComponent<SkinnedMeshRenderer>();
            var slots = body ? body.sharedMaterials : null;
            if (slots == null || slots.Length == 0 || !slots[0])
                throw new InvalidOperationException("Missing Shinano body skin slot.");
            if (slots[0] != target)
            {
                if (slots[0] != AssetDatabase.LoadAssetAtPath<Material>(StockBody))
                    throw new InvalidOperationException("Unexpected Shinano body skin: " + slots[0].name);
                slots[0] = target;
                body.sharedMaterials = slots;
                PrefabUtility.RecordPrefabInstancePropertyModifications(body);
                changed = true;
            }
        }
        if (!avatar.transform.Find(ModularSkinModule.MenuName))
        {
            ModularSkinModule.InstallMenu(avatar.transform, ShinanoBasePlugins.SettingsMenu(avatar));
            changed = true;
        }
        Validate(avatar, nsfw);
        return changed;
    }

    private static Material NsfwBodyMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(NsfwBody);
        var native = AssetDatabase.LoadAssetAtPath<Material>(StockBody);
        var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(ShinanoPaths.NsfwAtlas);
        if (!material || !native || material.parent != native || !atlas ||
            material.GetTexture("_MainTex") != atlas || material.GetTexture("_BaseMap") != atlas ||
            material.GetTexture("_BaseColorMap") != atlas)
            throw new InvalidOperationException("Expected the BOOTH 6115373 Shinano body atlas on " + NsfwBody);
        return material;
    }

    internal static void Validate(GameObject avatar, bool nsfw)
    {
        ModularSkinModule.ValidateMenu(avatar.transform.Find(ModularSkinModule.MenuName), ShinanoBasePlugins.SettingsMenu(avatar));

        CheckMaterial("Body", 0, AssetDatabase.LoadAssetAtPath<Material>(NativeMaterials + "Shinano_face.mat"));
        CheckMaterial("Body", 1, AssetDatabase.LoadAssetAtPath<Material>(NativeMaterials + "Shinano_face_alpha.mat"));
        CheckMaterial("Body_base", 0, nsfw ? NsfwBodyMaterial() : AssetDatabase.LoadAssetAtPath<Material>(StockBody));
        void CheckMaterial(string path, int slot, Material expected)
        {
            var renderer = avatar.transform.Find(path)?.GetComponent<SkinnedMeshRenderer>();
            if (!renderer || !expected || renderer.sharedMaterials.ElementAtOrDefault(slot) != expected)
                throw new InvalidOperationException("Unexpected Shinano skin on " + path + " slot " + slot);
        }
    }
}
