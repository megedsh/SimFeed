using SimFeed.Engine.Map;

namespace SimFeed.Engine.Scene;

/// <summary>
/// How the walls of a building look. The numbers are the rows of the table in Shaders.cs. From Store on, there is nothing
/// below the ground floor.
/// </summary>
public enum WindowStyle
{
    /// <summary>Single windows in regular rows.</summary>
    Rows,
    /// <summary>Few small ones, with some left out.</summary>
    House,
    /// <summary>Rows, and balconies in every third column.</summary>
    Balconies,
    /// <summary>A strip of glass along each floor.</summary>
    Bands,
    /// <summary>Glass from the bottom to the top, between pillars.</summary>
    Strips,
    /// <summary>Glass on the ground floor and plain walls above it.</summary>
    Store,
    /// <summary>One low strip below the roof.</summary>
    Hall,
    /// <summary>Tall, narrow and round at the top.</summary>
    Church,
    /// <summary>One open row between pillars, high up.</summary>
    Stadium,
    /// <summary>Open floors.</summary>
    Parking,
    None,
}

/// <summary>The windows of one building: their style, and whether the ground floor has shop windows instead.</summary>
public readonly record struct BuildingWindows(WindowStyle Style, bool Shops = false)
{
    /// <summary>Walls with windows have this colour alpha, plus the style, plus <see cref="ShopAlpha"/> with shops.</summary>
    public const uint FirstAlpha = 96, ShopAlpha = 16;
    public uint Alpha => FirstAlpha + (uint)Style + (Shops ? ShopAlpha : 0);

    /// <summary>Metres from the middle of one window to the next.</summary>
    public float Width => Style switch
    {
        WindowStyle.House => 4.2f, WindowStyle.Balconies => 3.6f, WindowStyle.Bands => 3, WindowStyle.Strips => 2.6f,
        WindowStyle.Hall => 6, WindowStyle.Church => 5.5f, WindowStyle.Stadium => 9, WindowStyle.Parking => 7, _ => 3.4f,
    };

    /// <summary>Metres from one row of windows to the next, so that whole rows fit on a wall of the given height.</summary>
    public float Floor(float wall)
    {
        var usual = Style switch
        {
            WindowStyle.Hall or WindowStyle.Stadium => wall,
            WindowStyle.Church => 26,
            WindowStyle.Bands or WindowStyle.Strips or WindowStyle.Store => 3.6f,
            _ => 3.1f,
        };
        return wall / MathF.Max(1, MathF.Round(wall / usual));
    }

    /// <summary>Glass that goes on around corners and curves, so that also a short piece of wall has some.</summary>
    public bool GoesOn => Style is WindowStyle.Bands or WindowStyle.Stadium or WindowStyle.Parking;

    /// <summary>Chooses by what the building is for, and by its size when that is not known.</summary>
    public static BuildingWindows For(in BuildingFacts b)
    {
        const float tower = 45;
        // Steady, so that a building keeps its windows when a finer tile replaces a coarse one.
        var pick = Math.Abs((int)MathF.Round(b.Height * 7) + b.Corners * 3) % 3;
        var tall = pick switch { 0 => WindowStyle.Bands, 1 => WindowStyle.Strips, _ => WindowStyle.Rows };
        var large = b.Area > 1500 && b.Height < 12;
        var style = b.Use switch
        {
            BuildingUse.Worship => WindowStyle.Church,
            BuildingUse.Stadium => WindowStyle.Stadium,
            BuildingUse.Parking => WindowStyle.Parking,
            BuildingUse.Bare => WindowStyle.None,
            BuildingUse.House => b.Height < 14 ? WindowStyle.House : WindowStyle.Rows,
            BuildingUse.Apartments => b.Height < 10 ? WindowStyle.House : WindowStyle.Balconies,
            BuildingUse.Shop => b.Height < 9 ? WindowStyle.Store : WindowStyle.Rows,
            BuildingUse.Industry when b.Height <= 20 => WindowStyle.Hall,
            BuildingUse.Industry when b.Area <= 400 => WindowStyle.None,   // chimneys and silos. Wider ones are offices, in towns
            _ when b.Height > tower && b.Area > 400 => tall,   // others are towers of town halls, castles and the like
            BuildingUse.Offices or BuildingUse.Industry => large ? WindowStyle.Hall : b.Height > 12 && pick > 0 ? WindowStyle.Bands : WindowStyle.Rows,
            BuildingUse.Public => WindowStyle.Rows,
            _ => large ? WindowStyle.Hall : b.Height < 10 ? WindowStyle.House : pick == 0 ? WindowStyle.Balconies : WindowStyle.Rows,
        };
        var shops = b.HasShops && style is not (WindowStyle.Church or WindowStyle.Stadium or WindowStyle.Parking or WindowStyle.None);
        return shops && style == WindowStyle.Hall ? new(WindowStyle.Store) : new(style, shops);
    }
}
