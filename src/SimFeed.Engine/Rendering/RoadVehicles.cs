using System.Numerics;
using SimFeed.Engine.Scene;

namespace SimFeed.Engine.Rendering;

/// <summary>The car and the truck. They are drawn in metres and then scaled to one metre each way, like the other models.</summary>
static partial class EntityModels
{
    static readonly Vector3 CarSize = new(4.5f, 1.8f, 1.5f), TruckSize = new(8.0f, 2.5f, 3.2f);
    static readonly uint Tyre = Fixed(28, 28, 30), Metal = Fixed(150, 152, 156), Lamp = Fixed(226, 228, 222), TailLamp = Fixed(150, 24, 22), Plate = Fixed(214, 214, 208);

    /// <summary>A slice across a body: how wide it is, and its lower and upper edge.</summary>
    readonly record struct Slice(float X, float HalfWidth, float Bottom, float Top, float Rounding = 0.08f);

    static void Car(MeshData m)
    {
        // From the front bumper to the rear one.
        Body(m, Body(),
            new(2.24f, .66f, .34f, .60f), new(2.17f, .78f, .26f, .68f), new(1.95f, .86f, .20f, .75f), new(1.40f, .89f, .18f, .84f),
            new(.95f, .90f, .18f, .91f), new(-.40f, .90f, .18f, .94f), new(-1.50f, .90f, .20f, .97f), new(-1.98f, .87f, .24f, .97f),
            new(-2.16f, .81f, .30f, .92f), new(-2.24f, .70f, .38f, .80f));

        // The cabin: a shell in the car's colour with the windows set on it.
        Vector3[] low = [new(1.05f, .80f, .88f), new(-1.92f, .78f, .94f)], high = [new(.28f, .60f, 1.47f), new(-1.30f, .59f, 1.47f)];
        Vector3 R(Vector3 p) => p with { Y = -p.Y };
        Panel(m, Body(), Vector3.UnitX, low[0], R(low[0]), R(high[0]), high[0]);
        Panel(m, Body(), -Vector3.UnitX, low[1], R(low[1]), R(high[1]), high[1]);
        Panel(m, Body(), Vector3.UnitY, low[0], low[1], high[1], high[0]);
        Panel(m, Body(), -Vector3.UnitY, R(low[0]), R(low[1]), R(high[1]), R(high[0]));
        var middle = new Vector3(-.5f, 0, 1.5f);
        foreach (var (a, b) in new[] { (high[0], R(high[0])), (R(high[0]), R(high[1])), (R(high[1]), high[1]), (high[1], high[0]) })
            Accent(m, () => Face(m, Body(), Vector3.UnitZ, a, b, middle));
        Panel(m, Glass, Vector3.UnitX, low[0], R(low[0]), R(high[0]), high[0], .06f, .94f, .10f, .93f);
        Panel(m, Glass, -Vector3.UnitX, low[1], R(low[1]), R(high[1]), high[1], .08f, .92f, .22f, .92f);
        foreach (var side in new[] { 1f, -1f })
        {
            Vector3 S(Vector3 p) => p with { Y = p.Y * side };
            Panel(m, Glass, new(0, side, 0), S(low[0]), S(low[1]), S(high[1]), S(high[0]), .10f, .49f, .14f, .90f);
            Panel(m, Glass, new(0, side, 0), S(low[0]), S(low[1]), S(high[1]), S(high[0]), .53f, .90f, .14f, .90f);
            Box(m, new(.70f, side * .92f, .97f), new(.12f, .24f, .13f), Body());                       // mirror
            Box(m, new(2.13f, side * .60f, .62f), new(.16f, .30f, .11f), Lamp);
            Box(m, new(-2.17f, side * .62f, .82f), new(.12f, .28f, .13f), TailLamp);
            foreach (var x in new[] { 1.38f, -1.34f }) Warm(m, Heat.Running, () => Wheel(m, x, side, .90f, .32f, .22f));
        }
        Warm(m, Heat.Engine, () =>
        {
            Box(m, new(2.20f, 0, .42f), new(.10f, 1.05f, .14f), Dark);                                 // grille
            Box(m, new(-2.21f, -.45f, .33f), new(.14f, .09f, .07f), Metal);                            // exhaust
        });
        Box(m, new(2.255f, 0, .42f), new(.02f, .46f, .10f), Plate);
        Box(m, new(-2.245f, 0, .62f), new(.02f, .46f, .10f), Plate);
        Scale(m, CarSize);
    }

