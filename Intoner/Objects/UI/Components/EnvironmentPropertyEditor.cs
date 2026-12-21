using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Intoner.Objects.Api;
using Intoner.Objects.Assets;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Setting = Intoner.Scene.SceneEnvironmentComposition.Setting;
using WeatherChoice = Intoner.Objects.UI.Components.EnvironmentInspection.WeatherChoice;

namespace Intoner.Objects.UI.Components;

/// <summary> edits the selected environments in the inspector </summary>
internal sealed class EnvironmentPropertyEditor(IObjectAssetFiles files, ITextureProvider textures)
{
    private const string AlphaTooltip = "Sets the alpha channel of this color.";
    private static readonly string[] ToggleStates = ["Off", "On"];
    private static readonly string[] MoonPhases = ["New moon", "Waxing crescent", "First quarter", "Waxing gibbous", "Full moon", "Waning gibbous", "Last quarter", "Waning crescent"];
    private static readonly (EnvironmentGroup Group, string Label, FontAwesomeIcon Icon, EnvironmentField[] Fields)[] Sections =
        EnvironmentField.Groups.Select(group => (group.Key, group.Key.ToString(), group.Key switch
        {
            EnvironmentGroup.Lighting => FontAwesomeIcon.Lightbulb,
            EnvironmentGroup.Sky => FontAwesomeIcon.CloudSun,
            EnvironmentGroup.Housing => FontAwesomeIcon.Home,
            EnvironmentGroup.Stars => FontAwesomeIcon.Star,
            EnvironmentGroup.Fog => FontAwesomeIcon.Smog,
            EnvironmentGroup.Rain => FontAwesomeIcon.CloudRain,
            EnvironmentGroup.Wind => FontAwesomeIcon.Wind,
            EnvironmentGroup.Particles => FontAwesomeIcon.Snowflake,
            _ => throw new ArgumentOutOfRangeException(nameof(group)),
        }, group.Value)).ToArray();

    private readonly Dictionary<Setting, EditorPropertyHint> _hints = [];
    private SceneEnvironmentActivity _hintActivity;
    private ImmutableArray<SceneEnvironmentEdit> _hintSelection;
    private IReadOnlyList<WeatherChoice>? _hintWeather;

    private readonly InspectorSections _sections = new(initiallyExpanded: false);
    private readonly EnvironmentTexturePicker _textures = new(files, textures);
    private readonly EditorColorField _colors = new();
    private readonly EditorIntegerStepper _priority = new();
    private readonly SelectionTextInput<SceneEnvironmentEdit> _name = new();

    private readonly EditorChoiceCombo<WeatherChoice> _weatherCombo = new(static choice => choice.Label,
        image: choice => choice.Weather.IconId > 0 && textures.TryGetFromGameIcon(choice.Weather.IconId, out var texture)
            ? new EditorImage(texture.GetWrapOrEmpty()) : null,
        rowId: static choice => choice.Weather.Id.ToString(CultureInfo.InvariantCulture),
        search: new("weatherSearch", "Search weather", ClearOnOpen: true))
    {
        EmptyText = "No matching weather",
        GroupLabel = static choice => choice.IsRegular ? "Regular" : "Special",
    };
    private static readonly EditorPropertyHint UnavailableWeather = new(FontAwesomeIcon.ExclamationTriangle, ThemeColors.AccentYellow,
        "Weather unavailable", "This location doesn't support the saved weather.");
    private static readonly EditorPropertyHint UnavailableSelectionWeather = new(FontAwesomeIcon.ExclamationTriangle, ThemeColors.AccentYellow,
        "Weather unavailable", "Some presets have weather that isn't available at their location.");

    public void Reset()
    {
        _colors.Reset();
        _name.Reset();
        _hints.Clear();
        _hintActivity = default;
        _hintSelection = default;
        _hintWeather = null;
    }

