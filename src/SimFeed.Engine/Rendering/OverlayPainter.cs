using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.OpenGL;
using SkiaSharp;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// Writes text and draws lines over a finished picture. Each letter is made once for each text size, when it is
/// first needed, so a frame costs the graphics card next to nothing. Positions are pixels from the upper left corner.
/// </summary>
sealed unsafe class OverlayPainter(GL gl, uint program)
{
    const int LettersAcross = 32, LettersDown = 16;
    /// <summary>Making a letter takes time, so a frame with many new ones leaves some for the next frames.</summary>
    const int NewLettersPerFrame = 40;
    /// <summary>A full sheet starts again when it lacks letters, but not in every frame: the video may show more letters than fit.</summary>
    const double SecondsBetweenSheets = 30;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    readonly record struct Corner(Vector2 Position, Vector2 Uv, uint Color);

    /// <summary>A sheet with a cell for each letter. The first cell is plain white, for the space and for areas.</summary>
    sealed record Letters(uint Texture, int Size, int CellWidth, int CellHeight, SKTypeface Face)
    {
        public readonly Dictionary<Rune, (int Cell, float Advance)> Known = [];
        public long StartedAt;
        public bool LacksLetters;
        public Vector2 Sheet => new(CellWidth * LettersAcross, CellHeight * LettersDown);
    }

    readonly Dictionary<int, Letters> _letters = [];
    /// <summary>Fonts for letters that the usual one does not have.</summary>
    readonly List<SKTypeface> _otherFaces = [];
    /// <summary>Letters that no font has. Looking through all fonts again would take long.</summary>
    readonly HashSet<Rune> _missing = [];
    int _newLetters;
    readonly List<Corner> _corners = [];
    uint _array, _buffer;
    Letters _now = null!;
    int _width, _height;

    /// <summary>The height of a line of text.</summary>
    public float LineHeight => _now.CellHeight;
    public int Width => _width;
    public int Height => _height;
    /// <summary>For lengths that look the same in every video: 1 in full HD.</summary>
    public float Scale { get; private set; }
    /// <summary>The size of the map credits in the lower right corner.</summary>
    public Vector2 Credits { get; private set; }

    public void Begin(int width, int height, Vector2 credits)
    {
        (_width, _height, Scale, Credits) = (width, height, Math.Max(height / 1080f, 0.5f), credits);
        var size = (int)MathF.Round(22 * Scale);
        if (!_letters.TryGetValue(size, out _now!)) _letters[size] = _now = MakeLetters(size);
        if (_now.LacksLetters && Stopwatch.GetElapsedTime(_now.StartedAt).TotalSeconds > SecondsBetweenSheets) StartSheet(_now);
        _newLetters = 0;
        _corners.Clear();
    }

    /// <summary>One line, on a background that keeps it readable on snow and at night.</summary>
    public void Text(float left, float top, string text, Vector4 color, Vector4 background)
    {
        var width = TextWidth(text);
        Rectangle(new(left - 5 * Scale, top), new(left + width + 5 * Scale, top + LineHeight), Pack(background));
        foreach (var letter in text.EnumerateRunes())
        {
            var (cell, advance) = Find(letter);
            Vector2 at = new(MathF.Round(left), MathF.Round(top)), size = new(_now.CellWidth, _now.CellHeight);
            var uv = new Vector2(cell % LettersAcross, cell / LettersAcross) * size / _now.Sheet;
            if (cell != 0) Quad(at, at + new Vector2(size.X, 0), at + size, at + new Vector2(0, size.Y), uv, uv + size / _now.Sheet, Pack(color));
            left += advance;
        }
    }

    public float TextWidth(string text)
    {
        var width = 0f;
        foreach (var letter in text.EnumerateRunes()) width += Find(letter).Advance;
        return width;
    }

    public void Line(Vector2 from, Vector2 to, Vector4 color, float thickness)
    {
        var along = to - from;
        if (along.LengthSquared() < 0.01f) return;
        var side = Vector2.Normalize(new(-along.Y, along.X)) * MathF.Max(thickness * Scale, 1) / 2;
        Solid(from + side, to + side, to - side, from - side, Pack(color));
    }

    /// <summary>The outline of a rectangle. Its lines do not overlap, so they are equally opaque at the corners.</summary>
    public void Frame(Vector2 min, Vector2 max, Vector4 color, float thickness)
    {
        var t = MathF.Max(MathF.Round(thickness * Scale), 1);
        (min, max) = (new(MathF.Round(min.X), MathF.Round(min.Y)), new(MathF.Round(max.X), MathF.Round(max.Y)));
        var paint = Pack(color);
        Rectangle(min - new Vector2(t), new(max.X + t, min.Y), paint);
        Rectangle(new(min.X - t, max.Y), max + new Vector2(t), paint);
        Rectangle(new(min.X - t, min.Y), new(min.X, max.Y), paint);
        Rectangle(new(max.X, min.Y), new(max.X + t, max.Y), paint);
    }

    void Rectangle(Vector2 from, Vector2 to, uint color) => Solid(from, new(to.X, from.Y), to, new(from.X, to.Y), color);

    // The first cell is white, so that plain areas can use the same picture.
    void Solid(Vector2 a, Vector2 b, Vector2 c, Vector2 d, uint color)
    {
        var uv = new Vector2(_now.CellWidth, _now.CellHeight) / 2 / _now.Sheet;
        Quad(a, b, c, d, uv, uv, color);
    }

