using Intoner.Objects.Assets;
using Intoner.Objects.Models;
using Intoner.Services.Configuration;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Runtime;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectHousingModeState(
    ObjectWorkspaceMode Mode,
    ObjectHousingSize Size,
    ObjectHousingArea Area,
    int FurnitureLimit)
{
    public bool IsHousingMode
        => Mode == ObjectWorkspaceMode.Housing;

    public bool TabletopPlacementEnabled
        => IsHousingMode;

    public bool FloatingPlacementProtectionEnabled
        => IsHousingMode;

    public bool AllowsKind(ObjectKind kind)
        => !IsHousingMode || kind == ObjectKind.Furniture;

    public bool AllowsFurniturePath(string sharedGroupPath)
    {
        if (!IsHousingMode)
        {
            return true;
        }

        string normalizedPath = GameAssetPathRules.NormalizeGamePath(sharedGroupPath);
        return Area switch
        {
            ObjectHousingArea.Indoor  => normalizedPath.StartsWith(GameAssetPathRules.IndoorHousingPrefix, StringComparison.OrdinalIgnoreCase),
            ObjectHousingArea.Outdoor => normalizedPath.StartsWith(GameAssetPathRules.OutdoorHousingPrefix, StringComparison.OrdinalIgnoreCase),
            _                         => false,
        };
    }

    public bool AllowsFurnitureCount(int currentCount, int additionalCount = 0)
        => !IsHousingMode || additionalCount <= FurnitureLimit - currentCount;

    public bool TryValidateModel(ObjectData? model, out string errorMessage)
    {
        if (!IsHousingMode)
        {
            errorMessage = string.Empty;
            return true;
        }

        if (model is null || !AllowsKind(model.Kind))
        {
            errorMessage = "Housing mode only allows furniture objects.";
            return false;
        }

        if (model is not FurnitureModel furnitureModel
            || string.IsNullOrWhiteSpace(furnitureModel.SharedGroupPath))
        {
            errorMessage = "Housing mode requires a valid housing furniture .sgb path.";
            return false;
        }

        if (!AllowsFurniturePath(furnitureModel.SharedGroupPath))
        {
            errorMessage = Area == ObjectHousingArea.Indoor
                ? "Housing mode is set to indoor furniture only."
                : "Housing mode is set to outdoor furniture only.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }
}

/// <summary>
/// Applies housing mode object restrictions at creation, import, and mutation boundaries.
/// </summary>
internal interface IObjectHousingModePolicy
{
    /// <summary>
    /// Gets the current resolved housing mode state.
    /// </summary>
    /// <returns>the current mode, selected housing size, selected area, and resolved furniture limit.</returns>
    ObjectHousingModeState GetState();

    /// <summary>
    /// Checks whether an object kind is allowed by the current mode.
    /// </summary>
    /// <param name="kind">the object kind to check.</param>
    /// <returns>true when the kind can be used.</returns>
    bool AllowsKind(ObjectKind kind);

    /// <summary>
    /// Checks whether a furniture sgb path is allowed by the current mode.
    /// </summary>
    /// <param name="sharedGroupPath">the furniture sgb path.</param>
    /// <returns>true when the path can be used.</returns>
    bool AllowsFurniturePath(string sharedGroupPath);

    /// <summary>
    /// Validates one snapshot against current mode restrictions.
    /// </summary>
    /// <param name="snapshot">the snapshot to validate.</param>
    /// <param name="errorMessage">the rejection reason when validation fails.</param>
    /// <returns>true when the snapshot is allowed.</returns>
    bool TryValidateSnapshot(ObjectSnapshot snapshot, out string errorMessage);

    /// <summary>
    /// Validates a create request against current mode restrictions and the selected furniture limit.
    /// </summary>
    /// <param name="snapshot">the snapshot being created.</param>
    /// <param name="currentSnapshots">the current scene snapshots that count toward the limit.</param>
    /// <param name="errorMessage">the rejection reason when validation fails.</param>
    /// <returns>true when the create is allowed.</returns>
    bool TryValidateCreate(ObjectSnapshot snapshot, IReadOnlyList<ObjectSnapshot> currentSnapshots, out string errorMessage);

    /// <summary>
    /// Validates a complete layout snapshot list against current mode restrictions.
    /// </summary>
    /// <param name="snapshots">the layout snapshots to validate.</param>
    /// <param name="errorMessage">the rejection reason when validation fails.</param>
    /// <returns>true when the layout is allowed.</returns>
    bool TryValidateLayout(IReadOnlyList<ObjectSnapshot> snapshots, out string errorMessage);
}

internal sealed class ObjectHousingModePolicy(IIntonerConfigurationService configurationService) : IObjectHousingModePolicy
{
    public ObjectHousingModeState GetState()
    {
        HousingModeConfiguration configuration = configurationService.Current.HousingMode;
        return new ObjectHousingModeState(
            configuration.Mode,
            configuration.Size,
            configuration.Area,
            ResolveFurnitureLimit(configuration.Size, configuration.Area));
    }

    public bool AllowsKind(ObjectKind kind)
        => GetState().AllowsKind(kind);

    public bool AllowsFurniturePath(string sharedGroupPath)
        => GetState().AllowsFurniturePath(sharedGroupPath);

    public bool TryValidateSnapshot(ObjectSnapshot snapshot, out string errorMessage)
        => GetState().TryValidateModel(snapshot.Model, out errorMessage);

    public bool TryValidateCreate(ObjectSnapshot snapshot, IReadOnlyList<ObjectSnapshot> currentSnapshots, out string errorMessage)
    {
        ObjectHousingModeState state = GetState();

        if (!state.TryValidateModel(snapshot.Model, out errorMessage))
        {
            return false;
        }

        if (!state.IsHousingMode)
        {
            return true;
        }

        int currentFurnitureCount = HousingFurnitureCounter.CountAndContains(currentSnapshots, snapshot.Id, out bool snapshotAlreadyCounted);
        int additionalCount = snapshotAlreadyCounted ? 0 : 1;

        if (!state.AllowsFurnitureCount(currentFurnitureCount, additionalCount))
        {
            errorMessage = $"Housing mode furniture limit reached ({state.FurnitureLimit}).";
            return false;
        }

        return true;
    }

    public bool TryValidateLayout(IReadOnlyList<ObjectSnapshot> snapshots, out string errorMessage)
    {
        ObjectHousingModeState state = GetState();

        if (!state.IsHousingMode)
        {
            errorMessage = string.Empty;
            return true;
        }

        foreach (ObjectSnapshot snapshot in snapshots)
        {
            if (!state.TryValidateModel(snapshot.Model, out errorMessage))
            {
                return false;
            }
        }

        int furnitureCount = HousingFurnitureCounter.Count(snapshots);

        if (!state.AllowsFurnitureCount(furnitureCount))
        {
            errorMessage = $"Housing mode layout exceeds the selected furniture limit ({furnitureCount}/{state.FurnitureLimit}).";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static int ResolveFurnitureLimit(ObjectHousingSize size, ObjectHousingArea area)
    {
        if (size == ObjectHousingSize.Apartment)
        {
            return 150;
        }

        return area switch
        {
            ObjectHousingArea.Outdoor => size switch
            {
                ObjectHousingSize.Small     => 40,
                ObjectHousingSize.Medium    => 60,
                ObjectHousingSize.Large     => 80,
                ObjectHousingSize.Apartment => 150,
                _                           => throw new InvalidDataException($"unsupported object housing size '{size}'"),
            },
            ObjectHousingArea.Indoor => size switch
            {
                ObjectHousingSize.Apartment => 150,
                ObjectHousingSize.Small     => 300,
                ObjectHousingSize.Medium    => 450,
                ObjectHousingSize.Large     => 600,
                _                           => throw new InvalidDataException($"unsupported object housing size '{size}'"),
            },
            _ => throw new InvalidDataException($"unsupported object housing area '{area}'"),
        };
    }
}