    public bool? Draw(EnvironmentInspection inspection)
    {
        using var dim = ImRaii.PushStyle(ImGuiStyleVar.DisabledAlpha, 0.6f);
        RefreshHints(inspection);
        bool? requestedEnabled = DrawGeneral(inspection);
        int interiors = inspection.InteriorCount;
        foreach (var (group, label, icon, fields) in Sections)
        {
            using var id = ImRaii.PushId(label);
            bool housing = group == EnvironmentGroup.Housing;
            int count = inspection.CountActive(group);
            string? disabledReason = housing && interiors == 0 ? "Housing category is only available for presets assigned to a housing interior." : null;
            if (!_sections.Draw(label, icon, count > 0 ? count.ToString() : null, disabledReason))
                continue;

            if (housing && interiors < inspection.Targets.Count)
                ImGui.TextDisabled($"Applies to {interiors} of {inspection.Targets.Count} Environments.");

            using var table = EditorPropertyTable.Begin("environmentAppearance", withOverrides: true);
            if (table)
                foreach (var field in fields)
                    DrawValue(field, inspection);
        }

        return requestedEnabled;
    }

    private void RefreshHints(EnvironmentInspection inspection)
    {
        var activity = inspection.Activity;
        var selection = inspection.Selection.Entries;
        if (activity == _hintActivity && selection == _hintSelection && _hintWeather == inspection.WeatherChoices)
            return;

        _hintActivity = activity;
        _hintSelection = selection;
        _hintWeather = inspection.WeatherChoices;
        _hints.Clear();
        if (activity.Applied is not { Conflicts.Count: > 0 } applied)
            return;

        foreach (var conflict in applied.Conflicts)
        {
            var setting = conflict.Setting;
            if (!activity.IsActive(setting.Output) || _hints.ContainsKey(setting))
                continue;

            bool selectedOther = Selected(conflict.Other);
            if (selectedOther || (conflict.Tied && Selected(conflict.Winner)))
                _hints.Add(setting, CreatePriorityHint(conflict, selectedOther, inspection));
        }

        bool Selected(SceneEnvironmentComposition.Source source)
            => inspection.Selection.Contains((source.LayoutId, source.Entry.Id));
    }

    private EditorPropertyHint CreatePriorityHint(SceneEnvironmentComposition.Conflict conflict, bool selectedOther, EnvironmentInspection inspection)
    {
        var winner = conflict.Winner;
        string detail = conflict switch
        {
            { Tied: false } => "Another preset has a higher priority.",
            _ when inspection.Selection.Entries.Length > 1 => "Several presets share the same priority.",
            _ when !selectedOther && winner.LayoutId == conflict.Other.LayoutId
                => "Both presets have equal priority.",
            _ when !selectedOther && conflict.Other.LayoutId is null
                => "Both presets have the same priority. Presets in saved layouts take precedence over presets that are not assigned to one.",
            _ when !selectedOther => "Both presets have the same priority. Most recent layout environment preset will be used.",
            _ when winner.Entry.Priority == int.MaxValue => "This preset is at maximum priority.",
            _ => "There is a conflict in preset priorities",
        };

        return conflict.Tied
            ? new(FontAwesomeIcon.ExclamationTriangle, ThemeColors.AccentYellow, "Priority conflict", detail, Properties)
            : new(FontAwesomeIcon.InfoCircle, ThemeColors.TextDisabled, "Overridden setting", detail, Properties);

        (string Label, string Value)[] Properties(string label) =>
        [
            (label, WinningValue(conflict.Setting, winner.Entry, inspection)),
            ("Preset", winner.Entry.Name),
            ("Layout", winner.LayoutName),
            ("Priority", winner.Entry.Priority.ToString(CultureInfo.InvariantCulture)),
        ];
    }

