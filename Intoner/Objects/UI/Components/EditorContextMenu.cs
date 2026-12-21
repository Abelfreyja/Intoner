using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

internal static class EditorContextMenu
{
    private const float MinimumPopupWidth = 200f;
    private const float MaximumPopupWidth = 320f;
    private const float PopupPadding = 6f;
    private const float PopupItemSpacing = 2f;
    private const float RowHeight = 28f;
    private const float RowPadding = 8f;
    private const float RowGap = 8f;
    private const float IconColumnWidth = 18f;
    private const float SeparatorSpacing = 2f;
    private const float SubMenuOverlap = 1f;
    private const double SubMenuCloseDelaySeconds = 0.15;
    private const ImGuiWindowFlags PopupFlags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings;
    private const ImGuiWindowFlags SubMenuPopupFlags = PopupFlags
        | ImGuiWindowFlags.ChildMenu
        | ImGuiWindowFlags.NoMove
        | ImGuiWindowFlags.NoTitleBar
        | ImGuiWindowFlags.NoNavFocus;

    private static readonly SubMenuLeaveTracker SubMenu = new();

    public static float ItemHeight
        => MathF.Max(RowHeight * ImGuiHelpers.GlobalScale,
            MathF.Max(ImGui.GetTextLineHeight(), UiBuilder.IconFont.FontSize) + 10f * ImGuiHelpers.GlobalScale);

    public static float ChildIndent
        => (RowPadding * 2f + IconColumnWidth + RowGap) * ImGuiHelpers.GlobalScale;

    public static float SeparatorHeight
        => (SeparatorSpacing * 2f * ImGuiHelpers.GlobalScale) + (ImGui.GetStyle().ItemSpacing.Y * 3f);

