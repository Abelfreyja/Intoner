using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using ObjectPasteDestination = Intoner.Objects.Api.ObjectPasteDestination;

namespace Intoner.Objects.UI.Components;

internal sealed class SceneEnvironmentControls(
    IObjectSceneView scene,
    ISceneEnvironmentService environments,
    ISceneEnvironmentRuntime runtime,
    ISceneLocationService locations,
    IHistoryCoordinator history,
    EditorInteraction interaction,
    SceneListRow sceneListRow,
    EnvironmentPropertyEditor properties,
    SceneEditorCommands commands,
    ObjectDestinationMenu destinations)
{
    internal const FontAwesomeIcon Icon = FontAwesomeIcon.CloudSun;

    private readonly EnvironmentInspection _inspection = new(locations, runtime, environments, history);
    private int _selectionRevision;
    private string _inspectorId = string.Empty;

    internal static SceneListRow.Status GetStatus(SceneEnvironmentActivity activity, Guid? layoutId, SceneEnvironment environment)
    {
        if (!environment.Enabled)
            return new("Disabled", ThemeColors.TextDisabled);

        if (!environment.HasApplicableOverrides)
            return new(environment.Appearance is { HasIndoorLighting: true } ? "Indoor lighting inactive" : "No overrides", ThemeColors.TextDisabled);

        if (!environment.Location.MatchesLocation(activity.Location, activity.DataCenterId))
            return SceneListRow.Status.Activity(false);

        if (activity.Paused)
            return new("Paused", ThemeColors.AccentYellow);

        if (activity.SuspendedInGPose)
            return new("Suspended in GPose", ThemeColors.AccentYellow);

        if (activity.Applied is null)
            return SceneListRow.Status.Activity(false);

        if (!activity.Applied.TryGetContribution(layoutId, environment.Id, out var contribution))
            return new("Overridden", ThemeColors.AccentYellow);

        if (contribution.Unavailable.HasFlag(EnvironmentOutput.Weather))
        {
            if (activity.WeatherState == WeatherLoadState.Loading)
                return new("Loading weather", ThemeColors.TextDisabled);
            if (activity.WeatherState == WeatherLoadState.Failed)
                return new("Couldn't load weather", ThemeColors.AccentYellow);
        }

        EnvironmentOutput unavailable = contribution.Unavailable | (contribution.Outputs & activity.UnavailableOutputs & ~activity.ExternalOutputs);

        if (unavailable != EnvironmentOutput.None)
        {
            if (activity.IsActive(contribution.Outputs))
                return new("Partially unavailable", ThemeColors.AccentYellow);

            string label = unavailable switch
            {
                EnvironmentOutput.Time => "Time unavailable",
                EnvironmentOutput.Weather => "Weather unavailable",
                (EnvironmentOutput.Time | EnvironmentOutput.Weather) => "Time and weather unavailable",
                _ when (unavailable & (EnvironmentOutput.Time | EnvironmentOutput.Weather)) != EnvironmentOutput.None => "Overrides unavailable",
                _ => "Appearance unavailable",
            };
            return new(label, ThemeColors.AccentYellow);
        }

        return (contribution.Outputs & activity.ExternalOutputs) switch
        {
            (EnvironmentOutput.Time | EnvironmentOutput.Weather) => new("Weatherman controls time and weather", ThemeColors.AccentYellow),
            EnvironmentOutput.Time => new("Weatherman controls time", ThemeColors.AccentYellow),
            EnvironmentOutput.Weather => new("Weatherman controls weather", ThemeColors.AccentYellow),
            _ when !activity.OverrideAvailable => new("Override unavailable", ThemeColors.AccentYellow),
            _ when contribution.Partial => new("Partially overridden", ThemeColors.AccentYellow),
            _ => SceneListRow.Status.Activity(true),
        };
    }

    internal void DrawAddMenuItem(Guid? layoutId)
    {
        SceneLocationScope location = locations.GetCurrentLocationScope();

        if (!EditorContextMenu.DrawItem(Icon, "Add Environment", enabled: location.IsValid,
                tooltip: location.IsValid ? null : "Make sure to be logged in and at a exact zone to add environment presets"))
            return;

        history.CommitPendingInspectorEdits();

        environments.Add(layoutId, location, interaction.Selection.Capture());
    }

    internal void DrawPauseMenuItem()
    {
        bool paused = runtime.IsPaused;

        if (EditorContextMenu.DrawItem(paused ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause,
                paused ? "Resume Environments" : "Pause Environments",
                tooltip: paused
                    ? "Resume every environment preset in every location."
                    : "Pauses every environment preset in every location."))
        {
            runtime.IsPaused = !paused;
        }
    }

    internal SceneListRow.RowGeometry DrawRow(
        Guid? layoutId, SceneItemPresentation.EnvironmentRow entry, SceneListRow.Metrics metrics,
        IReadOnlyList<(Guid? LayoutId, Guid Id)> rowOrder, int depth = 0)
    {
        var selection = interaction.Selection.Environments;
        SceneEnvironment environment = entry.Environment;
        SceneEnvironmentActivity activity = runtime.Activity;
        SceneListRow.Item row = new()
        {
            Id = entry.Id,
            Name = environment.Name,
            NameBadges = entry.LocationBadges,
            Detail = entry.Detail,
            TypeLabel = "Environment",
            TypeIcon = Icon,
            Accent = entry.Accent,
            Status = GetStatus(activity, layoutId, environment),
            Emphasized = activity.Contributes(layoutId, environment.Id),
            Locked = environment.Locked,
            Selected = !environment.Locked && selection.Contains((layoutId, environment.Id)),
        };
        var input = sceneListRow.DrawItem(row, metrics, (Controls: this, LayoutId: layoutId, Entry: environment),
            static context => context.Controls.DrawContextMenu(context.LayoutId, context.Entry), depth);

        if (input.Clicked && !environment.Locked)
            SceneListRow.Select(selection, (layoutId, environment.Id), rowOrder);

        return new SceneListRow.RowGeometry(input.Min, input.Max);
    }

    private void DrawContextMenu(Guid? layoutId, SceneEnvironment environment)
    {
        bool unlocked = !environment.Locked;

        if (unlocked && ImGui.IsWindowAppearing())
            interaction.Selection.Environments.TrySelectForContextMenu((layoutId, environment.Id));

        SceneEnvironmentEdit? lockedRow = unlocked ? null : new(layoutId, environment, environment);
        var selection = unlocked ? interaction.Selection.Environments.Resolve(scene) : EnvironmentSelection.Empty;

        if (unlocked && (selection.Entries.IsEmpty || !interaction.Selection.Environments.Contains((layoutId, environment.Id))))
        {
            ImGui.CloseCurrentPopup();
            return;
        }

        string noun = selection.Entries.Length > 1 ? "Environments" : "Environment";
        string? folder = ObjectDestinationMenu.CommonFolder(selection.Entries,
            target => target.LayoutId == layoutId ? target.Before.FolderPath : null);

        SceneListRow.DrawContextActions(clipboard: () =>
        {
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Copy, $"Copy {noun}"))
                commands.CopyEnvironments(lockedRow);
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Cut, $"Cut {noun}", enabled: unlocked))
                commands.RemoveSelectedEnvironments(cut: true);
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Paste, "Paste Here", enabled: commands.CanPasteSceneItems))
                commands.PasteObjectsFromClipboard(layoutId, environment.FolderPath.Length == 0
                    ? ObjectPasteDestination.Ungrouped : ObjectPasteDestination.Folder(environment.FolderPath));
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Clone, $"Duplicate {noun}"))
                commands.DuplicateEnvironments(lockedRow);
        }, organize: () =>
        {
            destinations.DrawMoveTo(environment.Id, layoutId, folder, (owner, path) => commands.MoveSelectedEnvironments(owner, path),
                includeDisabledLayouts: true, enabled: unlocked);

            string? unavailable = GetLocationEditUnavailableReason(!unlocked);
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.MapMarkerAlt, "Edit Location", enabled: unavailable is null, tooltip: unavailable))
                OpenLocationDialog();
        }, state: () =>
        {
            bool enable = unlocked ? selection.EnableOnToggle : !environment.Enabled;

            if (EditorContextMenu.DrawItem(enable ? FontAwesomeIcon.ToggleOff : FontAwesomeIcon.ToggleOn,
                    $"{(enable ? "Enable" : "Disable")} {noun}", enabled: !selection.Entries.IsEmpty))
                SetEnabled(enable);

            if (EditorContextMenu.DrawItem(unlocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.Unlock, $"{(unlocked ? "Lock" : "Unlock")} {noun}"))
                ToggleLock(lockedRow);

            if (unlocked && EditorAccentPicker.Draw("Environment Color", selection.RowColor, EditorColors.EnvironmentAccent()) is { } color)
            {
                var targets = commands.PrepareEnvironmentAction();

                if (targets.IsEmpty)
                    return;

                var edits = targets.Select(target => target with { After = target.Before with { RowColor = color } }).ToArray();

                if (_inspection.TrySave(edits))
                    ImGui.CloseCurrentPopup();
            }
        }, removal: () =>
        {
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Trash, $"Delete {noun}", enabled: unlocked, color: ThemeColors.DimRed))
                commands.RemoveSelectedEnvironments();
        });
    }

    internal bool TryDrawInspector(EditorOverlayLayer overlay, ImTextureID pixelPattern)
    {
        var selection = interaction.Selection;
        var presets = interaction.Selection.Environments.Resolve(scene, prune: true);
        if (presets.Entries.IsEmpty)
            return false;

        if (_selectionRevision != selection.Revision)
        {
            _selectionRevision = selection.Revision;
            _inspectorId = selection.Environments.Single is { } single ? $"{single.LayoutId:N}:{single.Id:N}" : "multipleEnvironments";
            _inspection.FailedUpdate = null;
            properties.Reset();
        }

        int selected = presets.Entries.Length;
        var first = presets.Entries[0];
        _inspection.Refresh(presets);

        using var idScope = ImRaii.PushId(_inspectorId);
        var environment = first.Before;
        string noun = selected == 1 ? "Environment" : "Environments";
        string title = selected == 1 ? environment.Name : $"{selected} Environments";

        EditorBadge? awayBadge = selected == 1 && _inspection.Away && _inspection.Live is null
            ? new EditorBadge("Inactive here", Icon: FontAwesomeIcon.MapMarkerAlt, Color: ThemeColors.TextDisabled,
                Tooltip: "Different location",
                TooltipDetail: "The environment is editable, but you'll need to be at the set location to see any changes.")
            : null;
        EditorBadge[]? titleBadges = null;
        if (selected == 1)
        {
            var status = GetStatus(_inspection.Activity, first.LayoutId, environment);
            titleBadges = [environment.Enabled && awayBadge is { } locationBadge ? locationBadge : EditorBadge.Label(status.Label, Icon, status.Color)];
        }

        EditorHeroCard.DrawCompact("environment-inspector-hero", Icon, title, EditorColors.EnvironmentAccent(presets.RowColor),
            new EditorHeroCard.Actions(
                [new("environmentLock", FontAwesomeIcon.Unlock, $"Lock {noun}"),
                    new("environmentRemove", FontAwesomeIcon.Trash, $"Delete {noun}", IconColor: ThemeColors.DimRed, TooltipTitleColor: ThemeColors.DimRed)],
                action =>
                {
                    if (string.Equals(action, "environmentLock", StringComparison.Ordinal))
                        ToggleLock();
                    else
                        commands.RemoveSelectedEnvironments();
                }), titleBadges);

        if (selection.Revision != _selectionRevision)
            return true;

        EditorCard.DrawScrollCard("environment-inspector-details", "##environmentInspectorScroll", overlay, _ =>
        {
            if (!environment.Enabled && awayBadge is { } locationBadge)
                EditorBadgeRenderer.DrawInline([locationBadge]);

            string? unavailable = GetLocationEditUnavailableReason(locked: false);
            if (SceneLocationEditor.DrawBadges("editEnvironmentLocation", _inspection.Badges,
                    "Change the worlds, territory or housing address.", unavailable))
                OpenLocationDialog();

            using var borders = new EditorFieldFrame.InputBorders(pixelPattern, fadeDisabled: true);
            if (!_inspection.Away && _inspection.Live is null)
                ImGui.TextDisabled("Live values unavailable.");
            using var fieldIds = ImRaii.PushId(_selectionRevision);
            _inspection.BeginEdit();
            bool? requestedEnabled = properties.Draw(_inspection);
            if (_inspection.EndEdit(ImGuiP.GetActiveID()) && requestedEnabled is bool enabled)
                SetEnabled(enabled);

            if (_inspection.FailedUpdate == first.Key)
                ImGui.TextColored(ThemeColors.DimRed, "The Environment settings could not be saved.");
        });
        return true;
    }

    private string? GetLocationEditUnavailableReason(bool locked)
    {
        if (locked)
            return "Unlock the Environment to edit its location.";

        return locations.PublicWorlds.Count == 0 ? "World selection is unavailable." : null;
    }

    private void OpenLocationDialog()
    {
        var targets = commands.PrepareEnvironmentAction();
        if (targets.Length == 0)
            return;

        SceneLocationEditor edit = new(locations, targets.Select(static t => t.Before.Location).ToArray(), allowTerritoryChange: true);
        string detail = targets.Length == 1 ? targets[0].Before.Name : $"{targets.Length} Environments";
        interaction.OpenDialog(edit.CreateDialog("environment-location", detail, Apply));

        bool Apply(IReadOnlyDictionary<SceneCreationContext, SceneLocationChange> changes)
        {
            SceneEnvironmentEdit[] edits = targets.ToArray();
            for (int i = 0; i < edits.Length; ++i)
            {
                SceneEnvironment preset = edits[i].Before;
                SceneCreationContext location = changes[preset.Location].Apply(preset.Location);
                edits[i] = edits[i] with { After = preset with { Location = location } };
            }

            return environments.TryChangeLocations(edits);
        }
    }

    private void SetEnabled(bool enabled)
    {
        var targets = commands.PrepareEnvironmentAction();
        if (targets.IsEmpty)
            return;

        _inspection.FailedUpdate = environments.TrySetEnabled(targets, enabled) ? null : targets[0].Key;
    }

    private void ToggleLock(SceneEnvironmentEdit? lockedRow = null)
    {
        var targets = commands.PrepareEnvironmentAction(lockedRow);
        if (targets.IsEmpty)
            return;

        bool saved = environments.TrySetLocked(targets, !targets[0].Before.Locked, interaction.Selection.Capture());
        _inspection.FailedUpdate = saved ? null : targets[0].Key;
    }
}
