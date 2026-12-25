using System.Collections.Concurrent;
using System.Numerics;
using SimFeed.Contracts;
using SimFeed.Engine.Scene;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// The models of the entities, each one metre long, wide and high: X forward from -0.5 to 0.5, Y left, Z up from 0 to 1.
/// Vertex alpha 255 takes the entity's colour, and 0 keeps the model's own.
/// </summary>
static partial class EntityModels
{
    static uint Body(int v = 255) => Vertex.Rgb(v, v, v);
    static uint Fixed(int r, int g, int b) => Vertex.Rgb(r, g, b) & 0x00FFFFFF;
    static readonly uint Glass = Fixed(38, 46, 54), Dark = Fixed(34, 34, 36), Skin = Fixed(196, 160, 134);

    const float AccentMark = 2;

    /// <summary>The parts that take the second colour of a painted entity: <c>Accent(m, () => ...)</c>.</summary>
    static void Accent(MeshData m, Action parts)
    {
        var from = m.Vertices.Count;
        parts();
        for (var i = from; i < m.Vertices.Count; i++) m.Vertices[i] = m.Vertices[i] with { Uv = new(AccentMark, m.Vertices[i].Uv.Y) };
    }

    static readonly ConcurrentDictionary<EntityModel, Vector3[]> Outlines = new();

    /// <summary>The points of a model that stick out furthest in many directions, which is enough to find its edges in a picture.</summary>
    public static Vector3[] Outline(EntityModel model) => Outlines.GetOrAdd(model, m =>
    {
        var points = Build(m).Vertices.Select(v => v.Position).Distinct().ToArray();
        const int directions = 200;
        return [.. Enumerable.Range(0, directions).Select(i =>
        {
            // Evenly over a sphere, along a spiral.
            float up = 1 - 2 * (i + 0.5f) / directions, around = MathF.Sqrt(1 - up * up), angle = i * 2.39996f;
            var direction = new Vector3(around * MathF.Cos(angle), around * MathF.Sin(angle), up);
            return points.MaxBy(p => Vector3.Dot(p, direction));
        }).Distinct()];
    });

    public static MeshData Build(EntityModel model)
    {
        var m = new MeshData();
        switch (model)
        {
            case EntityModel.Vehicle: Car(m); break;
            case EntityModel.Truck: Truck(m); break;
            case EntityModel.Person: Person(m); break;
            case EntityModel.Aircraft:
                Ellipsoid(m, new(0, 0, .42f), new(.5f, .07f, .24f), Body());
                Ellipsoid(m, new(.24f, 0, .56f), new(.11f, .05f, .15f), Glass);
                Accent(m, () =>
                {
                    Box(m, new(.02f, 0, .42f), new(.17f, 1, .05f), Body(235));                  // wings and tail
                    Box(m, new(-.43f, 0, .50f), new(.10f, .36f, .04f), Body(235));
                    Box(m, new(-.44f, 0, .74f), new(.11f, .02f, .52f), Body(235), taper: .6f);
                });
                Warm(m, Heat.Engine, () => Ellipsoid(m, new(-.485f, 0, .42f), new(.02f, .03f, .09f), Dark));   // exhaust
                break;
            case EntityModel.Boeing737: Jet(m); break;
            case EntityModel.Drone: MultiRotor(m); break;
            case EntityModel.FixedWingDrone: FixedWing(m); break;
            case EntityModel.Boat: Boat(m); break;
            case EntityModel.BigBird: BigBird(m); break;
            case EntityModel.SmallBird: SmallBird(m); break;
            case EntityModel.PersonGroup: PersonGroup(m); break;
            case EntityModel.Ship:
                Hull(m);
                Accent(m, () => Warm(m, Heat.Running, () => Box(m, new(-.26f, 0, .62f), new(.20f, .70f, .52f), Body(245))));
                Box(m, new(-.26f, 0, .82f), new(.205f, .72f, .08f), Glass);
                Warm(m, Heat.Engine, () => Box(m, new(-.28f, 0, .94f), new(.02f, .06f, .12f), Dark));          // funnel
                break;
            case EntityModel.Sphere:
                // Two halves with corners of their own, so that two colours meet in a sharp line.
                Ellipsoid(m, new(0, 0, .5f), new(.5f), Body(), 0, 6);
                Accent(m, () => Ellipsoid(m, new(0, 0, .5f), new(.5f), Body(), 6, 12));
                break;
            case EntityModel.Cylinder:
                Cylinder(m, new(0, 0, .5f), .5f, 1, Body());
                Accent(m, () => Cylinder(m, new(0, 0, 1), .501f, .004f, Body()));                 // the lid
                break;
            default:
                Warm(m, Heat.Cold, () =>                                                          // a thing, not a living one
                {
                    Box(m, new(0, 0, .5f), Vector3.One, Body());
                    Accent(m, () => Box(m, new(0, 0, 1), new(1.001f, 1.001f, .004f), Body()));    // the lid
                });
                break;
        }
        if (model is EntityModel.Vehicle or EntityModel.Truck) Smooth(m, model == EntityModel.Vehicle ? CarSize : TruckSize);
        // The first texture coordinate says how much sky a surface mirrors. Cloth, skin and feathers mirror none.
        var soft = model is EntityModel.Person or EntityModel.PersonGroup or EntityModel.BigBird or EntityModel.SmallBird;
        for (var i = 0; i < m.Vertices.Count; i++)
        {
            var v = m.Vertices[i];
            var mirror = v.Color == Glass ? 0.8f : v.Color >> 24 == 255 && !soft ? 0.3f : 0;
            // Cars and jets have their windows as accents too, and cars their tyres.
            var trim = model is EntityModel.Vehicle or EntityModel.Boeing737 && v.Color == Glass || model == EntityModel.Vehicle && v.Color == Tyre;
            m.Vertices[i] = v with { Uv = new(mirror + (v.Uv.X >= AccentMark || trim ? AccentMark : 0), v.Uv.Y) };
        }
        return m;
    }