    public static ImRaii.StyleDisposable PushStyle()
    {
        float scale = ImGuiHelpers.GlobalScale;
        return ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(MathF.Round(PopupPadding * scale)))
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(0f, PopupItemSpacing * scale));
    }

    private enum RowKind { Action, SubMenu, List, Choice, Checkbox }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Item(FontAwesomeIcon Icon, string Label)
    {
        public string? Id { get; init; }
        public bool Enabled { get; init; } = true;
        public bool Selected { get; init; }
        public Vector4? Color { get; init; }
        public Vector4? Accent { get; init; }
        public string? Tooltip { get; init; }
        public IReadOnlyList<EditorBadge>? Badges { get; init; }
        public float? Height { get; init; }

        public bool DrawInList(bool closeOnActivation = false)
            => DrawRow(this, RowKind.List).Finish(closeOnActivation);
    }

    private readonly record struct RowInteraction(bool Activated, bool Hovered, Vector2 Min, Vector2 Max, bool CheckboxActivated = false)
    {
        public bool Finish(bool close)
        {
            if (Activated && close)
                ImGui.CloseCurrentPopup();

            return Activated;
        }

        public void DrawBackground(ImDrawListPtr drawList, in Item item, bool checkbox)
        {
            float opacity = item.Selected && !checkbox ? 0.14f : 0f;
            if (item.Enabled && Hovered)
                opacity = ImGui.IsItemActive() ? 0.34f : 0.24f;

            if (opacity <= 0f)
                return;

            Vector4 highlight = item.Accent ?? item.Color ?? ThemeColors.AccentPrimary;
            drawList.AddRectFilled(Min, Max, ImGui.GetColorU32(ThemeColors.WithAlpha(highlight, opacity)), EditorLayout.Scaled(4f));
        }
    }

    internal readonly record struct OptionsMenu(string Id, FontAwesomeIcon Icon, string Title, float Width)
    {
        public bool IsOpen => ImGui.IsPopupOpen(Id);

        public PopupScope Begin(Vector4 accent)
        {
            bool open = ImGui.IsItemClicked(ImGuiMouseButton.Right);

            if (!open && !IsOpen)
                return default;

            var popup = BeginDropdownForLastItem(Id, open, EditorLayout.Scaled(Width), tooltipAccent: accent);

            if (popup)
                IntonerTooltipContent.Header(Icon, Title, accentOverride: accent);

            return popup;
        }
    }

    /// <summary> begins a right click menu for the previously drawn item </summary>
    public static PopupScope BeginForLastItem(string id)
    {
        ImGui.OpenPopupOnItemClick(id, ImGuiPopupFlags.MouseButtonRight);
        return BeginPopup(id, null, ImGuiCond.Appearing);
    }

    /// <summary> begins a menu below the previously drawn item and opens it when requested </summary>
    public static PopupScope BeginDropdownForLastItem(string id, bool open, float? width = null, Vector4? tooltipAccent = null)
    {
        Vector2 itemMin = ImGui.GetItemRectMin();
        Vector2 itemMax = ImGui.GetItemRectMax();
        return BeginDropdown(id, open, new Vector2(itemMin.X, itemMax.Y), width, tooltipAccent);
    }

    /// <summary> begins a menu at the supplied screen anchor with an optional width in scaled pixels </summary>
    public static PopupScope BeginDropdown(string id, bool open, Vector2 anchor, float? width = null, Vector4? tooltipAccent = null, bool fitToContents = false)
    {
        if (open)
        {
            ImGui.OpenPopup(id);
        }

        Vector2? position = open || !fitToContents ? anchor : null;
        return BeginPopup(id, position, ImGuiCond.Appearing, width, tooltipAccent: tooltipAccent,
            maximumHeight: fitToContents ? ImGui.GetWindowViewport().WorkSize.Y : null);
    }

    /// <summary> opens beside a control, aligned to its vertical center </summary>
    public static PopupScope BeginBeside(string id, EditorScreenArea control, Vector2 sizeLimit, Vector4 accent)
    {
        ImGuiViewportPtr viewport = ImGui.GetWindowViewport();
        Vector2 workMin = viewport.WorkPos;
        Vector2 workMax = workMin + viewport.WorkSize;
        float gap = ImGui.GetStyle().ItemSpacing.X;
        float right = workMax.X - control.Max.X - gap;
        float left = control.Min.X - workMin.X - gap;
        bool placeRight = right >= sizeLimit.X || right >= left;
        float width = MathF.Min(sizeLimit.X, MathF.Max(right, left));
        Vector2 size = ApplyPopupConstraints(width, maximumHeight: sizeLimit.Y);
        float x = placeRight ? control.Max.X + gap : control.Min.X - gap - size.X;
        float y = (control.Min.Y + control.Max.Y) * 0.5f;
        Vector2 anchor = Vector2.Clamp(new Vector2(x, y), workMin + new Vector2(0f, size.Y * 0.5f),
            workMax - new Vector2(size.X, size.Y * 0.5f));
        ImGui.SetNextWindowPos(anchor, ImGuiCond.Appearing, new Vector2(0f, 0.5f));
        return new PopupScope(id, PopupFlags, accent);
    }

    private static PopupScope BeginPopup(
        string id,
        Vector2? anchor,
        ImGuiCond positionCondition,
        float? width = null,
        ImGuiWindowFlags flags = PopupFlags,
        Vector4? tooltipAccent = null,
        float? maximumHeight = null)
    {
        if (ImGui.IsPopupOpen(id))
        {
            if (anchor.HasValue)
            {
                ImGui.SetNextWindowPos(anchor.Value, positionCondition);
            }

            ApplyPopupConstraints(width, maximumHeight: maximumHeight);
        }

        if ((flags & ImGuiWindowFlags.ChildMenu) != ImGuiWindowFlags.None)
        {
            Vector2 itemInnerSpacing = ImGui.GetStyle().ItemInnerSpacing;
            using var placementSpacing = ImRaii.PushStyle(
                ImGuiStyleVar.ItemInnerSpacing,
                new Vector2(SubMenuOverlap * ImGuiHelpers.GlobalScale, itemInnerSpacing.Y));
            return new PopupScope(id, flags, tooltipAccent);
        }

        return new PopupScope(id, flags, tooltipAccent);
    }

    public static bool DrawItem(FontAwesomeIcon icon, string label, bool selected = false, bool enabled = true,
        string? id = null, Vector4? color = null, string? tooltip = null, Vector4? accent = null)
        => DrawRow(new(icon, label)
        {
            Id = id, Selected = selected, Enabled = enabled, Color = color, Tooltip = tooltip, Accent = accent,
        }, RowKind.Action).Finish(close: true);

    public static bool DrawOption(FontAwesomeIcon icon, string label, bool selected, Vector4 accent, bool enabled = true, string? tooltip = null)
        => new Item(icon, label) { Selected = selected, Accent = accent, Enabled = enabled, Tooltip = tooltip }.DrawInList();

    public static bool DrawChoice(string id, string label, bool? selected, Vector4 accent,
        string? count = null, float? height = null, EditorImage? itemIcon = null)
    {
        var item = Choice(id, label, selected, accent) with { Height = height };
        return DrawRow(item, RowKind.Choice, count: count, itemIcon: itemIcon).Finish(close: true);
    }

    public static bool DrawCheckbox(string id, string label, bool? selected, Vector4 accent)
        => DrawRow(Choice(id, label, selected, accent), RowKind.Checkbox).Activated;

    public static bool DrawTreeChoice(string id, string label, bool? selected, ref bool expanded, Vector4 accent)
    {
        RowInteraction interaction = DrawRow(Choice(id, label, selected, accent), RowKind.Checkbox, expanded);

        if (!interaction.CheckboxActivated
            && (interaction.Activated || ImGui.IsItemFocused() && ImGui.IsKeyPressed(ImGuiKey.Enter)))
        {
            expanded = !expanded;
        }

        if (ImGui.IsItemFocused())
        {
            if (ImGui.IsKeyPressed(ImGuiKey.RightArrow))
            {
                expanded = true;
            }
            else if (ImGui.IsKeyPressed(ImGuiKey.LeftArrow))
            {
                expanded = false;
            }
        }

        return interaction.CheckboxActivated;
    }

    private static Item Choice(string id, string label, bool? selected, Vector4 accent)
    {
        FontAwesomeIcon icon = selected switch
        {
            true => FontAwesomeIcon.Check,
            null => FontAwesomeIcon.Minus,
            _ => FontAwesomeIcon.None,
        };
        return new(icon, label) { Id = id, Selected = selected is not false, Accent = accent };
    }

    public static SubMenuScope BeginSubMenu(
        string id,
        FontAwesomeIcon icon,
        string label,
        bool enabled = true,
        Vector4? color = null,
        string? tooltip = null,
        Vector4? accent = null)
    {
        string popupId = $"##editorContextSubMenu:{id}";
        RowInteraction interaction = DrawRow(new(icon, label)
        {
            Id = id, Enabled = enabled, Color = color, Tooltip = tooltip, Accent = accent,
        }, RowKind.SubMenu);

        if (enabled && (interaction.Hovered || interaction.Activated) && !ImGui.IsPopupOpen(popupId))
        {
            bool replacingSubMenu = HasOpenChildPopup();
            ImGui.OpenPopup(popupId);

            if (replacingSubMenu)
            {
                return default;
            }
        }

        Vector2 popupPosition = new(
            ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - (SubMenuOverlap * ImGuiHelpers.GlobalScale),
            interaction.Min.Y - ImGui.GetStyle().WindowPadding.Y);
        ImGuiWindowFlags popupFlags = SubMenuPopupFlags;
        if (SubMenu.Depth > 0)
        {
            popupFlags |= ImGuiWindowFlags.ChildWindow;
        }

        int depth = SubMenu.Depth + 1;
        PopupScope popup = BeginPopup(popupId, popupPosition, ImGuiCond.Always, flags: popupFlags);
        if (!popup)
        {
            SubMenu.ResetIfTracked(depth, popupId);
        }

        return new SubMenuScope(popupId, depth, interaction.Min, interaction.Max, popup);
    }

    public static void DrawFirstSectionLabel(string label)
        => DrawSectionLabel(label, false);

    public static void DrawSectionLabel(string label)
        => DrawSectionLabel(label, true);

    public static void DrawSeparator()
    {
        ImGuiHelpers.ScaledDummy(SeparatorSpacing);
        using (ImRaii.PushColor(
                   ImGuiCol.Separator,
                   ThemeColors.WithAlpha(ThemeColors.Separator, 0.70f)))
        {
            ImGui.Separator();
        }

        ImGuiHelpers.ScaledDummy(SeparatorSpacing);
    }

    private static void DrawSectionLabel(string label, bool drawSeparator)
    {
        if (drawSeparator)
        {
            DrawSeparator();
        }

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (RowPadding * ImGuiHelpers.GlobalScale));
        ImGui.TextDisabled(label);
    }

    public static void DrawHint(string text)
    {
        using var indent = ImRaii.PushIndent(RowPadding + IconColumnWidth + RowGap);
        ImGui.TextDisabled(text);
    }

    public static Vector2 ApplyPopupConstraints(float? width = null, float minimumWidth = 0f, float? maximumHeight = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        ImGuiViewportPtr viewport = ImGui.GetWindowViewport();
        float availableWidth = MathF.Max(1f, viewport.WorkSize.X - (24f * scale));
        float maxWidth = Math.Clamp(MathF.Max(minimumWidth, width ?? MaximumPopupWidth * scale), 1f, availableWidth);
        float minWidth = width.HasValue ? maxWidth : MathF.Min(MinimumPopupWidth * scale, maxWidth);
        float maxHeight = MathF.Max(1f, maximumHeight is { } requestedHeight
            ? MathF.Min(requestedHeight, viewport.WorkSize.Y - 24f * scale)
            : MathF.Min(420f * scale, viewport.WorkSize.Y * 0.70f));
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(minWidth, 0f),
            new Vector2(maxWidth, maxHeight));
        return new Vector2(maxWidth, maxHeight);
    }

    private static RowInteraction SubmitRow(in Item item, RowKind kind, Vector2 size)
    {
        bool activated;
        bool hovered;
        bool choice = kind is RowKind.Choice or RowKind.Checkbox;
        string id = $"##editorContextMenuItem:{item.Id ?? item.Label}";
        using (ImRaii.Disabled(!item.Enabled))
        {
            if (choice)
            {
                using ImRaii.ColorDisposable colors = ImRaii.PushColor(ImGuiCol.Header, Vector4.Zero)
                    .Push(ImGuiCol.HeaderHovered, Vector4.Zero)
                    .Push(ImGuiCol.HeaderActive, Vector4.Zero);

                activated = ImGui.Selectable(id, false, ImGuiSelectableFlags.DontClosePopups, size);
            }
            else
            {
                activated = ImGui.InvisibleButton(id, size);
            }

            ImGuiHoveredFlags hoverFlags = ImGuiHoveredFlags.AllowWhenDisabled;
            if (kind == RowKind.SubMenu || HasOpenChildPopup())
            {
                hoverFlags |= ImGuiHoveredFlags.AllowWhenBlockedByPopup;
            }

            hovered = ImGui.IsItemHovered(hoverFlags) || choice && ImGui.IsItemFocused();
        }

        Vector2 min = ImGui.GetItemRectMin();
        Vector2 max = ImGui.GetItemRectMax();
        return new(activated && item.Enabled, hovered, min, max);
    }

    private static RowInteraction DrawRow(in Item item, RowKind kind, bool? expanded = null,
        string? count = null, EditorImage? itemIcon = null)
    {
        string label = item.Label ?? string.Empty;
        float scale = ImGuiHelpers.GlobalScale;
        float padding = RowPadding * scale;
        float gap = RowGap * scale;
        bool multiple = kind == RowKind.Checkbox;
        FontAwesomeIcon leadingIcon = expanded switch
        {
            true => FontAwesomeIcon.ChevronDown,
            false => FontAwesomeIcon.ChevronRight,
            _ => item.Icon,
        };
        EditorIcon.Metrics iconMetrics = multiple && !expanded.HasValue || leadingIcon == FontAwesomeIcon.None
            ? default : EditorIcon.Measure(leadingIcon);
        FontAwesomeIcon? trailingIcon = kind switch
        {
            RowKind.SubMenu => FontAwesomeIcon.ChevronRight,
            RowKind.Checkbox => item.Icon == FontAwesomeIcon.None ? null : item.Icon,
            RowKind.Choice => null,
            _ => item.Selected ? FontAwesomeIcon.Check : null,
        };
        float trailingIconScale = multiple ? 0.65f : 1f;
        EditorIcon.Metrics trailingMetrics = trailingIcon is { } value
            ? EditorIcon.Measure(value, trailingIconScale)
            : default;
        float iconColumnWidth = MathF.Max(IconColumnWidth * scale, MathF.Max(iconMetrics.Size.X, trailingMetrics.Size.X));

        string displayLabel = item.Height.HasValue ? label.ReplaceLineEndings(" ") : label;
        Vector2 labelSize = ImGui.CalcTextSize(displayLabel);
        float rowHeight = item.Height ?? MathF.Max(
            RowHeight * scale,
            MathF.Max(labelSize.Y, MathF.Max(iconMetrics.Size.Y, trailingMetrics.Size.Y)) + (10f * scale));
        float leadingWidth = multiple && !expanded.HasValue ? 0f : iconColumnWidth + gap;
        float imageEdge = itemIcon.HasValue ? MathF.Min(EditorIcon.ItemImageSize, rowHeight - 4f * scale) : 0f;
        float imageWidth = itemIcon.HasValue ? imageEdge + gap : 0f;
        float rowWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);

        if (kind is RowKind.Action or RowKind.SubMenu)
        {
            float naturalWidth = 2f * padding + leadingWidth + imageWidth + labelSize.X + gap + iconColumnWidth;
            float maximumWidth = MaximumPopupWidth * scale - ImGui.GetStyle().WindowPadding.X * 2f;
            rowWidth = MathF.Min(maximumWidth, MathF.Max(rowWidth, naturalWidth));
        }

        RowInteraction interaction = SubmitRow(item, kind, new(rowWidth, rowHeight));

        if (!ImGui.IsItemVisible())
            return interaction;

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        interaction.DrawBackground(drawList, item, multiple);
        Vector2 min = interaction.Min;
        Vector2 max = interaction.Max;
        float contentHeight = max.Y - min.Y;
        Vector2 iconPosition = new(
            min.X + padding + ((iconColumnWidth - iconMetrics.Size.X) * 0.5f),
            min.Y + ((contentHeight - iconMetrics.Size.Y) * 0.5f));
        Vector2 labelPosition = new(
            min.X + padding + leadingWidth + imageWidth,
            min.Y + ((contentHeight - labelSize.Y) * 0.5f));
        float trailingRight = max.X - padding;
        Vector2 trailingPosition = new(
            trailingRight - trailingMetrics.Size.X - ((iconColumnWidth - trailingMetrics.Size.X) * 0.5f),
            min.Y + ((contentHeight - trailingMetrics.Size.Y) * 0.5f));
        float trailingWidth = kind == RowKind.Choice ? 0f : iconColumnWidth;
        float labelWidth = MathF.Max(1f, trailingRight - trailingWidth - gap - labelPosition.X);
        Vector2 tooltipMax = max;

        if (item.Badges is { Count: > 0 } || !string.IsNullOrEmpty(count))
        {
            EditorBadge? trailingBadge = string.IsNullOrEmpty(count) ? null : new EditorBadge(count, EditorBadgeStyle.Muted);
            float badgeLeft = new EditorBadgeRenderer(item.Badges, trailingBadge).DrawRightAligned(drawList,
                new(kind == RowKind.Choice ? trailingRight : trailingRight - iconColumnWidth - gap,
                    min.Y + (contentHeight - EditorBadgeRenderer.Height) * 0.5f), EditorBadgeRenderer.Frame.Panel);
            labelWidth = MathF.Max(1f, badgeLeft - gap - labelPosition.X);
            tooltipMax.X = badgeLeft - gap;
        }

        EditorTextUtility.ClippedText visibleLabel = EditorTextUtility.ClipTextToWidthResult(displayLabel, labelWidth);
        Vector4 textColor = ResolveRowColor(item.Color, item.Enabled);
        Vector4 iconColor = item.Accent.HasValue ? ResolveRowColor(item.Accent, item.Enabled) : textColor;
        if (!item.Accent.HasValue && !item.Color.HasValue && item.Enabled && (interaction.Hovered || item.Selected))
        {
            iconColor = ThemeColors.AccentBlue;
        }

        if (itemIcon.HasValue)
        {
            Vector2 imageMin = new(min.X + padding + leadingWidth, min.Y + (contentHeight - imageEdge) * 0.5f);
            Vector2 imageMax = imageMin + new Vector2(imageEdge);
            itemIcon.Value.DrawIcon(drawList, imageMin, imageMax, textColor.W);
        }

        if ((!multiple || expanded.HasValue) && leadingIcon != FontAwesomeIcon.None)
        {
            EditorIcon.Draw(drawList, leadingIcon, iconMetrics, iconPosition,
                expanded.HasValue ? ThemeColors.TextDisabled : iconColor);
        }

        drawList.AddText(labelPosition, ImGui.GetColorU32(textColor), visibleLabel.Text);

        if (multiple)
        {
            Vector2 checkMin = new(trailingRight - iconColumnWidth, min.Y + (contentHeight - iconColumnWidth) * 0.5f);
            Vector2 checkMax = checkMin + new Vector2(iconColumnWidth);
            if (expanded.HasValue)
            {
                interaction = interaction with
                {
                    CheckboxActivated = interaction.Activated && (ImGui.IsKeyPressed(ImGuiKey.Space)
                        || ImGui.IsMouseReleased(ImGuiMouseButton.Left) && EditorInputUtility.IsMouseInside(checkMin, checkMax)),
                };
            }

            Vector4 checkAccent = item.Accent ?? ThemeColors.AccentPrimary;
            drawList.AddRectFilled(checkMin, checkMax,
                ImGui.GetColorU32(item.Selected ? checkAccent with { W = 0.16f } : ThemeColors.Style(ImGuiCol.FrameBg)), 3f * scale);
            drawList.AddRect(checkMin, checkMax,
                ImGui.GetColorU32(item.Selected || interaction.Hovered ? checkAccent : ThemeColors.TextDisabled with { W = 0.55f }), 3f * scale, ImDrawFlags.None, scale);
        }

        if (trailingIcon is { } resolvedTrailingIcon)
        {
            Vector4 trailingColor = multiple ? item.Accent ?? ThemeColors.AccentPrimary : textColor;
            if (!multiple && item.Color.HasValue)
            {
                trailingColor = ThemeColors.WithAlpha(textColor, textColor.W * 0.72f);
            }
            else if (!multiple && item.Enabled)
            {
                trailingColor = ThemeColors.TextDisabled;
            }

            EditorIcon.Draw(
                drawList,
                resolvedTrailingIcon,
                trailingMetrics,
                trailingPosition,
                trailingColor);
        }

        if (interaction.Hovered && IntonerTooltip.IsAreaHovered(min, tooltipMax) && !string.IsNullOrEmpty(item.Tooltip))
        {
            IntonerTooltip.DrawDescription(
                item.Icon,
                label,
                item.Tooltip,
                new IntonerTooltipOptions { Accent = item.Accent ?? item.Color ?? ThemeColors.AccentPrimary });
        }
        else if (itemIcon?.TryDrawPreview() != true)
        {
            EditorTextUtility.AttachTooltipIfClipped(min, tooltipMax - min, label,
                visibleLabel.IsClipped || !string.Equals(displayLabel, label, StringComparison.Ordinal));
        }

        return interaction;
    }

    private static bool HasOpenChildPopup()
    {
        ImGuiContextPtr context = ImGui.GetCurrentContext();
        return context.OpenPopupStack.Size > context.BeginPopupStack.Size;
    }

    private static Vector4 ResolveRowColor(Vector4? color, bool enabled)
    {
        if (!enabled)
        {
            return color.HasValue
                ? ThemeColors.WithAlpha(color.Value, color.Value.W * 0.46f)
                : ThemeColors.TextDisabled;
        }

        return color ?? ThemeColors.Text;
    }

    public ref struct PopupScope
    {
        private readonly ImRaii.StyleDisposable? _style;
        private readonly IntonerTooltip.StyleScope _tooltipStyle;
        private ImRaii.PopupDisposable _popup;
        private bool _disposed;

        internal PopupScope(string id, ImGuiWindowFlags flags, Vector4? tooltipAccent)
        {
            _style = tooltipAccent.HasValue ? null : PushStyle();
            _tooltipStyle = tooltipAccent is { } accent
                ? IntonerTooltip.PushStyle(new IntonerTooltipOptions { Accent = accent, ItemSpacing = new Vector2(0f, PopupItemSpacing) })
                : default;
            _popup = ImRaii.Popup(id, flags);
        }

        public bool Success => _popup.Success;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _popup.Dispose();
            _tooltipStyle.Dispose();
            _style?.Dispose();
            _disposed = true;
        }

        public static implicit operator bool(PopupScope value)
            => value.Success;
    }

    public ref struct SubMenuScope
    {
        private readonly string _id;
        private readonly int _depth;
        private readonly Vector2 _parentMin;
        private readonly Vector2 _parentMax;
        private PopupScope _popup;
        private bool _disposed;

        internal SubMenuScope(string id, int depth, Vector2 parentMin, Vector2 parentMax, PopupScope popup)
        {
            _id = id;
            _depth = depth;
            _parentMin = parentMin;
            _parentMax = parentMax;
            _popup = popup;
            if (Success)
            {
                ++SubMenu.Depth;
            }
        }

        public bool Success => _popup.Success;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (Success && ShouldClose())
            {
                CloseCurrentSubMenu();
                SubMenu.Reset(_depth);
            }

            _popup.Dispose();
            if (Success)
            {
                --SubMenu.Depth;
            }

            _disposed = true;
        }

        public static implicit operator bool(SubMenuScope value)
            => value.Success;

        private bool ShouldClose()
        {
            ImGuiHoveredFlags hoverFlags = ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByPopup;
            bool hovered = ImGui.IsWindowHovered(hoverFlags) || EditorInputUtility.IsMouseInside(_parentMin, _parentMax);
            return SubMenu.ShouldClose(_depth, _id, hovered, ImGui.GetTime(), SubMenuCloseDelaySeconds);
        }

        private static void CloseCurrentSubMenu()
        {
            ImGuiContextPtr context = ImGui.GetCurrentContext();
            int remaining = context.BeginPopupStack.Size - 1;
            if (remaining >= 0 && remaining < context.OpenPopupStack.Size)
            {
                ImGuiP.ClosePopupToLevel(remaining, true);
            }
        }
    }
}

internal sealed class SubMenuLeaveTracker
{
    private readonly Dictionary<int, LeaveState> _states = [];

    public int Depth { get; set; }

    public bool ShouldClose(int depth, string id, bool hovered, double now, double delay)
    {
        if (hovered)
        {
            Reset(depth);
            return false;
        }

        if (!_states.TryGetValue(depth, out LeaveState state)
         || !string.Equals(state.Id, id, StringComparison.Ordinal))
        {
            _states[depth] = new LeaveState(id, now);
            return false;
        }

        return now - state.StartedAt >= delay;
    }

    public void Reset(int depth)
        => _states.Remove(depth);

    public void ResetIfTracked(int depth, string id)
    {
        if (_states.TryGetValue(depth, out LeaveState state)
         && string.Equals(state.Id, id, StringComparison.Ordinal))
        {
            Reset(depth);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LeaveState(string Id, double StartedAt);
}
