using System.Numerics;
using SimFeed.Engine.Scene;

namespace SimFeed.Engine.Rendering;

/// <summary>A Boeing 737-800 in plain white, with the entity's colour on the fin and the winglets.</summary>
static partial class EntityModels
{
    static readonly Vector3 JetSize = new(39.5f, 35.8f, 12.5f);

    static void Jet(MeshData m)
    {
        const int around = 32;
        var white = Fixed(232, 234, 236);
        uint grey = Fixed(176, 180, 184), metal = Fixed(120, 122, 126);

        // The fuselage: how far forward, the height of its middle, half its width and half its height, in metres.
        (float X, float Z, float W, float H)[] hull =
        [
            (19.75f, 2.75f, .02f, .02f), (19.55f, 2.77f, .38f, .36f), (19.1f, 2.82f, .72f, .68f), (18.4f, 2.92f, 1.06f, 1.02f), (17.6f, 3.05f, 1.34f, 1.36f),
            (16.8f, 3.18f, 1.56f, 1.66f), (15.8f, 3.27f, 1.74f, 1.86f), (14.4f, 3.3f, 1.86f, 1.98f), (12.5f, 3.3f, 1.88f, 2.0f), (0, 3.3f, 1.88f, 2.0f), (-7.5f, 3.3f, 1.88f, 2.0f),
            (-10, 3.42f, 1.8f, 1.88f), (-12.5f, 3.68f, 1.56f, 1.6f), (-15, 3.98f, 1.18f, 1.22f), (-17.2f, 4.24f, .74f, .8f), (-18.6f, 4.4f, .4f, .46f), (-19, 4.44f, .24f, .28f),
        ];
        Loft(m, [.. hull.Select(r => Ring(around, a => new(r.X, MathF.Sin(a) * r.W, r.Z + MathF.Cos(a) * r.H)))], (row, side) =>
        {
            var up = Math.Min(side, around - 1 - side);   // 0 at the top, on both sides
            return row is 4 or 5 && up < 7 && up != 6 - (row - 4) ? row == 4 ? Glass : up is > 2 and < 6 ? Glass : white : white;
        });
        for (var x = 12.6f; x > -11; x -= .52f)
        {
            if (Math.Abs(x - .9f) < .3f) continue;   // between the emergency exits
            var tail = Math.Clamp((-x - 7.5f) / 2.5f, 0, 1) * .07f;
            foreach (var y in new[] { 1, -1 })
            {
                var wall = y * (1.875f - tail);
                Face(m, Glass, new(0, y, .15f), new(x - .12f, wall, 3.62f), new(x + .12f, wall, 3.62f), new(x + .12f, wall - y * .07f, 3.98f), new(x - .12f, wall - y * .07f, 3.98f));
            }
        }

        foreach (var y in new[] { 1, -1 })
        {
            // Wing, in sections from the root to the tip: leading edge, chord, thickness.
            Loft(m, [Section(5.6f, 1.2f, 2.15f, 8.0f, 1.0f), Section(3.1f, 5.7f, 2.6f, 5.0f, .62f), Section(-3.0f, 16.9f, 3.75f, 1.7f, .2f)], (_, _) => grey);
            Accent(m, () => Loft(m, [Section(-3.0f, 16.9f, 3.75f, 1.7f, .2f), Section(-3.5f, 17.35f, 4.0f, 1.45f, .16f), Section(-4.6f, 17.88f, 6.1f, .6f, .07f)], (_, _) => Body()));
            Loft(m, [Section(-13.9f, .7f, 4.55f, 3.9f, .4f), Section(-17.4f, 7.15f, 5.35f, 1.4f, .13f)], (_, _) => grey);

            // Engine: the cowling, its dark inlet, the exhaust and the pylon.
            Vector3 middle = new(0, y * 4.85f, 1.62f);
            Vector3[] Hoop(float x, float r) => Ring(24, a => middle + new Vector3(x, MathF.Sin(a) * r, MathF.Max(MathF.Cos(a), -.92f) * r));
            Accent(m, () => Warm(m, Heat.Running, () => Loft(m, [Hoop(6.75f, .84f), Hoop(6.95f, .93f), Hoop(6.8f, 1.03f), Hoop(5.9f, 1.13f), Hoop(4.6f, 1.1f), Hoop(3.1f, .84f)], (row, _) => row < 2 ? metal : white)));
            Loft(m, [Hoop(6.75f, .84f), Hoop(6.2f, .8f), Hoop(6.19f, .01f)], (_, _) => Dark);
            Warm(m, Heat.Engine, () => Loft(m, [Hoop(3.1f, .84f), Hoop(3.12f, .55f), Hoop(2.3f, .4f), Hoop(2.29f, .01f)], (_, _) => metal));
            Loft(m, [Rib(5.7f, 2.6f, 3.2f, .16f, y * 4.85f), Rib(4.3f, 3.0f, 3.6f, .16f, y * 4.85f)], (_, _) => grey);

            Leg(new(-1.3f, y * 2.86f, 0), .56f, 2.1f);

            // An aerofoil across the wing, as a ring of points. Y grows outwards.
            Vector3[] Section(float front, float out_, float z, float chord, float thickness) => Ring(20, a =>
            {
                var along = (1 - MathF.Cos(a)) / 2;
                var thick = MathF.Sin(a) * thickness * .5f * MathF.Sqrt(along) * (1 - along) * 2.6f;
                return new(front - along * chord, y * out_, z + thick);
            });
        }
        Leg(new(14.2f, 0, 0), .35f, 1.7f);

        // The fin stands on the tail.
        Accent(m, () => Loft(m, [Fin(-10.6f, 5.15f, 7.6f, .5f), Fin(-13.4f, 6.3f, 5.3f, .42f), Fin(-17.1f, 12.5f, 2.15f, .16f)], (_, _) => Body()));

        // From metres to a model that is one metre long, wide and high. The shader stretches it again.
        for (var i = 0; i < m.Vertices.Count; i++)
        {
            var v = m.Vertices[i];
            m.Vertices[i] = v with { Position = v.Position / JetSize, Normal = Vector3.Normalize(v.Normal * JetSize) };
        }

        Vector3[] Fin(float front, float z, float chord, float thickness) => Ring(20, a =>
        {
            var along = (1 - MathF.Cos(a)) / 2;
            return new(front - along * chord, MathF.Sin(a) * thickness * .5f * MathF.Sqrt(along) * (1 - along) * 2.6f, z);
        });
        static Vector3[] Rib(float x, float low, float high, float half, float y) => [new(x, y - half, low), new(x, y + half, low), new(x - 2.2f, y + half, high), new(x - 2.2f, y - half, high)];
        void Leg(Vector3 at, float radius, float height)
        {
            Box(m, at + new Vector3(0, 0, (radius + height) / 2), new(.18f, .18f, height - radius), grey);
            foreach (var side in new[] { -.32f, .32f })
            {
                Vector3[] Tyre(float offset) => Ring(16, a => at + new Vector3(MathF.Sin(a) * radius, side + offset, radius + MathF.Cos(a) * radius));
                Vector3[] Hub(float offset) => Ring(16, _ => at + new Vector3(0, side + offset, radius));
                Warm(m, Heat.Running, () => Loft(m, [Hub(-.14f), Tyre(-.14f), Tyre(.14f), Hub(.14f)], (_, _) => Dark, smooth: false));
            }
        }
    }