    static void Truck(MeshData m)
    {
        Box(m, new(-.35f, 0, .82f), new(7.0f, .9f, .26f), Dark);                                       // frame
        Accent(m, () => Box(m, new(-1.10f, 0, 2.06f), new(5.75f, 2.44f, 2.20f), Body()));              // cargo box
        foreach (var x in new[] { -3.95f, 1.75f }) Accent(m, () => Box(m, new(x, 0, 2.06f), new(.06f, 2.48f, 2.24f), Body(222)));
        foreach (var side in new[] { 1f, -1f })
        {
            Box(m, new(-1.10f, side * 1.225f, 1.0f), new(5.72f, .05f, .10f), Metal);
            Box(m, new(-.55f, side * 1.12f, .66f), new(2.1f, .06f, .36f), Dark);                       // side guard
            Box(m, new(-3.96f, side * .98f, .84f), new(.08f, .36f, .14f), TailLamp);
            foreach (var x in new[] { 2.92f, -1.95f, -3.02f }) Warm(m, Heat.Running, () => Wheel(m, x, side, 1.20f, .48f, .32f));
        }
        Box(m, new(-3.99f, 0, 2.06f), new(.02f, .04f, 2.1f), Dark);                                    // gap between the doors
        Box(m, new(-3.97f, 0, .84f), new(.04f, .5f, .12f), Plate);

        Body(m, Body(),
            new(3.98f, 1.10f, .52f, 1.62f, .12f), new(3.92f, 1.18f, .46f, 1.70f, .12f), new(3.60f, 1.20f, .44f, 1.72f, .08f),
            new(2.25f, 1.20f, .60f, 1.72f, .08f), new(2.10f, 1.16f, .62f, 1.70f, .08f));
        Body(m, Body(),
            new(3.93f, 1.12f, 1.50f, 1.80f, .10f), new(3.72f, 1.12f, 1.50f, 2.62f, .14f), new(3.40f, 1.12f, 1.50f, 2.78f, .16f),
            new(2.20f, 1.12f, 1.50f, 2.86f, .16f), new(2.10f, 1.06f, 1.50f, 2.80f, .16f));
        Vector3 a = new(3.945f, 1.02f, 1.74f), b = new(3.745f, .98f, 2.56f);
        Panel(m, Glass, Vector3.UnitX, a, a with { Y = -a.Y }, b with { Y = -b.Y }, b);
        foreach (var side in new[] { 1f, -1f })
        {
            var y = side * 1.125f;
            Panel(m, Glass, new(0, side, 0), new(3.70f, y, 1.76f), new(2.62f, y, 1.76f), new(2.62f, y, 2.50f), new(3.58f, y, 2.50f));
            Box(m, new(3.74f, side * 1.34f, 2.16f), new(.10f, .20f, .50f), Dark);                      // mirror
            Box(m, new(3.96f, side * .90f, .84f), new(.08f, .34f, .18f), Lamp);
        }
        Warm(m, Heat.Engine, () =>
        {
            Box(m, new(3.97f, 0, 1.22f), new(.05f, 1.5f, .44f), Dark);                                 // grille
            Box(m, new(1.85f, -.55f, .62f), new(.55f, .22f, .22f), Metal);                             // exhaust
        });
        Box(m, new(3.98f, 0, .60f), new(.06f, 2.1f, .20f), Dark);
        Box(m, new(4.0f, 0, .60f), new(.03f, .5f, .11f), Plate);
        Scale(m, TruckSize);
    }

