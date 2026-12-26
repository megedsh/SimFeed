using System.Numerics;
using SkiaSharp;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>Draws land cover, water and roads into the picture that lies on the terrain.</summary>
public static class GroundPainter
{
    static readonly SKColor Asphalt = new(98, 98, 101);
    static readonly SKColor Land = new(150, 156, 128);
    /// <summary>Half transparent marks water for the renderer, which mirrors the sky in it.</summary>
    static readonly SKColor Water = new(78, 104, 120, 128);

    public static SKBitmap Paint(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, int size, bool markings, GroundColors? colors, float strength, BridgePlan? bridges = null)
    {
        var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(Land);
        using var paint = new SKPaint { IsAntialias = true };
        var perMeter = (float)(size / key.GroundSize);

        Fill("landcover", f => f.Text("class") switch
        {
            "wood" => new(94, 114, 82),
            "grass" => new(148, 162, 112),
            "farmland" => new(172, 168, 126),
            "sand" => new(206, 194, 158),
            "rock" => new(150, 146, 138),
            "ice" => new(230, 236, 240),
            "wetland" => new(124, 142, 118),
            _ => null,
        });
        Fill("landuse", f => f.Text("class") switch
        {
            "residential" or "suburb" or "neighbourhood" => new(166, 164, 150),
            "industrial" or "commercial" or "retail" or "suburb" or "quarter" or
            "neighbourhood" or "railway" or "garages" => new(160, 157, 152),
            "cemetery" => new(138, 152, 116),
            "pitch" or "playground" or "stadium" or "track" => new(136, 160, 110),
            "quarry" => new(170, 162, 148),
            _ => null,
        });
        // Between the runways of an airport is mostly grass.
        Fill("aeroway", f => f.Text("class") == "aerodrome" ? new(146, 156, 114) : null);
        colors?.Tint(bitmap, canvas, strength);

        // A map tile of a large area has no plan for its bridges. There, the water hides what is drawn as a bridge far away.
        if (bridges is null)
            foreach (var pass in new[] { 0, 1, 2 }) Lines("transportation", f => IsBridge(f) && Pass(f) == pass ? RoadWidth(f) : 0, RoadColor);
        Fill("water", f => f.Text("brunnel") == "tunnel" ? null : Water);
        Fill("aeroway", f => f.Text("class") switch
        {
            "aerodrome" or "heliport" => null,
            "runway" or "taxiway" => Asphalt,
            _ => new(150, 149, 145),
        });

        Lines("waterway", f => f.Text("brunnel") == "tunnel" ? 0 : f.Text("class") switch { "river" => 12, "canal" => 6, _ => 2 }, _ => Water);
        Lines("aeroway", f => f.Text("class") switch { "runway" => 45, "taxiway" => 15, _ => 0 }, _ => Asphalt);
        if (markings && perMeter > 0.4f) AirportMarkings.Draw(canvas, map, area, size, perMeter);
        // Small roads first, so that main roads stay whole at junctions.
        // Close up, a road also has a lighter shoulder.
        if (perMeter > 0.8f) Lines("transportation", f => IsPaved(f) && OnGround(f) ? RoadWidth(f) + 1.2f : 0, _ => new(140, 138, 130));
        foreach (var pass in new[] { 0, 1, 2 })
            Lines("transportation", f => Pass(f) == pass && OnGround(f) ? RoadWidth(f) : 0, RoadColor);
        if (markings && perMeter > 1.5f) Markings();
        canvas.Flush();
        return bitmap;

        bool OnGround(MapFeature f) => bridges is not null || !IsBridge(f);

        void Fill(string layer, Func<MapFeature, SKColor?> color)
        {
            if (!map.TryGetValue(layer, out var features)) return;
            paint.Style = SKPaintStyle.Fill;
            foreach (var f in features)
            {
                if (f.Kind != GeometryKind.Polygon || color(f) is not { } c) continue;
                paint.Color = c;
                paint.BlendMode = c.Alpha < 255 ? SKBlendMode.Src : SKBlendMode.SrcOver;
                using var path = ToPath(f, area, size, close: true);
                canvas.DrawPath(path, paint);
            }
        }

        void Lines(string layer, Func<MapFeature, float> meters, Func<MapFeature, SKColor> color)
        {
            if (!map.TryGetValue(layer, out var features)) return;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeCap = SKStrokeCap.Round;
            paint.StrokeJoin = SKStrokeJoin.Round;
            foreach (var f in features)
            {
                if (f.Kind != GeometryKind.Line || meters(f) is not (> 0 and var width)) continue;
                paint.Color = color(f);
                paint.BlendMode = paint.Color.Alpha < 255 ? SKBlendMode.Src : SKBlendMode.SrcOver;
                paint.StrokeWidth = Math.Max(width * perMeter, 1);
                using var path = ToPath(f, area, size, close: false, bridges?.Raised);
                canvas.DrawPath(path, paint);
            }
        }

        void Markings()
        {
            if (!map.TryGetValue("transportation", out var roads)) return;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeCap = SKStrokeCap.Butt;
            paint.StrokeWidth = 0.18f * perMeter;
            paint.Color = new(196, 196, 192);
            using var dashes = SKPathEffect.CreateDash([4 * perMeter, 6 * perMeter], 0);
            paint.PathEffect = dashes;
            foreach (var f in roads)
            {
                if (f.Kind != GeometryKind.Line || !HasCenterLine(f)) continue;
                using var path = ToPath(f, area, size, close: false, bridges?.Raised);
                canvas.DrawPath(path, paint);
            }
            paint.PathEffect = null;
        }
    }

