using System.Numerics;
using SkiaSharp;

namespace SimFeed.Engine.Map;

/// <summary>The painted lines, stripes and numbers of runways, and the yellow lines of taxiways.</summary>
public static class AirportMarkings
{
    const float RunwayWidth = 45;
    static readonly SKColor White = new(222, 222, 218), Yellow = new(196, 168, 62);

    public static void Draw(SKCanvas canvas, Dictionary<string, List<MapFeature>> map, MapArea area, int size, float perMeter)
    {
        if (!map.TryGetValue("aeroway", out var features)) return;
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        if (perMeter > 1)
        {
            line.Color = Yellow;
            line.StrokeWidth = Math.Max(0.3f * perMeter, 0.7f);
            foreach (var f in features)
            {
                if (f.Kind != GeometryKind.Line || f.Text("class") != "taxiway") continue;
                using var path = GroundPainter.ToPath(f, area, size, close: false);
                canvas.DrawPath(path, line);
            }
        }
        var runways = features.Where(f => f.Kind == GeometryKind.Line && f.Text("class") == "runway").ToList();
        // A runway can be in several pieces, so an end that touches another piece is not the end of the runway.
        var ends = runways.SelectMany(f => f.Parts).Where(p => p.Length > 1).SelectMany(p => new[] { p[0], p[^1] }).ToList();
        foreach (var f in runways)
            foreach (var part in f.Parts)
            {
                if (part.Length < 2) continue;
                Vector2 a = area.ToTile(part[0]) * size, b = area.ToTile(part[^1]) * size;
                var length = Vector2.Distance(a, b) / perMeter;
                if (length < 60) continue;
                bool startsHere = IsEnd(part[0]), endsHere = IsEnd(part[^1]);
                canvas.Save();
                // From here on in metres: Y runs along the runway from its start, X to the right of it.
                canvas.Translate(a.X, a.Y);
                canvas.RotateRadians(MathF.Atan2(b.Y - a.Y, b.X - a.X) - MathF.PI / 2);
                canvas.Scale(perMeter);
                line.Color = White;
                line.StrokeWidth = 0.9f;
                foreach (var x in new[] { -RunwayWidth / 2 + 1.2f, RunwayWidth / 2 - 1.2f }) canvas.DrawLine(x, 0, x, length, line);
                using (var dashes = SKPathEffect.CreateDash([30, 20], 0))
                {
                    line.PathEffect = dashes;
                    canvas.DrawLine(0, startsHere ? 80 : 0, 0, length - (endsHere ? 80 : 0), line);
                    line.PathEffect = null;
                }
                var heading = (MathF.Atan2(b.X - a.X, a.Y - b.Y) * 180 / MathF.PI + 360) % 360;
                if (startsHere) End(canvas, f.Text("ref"), heading, length);
                canvas.Translate(0, length);
                canvas.RotateDegrees(180);
                if (endsHere) End(canvas, f.Text("ref"), (heading + 180) % 360, length);
                canvas.Restore();
            }

        bool IsEnd(Vector2 p) => p is { X: > 0 and < 1, Y: > 0 and < 1 } && ends.Count(e => Vector2.DistanceSquared(e, p) < 1e-6f) == 1;
    }

    /// <summary>The stripes, the name and the aiming point that a landing pilot sees first.</summary>
    static void End(SKCanvas canvas, string names, float heading, float length)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = White };
        for (var i = 0; i < 6; i++)
            foreach (var side in new[] { -1, 1 })
                canvas.DrawRect(side * (2.7f + i * 3.4f) - 0.9f, 6, 1.8f, 30, paint);
        if (length > 900)
            foreach (var side in new[] { -1, 1 }) canvas.DrawRect(side * 11 - 3, 300, 6, 45, paint);
        if (NameFor(names, heading) is not { } name) return;
        using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 12);
        canvas.Save();
        // Numbers are read by someone who looks along the runway, so their top is away from the end.
        canvas.Translate(0, 46);
        canvas.Scale(-1, -1);
        var number = name.TrimEnd('L', 'C', 'R');
        if (number.Length < name.Length)
        {
            canvas.DrawText(name[number.Length..], 0, 0, SKTextAlign.Center, font, paint);
            canvas.Translate(0, -14);
        }
        canvas.DrawText(number, 0, 0, SKTextAlign.Center, font, paint);
        canvas.Restore();
    }

    /// <summary>"08L/26R" names both directions. The one that fits the heading is wanted.</summary>
    public static string? NameFor(string names, float heading)
    {
        string? best = null;
        var closest = 45f;
        foreach (var name in names.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(name.TrimEnd('L', 'C', 'R'), out var tens)) continue;
            var off = Math.Abs((tens * 10 - heading + 540) % 360 - 180);
            if (off < closest) (closest, best) = (off, name);
        }
        return best;
    }
}