    private string WinningValue(Setting setting, SceneEnvironment entry, EnvironmentInspection inspection)
    {
        if (setting == Setting.Time)
            return $"{entry.MinuteOfDay / 60:00}:{entry.MinuteOfDay % 60:00}";
        if (setting == Setting.Weather)
            return inspection.WeatherPreview(entry.WeatherId!.Value).Label;

        var field = EnvironmentField.ById[setting.Property!.Value];
        var appearance = entry.Appearance!;
        if (field.Input == EnvironmentInput.Texture)
            return _textures.GetLabel(field, appearance.Textures[field.Id]);
        if (field.IsColor && appearance.Color(field.Id) is { } color)
        {
            string rgb = $"R {color.X:0.###}  G {color.Y:0.###}  B {color.Z:0.###}";
            return field.Input == EnvironmentInput.Rgba ? $"{rgb}  A {color.W:0.###}" : rgb;
        }

        float number = appearance.Numbers[field.Id];
        return field.Input switch
        {
            EnvironmentInput.Toggle => ToggleStates[(int)number],
            EnvironmentInput.MoonPhase => MoonPhases[(int)number],
            EnvironmentInput.Degrees => $"{number:0.#}°",
            _ when field.Id == EnvironmentProperty.AmbientDirectionality => $"{number * 100f:0}%",
            _ => $"{number:0.###}",
        };
    }

    private EditorPropertyLabel Label(EnvironmentField field)
        => new(field.Label, Tooltip: field.Description) { Hint = _hints.GetValueOrDefault(Setting.For(field)) };

    private bool? DrawGeneral(EnvironmentInspection inspection)
    {
        using var table = EditorPropertyTable.Begin("environmentProperties", withOverrides: true);
        if (!table)
            return null;

        EditorPropertyTable.NextRow("Name");
        if (_name.Draw("Name", inspection.Targets, static t => t.After.Name, SceneEnvironment.MaximumNameLength) is { } input
            && !string.IsNullOrWhiteSpace(input))
            inspection.Edit(input.Trim(), static (preset, name) =>
                string.Equals(preset.Name, name, StringComparison.Ordinal) ? preset : preset with { Name = name });

        var selection = inspection.Selection;
        bool enabled = selection.Enabled == true;
        bool? requestedEnabled = null;
        EditorPropertyLabel label = new("Enabled", Tooltip: "Apply these settings at the saved location.");
        if (EditorPropertyTable.Checkbox("environmentEnabled", label, ref enabled, selection.Enabled is null))
            requestedEnabled = selection.EnableOnToggle;

        DrawPriority(inspection);
        DrawTime(inspection.Time);
        DrawWeather(inspection);
        return requestedEnabled;
    }

    private const string PriorityDescription = "For each setting, it uses the preset with the highest priority."
        + "\n\nFor example, rain at priority 1 will override clear skies at priority 0.";

    private static void DrawPriorityTooltip()
        => IntonerTooltip.DrawDescription(FontAwesomeIcon.InfoCircle, "Priority",
            PriorityDescription + "\n\nClick the input to enter a priority.", IntonerTooltipOptions.Compact);

    private static void DrawMixedPriorityTooltip()
        => IntonerTooltip.DrawDescription(FontAwesomeIcon.InfoCircle, "Priority",
            PriorityDescription + "\n\nClick to set a priority for all selected presets.", IntonerTooltipOptions.Compact);

    private void DrawPriority(EnvironmentInspection inspection)
    {
        int? priority = InspectorSelection.TryGet(inspection.Targets, static target => target.After.Priority, out int shared) ? shared : null;
        Action help = priority.HasValue ? DrawPriorityTooltip : DrawMixedPriorityTooltip;
        EditorPropertyTable.NextRow(new("Priority") { DrawTooltip = help });
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
        if (_priority.Draw("priority", priority, size, ThemeColors.AccentPrimary,
                style: EditorSegmentStyle.Input, drawValueTooltip: help) is not { } change)
            return;

        inspection.Edit(change, static (preset, step) =>
        {
            int value = step.Apply(preset.Priority);
            return value == preset.Priority ? preset : preset with { Priority = value };
        });
    }

    private const string TimeTooltip = "Changes the time of day.";
    private const string WeatherTooltip = "Changes the weather.";
    private const string WeatherUnavailableTooltip = "This location has no weather choices.";

