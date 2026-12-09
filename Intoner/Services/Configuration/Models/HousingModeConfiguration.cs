namespace Intoner.Services.Configuration;

internal enum ObjectWorkspaceMode
{
    Normal,
    Housing,
}

internal enum ObjectHousingSize
{
    Apartment,
    Small,
    Medium,
    Large,
}

internal enum ObjectHousingArea
{
    Indoor,
    Outdoor,
}

internal sealed class HousingModeConfiguration
{
    public required ObjectWorkspaceMode Mode { get; set; }
    public required ObjectHousingSize Size { get; set; }
    public required ObjectHousingArea Area { get; set; }
    public bool UseFurnitureOrigin { get; set; } = true;
    public bool UseFurnitureOriginInNormalMode { get; set; }

    internal bool ActiveFurnitureOrigin
    {
        get => Mode == ObjectWorkspaceMode.Housing ? UseFurnitureOrigin : UseFurnitureOriginInNormalMode;
        set
        {
            if (Mode == ObjectWorkspaceMode.Housing)
                UseFurnitureOrigin = value;
            else
                UseFurnitureOriginInNormalMode = value;
        }
    }

    public static HousingModeConfiguration CreateDefault()
        => new()
        {
            Mode = ObjectWorkspaceMode.Normal,
            Size = ObjectHousingSize.Small,
            Area = ObjectHousingArea.Indoor,
        };

    public HousingModeConfiguration Copy()
        => new()
        {
            Mode = Mode,
            Size = Size,
            Area = Area,
            UseFurnitureOrigin = UseFurnitureOrigin,
            UseFurnitureOriginInNormalMode = UseFurnitureOriginInNormalMode,
        };
}

