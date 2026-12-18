using System;
using System.IO;
using UnityEngine;

/// <summary>Renders the caller's evaluated face pose without sampling or changing its animator.</summary>
/// <remarks>SelestiaFaceAudit finds this type and its public Render method by name.</remarks>
public static class SelestiaFaceTrackingPreview
{
    private const int ImageSize = 1024;

    /// <summary>
    /// Call after evaluating the real FX graph and its layer-control behaviours. Filename is a
    /// basename, for example FT_Neutral.png. Output is projectroot/FaceTrackingPreview/filename.
    /// Rendering requires Unity with graphics enabled, not -nographics.
    /// </summary>
    public static void Render(GameObject alreadyAnimated, string filename)
    {
        if (string.IsNullOrWhiteSpace(filename) || Path.GetFileName(filename) != filename ||
            !filename.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Pass a PNG basename, such as FT_Neutral.png.");

        var png = AvatarPreviewCapture.CaptureFace(alreadyAnimated, ImageSize);
        var directory = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "FaceTrackingPreview");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, filename);
        File.WriteAllBytes(path, png);
        Debug.Log("SELESTIA_FACE_PREVIEW " + path);
    }

    internal static byte[] CaptureHairIcon(GameObject avatar, int imageSize = 256) =>
        AvatarPreviewCapture.CaptureHairIcon(avatar, imageSize);

    internal static byte[] CaptureOutfitCover(GameObject avatar, string bodyRenderer = "Selestia_body") =>
        AvatarPreviewCapture.CaptureOutfitCover(avatar, bodyRenderer);

    internal static byte[] CaptureOutfitDetail(GameObject avatar, Vector3 localCenter, Vector3 localDirection,
        float halfHeight, Renderer[] pieces) =>
        AvatarPreviewCapture.CaptureOutfitDetail(avatar, localCenter, localDirection, halfHeight, pieces);
}