    private void DrawTime(EnvironmentFieldValues<int> time)
    {
        using var row = time.BeginRow(new("Time", Tooltip: TimeTooltip) { Hint = _hints.GetValueOrDefault(Setting.Time) });
        float spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        float width = MathF.Max(1f, (ImGui.GetContentRegionAvail().X - spacing) * 0.5f);
        ImGui.SetNextItemWidth(width);
        using (new EditorFieldFrame.InputJoin(time.HasReset))
            DrawPart("##environmentHour", 23, "%02d h", static entry => entry.Displayed / 60, static (t, h) => h * 60 + t % 60);
        ImGui.SameLine(0f, spacing);
        ImGui.SetNextItemWidth(width);
        DrawPart("##environmentMinute", 59, "%02d m", static entry => entry.Displayed % 60, static (t, m) => t / 60 * 60 + m);

        void DrawPart(string id, int max, string format, Func<EnvironmentFieldValues<int>.Entry, int?> read, Func<int, int, int> write)
        {
            bool shared = InspectorSelection.TryGet(time.Entries, read, out int? first);
            if (!shared || first.HasValue)
            {
                int value = first.GetValueOrDefault();
                if (EditorFieldFrame.FinishInput(ImGui.DragInt(id, ref value, 0.2f, 0, max, shared ? format : "", ImGuiSliderFlags.AlwaysClamp)))
                    time.Edit(value, write);
                if (!shared)
                    EditorFieldFrame.DrawMixedInput();
                EditorFieldFrame.DrawDisabledEdges();
            }
            else
                EditorFieldFrame.EmptyInput(id);
            IntonerTooltip.Attach(TimeTooltip);
        }
    }

    private void DrawWeather(EnvironmentInspection inspection)
    {
        var weather = inspection.Weather;
        var choices = inspection.WeatherChoices;
        bool single = weather.Entries.Count == 1;
        string tooltip = WeatherTooltip;
        var hint = _hints.GetValueOrDefault(Setting.Weather);
        if (inspection.WeatherState == WeatherLoadState.Loading)
            tooltip = "Loading weather choices";
        else if (inspection.WeatherState == WeatherLoadState.Failed)
            tooltip = "Couldn't read the weather choices for this selection.";
        else
        {
            if (choices.Count == 0)
                tooltip = single ? WeatherTooltip + " " + WeatherUnavailableTooltip : "These locations have no weather choices in common.";
            else if (inspection.CanEnableWeather == false)
                tooltip += " Reset the saved weather to choose one available here.";

            if (inspection.HasUnavailableWeather)
                hint = single ? UnavailableWeather : UnavailableSelectionWeather;
        }

        using var row = weather.BeginRow(new("Weather", Tooltip: tooltip) { Hint = hint },
            inspection.CanEnableWeather);
        using var disabled = ImRaii.Disabled(choices.Count == 0);
        using var join = new EditorFieldFrame.InputJoin(weather.HasReset);
        bool shared = weather.TryGet(out byte? selected);
        if (shared && !selected.HasValue)
        {
            EditorFieldFrame.EmptyInput("##environmentWeather");
            IntonerTooltip.Attach(tooltip);
            return;
        }

        var current = shared && selected is { } id ? inspection.WeatherPreview(id) : null;

        if (_weatherCombo.Draw("##environmentWeather", current, tooltip, inspection, static view => view.WeatherChoices) is { } picked)
            weather.Set(picked.Weather.Id);
    }

    private void DrawValue(EnvironmentField field, EnvironmentInspection inspection)
    {
        using var id = ImRaii.PushId((int)field.Id);
        if (field.IsColor)
        {
            var colors = inspection.Colors;
            colors.Load(field, inspection);
            DrawColor(field, colors);
            colors.Store(field.Id, inspection);
        }
        else if (field.Input == EnvironmentInput.Texture)
        {
            var values = inspection.Textures;
            values.Load(field, inspection);
            using var row = values.BeginRow(Label(field));
            using var join = new EditorFieldFrame.InputJoin(values.HasReset);
            bool shared = values.TryGet(out int? selected);

            if (shared && !selected.HasValue)
            {
                EditorFieldFrame.EmptyInput("##texture");
                IntonerTooltip.Attach(field.Description);
            }
            else if (_textures.Draw(field, shared ? selected : null) is int picked)
            {
                values.Set(picked);
            }

            values.Store(field.Id, inspection);
        }
        else
        {
            var numbers = inspection.Numbers;
            numbers.Load(field, inspection);
            string? detail = numbers.Entries.Count == 1 && !numbers.Entries[0].Live.HasValue
                ? "Clears your saved value. You'll see the area's actual value when it's available." : null;
            using var row = numbers.BeginRow(Label(field), resetDetail: detail);
            using var join = new EditorFieldFrame.InputJoin(numbers.HasReset);
            bool shared = numbers.TryGet(out float? first);
            if (!shared || first.HasValue)
            {
                if (DrawNumber(field, first ?? field.Initial, !shared) is float changed)
                    numbers.Set(changed);
            }
            else
                EditorFieldFrame.EmptyInput("##value");
            IntonerTooltip.Attach(field.Description);
            numbers.Store(field.Id, inspection);
        }
    }

