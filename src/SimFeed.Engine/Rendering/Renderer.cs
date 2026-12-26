using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using NavigationToolkit.Interfaces;
using Silk.NET.OpenGL;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Scene;
using SkiaSharp;

namespace SimFeed.Engine.Rendering;

/// <summary>An entity that is ready to draw.</summary>
public readonly record struct EntityInstance(EntityModel Model, ILtpConversionContext Frame, Attitude Attitude, Vector3 Size, Vector3 Color, bool Solid = false, Vector3 Secondary = default);

/// <summary>How to draw one frame.</summary>
public readonly record struct RenderSettings(int Width, int Height, double Scale, int Samples, LightingMode Lighting, CameraSensor Sensor = CameraSensor.Visible, Atmosphere Atmosphere = default, SimpleLevel Level = SimpleLevel.Detailed);

/// <summary>
/// The sun and the clouds of one frame. Sun points to the sun, and CloudHeight is above the camera, both in the camera's
/// frame. East, North and Up are the directions of that frame in the noise of the clouds, and CloudOrigin is where the
/// camera is in it, so that the clouds stay where they are when the camera moves.
/// </summary>
public readonly record struct Atmosphere(Vector3 Sun, float Sunlight, float Shadows, float CloudCover, float CloudHeight,
    Vector3 CloudOrigin, Vector3 East, Vector3 North, Vector3 Up);

/// <summary>Draws the scene for one camera at a time. Every call must come from the thread that made it.</summary>
public sealed unsafe class Renderer : IDisposable
{
    const int ShadowSize = 2048, Cascades = 3;
    /// <summary>In the simple picture, buildings and trees that are fewer pixels high are left out.</summary>
    const float LowestBuilding = 4, LowestTree = 4;
    const float Near = 0.5f;
    /// <summary>Metres. Most trees are about this high.</summary>
    const float TreeHeight = 12;

    readonly GL _gl;
    readonly EngineOptions _options;
    readonly bool _simple;
    readonly uint _box, _plainGround, _plainPart, _plainSampler;
    readonly uint _scene, _shadow, _sky, _overlay, _nv12, _empty;
    readonly uint _shadowMap, _cloudNoise;
    readonly uint[] _shadowBuffers = new uint[Cascades];
    readonly Matrix4x4[] _shadowMatrices = new Matrix4x4[Cascades];
    readonly float[] _shadowTexels = new float[Cascades];
    readonly OverlayPainter _overlays;
    readonly uint _credits;
    readonly SKSizeI _creditsSize;
    readonly uint _barBack, _barFront;
    readonly Dictionary<string, (uint Texture, SKSizeI Size)> _messages = [];
    readonly Dictionary<EntityModel, (uint Array, uint Instances, int Count)> _models = [];
    readonly Dictionary<TreeModel, (uint Vertices, uint Indices, int Count)> _trees = [];
    readonly Dictionary<(int, int, int, int, int), Target> _targets = [];
    readonly Dictionary<(uint, string), int> _uniforms = [];
    readonly Dictionary<EntityModel, List<float>> _batches = [];
    readonly List<(DrawnTile Drawn, Matrix4x4 Model)> _visible = [];
    static readonly string[] ShadowMatrixNames = [.. Enumerable.Range(0, Cascades).Select(i => $"uShadowMatrix[{i}]")];
    static readonly string[] ShadowTexelNames = [.. Enumerable.Range(0, Cascades).Select(i => $"uShadowTexel[{i}]")];

    /// <summary>The buffers for one picture size, shared by all cameras that use it.</summary>
    sealed class Target
    {
        public uint SceneBuffer, SceneColor, SceneDepth;
        public uint OutputBuffer, Output, VideoBuffer, Video;
        public int SceneWidth, SceneHeight, Width, Height;
        /// <summary>The scene is drawn into the output itself.</summary>
        public bool IsDirect;
    }

    public string Gpu { get; }
    uint _frames;