    static Vector3[] Ring(int points, Func<float, Vector3> at) => [.. Enumerable.Range(0, points).Select(i => at(i * MathF.Tau / points))];

    /// <summary>A skin over rings of points. The colour depends on the row and on the place around it.</summary>
    static void Loft(MeshData m, Vector3[][] rings, Func<int, int, uint> color, bool smooth = true)
    {
        int rows = rings.Length, n = rings[0].Length;
        var centers = rings.Select(r => r.Aggregate(Vector3.Zero, (a, b) => a + b) / n).ToArray();
        var normals = new Vector3[rows, n];
        var faces = new Vector3[rows - 1, n];
        for (var r = 0; r < rows - 1; r++)
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                Vector3 a = rings[r][i], b = rings[r][j], c = rings[r + 1][j], d = rings[r + 1][i];
                var normal = Vector3.Cross(c - a, d - b);
                if (Vector3.Dot(normal, (a + b + c + d) / 4 - (centers[r] + centers[r + 1]) / 2) < 0) normal = -normal;
                faces[r, i] = normal;
                foreach (var (y, x) in new[] { (r, i), (r, j), (r + 1, j), (r + 1, i) }) normals[y, x] += normal;
            }
        for (var r = 0; r < rows - 1; r++)
            for (var i = 0; i < n; i++)
            {
                if (faces[r, i].LengthSquared() < 1e-12f) continue;
                var start = (uint)m.Vertices.Count;
                var flat = Vector3.Normalize(faces[r, i]);
                foreach (var (y, x) in new[] { (r, i), (r, (i + 1) % n), (r + 1, (i + 1) % n), (r + 1, i) })
                {
                    var soft = normals[y, x].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[y, x]) : flat;
                    // Sharp edges, such as the rear edge of a wing, stay sharp.
                    m.Vertices.Add(new(rings[y][x], smooth && Vector3.Dot(soft, flat) > 0.5f ? soft : flat, default, color(r, i)));
                }
                m.Indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
            }
    }

}
