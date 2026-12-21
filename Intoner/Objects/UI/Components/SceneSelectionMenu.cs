using Dalamud.Interface;
using Intoner.Objects.UI.Services;
using Intoner.Scene;

namespace Intoner.Objects.UI.Components
{
    internal static class SceneSelectionMenu
    {
        public static void DrawChildren(EditorSelectionService selection, IEnumerable<SceneItemSnapshot> items,
            IEnumerable<(Guid? LayoutId, SceneEnvironment Entry)>? environments = null)
        {
            bool hasEnvironments = environments?.Any() == true;
            bool hasItems = items.Any();
            if ((hasItems || !hasEnvironments) && EditorContextMenu.DrawItem(FontAwesomeIcon.Check, "Select All Children",
                    enabled: items.Any(static item => !item.Locked)))
                selection.Items.TryReplace(items.Where(static item => !item.Locked).Select(static item => item.Id));

            if (environments is null || !hasEnvironments)
                return;

            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Check, hasItems ? "Select Environments" : "Select All Children",
                    enabled: environments.Any(static row => !row.Entry.Locked)))
                selection.Environments.TryReplace(environments.Where(static row => !row.Entry.Locked).Select(static row => (row.LayoutId, row.Entry.Id)));
        }
    }
}