    /// <summary>A skin stretched over slices, with rounded edges and closed ends.</summary>
    static void Body(MeshData m, uint color, params Slice[] slices)
    {
        const int corner = 3;
        var rings = slices.Select(s =>
        {
            var ring = new List<Vector3>();
            var r = Math.Min(s.Rounding, (s.Top - s.Bottom) / 2.2f);
            foreach (var (y, z, start) in new[] { (1, 1, 0), (-1, 1, 1), (-1, -1, 2), (1, -1, 3) })
                for (var i = 0; i <= corner; i++)
                {
                    var (sin, cos) = MathF.SinCos((start + (float)i / corner) * MathF.PI / 2);
                    ring.Add(new(s.X, y * (s.HalfWidth - r) + cos * r, (z > 0 ? s.Top - r : s.Bottom + r) + sin * r));
                }
            return ring.ToArray();
        }).ToArray();
        for (var k = 0; k + 1 < rings.Length; k++)
        {
            Vector3 middle = (Middle(rings[k]) + Middle(rings[k + 1])) / 2;
            for (var i = 0; i < rings[k].Length; i++)
            {
                var j = (i + 1) % rings[k].Length;
                var outward = (rings[k][i] + rings[k][j] + rings[k + 1][i] + rings[k + 1][j]) / 4 - middle;
                Face(m, color, outward, rings[k][i], rings[k][j], rings[k + 1][j]);
                Face(m, color, outward, rings[k][i], rings[k + 1][j], rings[k + 1][i]);
            }
        }
        Face(m, color, Vector3.UnitX, rings[0]);
        Face(m, color, -Vector3.UnitX, rings[^1]);

        static Vector3 Middle(Vector3[] ring) => ring.Aggregate(Vector3.Zero, (a, b) => a + b) / ring.Length;
    }

    /// <summary>
    /// A part of the surface between four corners, a to b along the bottom and d to c along the top. A part that is
    /// smaller than the whole lies a little in front of it.
    /// </summary>
    static void Panel(MeshData m, uint color, Vector3 outward, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float left = 0, float right = 1, float low = 0, float high = 1)
    {
        var normal = Vector3.Normalize(Vector3.Cross(b - a, d - a));
        if (Vector3.Dot(normal, outward) < 0) normal = -normal;
        var front = color == Glass ? normal * 0.012f : default;
        Vector3 At(float u, float v) => Vector3.Lerp(Vector3.Lerp(a, b, u), Vector3.Lerp(d, c, u), v) + front;
        Face(m, color, outward, At(left, low), At(right, low), At(right, high), At(left, high));
    }

    static void Wheel(MeshData m, float x, float side, float outside, float radius, float width)
    {
        const int n = 20;
        var turn = new Vector3[n];
        for (var i = 0; i < n; i++)
        {
            var (s, c) = MathF.SinCos(i * MathF.Tau / n);
            turn[i] = new(c, 0, s);
        }
        var center = new Vector3(x, side * outside, radius);
        Vector3[] Ring(float r, float outwards) => [.. turn.Select(t => center + t * r + new Vector3(0, side * outwards, 0))];
        var outwardFace = new Vector3(0, side, 0);
        Face(m, Dark, outwardFace, Ring(radius * 1.16f, .004f));       // the dark wheel arch
        Face(m, Tyre, outwardFace, Ring(radius, .02f));
        Face(m, Metal, outwardFace, Ring(radius * .62f, .026f));
        Face(m, Dark, outwardFace, Ring(radius * .20f, .032f));
        Vector3[] rim = Ring(radius, .02f), inner = Ring(radius, -width);
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            Face(m, Tyre, turn[i] + turn[j], rim[i], rim[j], inner[j], inner[i]);
        }
    }

    static void Scale(MeshData m, Vector3 size)
    {
        for (var i = 0; i < m.Vertices.Count; i++) m.Vertices[i] = m.Vertices[i] with { Position = m.Vertices[i].Position / size };
    }

    /// <summary>Rounds the shading where faces meet at a small angle, and keeps real edges sharp.</summary>
    static void Smooth(MeshData m, Vector3 size)
    {
        var old = m.Vertices.ToArray();
        foreach (var group in Enumerable.Range(0, old.Length).GroupBy(i => (Rounded(old[i].Position * size), old[i].Color)))
        {
            var members = group.ToArray();
            foreach (var i in members)
            {
                var sum = members.Where(j => Vector3.Dot(old[i].Normal, old[j].Normal) > 0.72f).Aggregate(Vector3.Zero, (n, j) => n + old[j].Normal);
                // The shader expects normals of the stretched model.
                m.Vertices[i] = old[i] with { Normal = Vector3.Normalize(sum * size) };
            }
        }

        static (int, int, int) Rounded(Vector3 p) => ((int)MathF.Round(p.X * 500), (int)MathF.Round(p.Y * 500), (int)MathF.Round(p.Z * 500));
    }
}
