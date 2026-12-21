using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.UI.Components;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct EditorImage(IDalamudTextureWrap? Texture, string? PreviewTitle = null)
{
    public void DrawIcon(ImDrawListPtr drawList, Vector2 min, Vector2 max, float alpha = 1f, bool alignLeft = false)
    {
        if (Texture is not { Width: > 0, Height: > 0 } texture)
            return;

        Vector2 size = Fit(texture, max - min);
        min += (max - min - size) * new Vector2(alignLeft ? 0f : 0.5f, 0.5f);
        drawList.AddImage(texture.Handle, min, min + size, Vector2.Zero, Vector2.One, ImGui.GetColorU32(Vector4.One with { W = alpha }));
    }

    public bool TryDrawPreview(string description = "")
    {
        if (PreviewTitle is not null && Texture is { Width: > 0, Height: > 0 } texture && !IntonerTooltip.IsSuppressed && ImGui.IsItemHovered())
        {
            string title = PreviewTitle;
            ImTextureID handle = texture.Handle;
            float scale = ImGuiHelpers.GlobalScale;
            Vector2 size = Fit(texture, new Vector2(216f, 144f) * scale);
            float width = MathF.Max(size.X, IntonerTooltipContent.MeasureHeaderWidth(FontAwesomeIcon.Image, title, description));
            IntonerTooltip.DrawContentSized(() =>
            {
                IntonerTooltipContent.Header(FontAwesomeIcon.Image, title, description);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - size.X) * 0.5f));
                Vector2 min = ImGui.GetCursorScreenPos();
                ImGuiP.RenderColorRectWithAlphaCheckerboard(ImGui.GetWindowDrawList(), min, min + size,
                    ImGui.GetColorU32(ThemeColors.WindowBg with { W = 0.75f }), 6f * scale, Vector2.Zero);
                ImGui.Image(handle, size);
            }, width);
            return true;
        }

        return false;
    }

    private static Vector2 Fit(IDalamudTextureWrap texture, Vector2 bounds)
        => new Vector2(texture.Width, texture.Height) * MathF.Min(bounds.X / texture.Width, bounds.Y / texture.Height);

    public static void DrawCover(
        ImDrawListPtr drawList,
        IDalamudTextureWrap texture,
        Vector2 min,
        Vector2 max,
        float rounding = 0f,
        float alpha = 1f,
        bool drawBorder = true)
    {
        Vector2 uvMin = Vector2.Zero;
        Vector2 uvMax = Vector2.One;
        float targetWidth = max.X - min.X;
        float targetHeight = max.Y - min.Y;
        if (texture.Width > 0 && texture.Height > 0 && targetWidth > 0f && targetHeight > 0f)
        {
            float sourceAspect = texture.Width / (float)texture.Height;
            float targetAspect = targetWidth / targetHeight;
            if (sourceAspect > targetAspect)
            {
                float visibleWidth = targetAspect / sourceAspect;
                uvMin.X = (1f - visibleWidth) * 0.5f;
                uvMax.X = 1f - uvMin.X;
            }
            else if (sourceAspect < targetAspect)
            {
                float visibleHeight = sourceAspect / targetAspect;
                uvMin.Y = (1f - visibleHeight) * 0.5f;
                uvMax.Y = 1f - uvMin.Y;
            }
        }

        drawList.AddImageRounded(
            texture.Handle,
            min,
            max,
            uvMin,
            uvMax,
            ImGui.GetColorU32(Vector4.One with { W = alpha }),
            rounding);
        if (drawBorder)
        {
            drawList.AddRect(
                min,
                max,
                ImGui.GetColorU32(ThemeColors.Border with { W = 0.58f * alpha }),
                rounding,
                ImDrawFlags.None,
                MathF.Max(ImGuiHelpers.GlobalScale, 1f));
        }
    }
}