    private void DrawColor(EnvironmentField field, EnvironmentFieldValues<ObjectVector4> colors)
    {
        bool alpha = field.Input == EnvironmentInput.Rgba;
        var entries = colors.Entries;
        bool single = entries.Count == 1;
        string? resetDetail = null;
        if (alpha)
            resetDetail = single ? "Removes both your saved color and its opacity from this preset."
                : "Clears the saved color and opacity from each selected Environment you can edit.";
        using var row = colors.BeginRow(Label(field), resetDetail: resetDetail);
        var palette = _colors.GetLivePalette(entries, static entry =>
            entry.Displayed is { } value ? ObjectApiMapper.ToVector4(value) : null);
        using (new EditorFieldFrame.InputJoin(colors.HasReset, fullDivider: true))
        using (ImRaii.Group())
        {
            if (palette is not { } current)
                EditorColorField.DrawEmptyValue("color");
            else if (single)
            {
                Vector4 rgba = current.First;

                if (_colors.DrawValue("color", ref rgba, alpha))
                    colors.Set(ObjectApiMapper.ToObjectVector4(rgba));
            }
            else if (_colors.DrawSelection(current, alpha) is { } edit)
                colors.Edit(edit, static (c, e) => ObjectApiMapper.ToObjectVector4(e.ApplyTo(ObjectApiMapper.ToVector4(c))));
        }
        IntonerTooltip.Attach(field.Description);
        if (!alpha)
            return;

        EditorPropertyTable.NextChildRow(new("Alpha", Tooltip: AlphaTooltip));
        if (palette.HasValue)
        {
            bool shared = InspectorSelection.TryGet(entries, static entry => entry.Displayed?.W, out float? first);
            float opacity = first ?? 1f;

            if (EditorPropertyTable.FloatInput("alpha", ref opacity, 0f, 1f, shared ? "%.3f" : null))
                colors.Edit(opacity, static (c, a) => c with { W = a });
        }
        else
        {
            EditorFieldFrame.EmptyInput("##alpha");
        }

        IntonerTooltip.Attach(AlphaTooltip);
    }

    private static float? DrawNumber(EnvironmentField field, float value, bool mixed)
    {
        if (field.Input is EnvironmentInput.Toggle or EnvironmentInput.MoonPhase)
        {
            string[] choices = field.Input == EnvironmentInput.Toggle ? ToggleStates : MoonPhases;
            return EditorPropertyTable.ChoiceInput("##value", choices, mixed ? null : choices[(int)value]);
        }

        var (format, speed) = field.Id switch
        {
            EnvironmentProperty.AmbientDirectionality => ("%.0f%%", 0f),
            EnvironmentProperty.DirectionalLightFadeRate => ("%.2f", 0.025f),
            EnvironmentProperty.DirectionalLightFadeStart or EnvironmentProperty.FogDistance or EnvironmentProperty.SkyFogStart
                => ("%.1f yalms", 0.5f),
            EnvironmentProperty.FogThickness => ("%.3f", 0.025f),
            _ => (field.Input == EnvironmentInput.Degrees ? "%.1f°" : "%.3f", 0f),
        };

        float scale = field.Id == EnvironmentProperty.AmbientDirectionality ? 100f : 1f;
        value *= scale;
        if (!EditorPropertyTable.FloatInput("value", ref value, field.Min * scale, field.Max * scale, mixed ? null : format, speed))
            return null;

        return Math.Clamp(value / scale, field.Min, field.Max);
    }
}
