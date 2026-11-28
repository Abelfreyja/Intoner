using Intoner.Objects.Models;
using Intoner.Objects.Runtime;

namespace Intoner.Objects.UI;

internal sealed class CreateBrowserSelection
{
    private readonly IObjectHousingModePolicy _housingModePolicy;

    public LibraryBrowserState Library { get; } = new();

    public CreateBrowserSource Source { get; set; }

    public ObjectKind Kind { get; private set; } = ObjectKind.Furniture;

    public CreateBrowserSelection(IObjectHousingModePolicy housingModePolicy)
    {
        _housingModePolicy = housingModePolicy;
    }

    internal enum CreateBrowserSource
    {
        Catalog,
        Library,
    }

    public void ApplyPresetKind(ObjectKind kind)
        => Kind = kind;

    internal void SetDraftKind(ObjectKind kind)
    {
        if (Kind == kind)
        {
            return;
        }

        Kind = kind;
        _ = Library.Selection.TryClear();
    }

    internal bool IsKindAvailable(ObjectKind kind)
        => _housingModePolicy.GetState().AllowsKind(kind);

    internal void NormalizeDraftKindForHousingMode()
    {
        if (!IsKindAvailable(Kind))
        {
            SetDraftKind(ObjectKind.Furniture);
        }
    }
}
