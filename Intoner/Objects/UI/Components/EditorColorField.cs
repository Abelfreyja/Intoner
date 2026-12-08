using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.UI.Performance;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

internal sealed class EditorColorField
{
    internal static FloatDragSettings ChannelDrag(float maxComponent) => new(0f, maxComponent, .005f);

    internal readonly record struct Palette(Vector4 First, int ObjectCount = 1, bool MixedAlpha = false, (Vector3 Color, int Count)[]? Colors = null)
    {
        public static Palette FromSelection<T>(IReadOnlyList<T> items, Func<T, Vector4> read)
        {
            Vector4 first = read(items[0]);
            Dictionary<Vector3, int> counts = new() { [new(first.X, first.Y, first.Z)] = 1 };
            bool mixedAlpha = false;
            for (int i = 1; i < items.Count; ++i)
            {
                Vector4 color = read(items[i]);
                ++CollectionsMarshal.GetValueRefOrAddDefault(counts, new(color.X, color.Y, color.Z), out _);
                mixedAlpha |= !EqualityComparer<float>.Default.Equals(first.W, color.W);
            }

            var colors = counts.OrderByDescending(entry => entry.Value).Select(entry => (entry.Key, entry.Value)).ToArray();
            return new(first, items.Count, mixedAlpha, colors);
        }

        public InspectorAxes SharedRgb => Colors is { Length: > 1 } colors ? InspectorAxes.Read(colors, static entry => entry.Color)
            : new(First.X, First.Y, First.Z);
        public int Count => Colors?.Length ?? 1;
        public Vector3 RgbAt(int index) => Colors is null ? new(First.X, First.Y, First.Z) : Colors[index].Color;
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Edit(Vector3? Rgb, float? Alpha)
    {
        public Vector4 ApplyTo(Vector4 color)
            => new(Rgb ?? new Vector3(color.X, color.Y, color.Z), Alpha ?? color.W);
    }

    private static readonly (string Id, string Format, Vector4 Color)[] RgbChannels =
    [
        ("R", "R:%d", EditorPropertyTable.AxisColor(0)), ("G", "G:%d", EditorPropertyTable.AxisColor(1)), ("B", "B:%d", EditorPropertyTable.AxisColor(2)),
    ];
    private static readonly (string Id, string Format, Vector4 Color)[] HsvChannels =
    [
        ("H", "H:%d", ThemeColors.AccentRose), ("S", "S:%d", ThemeColors.AccentCyan), ("V", "V:%d", ThemeColors.AccentYellow),
    ];

    private uint _openId;
    private Palette _start;
    private Vector3 _palette;
    private Vector3 _hsv;
    private float _alpha;
    private bool _rgbEdited;
    private bool _alphaEdited;

    public void Reset()
    {
        _openId = 0;
        _start = default;
    }

    public bool Draw(string id, string label, ref Vector4 value, out bool applied, bool alpha = false, float maxComponent = 1f)
    {
        using var scope = ImRaii.PushId(id);
        Vector4 original = value;
        Edit? change = DrawSwatch(label, new Palette(value), alpha, maxComponent);
        applied = change.HasValue;
        if (change is { } edit)
            value = edit.ApplyTo(value);

        Vector3 rgb = new(value.X, value.Y, value.Z);
        FloatDragSettings drag = ChannelDrag(maxComponent);

        if (EditorPropertyTable.DrawDragFloat3Inputs(id, ref rgb, drag, EditorPropertyTable.ColorLabels))
            value = new(drag.Clamp(rgb), value.W);

        if (alpha)
            EditorPropertyTable.FloatRow("alpha", "Alpha", ref value.W, 0f, 1f, "%.3f");
        return value != original;
    }

    internal Edit? DrawSwatch(EditorPropertyLabel label, Palette palette, bool alpha, float maxComponent)
    {
        EditorPropertyTable.NextRow(label);
        Edit? edit = null;
        uint key = ImGui.GetID("##colors");
        if (DrawPaletteButton(palette, out EditorScreenArea swatch))
        {
            _openId = key;
            _start = palette;
            _palette = palette.RgbAt(0);
            _hsv = default;
            UpdateHsv();
            _alpha = palette.First.W;
            _alphaEdited = _rgbEdited = false;
            ImGui.OpenPopup("##palette");
        }

        if (ImGui.IsItemHovered() && palette.ObjectCount > 1)
            IntonerTooltip.DrawText($"{palette.Count} {(palette.Count == 1 ? "color" : "colors")} across {palette.ObjectCount} objects");

        if (ImGui.IsPopupOpen("##palette"))
        {
            float pickerWidth = EditorLayout.Scaled(252f);
            int listRows = palette.Count > 1 ? Math.Min(4, palette.Count) : 0;
            float heightLimit = pickerWidth + (listRows + (alpha ? 7 : 6)) * ImGui.GetFrameHeightWithSpacing();
            using var popup = EditorContextMenu.BeginBeside("##palette", swatch, new Vector2(pickerWidth, heightLimit), ThemeColors.AccentPrimary);

            if (popup)
            {
                if (_openId != key || _start != palette)
                    ImGui.CloseCurrentPopup();
                else if (DrawPalette(palette, alpha, maxComponent))
                {
                    Vector3? rgb = _rgbEdited || !_alphaEdited ? Vector3.Clamp(_palette, Vector3.Zero, new Vector3(maxComponent)) : null;
                    edit = new(rgb, _alphaEdited ? _alpha : null);
                }
            }
        }
        else if (_openId == key)
            Reset();

        ImGui.SameLine();
        return edit;
    }

    private static bool DrawPaletteButton(Palette palette, out EditorScreenArea swatch)
    {
        int shown = Math.Min(3, palette.Count);
        string extra = palette.Count > shown ? $"+{palette.Count - shown}" : string.Empty;
        float height = ImGui.GetFrameHeight();
        float extraWidth = extra.Length == 0 ? 0 : ImGui.CalcTextSize(extra).X + EditorLayout.Scaled(8);
        float width = Math.Max(1, Math.Min(height * (shown == 1 ? 1 : 2.2f) + extraWidth, ImGui.GetContentRegionAvail().X * .32f));
        Vector2 pos = ImGui.GetCursorScreenPos();

        Vector2 size = new(width, height);
        swatch = new(pos, pos + size);
        if (shown == 1)
        {
            bool clicked = ImGui.ColorButton("##colors", new Vector4(palette.RgbAt(0), 1f),
                ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoDragDrop | ImGuiColorEditFlags.NoBorder, size);
            EditorFieldFrame.DrawInsetBorder(ImGui.IsItemHovered() ? ThemeColors.TextDisabled : EditorFieldFrame.NeutralFormBorder);
            return clicked;
        }

        bool open;
        using (ImRaii.PushColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg])
            .Push(ImGuiCol.ButtonHovered, ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBgHovered])
            .Push(ImGuiCol.ButtonActive, ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBgActive]))
            open = EditorFieldFrame.FinishInput(ImGui.Button("##colors", size));

        float pad = EditorLayout.Scaled(3);
        var draw = ImGui.GetWindowDrawList();
        float gap = EditorLayout.Scaled(1f);
        float segment = MathF.Max(1f, (width - extraWidth - 2 * pad - (shown - 1) * gap) / shown);
        for (int i = 0; i < shown; ++i)
        {
            Vector2 from = pos + new Vector2(pad + i * (segment + gap), pad);
            draw.AddRectFilled(from, from + new Vector2(segment, height - 2 * pad),
                ImGui.GetColorU32(new Vector4(palette.RgbAt(i), 1)), pad * .5f);
        }

        if (extra.Length > 0)
            draw.AddText(pos + new Vector2(width - extraWidth + pad, (height - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(ImGuiCol.Text), extra);
        return open;
    }

    private bool DrawPalette(Palette palette, bool alpha, float maxComponent)
    {
        var cancel = new EditorBadgeRenderer.InlineAction("cancelPalette",
            EditorBadge.IconOnly(FontAwesomeIcon.Times, color: ThemeColors.AccentGrey));
        if (IntonerTooltipContent.Header(FontAwesomeIcon.Palette, "Selection colors", trailing: (EditorBadge.Count(palette.Count), cancel)))
        {
            ImGui.CloseCurrentPopup();
            return false;
        }

        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(EditorLayout.Scaled(4f)));
        if (palette.Colors is { Length: > 1 } colors)
            DrawPaletteList(colors);

        float width = ImGui.GetContentRegionAvail().X;
        ImGuiColorEditFlags hdr = maxComponent > 1 ? ImGuiColorEditFlags.Hdr : ImGuiColorEditFlags.None;
        ImGui.SetNextItemWidth(width);
        if (ImGui.ColorPicker3("##pick", ref _hsv, hdr | ImGuiColorEditFlags.InputHsv | ImGuiColorEditFlags.NoInputs
            | ImGuiColorEditFlags.NoSmallPreview | ImGuiColorEditFlags.NoSidePreview))
            UpdateRgb();

        if (DrawChannels(RgbChannels, ref _palette, new Vector3(maxComponent)))
            UpdateHsv(rgbEdited: true);

        if (DrawChannels(HsvChannels, ref _hsv, new Vector3(1f, 1f, maxComponent)))
            UpdateRgb();

        using var borders = new EditorFieldFrame.InputBorders(default);
        if (alpha)
        {
            ImGui.SetNextItemWidth(width);
            string format = palette.MixedAlpha && !_alphaEdited ? "A: Mixed" : "A: %.3f";
            _alphaEdited |= EditorFieldFrame.FinishInput(ImGui.SliderFloat("##alpha", ref _alpha, 0f, 1f, format, ImGuiSliderFlags.AlwaysClamp));
            if (palette.MixedAlpha && ImGui.IsItemActivated())
                _alphaEdited = true;
        }

        float applyWidth = EditorButton.MeasureWidth(FontAwesomeIcon.Check, "Apply");
        float hexWidth = width - applyWidth - ImGui.GetStyle().ItemSpacing.X;
        bool inline = hexWidth >= ImGui.CalcTextSize("#FFFFFF").X + 2f * ImGui.GetStyle().FramePadding.X;
        ImGui.SetNextItemWidth(inline ? hexWidth : width);
        if (EditorFieldFrame.FinishInput(ImGui.ColorEdit3("##hex", ref _palette, ImGuiColorEditFlags.InputRgb | ImGuiColorEditFlags.DisplayHex
            | ImGuiColorEditFlags.NoSmallPreview | ImGuiColorEditFlags.NoPicker | ImGuiColorEditFlags.NoOptions)))
            UpdateHsv(rgbEdited: true);

        if (inline)
            ImGui.SameLine();
        Vector2 size = new(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
        bool apply = EditorButton.DrawFormAction("apply", FontAwesomeIcon.Check, "Apply", ThemeColors.AccentPrimary, size);
        if (apply)
            ImGui.CloseCurrentPopup();

        return apply;
    }

    private static bool DrawChannels((string Id, string Format, Vector4 Color)[] channels, ref Vector3 value, Vector3 maxima)
    {
        float width = MathF.Floor((ImGui.GetContentRegionAvail().X - 2f * ImGui.GetStyle().ItemSpacing.X) / 3f);
        using var borderSize = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, EditorLayout.Scaled(1f));
        bool changed = false;
        for (int i = 0; i < channels.Length; ++i)
        {
            if (i > 0)
                ImGui.SameLine();
            ImGui.SetNextItemWidth(i == 2 ? ImGui.GetContentRegionAvail().X : width);
            var (id, format, color) = channels[i];
            using var scope = ImRaii.PushId(id);
            using var border = ImRaii.PushColor(ImGuiCol.Border, color with { W = 0.90f });
            int channel = (int)MathF.Round(value[i] * 255f);
            if (ImGui.DragInt("##channel", ref channel, 1f, 0, (int)MathF.Ceiling(maxima[i] * 255f), format, ImGuiSliderFlags.AlwaysClamp))
            {
                value[i] = MathF.Min(maxima[i], channel / 255f);
                changed = true;
            }
        }
        return changed;
    }

    private void UpdateHsv(bool rgbEdited = false)
    {
        Vector3 hsv = default;
        ImGui.ColorConvertRGBtoHSV(_palette.X, _palette.Y, _palette.Z, ref hsv.X, ref hsv.Y, ref hsv.Z);
        _hsv = new(hsv.Y == 0f ? _hsv.X : hsv.X, hsv.Z == 0f ? _hsv.Y : hsv.Y, hsv.Z);
        _rgbEdited |= rgbEdited;
    }

    private void UpdateRgb()
    {
        Vector3 before = _palette;
        ImGui.ColorConvertHSVtoRGB(_hsv.X, _hsv.Y, _hsv.Z, ref _palette.X, ref _palette.Y, ref _palette.Z);
        _rgbEdited |= before != _palette;
    }

    private void DrawPaletteList((Vector3 Color, int Count)[] colors)
    {
        float pad = EditorLayout.Scaled(3f);
        float height = ImGui.GetTextLineHeight() + 2f * pad;
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0f, EditorLayout.Scaled(2f)));
        float listHeight = Math.Min(4, colors.Length) * (height + ImGui.GetStyle().ItemSpacing.Y) - ImGui.GetStyle().ItemSpacing.Y;
        using var list = EditorScrollList.Begin("##choices", new Vector2(0, listHeight),
            EditorScrollListOptions.Panel(ThemeColors.WindowBg, EditorLayout.Scaled(4f), ThemeColors.AccentPrimary) with { HideEdgeFade = true });

        if (!list)
            return;

        using var rowColors = ImRaii.PushColor(ImGuiCol.HeaderHovered, ThemeColors.AccentGrey with { W = 0.18f })
            .Push(ImGuiCol.HeaderActive, ThemeColors.AccentGrey with { W = 0.27f });
        UiVirtualList.Draw(colors, UiVirtualListOptions.Rows(height, ImGui.GetStyle().ItemSpacing.Y), (entry, i) =>
        {
            using var id = ImRaii.PushId(i);
            var (rgb, count) = entry;
            Vector2 pos = ImGui.GetCursorScreenPos();

            if (ImGui.Selectable("##choice", _palette == rgb, ImGuiSelectableFlags.DontClosePopups, new Vector2(0, height)))
            {
                _palette = rgb;
                UpdateHsv(rgbEdited: true);
            }

            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos + new Vector2(pad), pos + new Vector2(height - pad), ImGui.GetColorU32(new Vector4(rgb, 1)), pad * .5f);
            string name = Vector3.Clamp(rgb, Vector3.Zero, Vector3.One) == rgb
                ? $"#{(int)(rgb.X * 255 + .5f):X2}{(int)(rgb.Y * 255 + .5f):X2}{(int)(rgb.Z * 255 + .5f):X2}"
                : $"{rgb.X:G4}, {rgb.Y:G4}, {rgb.Z:G4}";
            float y = pos.Y + (height - ImGui.GetTextLineHeight()) / 2;
            string quantity = count.ToString(CultureInfo.InvariantCulture);
            float countX = ImGui.GetItemRectMax().X - pad - EditorBadgeRenderer.MeasureQuantity(quantity);
            EditorBadgeRenderer.DrawQuantity(draw, quantity, new Vector2(countX, MathF.Floor(y)));
            float labelX = pos.X + height + pad;
            draw.AddText(new Vector2(labelX, y), ImGui.GetColorU32(ImGuiCol.Text), UiText.ClipToWidth(name, MathF.Max(0f, countX - pad - labelX)));
        });
    }
}
