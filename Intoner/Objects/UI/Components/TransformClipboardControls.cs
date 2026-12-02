using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Intoner.Objects.Api;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal static class TransformClipboardControls
{
    public static Vector3? NextRow(IObjectClipboardService clipboard, string id, ObjectTransformPart part, Vector3? value, bool uniformScale = false)
    {
        float width = 2 * EditorIconButton.MeasureCompactEdge() + ImGui.GetStyle().ItemSpacing.X;
        Vector3? paste = null;
        EditorPropertyTable.NextRow(part.ToString(), width, () =>
        {
            if (Draw(clipboard, id, part, value, out Vector3 next, uniformScale))
                paste = next;
        });
        return paste;
    }

    public static bool Draw(IObjectClipboardService clipboard, string id, ObjectTransformPart part, Vector3? value, out Vector3 pastedValue,
        bool uniformScale = false)
    {
        string label = part.ToString();
        Vector4 accent = ResolveAccent(part);
        if (EditorIconButton.DrawCompact($"{id}_copy", FontAwesomeIcon.Copy, $"Copy {label}", accent, value.HasValue) && value is { } copy)
        {
            _ = clipboard.CopyTransform(part, copy);
        }

        ImGui.SameLine();

        bool hasTransform = clipboard.TryPasteTransform(part, out pastedValue);
        bool canPaste = hasTransform && (!uniformScale || SceneTransformMath.IsUniformScale(pastedValue));
        string pasteTooltip = canPaste ? $"Paste {label}" : "Group scaling requires equal X, Y, and Z values.";

        if (!hasTransform)
        {
            pasteTooltip = $"Clipboard does not contain {label}";
        }

        return EditorIconButton.DrawCompact($"{id}_paste", FontAwesomeIcon.FileImport, pasteTooltip, accent, canPaste);
    }

    private static Vector4 ResolveAccent(ObjectTransformPart part)
        => part switch
        {
            ObjectTransformPart.Position => EditorColors.TransformModeAccent(GizmoTransformMode.Translation),
            ObjectTransformPart.Rotation => EditorColors.TransformModeAccent(GizmoTransformMode.Rotation),
            ObjectTransformPart.Scale    => EditorColors.TransformModeAccent(GizmoTransformMode.Scale),
            _                            => ThemeColors.AccentPrimary,
        };
}
