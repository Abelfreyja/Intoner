using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using System.Numerics;

namespace Intoner.Objects.UI
{
    internal sealed class CreatePlacementControls(
        IObjectSceneView sceneView,
        IObjectLayoutManager layoutManager,
        LayoutActions layoutActions,
        EditorOverlayLayer overlay,
        ObjectCreationDraft draft,
        ObjectCreateActions createActions)
    {
        internal static float MeasureHeight()
        {
            float padding = EditorLayout.Scaled(8f) * 2f;
            float spacing = ImGui.GetStyle().ItemSpacing.Y;
            return (padding + EditorButton.PrimaryHeight + spacing * 2f) + spacing;
        }

        internal void Draw(string id, ObjectKindInfo kindInfo, float hostHeight)
        {
            ImGuiStylePtr style = ImGui.GetStyle();
            using var zeroVerticalPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(style.WindowPadding.X, 0f));
            using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
            using var child = ImRaii.Child(
                $"##{id}-action-host",
                new Vector2(0f, EditorLayout.Positive(hostHeight)),
                false,
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground);

            if (!child)
            {
                return;
            }

            EditorCard.DrawPanelCard(
                $"create-action-{id}",
                ThemeColors.AccentPrimary with { W = 0.14f },
                ThemeColors.AccentPrimary with { W = 0.32f },
                EditorLayout.Scaled(8f),
                EditorLayout.ResolveObjectListCardPadding(),
                () => DrawButtons(id, kindInfo));

            float bottomInset = ImGui.GetStyle().ItemSpacing.Y;

            if (bottomInset > 0f)
            {
                ImGui.Dummy(new Vector2(0f, bottomInset));
            }

            overlay.CaptureCurrentWindow();
        }

        private void DrawButtons(string id, ObjectKindInfo kindInfo)
        {
            (Guid? layoutId, string folderPath) = createActions.ResolvePlacementDestination();
            string layoutName = layoutId.HasValue && layoutManager.TryGetLayout(layoutId.Value, out ObjectLayoutSnapshot layout)
                ? layout.Name : ObjectDestinationMenu.UnassignedLabel;
            bool hasFolder = folderPath.Length > 0;
            string destination = hasFolder ? $"{layoutName} / {folderPath}" : layoutName;
            string placementLabel = $"{ObjectEditorCatalog.ResolvePlacementActionLabel(kindInfo.Kind)} ({destination})";

            float buttonGap = EditorLayout.Scaled(8f);
            float availableWidth = EditorLayout.Positive(ImGui.GetContentRegionAvail().X);
            float buttonHeight = EditorButton.PrimaryHeight;
            float buttonWidth = EditorLayout.Positive(availableWidth - buttonHeight - buttonGap);

            if (EditorButton.DrawPrimary(
                    $"createAction:{id}:place",
                    FontAwesomeIcon.Play,
                    placementLabel,
                    ThemeColors.AccentOrange,
                    new Vector2(buttonWidth, buttonHeight),
                    createActions.CanPlaceDraft(kindInfo)))
            {
                _ = createActions.TryPlaceDraft();
            }

            if (ImGui.IsItemHovered())
            {
                string description = kindInfo.Kind switch
                {
                    ObjectKind.BgObject  => "The object will be placed at your current character position.",
                    ObjectKind.Furniture => "The furniture will be placed at your current character position.",
                    ObjectKind.Vfx       => "The VFX will be placed at your current character position.",
                    ObjectKind.Light     => "The light will be created at your current character position.",
                    _                    => throw new ArgumentOutOfRangeException(nameof(kindInfo)),
                };
                IntonerTooltip.Attach(
                    FontAwesomeIcon.Play,
                    placementLabel,
                    description,
                    new IntonerTooltipOptions { Accent = ThemeColors.AccentOrange });
            }

            ImGui.SameLine(0f, buttonGap);
            FontAwesomeIcon folderIcon = hasFolder ? FontAwesomeIcon.FolderOpen : FontAwesomeIcon.LayerGroup;
            bool destinationSelected = layoutId.HasValue || hasFolder;
            bool folderButtonClicked = EditorIconButton.DrawToggle(
                $"createAction:{id}:folder",
                folderIcon,
                new Vector2(buttonHeight),
                destinationSelected,
                ThemeColors.AccentPrimary,
                ThemeColors.AccentOrange);
            bool folderButtonHovered = ImGui.IsItemHovered();

            using (EditorContextMenu.PopupScope popup = EditorContextMenu.BeginDropdownForLastItem($"##create-action-folder-popup:{id}", folderButtonClicked))
            {
                if (popup)
                {
                    ObjectDestinationMenu.Draw(layoutManager.GetEnabledLayouts(), sceneView.GetPlacedFolders,
                        layoutId, folderPath, SelectDestination);
                }
            }

            if (folderButtonHovered)
            {
                IntonerTooltip.Attach(
                    folderIcon,
                    "Placement Destination",
                    destination,
                    new IntonerTooltipOptions
                    {
                        Accent = destinationSelected ? ThemeColors.AccentPrimary : ThemeColors.AccentOrange,
                    });
            }
        }

        private void SelectDestination(Guid? layoutId, string folderPath)
        {
            if (layoutActions.SetCreation(layoutId))
            {
                draft.SetCreatePlacementFolderPath(layoutId, folderPath);
            }
        }
    }
}