    static void Face(MeshData m, uint color, Vector3 outward, params Vector3[] p)
    {
        var n = Vector3.Normalize(Vector3.Cross(p[1] - p[0], p[2] - p[0]));
        if (Vector3.Dot(n, outward) < 0) n = -n;
        var start = (uint)m.Vertices.Count;
        foreach (var v in p) m.Vertices.Add(new(v, n, default, color));
        for (var i = 2u; i < p.Length; i++) m.Indices.AddRange([start, start + i - 1, start + i]);
    }

    static void Box(MeshData m, Vector3 center, Vector3 size, uint color, float taper = 1, float yaw = 0)
    {
        var (s, c) = MathF.SinCos(yaw);
        Vector3 P(int x, int y, int z)
        {
            var k = z > 0 ? taper : 1;
            float px = x * size.X / 2 * k, py = y * size.Y / 2 * k;
            return center + new Vector3(px * c - py * s, px * s + py * c, z * size.Z / 2);
        }
        Vector3 D(float x, float y) => new(x * c - y * s, x * s + y * c, 0);
        Face(m, color, Vector3.UnitZ, P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1));
        Face(m, color, -Vector3.UnitZ, P(-1, -1, -1), P(1, -1, -1), P(1, 1, -1), P(-1, 1, -1));
        Face(m, color, D(1, 0), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), P(1, -1, 1));
        Face(m, color, D(-1, 0), P(-1, -1, -1), P(-1, 1, -1), P(-1, 1, 1), P(-1, -1, 1));
        Face(m, color, D(0, 1), P(-1, 1, -1), P(1, 1, -1), P(1, 1, 1), P(-1, 1, 1));
        Face(m, color, D(0, -1), P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1));
    }

    static void Cylinder(MeshData m, Vector3 center, float radius, float height, uint color)
    {
        const int n = 24;
        var top = new Vector3[n];
        for (var i = 0; i < n; i++)
        {
            var (s, c) = MathF.SinCos(i * MathF.Tau / n);
            top[i] = center + new Vector3(c * radius, s * radius, height / 2);
        }
        var down = new Vector3(0, 0, -height);
        Face(m, color, Vector3.UnitZ, top);
        Face(m, color, -Vector3.UnitZ, [.. top.Select(p => p + down)]);
        for (var i = 0; i < n; i++)
        {
            Vector3 a = top[i], b = top[(i + 1) % n];
            Face(m, color, (a + b) / 2 - center - new Vector3(0, 0, height / 2), a, b, b + down, a + down);
        }
    }

    /// <summary>Rows go from the top, 0, to the bottom, 12.</summary>
    static void Ellipsoid(MeshData m, Vector3 center, Vector3 radius, uint color, int from = 0, int to = 12)
    {
        const int around = 20, rows = 12;
        var start = (uint)m.Vertices.Count;
        for (var y = from; y <= to; y++)
            for (var x = 0; x <= around; x++)
            {
                var (st, ct) = MathF.SinCos(y * MathF.PI / rows);
                var (sp, cp) = MathF.SinCos(x * MathF.Tau / around);
                var d = new Vector3(st * cp, st * sp, ct);
                m.Vertices.Add(new(center + d * radius, Vector3.Normalize(d / radius), default, color));
            }
        for (var y = 0u; y < to - from; y++)
            for (var x = 0u; x < around; x++)
            {
                var i = start + y * (around + 1) + x;
                m.Indices.AddRange([i, i + 1, i + around + 2, i, i + around + 2, i + around + 1]);
            }
    }

    static void Hull(MeshData m)
    {
        Vector2[] deck = [new(.5f, 0), new(.32f, .42f), new(.1f, .5f), new(-.5f, .44f), new(-.5f, -.44f), new(.1f, -.5f), new(.32f, -.42f)];
        var top = deck.Select(p => new Vector3(p.X, p.Y, .36f)).ToArray();
        var keel = deck.Select(p => new Vector3(p.X * .9f, p.Y * .72f, 0)).ToArray();
        Face(m, Fixed(150, 146, 138), Vector3.UnitZ, top);
        for (var i = 0; i < top.Length; i++)
        {
            var j = (i + 1) % top.Length;
            Face(m, Body(), ((top[i] + top[j]) / 2) with { Z = 0 }, keel[i], keel[j], top[j], top[i]);
        }
    }
}