    /// <summary>Roads that are wide enough for a line in the middle.</summary>
    internal static bool HasCenterLine(MapFeature f) => IsPaved(f) && RoadWidth(f) >= 8 && !f.Flag("ramp") && !f.Flag("oneway");

    static bool IsPaved(MapFeature f) => f.Text("class") is not ("track" or "path" or "rail" or "") && RoadWidth(f) > 0;

    static int Pass(MapFeature f) => f.Text("class") switch
    {
        "motorway" or "trunk" or "primary" => 2,
        "secondary" or "tertiary" or "minor" or "service" or "rail" => 1,
        _ => 0,
    };

    internal static float RoadWidth(MapFeature f) => f.Text("brunnel") == "tunnel" ? 0 : f.Text("class") switch
    {
        "motorway" => f.Flag("ramp") ? 6 : 12,
        "trunk" => f.Flag("ramp") ? 6 : 11,
        "primary" => 10,
        "secondary" => 9,
        "tertiary" => 8,
        "minor" or "busway" => 6,
        "service" => 4,
        "track" => 3,
        "path" => 2,
        "rail" => 3,
        _ => 0,
    };

    static bool IsBridge(MapFeature f) => f.Text("brunnel") == "bridge";

    /// <summary>The same as on the ground, so that a road goes on over a bridge.</summary>
    internal static SKColor ColorOf(DeckKind kind) => kind switch { DeckKind.Path or DeckKind.Steps => new(176, 168, 152), DeckKind.Rail => new(122, 114, 108), _ => new(104, 104, 107) };

    static SKColor RoadColor(MapFeature f) => f.Text("class") switch
    {
        "track" => new(158, 146, 122),
        "path" => new(176, 168, 152),
        "rail" => new(122, 114, 108),
        _ => new(104, 104, 107),
    };

