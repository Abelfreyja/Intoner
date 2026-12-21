using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.UI.Components
{
    internal sealed class ObjectDestinationMenu(IObjectLayoutManager layouts, IObjectSceneView scene)
    {
        public const string UnassignedLabel = "Unassigned";

        private readonly Dictionary<Guid, IReadOnlyList<string>> _savedFolders = [];
        private IReadOnlyList<ObjectLayoutSnapshot>? _savedLayouts;
        private long _folderSceneRevision;

        public static string? CommonFolder<T>(IReadOnlyList<T> items, Func<T, string?> path)
            => InspectorSelection.TryGet(items, path, out var common, StringComparer.OrdinalIgnoreCase) ? common : null;

        public string? GetLayoutName(Guid? owner)
        {
            if (owner is not Guid id)
                return UnassignedLabel;

            return layouts.TryGetLayout(id, out var layout) ? LayoutName(layout) : null;
        }

        private static string LayoutName(ObjectLayoutSnapshot layout)
            => TextUtility.TrimOrFallback(layout.Name, "Unnamed layout");

        public void DrawFolders(IReadOnlyList<ObjectSceneItemSnapshot> items, Action<string> select)
        {
            var folders = InspectorSelection.TryGet(items, static item => item.LayoutId, out var owner)
                ? scene.GetPlacedFolders(owner)
                : ObjectFolderUtility.OrderFolders(items.Select(static item => item.LayoutId).Distinct().SelectMany(scene.GetPlacedFolders));
            FolderSelectionMenu.DrawPaths(folders, CommonFolder(items, static item => item.FolderPath), select);
        }

        public void Draw(Guid? owner, string? folder, Action<Guid?, string> select)
            => DrawOwners(layouts.GetEnabledLayouts(), scene.GetPlacedFolders, owner, folder, select);

        public void DrawMoveTo(Guid itemId, Guid? owner, string? folder, Action<Guid?, string> select, bool includeDisabledLayouts = false, bool enabled = true)
        {
            using var menu = EditorContextMenu.BeginSubMenu($"placedObjectDestination:{itemId}", FontAwesomeIcon.FolderOpen, "Move To", enabled);
            if (!menu)
                return;

            IReadOnlyList<ObjectLayoutSnapshot> ownerLayouts = includeDisabledLayouts ? layouts.GetLayouts() : layouts.GetEnabledLayouts();

            if (includeDisabledLayouts)
            {
                long revision = scene.GetPersistentSceneRevision();

                if (_folderSceneRevision != revision || !ReferenceEquals(_savedLayouts, ownerLayouts))
                {
                    _folderSceneRevision = revision;
                    _savedLayouts = ownerLayouts;
                    _savedFolders.Clear();
                }
            }

            Func<Guid?, IReadOnlyList<string>> getFolders = includeDisabledLayouts ? GetSavedFolders : scene.GetPlacedFolders;
            IReadOnlyList<string> localFolders = getFolders(owner);
            if (localFolders.Count > 0)
            {
                using var ids = ImRaii.PushId("currentLayoutFolders");
                FolderSelectionMenu.DrawPaths(localFolders, folder, path => select(owner, path));
                EditorContextMenu.DrawSeparator();
            }
            DrawOwners(ownerLayouts, layoutId => layoutId == owner ? localFolders : getFolders(layoutId), owner, folder, select);
        }

        private IReadOnlyList<string> GetSavedFolders(Guid? layoutId)
        {
            Guid key = layoutId.GetValueOrDefault();
            if (!_savedFolders.TryGetValue(key, out IReadOnlyList<string>? folders))
                _savedFolders[key] = folders = scene.GetDestinationFolders(layoutId);

            return folders;
        }

        private static void DrawOwners(
            IReadOnlyList<ObjectLayoutSnapshot> layouts,
            Func<Guid?, IReadOnlyList<string>> getFolders,
            Guid? selectedLayoutId,
            string? selectedFolderPath,
            Action<Guid?, string> select)
        {
            DrawOwner(null, UnassignedLabel, FontAwesomeIcon.Cubes);
            foreach (ObjectLayoutSnapshot layout in layouts)
            {
                DrawOwner(layout.Id, LayoutName(layout), FontAwesomeIcon.LayerGroup);
            }
            if (layouts.Count == 0)
            {
                EditorContextMenu.DrawHint("No layouts available");
            }

            void DrawOwner(Guid? layoutId, string name, FontAwesomeIcon icon)
            {
                IReadOnlyList<string> folders = getFolders(layoutId);
                string id = layoutId?.ToString("N") ?? "unassigned";
                bool selectedOwner = selectedFolderPath is not null && selectedLayoutId == layoutId;
                Vector4? accent = layoutId.HasValue ? null : ThemeColors.AccentRose;
                if (folders.Count == 0)
                {
                    if (EditorContextMenu.DrawItem(icon, name, selectedOwner && selectedFolderPath!.Length == 0,
                            id: $"destination:{id}", accent: accent))
                    {
                        select(layoutId, string.Empty);
                    }
                    return;
                }

                using EditorContextMenu.SubMenuScope menu = EditorContextMenu.BeginSubMenu(
                    $"destination:{id}", icon, name,
                    color: selectedOwner && layoutId.HasValue ? ThemeColors.AccentPrimary : null, accent: accent);
                if (menu)
                {
                    FolderSelectionMenu.DrawPaths(folders, selectedOwner ? selectedFolderPath : null,
                        folder => select(layoutId, folder), "This Layout", icon);
                }
            }
        }
    }
}