    public Renderer(GL gl, EngineOptions options)
    {
        (_gl, _options, _simple) = (gl, options, options.Render.DrawsSimply);
        Gpu = gl.GetStringS(StringName.Renderer) ?? "";
        _scene = Program(Shaders.SceneVertex, Shaders.SceneFragment);
        if (_simple)
        {
            _box = Program(Shaders.PlainVertex, Shaders.PlainFragment);
            _plainGround = Program(Shaders.PlainVertex, Shaders.PlainFragment, "GROUND");
            _plainPart = Program(Shaders.PlainVertex, Shaders.PlainFragment, "GROUND", "CUT");
            _plainSampler = gl.GenSampler();
            gl.SamplerParameter(_plainSampler, SamplerParameterI.MinFilter, (int)GLEnum.LinearMipmapNearest);
            gl.SamplerParameter(_plainSampler, SamplerParameterI.MagFilter, (int)GLEnum.Linear);
            gl.SamplerParameter(_plainSampler, SamplerParameterI.WrapS, (int)GLEnum.ClampToEdge);
            gl.SamplerParameter(_plainSampler, SamplerParameterI.WrapT, (int)GLEnum.ClampToEdge);
        }
        _shadow = Program(Shaders.SceneVertex, Shaders.ShadowFragment);
        _sky = Program(Shaders.ScreenVertex, Shaders.SkyFragment);
        _overlay = Program(Shaders.OverlayVertex, Shaders.OverlayFragment);
        _overlays = new(gl, Program(Shaders.OverlayTextVertex, Shaders.OverlayTextFragment));
        _nv12 = Program(Shaders.ScreenVertex, Shaders.Nv12Fragment);
        _empty = gl.GenVertexArray();
        // Reversed depth in floating point stays precise from half a metre to the horizon.
        gl.ClipControl(ClipControlOrigin.LowerLeft, ClipControlDepth.ZeroToOne);

        _shadowMap = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2DArray, _shadowMap);
        var shadowSize = _simple ? 1u : ShadowSize;   // the simple picture has no shadows
        gl.TexStorage3D(TextureTarget.Texture2DArray, 1, SizedInternalFormat.DepthComponent32f, shadowSize, shadowSize, Cascades);
        foreach (var (name, value) in new[]
                 {
                     (TextureParameterName.TextureMinFilter, (int)GLEnum.Linear), (TextureParameterName.TextureMagFilter, (int)GLEnum.Linear),
                     (TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge), (TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge),
                     (TextureParameterName.TextureCompareMode, (int)GLEnum.CompareRefToTexture), (TextureParameterName.TextureCompareFunc, (int)GLEnum.Lequal),
                 })
            gl.TexParameter(TextureTarget.Texture2DArray, name, value);
        for (var i = 0; i < Cascades; i++)
        {
            _shadowBuffers[i] = gl.GenFramebuffer();
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowBuffers[i]);
            gl.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, _shadowMap, 0, i);
            gl.DrawBuffer(DrawBufferMode.None);
        }

        _cloudNoise = MakeCloudNoise();
        foreach (var model in Enum.GetValues<EntityModel>()) AddModel(model);
        foreach (var tree in Enum.GetValues<TreeModel>())
        {
            var mesh = TreeModels.Build(tree);
            MeshArray(mesh, out var vertices, out var indices);
            _trees[tree] = (vertices, indices, mesh.Indices.Count);
        }
        (_credits, _creditsSize) = MakeCredits(TileSources.Credits(options));
        (_barBack, _barFront) = (OneColor(new SKColor(44, 56, 74)), OneColor(new SKColor(255, 158, 44)));
    }

    // ---- tiles

    public void Upload(SceneTile tile)
    {
        var mesh = tile.Mesh!;
        tile.VertexArray = MeshArray(mesh, out tile.VertexBuffer, out tile.IndexBuffer);
        tile.IndexCount = tile.DetailedIndices;
        tile.GpuBytes = mesh.Vertices.Count * (long)Vertex.SizeInBytes + mesh.Indices.Count * 4L;
        tile.Mesh = null;
        if (tile.Picture is not { } picture) return;
        tile.Texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, tile.Texture);
        var format = picture.HasAlpha ? InternalFormat.CompressedRgbaS3TCDxt5Ext : InternalFormat.CompressedRgbS3TCDxt1Ext;
        for (var i = 0; i < picture.Levels.Count; i++)
            _gl.CompressedTexImage2D<byte>(TextureTarget.Texture2D, i, format, (uint)(picture.Size >> i), (uint)(picture.Size >> i), 0, picture.Levels[i]);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, picture.Levels.Count - 1);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxAnisotropy, _simple ? 2f : 16f);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        tile.GpuBytes += picture.Bytes;
        foreach (var (model, (instances, patches)) in tile.TreeInstances!)
        {
            var buffer = _gl.GenBuffer();
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, buffer);
            _gl.BufferData<float>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(instances), BufferUsageARB.StaticDraw);
            tile.Trees.Add((model, [.. Enumerable.Range(0, TreeModels.Levels - TreeModels.LevelOf(model)).Select(steps => TreeArray(TreeModels.Rougher(model, steps), buffer))], buffer, patches));
            tile.GpuBytes += instances.Count * 4L;
        }
        tile.TreeInstances = null;
        tile.Picture = null;
    }

    public void Release(SceneTile tile)
    {
        _gl.DeleteVertexArray(tile.VertexArray);
        _gl.DeleteBuffer(tile.VertexBuffer);
        _gl.DeleteBuffer(tile.IndexBuffer);
        _gl.DeleteTexture(tile.Texture);
        foreach (var t in tile.Trees)
        {
            foreach (var array in t.Arrays) _gl.DeleteVertexArray(array);
            _gl.DeleteBuffer(t.Instances);
        }
    }

    // ---- frames

    /// <summary>Draws a frame. Read it with <see cref="StartVideoRead"/> or <see cref="ReadPicture"/> before drawing the next one.</summary>
    public void Draw(in SceneView view, Vector3 right, Vector3 up, IReadOnlyList<DrawnTile> tiles, IReadOnlyList<SkylinePart> skyline, IReadOnlyList<EntityInstance> entities, RenderSettings settings)
    {
        var target = GetTarget(settings);
        float tx = view.TanHalfWidth, ty = view.TanHalfHeight;
        var look = Matrix4x4.CreateLookAt(Vector3.Zero, view.Forward, up);
        // Row vectors. Y is flipped, so that the first row in memory is the top of the picture.
        var projection = new Matrix4x4(1 / tx, 0, 0, 0, 0, -1 / ty, 0, 0, 0, 0, 0, -1, 0, 0, Near, 0);
        var viewProjection = look * projection;
        var plain = _simple && settings.Level > SimpleLevel.Detailed;
        if (plain) settings = settings with { Atmosphere = settings.Atmosphere with { CloudCover = 0 } };
        var air = settings.Atmosphere;
        var sun = air.Sun;
        var shadows = !_simple && settings.Lighting >= LightingMode.EntityShadows && air.Shadows > 0 && air.Sunlight > 0;

        FillBatches(view.Camera, entities);
        if (shadows)
            DrawShadows(view, tiles, sun, settings.Lighting == LightingMode.FullShadows);

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.SceneBuffer);
        _gl.Viewport(0, 0, (uint)target.SceneWidth, (uint)target.SceneHeight);
        _gl.ClearDepth(0);
        _gl.DepthMask(true);
        _gl.Clear(ClearBufferMask.DepthBufferBit);
        if (!_simple) DrawSky(view, right * tx, up * -ty, settings, onlyBehind: false);

        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Gequal);
        _gl.UseProgram(_scene);
        Set(_scene, "uFromCamera", 1);
        Set(_scene, "uViewProjection", viewProjection);
        for (var i = 0; i < Cascades; i++)
        {
            Set(_scene, ShadowMatrixNames[i], _shadowMatrices[i]);
            Set(_scene, ShadowTexelNames[i], _shadowTexels[i]);
        }
        SetAtmosphere(_scene, air, (float)view.Sight);
        Set(_scene, "uSun", sun);
        Set(_scene, "uSunlight", air.Sunlight);
        Set(_scene, "uShadows", air.Shadows);
        Set(_scene, "uLighting", (int)settings.Lighting);
        Set(_scene, "uCameraHeight", (float)(view.Camera.Origin.Altitude % 20000));
        Set(_scene, "uGround", 0);
        Set(_scene, "uSensor", (int)settings.Sensor);
        // The grain of a thermal picture changes from frame to frame.
        Set(_scene, "uGrain", (int)(_frames++ % 64));
        Set(_scene, "uShadow", 1);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2DArray, _shadowMap);
        _gl.ActiveTexture(TextureUnit.Texture0);
        // How high something of one metre is in the picture, one metre away.
        var pixels = target.SceneHeight / (2 * ty);
        if (plain) DrawPlain(view, viewProjection, tiles, skyline, settings, pixels);
        else DrawTiles(_scene, view, tiles, null, metres => (TreeHeight * pixels / metres, _simple) switch
        {
            ( < LowestTree, true) => null,
            ( < 50, true) or ( < 9, _) => 2,
            (_, true) or ( < 40, _) => 1,
            _ => 0,
        }, _simple ? LowestBuilding / pixels : 0);
        if (!plain) DrawSkyline(view, skyline);
        DrawEntities(_scene);
        // On a processor, what the world hides of the sky is not worth drawing first.
        if (_simple) DrawSky(view, right * tx, up * -ty, settings, onlyBehind: true);

        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.SceneBuffer);
        if (settings.Samples > 1 && (target.SceneWidth != target.Width || target.SceneHeight != target.Height))
            throw new InvalidOperationException("A scaled picture cannot be antialiased.");   // OpenGL cannot do both in one copy
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, target.OutputBuffer);
        if (!target.IsDirect) _gl.BlitFramebuffer(0, 0, target.SceneWidth, target.SceneHeight, 0, 0, target.Width, target.Height, ClearBufferMask.ColorBufferBit,
            target.SceneWidth == target.Width ? BlitFramebufferFilter.Nearest : BlitFramebufferFilter.Linear);

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.OutputBuffer);
        _gl.Viewport(0, 0, (uint)target.Width, (uint)target.Height);
        _gl.Disable(EnableCap.DepthTest);
        DrawCredits(target);
    }

    /// <summary>The ground and the buildings of the faster levels of the simple picture. It leaves the scene's program in use.</summary>
    void DrawPlain(in SceneView view, Matrix4x4 viewProjection, IReadOnlyList<DrawnTile> tiles, IReadOnlyList<SkylinePart> skyline, in RenderSettings settings, float pixels)
    {
        FindVisible(view, tiles, null);
        // Heat is worked out in the scene's own program, which can draw all of this too.
        var heat = settings.Sensor != CameraSensor.Visible;
        if (settings.Level < SimpleLevel.Ground)
        {
            var lowest = (settings.Level == SimpleLevel.Boxes ? 5 : 16) / pixels;
            var program = Start(_box, view, settings);
            foreach (var (drawn, model) in _visible) Boxes(program, drawn.Tile, model);
            foreach (var (tile, _) in skyline) Boxes(program, tile, tile.Frame.MatrixTo(view.Camera));

            void Boxes(uint program, SceneTile tile, Matrix4x4 model)
            {
                var count = tile.BoxesAbove(lowest * Math.Max(model.Translation.Length() - (float)tile.Space.Reach, 0));
                if (count > 0) Range(program, tile, model, tile.BoxStart, count);
            }
        }
        _gl.BindSampler(0, _plainSampler);
        var ground = Start(_plainGround, view, settings);
        foreach (var (drawn, model) in _visible) if (drawn.IsWhole) Ground(ground, drawn.Tile, model);
        ground = Start(_plainPart, view, settings);
        for (var i = 0; i < 4; i++) _gl.Enable(EnableCap.ClipDistance0 + i);
        foreach (var (drawn, model) in _visible)
        {
            if (drawn.IsWhole) continue;
            Set(ground, "uPart", drawn.Corners);
            Ground(ground, drawn.Tile, model);
        }
        for (var i = 0; i < 4; i++) _gl.Disable(EnableCap.ClipDistance0 + i);
        _gl.BindSampler(0, 0);
        _gl.UseProgram(_scene);
        Set(_scene, "uPart", new Vector4(-1e6f, -1e6f, 1e6f, 1e6f));
        // Bridges have no simpler form.
        Set(_scene, "uInstanced", 0);
        Set(_scene, "uKind", 0);
        foreach (var (drawn, model) in _visible)
            if (drawn.Tile.FixedIndices > drawn.Tile.TerrainIndices) Range(_scene, drawn.Tile, model, drawn.Tile.TerrainIndices, drawn.Tile.FixedIndices - drawn.Tile.TerrainIndices);

        uint Start(uint program, in SceneView view, in RenderSettings settings)
        {
            if (heat)
            {
                Set(_scene, "uInstanced", 0);
                Set(_scene, "uKind", 0);
                return _scene;
            }
            _gl.UseProgram(program);
            Set(program, "uViewProjection", viewProjection);
            Set(program, "uSun", settings.Atmosphere.Sun);
            Set(program, "uSunlight", settings.Atmosphere.Sunlight);
            Set(program, "uSight", (float)view.Sight);
            Set(program, "uGround", 0);
            return program;
        }

        void Ground(uint program, SceneTile tile, Matrix4x4 model)
        {
            _gl.BindTexture(TextureTarget.Texture2D, tile.Texture);
            Range(program, tile, model, tile.PlainGroundStart, tile.BoxStart - tile.PlainGroundStart);
        }

        void Range(uint program, SceneTile tile, Matrix4x4 model, int start, int count)
        {
            Set(program, "uModel", model);
            Set(program, "uTileSize", (float)tile.Key.GroundSize);
            _gl.BindVertexArray(tile.VertexArray);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)count, DrawElementsType.UnsignedInt, (void*)(start * 4L));
        }
    }

    void DrawSky(in SceneView view, Vector3 right, Vector3 down, in RenderSettings settings, bool onlyBehind)
    {
        // The sky is at depth 0, where nothing else is.
        if (onlyBehind) _gl.DepthFunc(DepthFunction.Equal);
        else _gl.Disable(EnableCap.DepthTest);
        _gl.UseProgram(_sky);
        Set(_sky, "uForward", view.Forward);
        Set(_sky, "uRight", right);
        Set(_sky, "uDown", down);
        Set(_sky, "uSensor", (int)settings.Sensor);
        SetAtmosphere(_sky, settings.Atmosphere, (float)view.Sight);
        _gl.BindVertexArray(_empty);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
    }

    void SetAtmosphere(uint program, in Atmosphere air, float sight)
    {
        Set(program, "uSight", sight);
        Set(program, "uSun", air.Sun);
        Set(program, "uSunlight", air.Sunlight);
        Set(program, "uCloudCover", air.CloudCover);
        Set(program, "uCloudHeight", air.CloudHeight);
        Set(program, "uCloudOrigin", air.CloudOrigin);
        Set(program, "uCloudEast", air.East);
        Set(program, "uCloudNorth", air.North);
        Set(program, "uCloudUp", air.Up);
        Set(program, "uCloudNoise", 2);
        _gl.ActiveTexture(TextureUnit.Texture2);
        _gl.BindTexture(TextureTarget.Texture3D, _cloudNoise);
        _gl.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>A small block of smooth noise that repeats in every direction. All clouds are cut out of it.</summary>
    uint MakeCloudNoise()
    {
        var values = CloudNoise.Build();
        var texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture3D, texture);
        const uint size = CloudNoise.Size;
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        _gl.TexImage3D<byte>(TextureTarget.Texture3D, 0, InternalFormat.R8, size, size, size, 0, PixelFormat.Red, PixelType.UnsignedByte, values);
        _gl.GenerateMipmap(TextureTarget.Texture3D);
        _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        return texture;
    }

    /// <summary>Three shadow maps, each for a longer part of the view, so that shadows close by are sharp.</summary>
    void DrawShadows(in SceneView view, IReadOnlyList<DrawnTile> tiles, Vector3 sun, bool everything)
    {
        var lla = view.Camera.Origin;
        var above = 50.0;
        foreach (var (tile, part) in tiles)
        {
            if (part.FromGeo(lla.Latitude, lla.Longitude) is not { U: >= 0 and <= 1, V: >= 0 and <= 1 }) continue;
            var (u, v) = tile.Key.FromGeo(lla.Latitude, lla.Longitude);
            above = Math.Max(lla.Altitude - tile.HeightAt(u, v), 1);
            break;
        }
        // The nearest ground in the picture is at the lower edge.
        var down = MathF.Asin(Math.Clamp(-view.Forward.Z, -1, 1)) + MathF.Atan(view.TanHalfHeight);
        var nearest = down > 0.02f ? (float)Math.Clamp(above / Math.Sin(Math.Min(down, MathF.PI / 2)), 5, 4000) : 60;
        // Steps in size, not a smooth change, keep the edges still while the camera moves.
        nearest = MathF.Pow(2, MathF.Ceiling(MathF.Log2(nearest) * 2) / 2);
        var ends = new[] { nearest * 2, nearest * 6, Math.Clamp(nearest * 22, 500, 9000) };

        var across = Vector3.Normalize(Vector3.Cross(MathF.Abs(sun.Z) > 0.99f ? Vector3.UnitY : Vector3.UnitZ, sun));
        var upward = Vector3.Cross(sun, across);
        var anchor = tiles.Count > 0 ? tiles[0].Tile.Frame.MatrixTo(view.Camera).Translation : default;
        var t2 = view.TanHalfWidth * view.TanHalfWidth + view.TanHalfHeight * view.TanHalfHeight;
        _gl.Viewport(0, 0, ShadowSize, ShadowSize);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.DepthMask(true);
        _gl.ClearDepth(1);
        _gl.Enable(EnableCap.PolygonOffsetFill);
        _gl.PolygonOffset(1.5f, 2);
        _gl.UseProgram(_shadow);
        for (var i = 0; i < Cascades; i++)
        {
            // The smallest ball around this part of the view.
            float from = i == 0 ? 0 : ends[i - 1], to = ends[i];
            var along = Math.Min((from + to) / 2 * (1 + t2), to);
            var radius = MathF.Sqrt((to - along) * (to - along) + to * to * t2) * 1.05f;
            var texel = 2 * radius / ShadowSize;
            var center = view.Forward * along;
            // Moving in whole pixels, seen from the ground, keeps the edges from shimmering.
            var offset = center - anchor;
            float x = Vector3.Dot(offset, across), y = Vector3.Dot(offset, upward);
            center += across * (MathF.Round(x / texel) * texel - x) + upward * (MathF.Round(y / texel) * texel - y);

            var depth = radius + 600;
            var matrix = Matrix4x4.CreateLookAt(center + sun * depth, center, upward) *
                         new Matrix4x4(1 / radius, 0, 0, 0, 0, 1 / radius, 0, 0, 0, 0, -0.5f / depth, 0, 0, 0, 0, 1);
            // The picture goes from -1 to 1 and the shader reads from 0 to 1. Depth is 0 to 1 in both.
            _shadowMatrices[i] = matrix * new Matrix4x4(0.5f, 0, 0, 0, 0, 0.5f, 0, 0, 0, 0, 1, 0, 0.5f, 0.5f, 0, 1);
            _shadowTexels[i] = texel;
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowBuffers[i]);
            _gl.Clear(ClearBufferMask.DepthBufferBit);
            Set(_shadow, "uViewProjection", matrix);
            if (everything) DrawTiles(_shadow, view, tiles, (center, radius * 1.2f), _ => texel switch { > 0.3f => 2, > 0.06f => 1, _ => 0 });
            DrawEntities(_shadow);
        }
        _gl.Disable(EnableCap.PolygonOffsetFill);
    }

    /// <summary>The tiles in the picture, or those that touch a ball.</summary>
    void FindVisible(in SceneView view, IReadOnlyList<DrawnTile> tiles, (Vector3 Center, float Radius)? only)
    {
        _visible.Clear();
        foreach (var drawn in tiles)
        {
            var tile = drawn.Tile;
            var model = tile.Frame.MatrixTo(view.Camera);
            if (only is { } o)
            {
                if (!tile.Space.Touches(model.Translation, o.Center, o.Radius)) continue;
            }
            else if (!tile.Space.InView(view, model.Translation)) continue;
            _visible.Add((drawn, model));
        }
        // The nearest first, so that what they hide costs little.
        if (only is null) _visible.Sort((a, b) => a.Model.Translation.LengthSquared().CompareTo(b.Model.Translation.LengthSquared()));
    }

    void DrawTiles(uint program, in SceneView view, IReadOnlyList<DrawnTile> tiles, (Vector3 Center, float Radius)? only, Func<float, int?> treeLevel, float lowest = 0)
    {
        Set(program, "uInstanced", 0);
        Set(program, "uKind", 0);
        FindVisible(view, tiles, only);
        foreach (var (drawn, model) in _visible)
        {
            var tile = drawn.Tile;
            Set(program, "uModel", model);
            if (!drawn.IsWhole)
            {
                Set(program, "uPart", drawn.Corners);
                for (var i = 0; i < 4; i++) _gl.Enable(EnableCap.ClipDistance0 + i);
            }
            if (program == _scene) _gl.BindTexture(TextureTarget.Texture2D, tile.Texture);
            Set(program, "uTileSize", (float)tile.Key.GroundSize);
            _gl.BindVertexArray(tile.VertexArray);
            // Buildings below this height are too small to see. Zero draws everything.
            var height = lowest * (model.Translation.Length() - (float)tile.Space.Reach);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)(height > 0 && tile.Steps.Count > 0 ? tile.CountAbove(height) : tile.IndexCount), DrawElementsType.UnsignedInt, null);
            if (drawn.IsWhole) continue;
            for (var i = 0; i < 4; i++) _gl.Disable(EnableCap.ClipDistance0 + i);
            Set(program, "uPart", new Vector4(-1e6f, -1e6f, 1e6f, 1e6f));
        }
        _visible.RemoveAll(v => v.Drawn.Tile.Trees.Count == 0);
        if (_visible.Count == 0) return;
        Set(program, "uInstanced", 1);
        Set(program, "uKind", 2);
        foreach (var (withTrees, model) in _visible)
        {
            Set(program, "uModel", model);
            foreach (var trees in withTrees.Tile.Trees)
            {
                int start = 0, count = 0, drawn = -1;
                foreach (var patch in trees.Patches)
                {
                    var center = Vector3.Transform(patch.Center, model);
                    if (only is { } ball ? (center - ball.Center).Length() > ball.Radius + patch.Radius : !SceneCache.InView(view, center, patch.Radius)) continue;
                    if (treeLevel(Math.Max(center.Length() - patch.Radius, 1)) is not { } wanted) continue;
                    var level = Math.Max(wanted, TreeModels.LevelOf(trees.Model));
                    if (level != drawn || patch.Start != start + count)
                    {
                        DrawTrees(trees.Model, trees.Arrays, drawn, start, count);
                        (start, count, drawn) = (patch.Start, 0, level);
                    }
                    count += patch.Count;
                }
                DrawTrees(trees.Model, trees.Arrays, drawn, start, count);
            }
        }
    }

    void DrawTrees(TreeModel model, uint[] arrays, int level, int start, int count)
    {
        if (count == 0) return;
        var rougher = level - TreeModels.LevelOf(model);
        _gl.BindVertexArray(arrays[rougher]);
        _gl.DrawElementsInstancedBaseInstance(PrimitiveType.Triangles, (uint)_trees[TreeModels.Rougher(model, rougher)].Count, DrawElementsType.UnsignedInt, null, (uint)count, (uint)start);
    }

    /// <summary>Too far away for shadows, so it is only in the picture itself.</summary>
    void DrawSkyline(in SceneView view, IReadOnlyList<SkylinePart> skyline)
    {
        Set(_scene, "uInstanced", 0);
        Set(_scene, "uKind", 0);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        foreach (var (tile, count) in skyline)
        {
            Set(_scene, "uModel", tile.Frame.MatrixTo(view.Camera));
            Set(_scene, "uTileSize", (float)tile.Key.GroundSize);
            _gl.BindVertexArray(tile.VertexArray);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)count, DrawElementsType.UnsignedInt, null);
        }
    }

    void FillBatches(ILtpConversionContext camera, IReadOnlyList<EntityInstance> entities)
    {
        foreach (var b in _batches.Values) b.Clear();
        foreach (var e in entities)
        {
            if (!_batches.TryGetValue(e.Model, out var list)) _batches[e.Model] = list = [];
            // The attitude is relative to north and up where the entity is, not where the camera is.
            var m = Matrix4x4.CreateScale(e.Size) * e.Attitude.ToMatrix() * e.Frame.MatrixTo(camera);
            // The last column of a placement is always 0, 0, 0, so it carries the second colour of a painted entity.
            var second = e.Solid ? e.Secondary : default;
            list.AddRange([m.M11, m.M12, m.M13, second.X, m.M21, m.M22, m.M23, second.Y, m.M31, m.M32, m.M33, second.Z,
                m.M41, m.M42, m.M43, 1, e.Color.X, e.Color.Y, e.Color.Z, e.Solid ? 2 : 1]);
        }
        foreach (var (model, list) in _batches)
        {
            if (list.Count == 0) continue;
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _models[model].Instances);
            _gl.BufferData<float>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(list), BufferUsageARB.StreamDraw);
        }
    }

    void DrawEntities(uint program)
    {
        Set(program, "uInstanced", 1);
        Set(program, "uKind", 1);
        Set(program, "uModel", Matrix4x4.Identity);
        foreach (var (model, list) in _batches)
        {
            if (list.Count == 0) continue;
            _gl.BindVertexArray(_models[model].Array);
            _gl.DrawElementsInstanced(PrimitiveType.Triangles, (uint)_models[model].Count, DrawElementsType.UnsignedInt, null, (uint)(list.Count / 20));
        }
    }

    void DrawCredits(Target target)
    {
        if (_credits == 0) return;
        var size = CreditsIn(target.Height) * 2 / new Vector2(target.Width, target.Height);
        Overlay(_credits, 1 - size.X, 1 - size.Y, 1, 1);   // bottom right, because rows go down
    }

    Vector2 CreditsIn(int height) => new Vector2(_creditsSize.Width, _creditsSize.Height) * Math.Max(height / 1080f, 0.45f);

    /// <summary>A message and a bar instead of the world, while that is still loading.</summary>
    public void DrawMessage(string text, double progress, RenderSettings settings)
    {
        var target = GetTarget(settings);
        if (!_messages.TryGetValue(text, out var message)) _messages[text] = message = MakeMessage(text);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.OutputBuffer);
        _gl.Viewport(0, 0, (uint)target.Width, (uint)target.Height);
        _gl.Disable(EnableCap.DepthTest);
        _gl.ClearColor(0.055f, 0.075f, 0.11f, 1);
        _gl.Clear(ClearBufferMask.ColorBufferBit);
        // Sizes are for a picture that is 1080 rows high.
        float x = 2f * target.Height / 1080 / target.Width, y = 2f / 1080;
        float w = message.Size.Width * x / 2, h = message.Size.Height * y / 2;
        Overlay(message.Texture, -w, -h - 40 * y, w, h - 40 * y);
        const int bar = 260, thickness = 6, below = 50;
        Overlay(_barBack, -bar * x, below * y, bar * x, (below + thickness) * y);
        Overlay(_barFront, -bar * x, below * y, (-bar + 2 * bar * (float)Math.Clamp(progress, 0.02, 1)) * x, (below + thickness) * y);
    }

    /// <summary>For writing and drawing over the frame that was just drawn. Call End on it before reading the frame.</summary>
    internal OverlayPainter BeginOverlays(RenderSettings settings)
    {
        var target = GetTarget(settings);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.OutputBuffer);
        _gl.Viewport(0, 0, (uint)target.Width, (uint)target.Height);
        _overlays.Begin(target.Width, target.Height, CreditsIn(target.Height));
        return _overlays;
    }

    void Overlay(uint texture, float left, float top, float right, float bottom)
    {
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        _gl.UseProgram(_overlay);
        Set(_overlay, "uPicture", 0);
        _gl.Uniform4(Uniform(_overlay, "uRect"), left, top, right, bottom);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        _gl.BindVertexArray(_empty);
        _gl.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        _gl.Disable(EnableCap.Blend);
    }

    // ---- reading frames back

    public static int VideoFrameSize(int width, int height) => width * height * 3 / 2;

    /// <summary>Converts the last frame to NV12 and starts copying it into the buffer, without waiting for the GPU.</summary>
    public void StartVideoRead(RenderSettings settings, uint pixelBuffer)
    {
        var target = GetTarget(settings);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.VideoBuffer);
        _gl.Viewport(0, 0, (uint)target.Width, (uint)(target.Height * 3 / 2));
        _gl.Disable(EnableCap.DepthTest);
        _gl.UseProgram(_nv12);
        Set(_nv12, "uPicture", 0);
        _gl.Uniform2(Uniform(_nv12, "uSize"), target.Width, target.Height);
        _gl.BindTexture(TextureTarget.Texture2D, target.Output);
        _gl.BindVertexArray(_empty);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, pixelBuffer);
        _gl.ReadPixels(0, 0, (uint)target.Width, (uint)(target.Height * 3 / 2), PixelFormat.Red, PixelType.UnsignedByte, null);
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);
    }

    public uint CreatePixelBuffer(int size)
    {
        var buffer = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, buffer);
        _gl.BufferData(BufferTargetARB.PixelPackBuffer, (nuint)size, null, BufferUsageARB.StreamRead);
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);
        return buffer;
    }

    public void FinishVideoRead(uint pixelBuffer, Span<byte> destination)
    {
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, pixelBuffer);
        var data = _gl.MapBufferRange(BufferTargetARB.PixelPackBuffer, 0, (nuint)destination.Length, MapBufferAccessMask.ReadBit);
        if (data is not null) new ReadOnlySpan<byte>(data, destination.Length).CopyTo(destination);
        _gl.UnmapBuffer(BufferTargetARB.PixelPackBuffer);
        _gl.BindBuffer(BufferTargetARB.PixelPackBuffer, 0);
    }

    public GpuTimer CreateTimer() => new(_gl);

    public void DeletePixelBuffer(uint buffer) => _gl.DeleteBuffer(buffer);

    public SKBitmap ReadPicture(RenderSettings settings)
    {
        var target = GetTarget(settings);
        var bitmap = new SKBitmap(new SKImageInfo(target.Width, target.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.OutputBuffer);
        _gl.ReadPixels(0, 0, (uint)target.Width, (uint)target.Height, PixelFormat.Rgba, PixelType.UnsignedByte, (void*)bitmap.GetPixels());
        return bitmap;
    }

    // ---- set-up

    Target GetTarget(RenderSettings s)
    {
        // Antialiasing and scaling do not combine, so a scaled picture is drawn without it.
        var scaled = s.Scale < 1;
        var samples = scaled ? 1 : Math.Max(1, s.Samples);
        int w = scaled ? Math.Max(16, (int)(s.Width * s.Scale)) : s.Width, h = scaled ? Math.Max(16, (int)(s.Height * s.Scale)) : s.Height;
        var key = (s.Width, s.Height, w, h, samples);
        if (_targets.TryGetValue(key, out var t)) return t;
        t = new() { SceneWidth = w, SceneHeight = h, Width = s.Width, Height = s.Height };
        t.Output = Texture(s.Width, s.Height, InternalFormat.Rgba8, PixelFormat.Rgba, PixelType.UnsignedByte, TextureMinFilter.Linear);
        t.OutputBuffer = ColorBuffer(t.Output);
        // On a processor, copying a picture takes a noticeable time, so it is drawn where it is needed when it can be.
        t.IsDirect = _simple && !scaled && samples == 1;
        if (!t.IsDirect) t.SceneColor = Storage(InternalFormat.Rgba8);
        t.SceneDepth = Storage(InternalFormat.DepthComponent32f);
        t.SceneBuffer = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, t.SceneBuffer);
        if (t.IsDirect) _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, t.Output, 0);
        else _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, t.SceneColor);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, t.SceneDepth);
        Verify();
        t.Video = Texture(s.Width, s.Height * 3 / 2, InternalFormat.R8, PixelFormat.Red, PixelType.UnsignedByte, TextureMinFilter.Nearest);
        t.VideoBuffer = ColorBuffer(t.Video);
        return _targets[key] = t;

        uint Storage(InternalFormat format)
        {
            var r = _gl.GenRenderbuffer();
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, r);
            _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples > 1 ? (uint)samples : 0, format, (uint)w, (uint)h);
            return r;
        }
    }

    /// <summary>Frees the buffers of picture sizes that nobody uses any more.</summary>
    public void TrimTargets(IReadOnlySet<(int Width, int Height)> inUse)
    {
        foreach (var (key, t) in _targets.Where(p => !inUse.Contains((p.Value.Width, p.Value.Height))).ToList())
        {
            Free(t);
            _targets.Remove(key);
        }
    }

    void Free(Target t)
    {
        _gl.DeleteFramebuffer(t.SceneBuffer);
        _gl.DeleteFramebuffer(t.OutputBuffer);
        _gl.DeleteFramebuffer(t.VideoBuffer);
        _gl.DeleteRenderbuffer(t.SceneColor);
        _gl.DeleteRenderbuffer(t.SceneDepth);
        _gl.DeleteTexture(t.Output);
        _gl.DeleteTexture(t.Video);
    }

    uint ColorBuffer(uint texture)
    {
        var f = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, f);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
        Verify();
        return f;
    }

    void Verify()
    {
        var status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete) throw new InvalidOperationException($"The graphics driver refused a frame buffer: {status}.");
    }

    uint Texture(int width, int height, InternalFormat format, PixelFormat pixels, PixelType type, TextureMinFilter filter)
    {
        var t = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, t);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, format, (uint)width, (uint)height, 0, pixels, type, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)filter);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)filter);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return t;
    }

    uint MeshArray(MeshData mesh, out uint vertices, out uint indices)
    {
        var array = _gl.GenVertexArray();
        _gl.BindVertexArray(array);
        vertices = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vertices);
        _gl.BufferData<Vertex>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(mesh.Vertices), BufferUsageARB.StaticDraw);
        indices = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, indices);
        _gl.BufferData<uint>(BufferTargetARB.ElementArrayBuffer, CollectionsMarshal.AsSpan(mesh.Indices), BufferUsageARB.StaticDraw);
        VertexAttributes();
        return array;
    }

    void VertexAttributes()
    {
        Attribute(0, 3, VertexAttribPointerType.Float, false, Vertex.SizeInBytes, 0);
        Attribute(1, 4, VertexAttribPointerType.Int2101010Rev, true, Vertex.SizeInBytes, 12);
        Attribute(2, 2, VertexAttribPointerType.Float, false, Vertex.SizeInBytes, 16);
        Attribute(3, 4, VertexAttribPointerType.UnsignedByte, true, Vertex.SizeInBytes, 24);
    }

    void Attribute(uint index, int size, VertexAttribPointerType type, bool normalized, uint stride, int offset)
    {
        _gl.EnableVertexAttribArray(index);
        _gl.VertexAttribPointer(index, size, type, normalized, stride, (void*)offset);
    }

    void AddModel(EntityModel model)
    {
        var mesh = EntityModels.Build(model);
        var array = MeshArray(mesh, out _, out _);
        var instances = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, instances);
        InstanceAttributes();
        _models[model] = (array, instances, mesh.Indices.Count);
    }

    /// <summary>A matrix and a colour for each instance, from the buffer that is bound now.</summary>
    void InstanceAttributes()
    {
        for (var i = 0u; i < 5; i++)
        {
            Attribute(4 + i, 4, VertexAttribPointerType.Float, false, 80, (int)i * 16);
            _gl.VertexAttribDivisor(4 + i, 1);
        }
    }

    uint TreeArray(TreeModel model, uint instances)
    {
        var array = _gl.GenVertexArray();
        _gl.BindVertexArray(array);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _trees[model].Vertices);
        VertexAttributes();
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _trees[model].Indices);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, instances);
        InstanceAttributes();
        return array;
    }

    (uint, SKSizeI) MakeCredits(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (0, default);
        const int height = 20;
        var lines = text.Split('\n');
        using var font = new SKFont(SKTypeface.Default, 14);
        var size = new SKSizeI((int)lines.Max(l => font.MeasureText(l)) + 16, lines.Length * height + 6);
        using var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(255, 255, 255, 150));
            using var paint = new SKPaint { Color = new SKColor(30, 30, 30), IsAntialias = true };
            for (var i = 0; i < lines.Length; i++) canvas.DrawText(lines[i], size.Width - 8, (i + 1) * height - 3, SKTextAlign.Right, font, paint);
        }
        return (PictureTexture(bitmap), size);
    }

    (uint, SKSizeI) MakeMessage(string text)
    {
        using var font = new SKFont(SKTypeface.Default, 64);
        var size = new SKSizeI(Math.Min((int)font.MeasureText(text) + 8, 4096), 88);
        using var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { Color = new SKColor(236, 240, 245), IsAntialias = true };
            canvas.DrawText(text, size.Width / 2f, 64, SKTextAlign.Center, font, paint);
        }
        return (PictureTexture(bitmap), size);
    }

    uint OneColor(SKColor color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(color);
        return PictureTexture(bitmap);
    }

    uint PictureTexture(SKBitmap bitmap)
    {
        var t = Texture(bitmap.Width, bitmap.Height, InternalFormat.Rgba8, PixelFormat.Rgba, PixelType.UnsignedByte, TextureMinFilter.Linear);
        _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)bitmap.Width, (uint)bitmap.Height, PixelFormat.Rgba, PixelType.UnsignedByte, (void*)bitmap.GetPixels());
        return t;
    }

    uint Program(string vertex, string fragment, params string[] defines)
    {
        uint Shader(ShaderType type, string source)
        {
            var s = _gl.CreateShader(type);
            _gl.ShaderSource(s, defines.Length > 0 || _simple ? source.Replace("#version 450 core", "#version 450 core" + string.Concat(defines.Append("SIMPLE").Select(d => $"\n#define {d}"))) : source);
            _gl.CompileShader(s);
            if (_gl.GetShader(s, ShaderParameterName.CompileStatus) == 0) throw new InvalidOperationException($"{type}: {_gl.GetShaderInfoLog(s)}");
            return s;
        }
        uint v = Shader(ShaderType.VertexShader, vertex), f = Shader(ShaderType.FragmentShader, fragment), p = _gl.CreateProgram();
        _gl.AttachShader(p, v);
        _gl.AttachShader(p, f);
        _gl.LinkProgram(p);
        if (_gl.GetProgram(p, ProgramPropertyARB.LinkStatus) == 0) throw new InvalidOperationException(_gl.GetProgramInfoLog(p));
        _gl.DeleteShader(v);
        _gl.DeleteShader(f);
        return p;
    }

    int Uniform(uint program, string name) =>
        _uniforms.TryGetValue((program, name), out var l) ? l : _uniforms[(program, name)] = _gl.GetUniformLocation(program, name);
    void Set(uint program, string name, int v) => _gl.Uniform1(Uniform(program, name), v);
    void Set(uint program, string name, float v) => _gl.Uniform1(Uniform(program, name), v);
    void Set(uint program, string name, Vector3 v) => _gl.Uniform3(Uniform(program, name), v.X, v.Y, v.Z);
    void Set(uint program, string name, Vector4 v) => _gl.Uniform4(Uniform(program, name), v.X, v.Y, v.Z, v.W);
    void Set(uint program, string name, Matrix4x4 m) => _gl.UniformMatrix4(Uniform(program, name), 1, false, (float*)&m);

    public static Vector3 ParseColor(string hex)
    {
        var v = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new((v >> 16 & 255) / 255f, (v >> 8 & 255) / 255f, (v & 255) / 255f);
    }

    public void Dispose()
    {
        foreach (var t in _targets.Values) Free(t);
        _targets.Clear();
    }
}