    void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 uv0, Vector2 uv1, uint color)
    {
        Corner At(Vector2 p, Vector2 uv) => new(new(p.X / _width * 2 - 1, p.Y / _height * 2 - 1), uv, color);   // rows go down
        Corner first = At(a, uv0), third = At(c, uv1);
        _corners.AddRange([first, At(b, new(uv1.X, uv0.Y)), third, first, third, At(d, new(uv0.X, uv1.Y))]);
    }

    static uint Pack(Vector4 color)
    {
        var alpha = color.W;
        static uint Byte(float v) => (uint)(Math.Clamp(v, 0, 1) * 255);
        return Byte(color.X * alpha) | Byte(color.Y * alpha) << 8 | Byte(color.Z * alpha) << 16 | Byte(alpha) << 24;
    }

    public void End()
    {
        if (_corners.Count == 0) return;
        if (_array == 0)
        {
            _array = gl.GenVertexArray();
            _buffer = gl.GenBuffer();
            gl.BindVertexArray(_array);
            gl.BindBuffer(BufferTargetARB.ArrayBuffer, _buffer);
            for (var i = 0u; i < 3; i++) gl.EnableVertexAttribArray(i);
            gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, (uint)sizeof(Corner), (void*)0);
            gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, (uint)sizeof(Corner), (void*)8);
            gl.VertexAttribPointer(2, 4, VertexAttribPointerType.UnsignedByte, true, (uint)sizeof(Corner), (void*)16);
        }
        gl.BindVertexArray(_array);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _buffer);
        gl.BufferData<Corner>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(_corners), BufferUsageARB.StreamDraw);
        gl.Disable(EnableCap.DepthTest);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        gl.UseProgram(program);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _now.Texture);
        gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)_corners.Count);
        gl.Disable(EnableCap.Blend);
    }

    Letters MakeLetters(int size)
    {
        var face = SKTypeface.FromFamilyName(OperatingSystem.IsWindows() ? "Consolas" : "monospace") ?? SKTypeface.Default;
        // Wide enough for Chinese, which is as wide as it is high.
        var letters = new Letters(gl.GenTexture(), size, size + 4, (int)MathF.Ceiling(size * 1.3f), face);
        gl.BindTexture(TextureTarget.Texture2D, letters.Texture);
        gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)letters.Sheet.X, (uint)letters.Sheet.Y, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        StartSheet(letters);
        return letters;
    }

    void StartSheet(Letters letters)
    {
        letters.Known.Clear();
        (letters.StartedAt, letters.LacksLetters) = (Stopwatch.GetTimestamp(), false);
        using var font = new SKFont(letters.Face, letters.Size);
        letters.Known[new(' ')] = (0, font.MeasureText(" "));
        Draw(letters, 0, canvas => canvas.Clear(SKColors.White));
        Add(letters, new('?'), letters.Face);
    }

    /// <summary>
    /// The cell of a letter. One that the usual font does not have comes from another font of this computer, or becomes a
    /// question mark. One that has to wait for a later frame is a space until then.
    /// </summary>
    (int Cell, float Advance) Find(Rune letter)
    {
        if (_now.Known.TryGetValue(letter, out var known)) return known;
        if (Rune.IsControl(letter) || _missing.Contains(letter)) return _now.Known[new('?')];
        if (_now.Known.Count >= LettersAcross * LettersDown)
        {
            _now.LacksLetters = true;
            return _now.Known[new('?')];
        }
        if (_newLetters >= NewLettersPerFrame && !letter.IsAscii) return _now.Known[new(' ')];
        _newLetters++;
        if (FaceFor(letter.Value) is { } face) return Add(_now, letter, face);
        _missing.Add(letter);
        return _now.Known[new('?')];
    }

    (int Cell, float Advance) Add(Letters letters, Rune letter, SKTypeface face)
    {
        var cell = letters.Known.Count;
        using var font = new SKFont(face, letters.Size);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        Draw(letters, cell, canvas => canvas.DrawText(letter.ToString(), 1, letters.Size, SKTextAlign.Left, font, paint));
        return letters.Known[letter] = (cell, font.MeasureText(letter.ToString()));
    }

    SKTypeface? FaceFor(int letter)
    {
        if (Has(_now.Face)) return _now.Face;
        if (_otherFaces.Find(Has) is { } used) return used;
        // Skia finds a font for a letter on Windows. On Linux it only knows which fonts there are.
        var found = SKFontManager.Default.MatchCharacter(letter) ?? (OperatingSystem.IsLinux() ? SKFontManager.Default.FontFamilies.Select(f => SKFontManager.Default.MatchFamily(f)).FirstOrDefault(f => f is not null && Has(f)) : null);
        if (found is not null) _otherFaces.Add(found);
        return found;

        bool Has(SKTypeface face)
        {
            using var font = new SKFont(face);
            return font.ContainsGlyph(letter);
        }
    }

    void Draw(Letters letters, int cell, Action<SKCanvas> draw)
    {
        using var picture = new SKBitmap(new SKImageInfo(letters.CellWidth, letters.CellHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(picture))
        {
            canvas.Clear(SKColors.Transparent);
            draw(canvas);
        }
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, letters.Texture);
        gl.TexSubImage2D(TextureTarget.Texture2D, 0, cell % LettersAcross * letters.CellWidth, cell / LettersAcross * letters.CellHeight, (uint)letters.CellWidth, (uint)letters.CellHeight,
            PixelFormat.Rgba, PixelType.UnsignedByte, (void*)picture.GetPixels());
    }
}
