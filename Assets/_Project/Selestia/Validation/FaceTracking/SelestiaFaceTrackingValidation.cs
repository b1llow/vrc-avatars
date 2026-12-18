using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

public static partial class SelestiaFaceTrackingValidation
{

    [MenuItem("Tools/Selestia/Validate Face Tracking and Expressions")]
    public static void Run()
    {
        ValidateAvatar();
    }

    private static void ValidateAvatar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run face validation in Edit Mode.");
        var report = new StringBuilder("Selestia face and expressions " + DateTime.UtcNow.ToString("u") + "\n");
        var audit = new SelestiaFaceAudit(report);
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.Main);
        try
        {
            var source = SelestiaOutfitVariants.Avatar(scene);
            audit.CheckVariantFace(source, "Source", false);
            var built = Object.Instantiate(source, new InstantiateParameters { scene = scene });
            AvatarPreviewBuild.RequireCompiled(built);
            audit.CheckVariantFace(built, "NDMF", true, source.GetComponent<VRCAvatarDescriptor>());
        }
        catch (Exception ex) { audit.Check(false, ex.ToString()); }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
            report.AppendLine("RESULT checks=" + audit.Checks + " failures=" + audit.Failures);
            report.AppendLine(audit.Failures == 0 ? "SELESTIA_FACE_VALIDATION_PASS" : "SELESTIA_FACE_VALIDATION_FAIL");
            File.WriteAllText("Selestia-face-validation.txt", report.ToString());
        }
        if (audit.Failures != 0)
            throw new InvalidOperationException("Selestia face validation failed. See Selestia-face-validation.txt.");
        Debug.Log("SELESTIA_FACE_VALIDATION_PASS: " + audit.Checks + " checks");
    }
}
