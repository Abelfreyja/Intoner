using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct EditorCard(Vector4 Background, Vector4 Border)
{
    public float Rounding { get; init; } = EditorLayout.Scaled(8f);
    public Vector2 Padding { get; init; } = EditorLayout.ResolveObjectListCardPadding();

    public static EditorCard Hero(Vector4 accent, float borderAlpha = 0.24f)
        => new(ThemeColors.ButtonDefault with { W = 0.30f }, accent with { W = borderAlpha });

    public static void DrawScrollCard(string id, string scrollId, EditorOverlayLayer overlay, Action<float> content,
        float? height = null, float? contentSpacing = null, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        Vector4 accent = ThemeColors.AccentPrimary;
        var card = new EditorCard(ThemeColors.ButtonDefault with { W = 0.24f }, accent with { W = 0.18f });
        float spacing = ImGui.GetStyle().ItemSpacing.Y;
        float available = height ?? EditorLayout.ResolveRemainingRegionHeight(bottomInset: spacing);
        float innerHeight = EditorLayout.Positive(available - card.Padding.Y * 2f - (contentSpacing ?? spacing));

        card.Draw(id, () =>
        {
            using var childBackground = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
            using var child = EditorScrollList.Begin(scrollId, new Vector2(0f, innerHeight),
                overlay.CreateScrollPanelOptions(card.Background, card.Rounding, accent), flags: flags);

            if (child)
                content(innerHeight);
        }, height ?? 0f);
    }

    public void Draw(string id, Action content, float height = 0f, bool fixedHeight = false)
    {
        using var scope = ImRaii.PushId(id);
        Vector2 start = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        float contentWidth = EditorLayout.Positive(width - Padding.X * 2f);
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSplit(2);
        try
        {
            drawList.ChannelsSetCurrent(1);
            using (ImRaii.Group())
            {
                ImGui.Dummy(new Vector2(0f, Padding.Y));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Padding.X);
                using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, Vector2.Zero))
                {
                    using var table = ImRaii.Table("##cardContent", 1, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadInnerX | ImGuiTableFlags.NoPadOuterX, new Vector2(contentWidth, 0f));

                    if (table)
                    {
                        ImGui.TableSetupColumn("Content", ImGuiTableColumnFlags.WidthStretch, 1f);
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        content();
                    }
                }

                ImGui.Dummy(new Vector2(0f, Padding.Y));
            }

            float contentHeight = ImGui.GetItemRectMax().Y - start.Y;
            float cardHeight = fixedHeight ? height : MathF.Max(contentHeight, height);

            if (fixedHeight || cardHeight > contentHeight)
            {
                ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + cardHeight));
                ImGui.Dummy(Vector2.Zero);
            }

            Vector2 max = start + new Vector2(width, cardHeight);
            float thickness = MathF.Max(1f, ImGui.GetStyle().ChildBorderSize);
            drawList.ChannelsSetCurrent(0);
            drawList.AddRectFilled(start, max, ImGui.GetColorU32(Background), Rounding, ImDrawFlags.RoundCornersAll);
            drawList.AddRect(start, max, ImGui.GetColorU32(Border), Rounding, ImDrawFlags.RoundCornersAll, thickness);
        }
        finally
        {
            drawList.ChannelsMerge();
        }
    }

    public static void DrawCardHeader(string id, FontAwesomeIcon icon, string title, string subtitle, Vector4 accent,
        (Vector2 Size, Action Draw)? actions = null, EditorIconTextOptions options = default)
    {
        ImGuiTableFlags flags = actions.HasValue
            ? ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX
            : ImGuiTableFlags.SizingStretchSame;
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding,
            Vector2.Max(ImGui.GetStyle().CellPadding, EditorLayout.ScaledVector(2f, 2f)), actions.HasValue);
        using var table = ImRaii.Table($"##{id}", actions.HasValue ? 2 : 1, flags);

        if (!table)
            return;

        ImGui.TableSetupColumn(actions.HasValue ? "Info" : "Content", ImGuiTableColumnFlags.WidthStretch);

        if (actions is { } strip)
            ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, strip.Size.X);

        ImGui.TableNextRow();
        ImGui.TableNextColumn();

        if (actions is { Size.Y: > 0f } row && !options.WrapTitle && string.IsNullOrEmpty(subtitle) && options.DrawAfterTitle is null)
        {
            float titleHeight = EditorIconText.MeasureHeight(icon, title, subtitle, ImGui.GetContentRegionAvail().X, options);
            ImGui.SetCursorPosY(EditorLayout.CenterY(ImGui.GetCursorPosY(), row.Size.Y, titleHeight));
        }

        EditorIconText.Draw(icon, title, subtitle, accent, options);

        if (actions is { } buttons)
        {
            ImGui.TableNextColumn();
            buttons.Draw();
        }
    }
}
