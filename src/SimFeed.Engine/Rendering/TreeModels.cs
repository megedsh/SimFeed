using System.Numerics;
using SimFeed.Engine.Scene;

namespace SimFeed.Engine.Rendering;

/// <summary>From fine to rough. The rough ones are for trees that are a few pixels high, in the picture or in a shadow map.</summary>
public enum TreeModel { Broadleaf, Conifer, SimpleBroadleaf, SimpleConifer, RoughBroadleaf, RoughConifer }

/// <summary>Trees that are one metre wide and high. The crown takes the tree's colour, and is darker below, where less light comes.</summary>
static class TreeModels
{
    /// <summary>Each level of detail has a broadleaf tree and a conifer, in the order of the enum.</summary>
    public const int Levels = 3;
    public static int LevelOf(TreeModel model) => (int)model / 2;
    public static TreeModel Rougher(TreeModel model, int steps) => model + 2 * steps;

    static readonly uint Bark = Vertex.Rgb(92, 80, 68) & 0x00FFFFFF;

    public static MeshData Build(TreeModel model)
    {
        var m = new MeshData();
        switch (model)
        {
            case TreeModel.Broadleaf:
                Trunk(m, 6, 0.035f, 0.5f);
                Crown(m, new(0, 0, .62f), new(.42f, .42f, .32f), 2, 1);
                Crown(m, new(.17f, .10f, .47f), new(.30f, .28f, .21f), 1, 2);
                Crown(m, new(-.16f, -.13f, .50f), new(.31f, .30f, .23f), 1, 3);
                Crown(m, new(-.05f, .15f, .78f), new(.27f, .26f, .20f), 1, 4);
                break;
            case TreeModel.SimpleBroadleaf:
                Trunk(m, 3, 0.04f, 0.4f);
                Crown(m, new(0, 0, .60f), new(.47f, .47f, .39f), 1, 1);
                break;
            case TreeModel.Conifer:
                Trunk(m, 6, 0.05f, 0.25f);
                for (var i = 0; i < 6; i++) Skirt(m, .12f + i * .135f, .50f - i * .072f, .27f, 11, i);
                break;
            case TreeModel.SimpleConifer:
                Trunk(m, 3, 0.05f, 0.2f);
                Skirt(m, .12f, .46f, .55f, 7, 0);
                Skirt(m, .42f, .32f, .58f, 7, 1);
                break;
            case TreeModel.RoughBroadleaf:
                Crown(m, new(0, 0, .60f), new(.51f, .51f, .42f), 0, 1);
                break;
            case TreeModel.RoughConifer:
                Skirt(m, .12f, .44f, .88f, 3, 0);
                break;
        }
        return m;
    }

    static uint Shade(float light)
    {
        var v = (int)(255 * Math.Clamp(light, 0, 1));
        return Vertex.Rgb(v, v, v);
    }

    static void Trunk(MeshData m, int sides, float radius, float height)
    {
        var start = (uint)m.Vertices.Count;
        for (var i = 0; i <= sides; i++)
        {
            var (s, c) = MathF.SinCos(i * MathF.Tau / sides);
            m.Vertices.Add(new(new(c * radius, s * radius, 0), new(c, s, 0), new(i, 0), Bark));
            m.Vertices.Add(new(new(c * radius * .7f, s * radius * .7f, height), new(c, s, 0), new(i, 3), Bark));
        }
        for (var i = 0u; i < sides; i++)
        {
            var k = start + i * 2;
            m.Indices.AddRange([k, k + 2, k + 3, k, k + 3, k + 1]);
        }
    }

    /// <summary>An uneven ball of leaves.</summary>
    static void Crown(MeshData m, Vector3 center, Vector3 radius, int detail, int seed)
    {
        var (points, faces) = Ball(detail);
        var start = (uint)m.Vertices.Count;
        foreach (var d in points)
        {
            // Sums of waves make lumps without a seam.
            var lump = 1 + .10f * MathF.Sin(d.X * 5 + seed * 2.1f) * MathF.Cos(d.Y * 6 + seed) + .09f * MathF.Sin(d.Z * 7 + d.X * 4 + seed * 1.3f);
            var p = center + d * radius * lump;
            var uv = new Vector2(MathF.Atan2(d.Y, d.X) * 4 + 20, d.Z * 7 + 20 + seed * 5);
            m.Vertices.Add(new(p, Vector3.Normalize(d / radius), uv, Shade(.55f + .45f * Math.Clamp((p.Z - .3f) / .5f, 0, 1))));
        }
        foreach (var i in faces) m.Indices.Add(start + i);
    }

    /// <summary>One layer of a fir's branches: a cone with a ragged edge.</summary>
    static void Skirt(MeshData m, float bottom, float radius, float height, int sides, int seed)
    {
        var start = (uint)m.Vertices.Count;
        for (var i = 0; i <= sides * 2; i++)
        {
            var (s, c) = MathF.SinCos((i + seed * .7f) * MathF.PI / sides);
            var r = radius * (i % 2 == 0 ? 1 : .74f);
            m.Vertices.Add(new(new(c * r, s * r, bottom + (i % 2 == 0 ? 0 : .025f)), Vector3.Normalize(new(c, s, .6f)), new(i * 1.7f, seed * 4), Shade(.60f)));
            m.Vertices.Add(new(new(0, 0, Math.Min(bottom + height, 1)), Vector3.Normalize(new(c, s, .8f)), new(i * 1.7f, seed * 4 + 4), Shade(1)));
        }
        for (var i = 0u; i < sides * 2; i++)
        {
            var k = start + i * 2;
            m.Indices.AddRange([k, k + 2, k + 1]);
        }
    }

    /// <summary>A ball of triangles, made by splitting the faces of an icosahedron.</summary>
    static (List<Vector3> Points, List<uint> Faces) Ball(int detail)
    {
        var t = (1 + MathF.Sqrt(5)) / 2;
        List<Vector3> points = [.. new Vector3[]
        {
            new(-1, t, 0), new(1, t, 0), new(-1, -t, 0), new(1, -t, 0), new(0, -1, t), new(0, 1, t),
            new(0, -1, -t), new(0, 1, -t), new(t, 0, -1), new(t, 0, 1), new(-t, 0, -1), new(-t, 0, 1),
        }.Select(Vector3.Normalize)];
        List<uint> faces =
        [
            0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
            3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
        ];
        for (; detail > 0; detail--)
        {
            var middles = new Dictionary<(uint, uint), uint>();
            uint Middle(uint a, uint b)
            {
                var key = (Math.Min(a, b), Math.Max(a, b));
                if (middles.TryGetValue(key, out var i)) return i;
                points.Add(Vector3.Normalize(points[(int)a] + points[(int)b]));
                return middles[key] = (uint)points.Count - 1;
            }
            var smaller = new List<uint>();
            for (var i = 0; i < faces.Count; i += 3)
            {
                uint a = faces[i], b = faces[i + 1], c = faces[i + 2], ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
                smaller.AddRange([a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca]);
            }
            faces = smaller;
        }
        return (points, faces);
    }
}
