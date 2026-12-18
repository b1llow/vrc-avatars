using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

public static partial class SelestiaFaceTrackingValidation
{
    public static bool ValidateAllVariantFaces(string stage)
    {
        bool passed = true;
        foreach (string key in SelestiaOutfitVariants.Names.Keys)
            passed &= ValidateVariantFaces(key, stage);
        return passed;
    }

    public static bool ValidateVariantFaces(string key, string stage = "after")
    {
        if (!SelestiaOutfitVariants.Names.ContainsKey(key) || (stage != "before" && stage != "after"))
            throw new ArgumentException("Expected a wardrobe variant and a before or after report.");
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run variant face checks in Edit Mode.");

        string output = Path.Combine(SelestiaPaths.Output("Analysis"), "ExpressionRepair", stage);
        Directory.CreateDirectory(output);
        var report = new StringBuilder($"Dynamic expressions {key} {stage} {DateTime.UtcNow:u}\n");
        var audit = new SelestiaFaceAudit(report);
        var scene = default(Scene);
        try
        {
            scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
            var avatar = SelestiaOutfitVariants.Avatar(scene);
            audit.RunFacePhase("Source", () => audit.CheckVariantFace(avatar, "Source", false));
            audit.RunFacePhase("NDMF", () =>
            {
                var built = Object.Instantiate(avatar, new InstantiateParameters { scene = scene });
                try
                {
                    AvatarPreviewBuild.RequireCompiled(built);
                    audit.CheckVariantFace(built, "NDMF", true, avatar.GetComponent<VRCAvatarDescriptor>());
                }
                finally { if (built) Object.DestroyImmediate(built); }
            });
        }
        catch (Exception ex) { audit.Check(false, ex.ToString()); }
        finally
        {
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            report.AppendLine($"RESULT {key} {audit.Checks} checks, {audit.Failures} failures");
            File.WriteAllText(Path.Combine(output, key + ".txt"), report.ToString());
        }
        return audit.Failures == 0;
    }
}
