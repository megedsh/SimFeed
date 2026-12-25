using SkiaSharp;

namespace SimFeed.Engine.Scene;

/// <summary>Colours for buildings: the ones from the map, or a likely one for the height.</summary>
public static class BuildingColors
{
    static readonly SKColor[] Low = [new(204, 199, 190), new(198, 186, 166), new(186, 160, 140), new(212, 206, 196), new(176, 168, 158), new(190, 178, 160)];
    static readonly SKColor[] High = [new(178, 184, 188), new(150, 164, 176), new(192, 184, 172), new(132, 146, 156), new(168, 156, 144), new(200, 198, 192)];

    public static (uint Wall, uint Foundation, uint Roof) For(string named, float height, int corners)
    {
        // Steady, so that a building keeps its colour when a finer tile replaces a coarse one.
        var pick = (int)MathF.Round(height * 7) + corners * 3;
        var c = Parse(named) ?? (height > 45 ? High : Low)[Math.Abs(pick % 6)];   // some heights in the map are negative
        return (Shaded(c, 1), Shaded(c, 0.72f), Shaded(Mix(c, new(160, 157, 152), 0.65f), 1));
    }

    /// <summary>"#c0bab2" or a web colour name such as "white". Toned down, because real walls are never pure white or red.</summary>
    public static SKColor? Parse(string text)
    {
        if (text.Length == 0) return null;
        if (!SKColor.TryParse(text, out var c))
        {
            var named = System.Drawing.Color.FromName(text);
            if (!named.IsKnownColor || named.IsSystemColor || named.A < 255) return null;
            c = new(named.R, named.G, named.B);
        }
        var grey = (byte)(c.Red * 0.3f + c.Green * 0.59f + c.Blue * 0.11f);
        return Mix(Mix(c, new(grey, grey, grey), 0.45f), new(170, 167, 162), 0.3f);
    }

    static SKColor Mix(SKColor a, SKColor b, float t) =>
        new((byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t), (byte)(a.Blue + (b.Blue - a.Blue) * t));

    static uint Shaded(SKColor c, float light) => Vertex.Rgb((int)(c.Red * light), (int)(c.Green * light), (int)(c.Blue * light));
}
