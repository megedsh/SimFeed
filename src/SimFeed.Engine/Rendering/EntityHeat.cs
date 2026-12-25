using SimFeed.Engine.Scene;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// How warm the parts of a model look to a thermal camera. It is the second texture coordinate of a vertex, from 0 to 1.
/// The ground and the buildings are around 0.45. Parts without a value look like a warm body.
/// </summary>
static partial class EntityModels
{
    /// <summary>For skin, bodies, engines and exhausts, wrap the lines that make the part: <c>Warm(m, Heat.Engine, () => ...)</c>.</summary>
    static class Heat
    {
        public const float Cold = 0.35f, Usual = 0.62f, Running = 0.75f, Body = 0.85f, Skin = 0.93f, Engine = 1f;
    }

    static void Warm(MeshData m, float heat, Action parts)
    {
        var from = m.Vertices.Count;
        parts();
        for (var i = from; i < m.Vertices.Count; i++)
        {
            var v = m.Vertices[i];
            // A part inside a warm part keeps its own value.
            if (v.Uv.Y == 0) m.Vertices[i] = v with { Uv = new(v.Uv.X, heat) };
        }
    }
}