    static bool Touches(Vector2[] ring, MapArea area, float margin)
    {
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var p in ring) (low, high) = (Vector2.Min(low, p), Vector2.Max(high, p));
        (low, high) = (area.ToTile(low), area.ToTile(high));
        return high.X > -margin && high.Y > -margin && low.X < 1 + margin && low.Y < 1 + margin;
    }

    internal static SKPath ToPath(MapFeature f, MapArea area, float size, bool close, IReadOnlySet<ShapeId>? without = null)
    {
        using var b = new SKPathBuilder { FillType = SKPathFillType.EvenOdd };
        foreach (var part in f.Parts)
        {
            if (without?.Contains(ShapeId.Of(part)) == true) continue;
            for (var i = 0; i < part.Length; i++)
            {
                var p = area.ToTile(part[i]) * size;
                if (i == 0) b.MoveTo(p.X, p.Y);
                else b.LineTo(p.X, p.Y);
            }
            if (close) b.Close();
        }
        return b.Detach();
    }

    /// <summary>How likely a tree is at each place, 0 to 255. Roads, water and buildings are kept free.</summary>
    public static byte[] TreeMask(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, int size)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        var perMeter = (float)(size / key.GroundSize);
        Draw("landuse", f => f.Text("class") switch { "residential" or "suburb" or "neighbourhood" => 14, "cemetery" => 30, _ => 0 });
        Draw("landcover", f => (f.Text("class"), f.Text("subclass")) switch
        {
            ("wood", _) => 215,
            ("grass", "park" or "garden" or "village_green") => 28,
            ("wetland", _) => 10,
            ("sand" or "rock" or "ice", _) => 0,   // also in a district, such as the desert around the pyramids of Giza
            _ => null,
        });
        Draw("landuse", f => f.Text("class") is "pitch" or "playground" or "stadium" or "track" or "quarry" ? 0 : null);
        Draw("water", _ => 0, margin: 3);
        Draw("aeroway", _ => 0, margin: 20);
        Draw("building", _ => 0, margin: 3);
        Draw("waterway", _ => 0, width: _ => 6);
        Draw("transportation", _ => 0, width: f => RoadWidth(f) is > 0 and var w ? w + 5 : 0);
        canvas.Flush();
        var pixels = bitmap.GetPixelSpan();
        var mask = new byte[size * size];
        for (var i = 0; i < mask.Length; i++) mask[i] = pixels[i * 4];
        return mask;

        void Draw(string layer, Func<MapFeature, int?> value, float margin = 0, Func<MapFeature, float>? width = null)
        {
            if (!map.TryGetValue(layer, out var features)) return;
            foreach (var f in features)
            {
                if (value(f) is not { } v) continue;
                var meters = f.Kind == GeometryKind.Line ? width?.Invoke(f) ?? 0 : margin * 2;
                if (f.Kind != GeometryKind.Polygon && (f.Kind != GeometryKind.Line || meters <= 0)) continue;
                paint.Color = new((byte)v, (byte)v, (byte)v);
                paint.Style = f.Kind == GeometryKind.Line ? SKPaintStyle.Stroke : margin > 0 ? SKPaintStyle.StrokeAndFill : SKPaintStyle.Fill;
                paint.StrokeWidth = meters * perMeter;
                using var path = ToPath(f, area, size, close: f.Kind == GeometryKind.Polygon);
                canvas.DrawPath(path, paint);
            }
        }
    }

    /// <summary>Which of the elevation points lie in the sea. Elevation data often has the sea floor there.</summary>
    public static byte[]? SeaMask(Dictionary<string, List<MapFeature>> map, MapArea area, int cells) =>
        PointMask(map, "water", f => f.Text("class") == "ocean", area, cells);

    /// <summary>
    /// How far beyond its shore the ground is level with the water. Where the points are far apart, this has to be further,
    /// or a point on land pulls the ground up well out into the water.
    /// </summary>
    static float ShoreReach(TileKey key, int cells) => Math.Max(25, (float)(key.GroundSize / cells) + 15);

    /// <summary>Which of the elevation points lie in open water. The banks close to it count partly.</summary>
    public static byte[]? WaterMask(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, int cells) =>
        PointMask(map, "water", f => f.Text("class") != "swimming_pool" && f.Text("brunnel") != "tunnel", area, cells, (float)(cells / key.GroundSize), ShoreReach(key, cells), 10);

    /// <summary>Like the water mask, but only rivers and the sea.</summary>
    public static byte[]? RiverMask(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, int cells) =>
        PointMask(map, "water", f => f.Text("class") is "river" or "ocean" && f.Text("brunnel") != "tunnel", area, cells, (float)(cells / key.GroundSize), ShoreReach(key, cells), 10);

    /// <summary>Metres.</summary>
    public const int TowerHeight = 25;

    /// <summary>Whether a map tile, without its neighbours, has many towers.</summary>
    public static bool HasTowers(Dictionary<string, List<MapFeature>> map) =>
        map.GetValueOrDefault("building")?.Count(f => f.Number("render_height") >= TowerHeight) > 20;

    /// <summary>Metres around a map tile with many towers in which it counts less and less.</summary>
    const float TowersReach = 200;

    /// <summary>
    /// How much each of the elevation points is in a built-up place. Elevation data often shows buildings as hills, also
    /// those that the map does not have, or that are gone since. So whole districts count, not only mapped buildings.
    /// The map tiles with many towers are given by where they are from the one of the area, which is 0, 0.
    /// </summary>
    public static byte[]? BuiltMask(Dictionary<string, List<MapFeature>> map, IReadOnlyList<Vector2> withTowers, TileKey key, MapArea area, int cells)
    {
        // Between towers, everything counts: there, a small hill is more often something that was built.
        // It depends only on the place, or the grounds of two tiles do not meet at their border.
        var towers = withTowers.Count == 0 ? null : new byte[(cells + 3) * (cells + 3)];
        for (var i = 0; i < towers?.Length; i++)
        {
            var p = (new Vector2(i % (cells + 3) - 1, i / (cells + 3) - 1) / cells + area.Offset) / area.Scale;
            var away = withTowers.Min(t => Vector2.Distance(p, Vector2.Clamp(p, t, t + Vector2.One))) * (float)area.Tile.GroundSize;
            var share = Math.Clamp(1 - away / TowersReach, 0, 1);
            towers[i] = (byte)(255 * share * share * (3 - 2 * share) + 0.5f);
        }
        if (withTowers.Contains(Vector2.Zero)) return towers;
        var perMeter = (float)(cells / key.GroundSize);
        var buildings = PointMask(map, "building", f => f.Number("render_height") >= 6, area, cells, perMeter, 40, 25);
        var districts = PointMask(map, "landuse", f => f.Text("class") is "residential" or "commercial" or "retail" or "industrial" or "railway" or "school" or "university" or "college" or "hospital" or "bus_station" or "stadium" or "garages", area, cells, perMeter, 20, 60);
        var built = buildings is null || districts is null ? buildings ?? districts : Highest(buildings, districts);
        var airfields = AirfieldMask(map, key, area, cells);
        built = built is null || airfields is null ? built ?? airfields : Highest(built, airfields);
        return built is null || towers is null ? built ?? towers : Highest(built, towers);
    }

    /// <summary>Airports are level ground too, also the grass between their runways.</summary>
    static byte[]? AirfieldMask(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, int cells) =>
        PointMask(map, "aeroway", _ => true, area, cells, (float)(cells / key.GroundSize), 20, 60);

    static byte[] Highest(byte[] a, byte[] b)
    {
        for (var i = 0; i < a.Length; i++) a[i] = Math.Max(a[i], b[i]);
        return a;
    }

    /// <summary>Parks and woods, which in a city are often on real hills.</summary>
    public static byte[]? ParkMask(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, int cells)
    {
        // Soft over a wide edge, so that a small patch of grass between houses hardly counts.
        var parks = PointMask(map, "landcover", f => f.Text("class") is "grass" or "wood", area, cells, (float)(cells / key.GroundSize), 0, 60);
        if (parks is not null && AirfieldMask(map, key, area, cells) is { } airfields)
            for (var i = 0; i < parks.Length; i++) parks[i] = (byte)Math.Max(parks[i] - airfields[i], 0);
        return parks;
    }

    /// <summary>One value for each corner of the cells, and for one more ring around them.</summary>
    static byte[]? PointMask(Dictionary<string, List<MapFeature>> map, string layer, Func<MapFeature, bool> use, MapArea area, int cells, float perMeter = 0, float margin = 0, float blurred = 0)
    {
        var features = map.GetValueOrDefault(layer)?.Where(f => f.Kind == GeometryKind.Polygon && use(f)).ToList();
        if (features is null or { Count: 0 }) return null;
        var size = cells + 3;
        if (blurred * perMeter > 4.5f)
        {
            // A wide blur has no fine detail, so it is drawn small and read back evenly.
            var few = Math.Max((int)Math.Ceiling(cells * 4 / (blurred * perMeter)), 4);
            if (few < cells)
            {
                var small = PointMask(map, layer, use, area, few, perMeter * few / cells, margin, blurred);
                if (small is null) return null;
                var wide = few + 3;
                var big = new byte[size * size];
                for (var y = 0; y < size; y++)
                    for (var x = 0; x < size; x++)
                    {
                        float a = (x - 1) * (float)few / cells + 1, b = (y - 1) * (float)few / cells + 1;
                        int i = (int)a, j = (int)b;
                        a -= i; b -= j;
                        var n = j * wide + i;
                        big[y * size + x] = (byte)((small[n] * (1 - a) + small[n + 1] * a) * (1 - b) + (small[n + wide] * (1 - a) + small[n + wide + 1] * a) * b + 0.5f);
                    }
                return big;
            }
        }
        using var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { Color = SKColors.White };
        if (perMeter > 0)
        {
            // Wide, soft edges, so that the ground does not step.
            var wider = Math.Max(margin * perMeter, 0.7f);
            using var dilate = SKImageFilter.CreateDilate(wider, wider);
            using var blur = SKImageFilter.CreateBlur(blurred * perMeter, blurred * perMeter, dilate);
            using var soft = new SKPaint { ImageFilter = blur };
            canvas.SaveLayer(soft);
        }
        canvas.Translate(1.5f, 1.5f);
        var near = 0.1f + (margin + 3 * blurred) * perMeter / cells;
        foreach (var f in features)
        {
            if (!f.Parts.Any(p => Touches(p, area, near))) continue;
            using var path = ToPath(f, area, cells, close: true);
            canvas.DrawPath(path, paint);
        }
        if (perMeter > 0) canvas.Restore();
        canvas.Flush();
        var pixels = bitmap.GetPixelSpan();
        var mask = new byte[size * size];
        for (var i = 0; i < mask.Length; i++) mask[i] = pixels[i * 4];
        return mask;
    }
}
