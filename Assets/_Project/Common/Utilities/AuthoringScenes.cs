using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

// Scene generation and release must agree about preview scenes and unsaved user edits.
internal static class AuthoringScenes
{
    internal static bool HasUnsavedEdits(Scene scene) => HasUnsavedEdits(scene, scene.path);

    internal static bool HasUnsavedEdits(Scene scene, string savedPath)
    {
        if (!scene.isDirty) return false;
        if (string.IsNullOrEmpty(savedPath) || !File.Exists(savedPath)) return true;
        // SDK selection and editor previews can mark an unchanged scene dirty.
        // Serialize a separate copy so checking cannot overwrite the authoring scene.
        string path = "Temp/AvatarReleaseScene-" + Guid.NewGuid().ToString("N") + ".unity";
        try
        {
            if (!EditorSceneManager.SaveScene(scene, path, true)) return true;
            return !SameSceneContents(File.ReadAllBytes(path), File.ReadAllBytes(savedPath));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".meta")) File.Delete(path + ".meta");
        }
    }

    private static readonly Regex ConstraintGroup = new Regex(@"^  cachedExecutionGroupIndex: -?[0-9]+(?=\r?$)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private const string ConstraintAssembly = ", guid: 58e2f01a24261a14cb82e6d3399e8b16, type: 3}";

    private static bool SameSceneContents(byte[] left, byte[] right)
    {
        if (left.SequenceEqual(right)) return true;
        string Normalize(byte[] bytes)
        {
            if (bytes.Length == 0 || bytes[0] != '%') return null;
            string yaml = new UTF8Encoding(false, true).GetString(bytes);
            if (!yaml.StartsWith("%YAML ", StringComparison.Ordinal)) return null;
            return ConstraintGroup.Replace(yaml, match =>
            {
                int doc = yaml.LastIndexOf("\n--- !u!", match.Index, StringComparison.Ordinal);
                if (doc < 0 || !yaml.AsSpan(doc).StartsWith("\n--- !u!114 &".AsSpan(), StringComparison.Ordinal)) return match.Value;
                int script = yaml.IndexOf("\n  m_Script: {fileID: ", doc, match.Index - doc, StringComparison.Ordinal);
                if (script < 0) return match.Value;
                int end = yaml.IndexOf('\n', script + 1);
                return end > script && yaml.IndexOf(ConstraintAssembly, script, end - script, StringComparison.Ordinal) >= 0
                    ? "  cachedExecutionGroupIndex: <runtime>" : match.Value;
            });
        }
        string a = Normalize(left);
        return a != null && a == Normalize(right);
    }

    // NDMF and Modular Avatar use ordinary additive scenes for their disposable editor previews.
    internal static bool IsEditorPreview(Scene scene)
    {
        if (EditorSceneManager.IsPreviewScene(scene)) return true;
        string id = AssetDatabase.AssetPathToGUID(scene.path);
        return id == "8cbd3f19cef3477439841053ced0661b" || id == "64d4671a3d1037a43a67356b2e8120ac";
    }
}
