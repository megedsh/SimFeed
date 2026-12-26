using System.Globalization;
using System.Numerics;
using NavigationToolkit.Interfaces;
using NavigationToolkit.Model;
using NavigationToolkit.Model.LocalTangentPlane;
using NavigationToolkit.Utils;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Rendering;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>An entity with overlays, as it is in this frame.</summary>
readonly record struct MarkedEntity(string Id, EntityInfo Info, ILtpConversionContext Frame, Attitude Attitude, Vector3 Size, LtpVelocity? Velocity, EntityOverlays Overlays, string MountId, string[] Classification, string[] Text);

/// <summary>What is written and drawn over the picture about its camera and about entities.</summary>
public static class Overlays
{
    const float Near = 0.5f;
    /// <summary>The box around something tiny is not smaller than this, in pixels of full HD.</summary>
    const float SmallestBox = 14;
    const float VelocitySeconds = 1;

    /// <summary>Returns the lower right corner of what it wrote.</summary>
    internal static Vector2 ForCamera(OverlayPainter paint, CameraOverlays shown, in SceneView view, double? ground)
    {
        float left = 20 * paint.Scale, top = 16 * paint.Scale, right = 0;
        foreach (var (overlay, line) in CameraLines(view, ground))
        {
            if (shown.Of(overlay) is not { } style) continue;
            paint.Text(left, top, line, style.Paint, style.BackgroundPaint);
            top += paint.LineHeight;
            right = Math.Max(right, left + paint.TextWidth(line));
        }
        return right == 0 ? default : new(right, top);
    }

    /// <summary>
    /// Writes the text of the camera in the lower left corner, above the map credits when it is too wide to stand beside them.
    /// Returns the upper right corner of what it wrote.
    /// </summary>
    internal static Vector2 ForCameraText(OverlayPainter paint, OverlayStyle style, string text)
    {
        float left = 20 * paint.Scale, edge = 16 * paint.Scale;
        var lines = text.ReplaceLineEndings("\n").Split('\n').SelectMany(l => Wrap(l, paint.Width - 2 * left, paint.TextWidth)).Select(TextOrder.LeftToRight).ToList();
        var right = left + lines.Max(paint.TextWidth);
        var bottom = paint.Height - (right + edge > paint.Width - paint.Credits.X ? paint.Credits.Y : 0) - edge;
        var top = Math.Max(bottom - lines.Count * paint.LineHeight, 0);
        for (var i = 0; i < lines.Count; i++) paint.Text(left, top + i * paint.LineHeight, lines[i], style.Paint, style.BackgroundPaint);
        return new(right, top);
    }

    /// <summary>Breaks a line that is too wide between words, and a word that is too wide anywhere.</summary>
    internal static IEnumerable<string> Wrap(string line, float room, Func<string, float> width)
    {
        while (width(line) > room)
        {
            // Whole letters only: some take two chars.
            int fits = 0, space = 0;
            foreach (var letter in line.EnumerateRunes())
            {
                if (fits > 0 && width(line[..(fits + letter.Utf16SequenceLength)]) > room) break;
                fits += letter.Utf16SequenceLength;
                if (fits < line.Length && line[fits] == ' ') space = fits;
            }
            if (fits == line.Length) break;
            var end = space > 0 ? space : fits;
            yield return line[..end];
            line = line[end..].TrimStart(' ');
        }
        yield return line;
    }

    /// <summary>In the order in which they are written, whichever was added first.</summary>
    public static (CameraOverlay Overlay, string Text)[] CameraLines(in SceneView view, double? ground)
    {
        var at = view.Camera.Origin;
        var f = view.Forward;
        return
        [
            (CameraOverlay.FieldOfView, Text($"FOV {2 * AngleUtils.RadToDeg(Math.Atan(view.TanHalfWidth)):0.0}°")),
            (CameraOverlay.Position, Position(at)),
            (CameraOverlay.Height, ground is { } g ? Text($"AGL {at.Altitude - g:0.0} m") : "AGL -"),
            (CameraOverlay.Direction, Text($"PAN {Degrees360(Math.Atan2(f.X, f.Y)):000.0}° N  TILT {Math.Asin(Math.Clamp(f.Z, -1, 1)) * 180 / Math.PI:+0.0;-0.0;0.0}° HOR")),
        ];
    }

    internal static void ForEntity(OverlayPainter paint, MarkedEntity e, in SceneView view, Vector3 right, Vector3 up, Vector2 cameraText, Vector2? cornerText)
    {
        var lens = new Lens(view, right, up, paint.Width, paint.Height);
        var toCamera = e.Frame.MatrixTo(view.Camera);
        // The models are one metre in each direction, on their bottom centre.
        var model = Matrix4x4.CreateScale(e.Size) * e.Attitude.ToMatrix() * toCamera;
        var middle = Vector3.Transform(new Vector3(0, 0, 0.5f), model);
        if (!lens.Frame(e.Info.Model, model, out var center, out var min, out var max)) return;
        // Something tiny still gets a box that can be seen.
        var least = new Vector2(SmallestBox * paint.Scale / 2);
        (min, max) = (Vector2.Min(min, (min + max) / 2 - least), Vector2.Max(max, (min + max) / 2 + least));
        if (max.X < 0 || max.Y < 0 || min.X > paint.Width || min.Y > paint.Height) return;

        if (e.Overlays.Of(EntityOverlay.BoundingBox, e.MountId) is { } box) paint.Frame(min, max, box.Paint, (float)box.Thickness);
        if (e.Velocity is { } v && e.Overlays.Of(EntityOverlay.Velocity, e.MountId) is { } arrow)
        {
            // To where it is one second later.
            var later = middle + Vector3.TransformNormal(new Vector3((float)v.East, (float)v.North, (float)v.Up) * VelocitySeconds, toCamera);
            if (lens.See(middle, later, out var from, out var to))
            {
                paint.Line(from, to, arrow.Paint, (float)arrow.Thickness);
                if ((to - from).Length() > 12 * paint.Scale)
                {
                    var back = Vector2.Normalize(from - to) * 12 * paint.Scale;
                    var side = new Vector2(-back.Y, back.X) * 0.5f;
                    paint.Line(to, to + back + side, arrow.Paint, (float)arrow.Thickness);
                    paint.Line(to, to + back - side, arrow.Paint, (float)arrow.Thickness);
                }
            }
        }

        var lines = new List<(string Text, OverlayStyle Style)>();
        if (e.Overlays.Of(EntityOverlay.Id, e.MountId) is { } id) lines.Add((e.Id, id));
        if (e.Overlays.Of(EntityOverlay.Classification, e.MountId) is { } classification) AddLines(e.Classification, classification);
        if (e.Overlays.Of(EntityOverlay.Text, e.MountId) is { } text) AddLines(e.Text, text);
        if (e.Overlays.Of(EntityOverlay.Position, e.MountId) is { } position) lines.Add((Position(e.Frame.Origin), position));
        if (e.Overlays.Of(EntityOverlay.Velocity, e.MountId) is { } velocity) lines.Add((Velocity(e.Velocity), velocity));
        if (lines.Count == 0) return;
        void AddLines(string[] text, OverlayStyle style) => lines.AddRange(text.Select(l => (l, style)));
        // Above the entity, but never outside the picture.
        var width = lines.Max(l => paint.TextWidth(l.Text));
        var left = Math.Clamp(center.X - width / 2, 8 * paint.Scale, Math.Max(paint.Width - width, 16 * paint.Scale) - 8 * paint.Scale);
        var top = Math.Clamp(min.Y - 8 * paint.Scale - lines.Count * paint.LineHeight, 0, Math.Max(paint.Height - lines.Count * paint.LineHeight, 0));
        // The text about the camera stays readable.
        if (top < cameraText.Y && left < cameraText.X + 16 * paint.Scale) top = Math.Max(max.Y + 8 * paint.Scale, cameraText.Y + 8 * paint.Scale);
        if (cornerText is { } corner && top + lines.Count * paint.LineHeight > corner.Y && left < corner.X + 16 * paint.Scale) top = corner.Y - 8 * paint.Scale - lines.Count * paint.LineHeight;
        foreach (var (line, style) in lines)
        {
            paint.Text(left, top, line, style.Paint, style.BackgroundPaint);
            top += paint.LineHeight;
        }
    }

    public static string Position(LlaPosition p) => Text($"LAT {p.Latitude:0.000000}° LON {p.Longitude:0.000000}° ALT {p.Altitude:0.0} m");

    public static string Velocity(LtpVelocity? velocity)
    {
        if (velocity is not { } v) return "VEL -";
        var level = Math.Sqrt(v.East * v.East + v.North * v.North);
        return Text($"VEL {level:0.0} m/s HDG {Degrees360(Math.Atan2(v.East, v.North)):000}° UP {v.Up:+0.0;-0.0;0.0} m/s");
    }

    /// <summary>The lines of a text, in the order in which they are drawn.</summary>
    internal static string[] Lines(string? text) => text is null ? [] : [.. text.ReplaceLineEndings("\n").Split('\n').Select(TextOrder.LeftToRight)];

    /// <summary>What the client says the entity is, or else its model: "FixedWingDrone" becomes "Fixed wing drone".</summary>
    public static string Classification(EntityInfo e) => e.Classification ?? e.Model switch
    {
        EntityModel.Boeing737 => "Boeing 737",
        var m => string.Concat(m.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString())),
    };

    static double Degrees360(double radians) => (radians * 180 / Math.PI + 360) % 360;
    static string Text(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>From places relative to the camera to pixels.</summary>
    internal readonly record struct Lens(SceneView View, Vector3 Right, Vector3 Up, int Width, int Height)
    {
        Vector2 Project(Vector3 p)
        {
            var ahead = Vector3.Dot(p, View.Forward);
            return new((Vector3.Dot(p, Right) / (ahead * View.TanHalfWidth) + 1) / 2 * Width, (1 - Vector3.Dot(p, Up) / (ahead * View.TanHalfHeight)) / 2 * Height);
        }

        /// <summary>False for what is behind the camera.</summary>
        public bool See(Vector3 p, out Vector2 at)
        {
            var ahead = Vector3.Dot(p, View.Forward) >= Near;
            at = ahead ? Project(p) : default;
            return ahead;
        }

        /// <summary>The rectangle around an entity. False when its middle is behind the camera or lost in the haze.</summary>
        public bool Frame(EntityModel shape, Matrix4x4 model, out Vector2 center, out Vector2 min, out Vector2 max)
        {
            var middle = Vector3.Transform(new Vector3(0, 0, 0.5f), model);
            var seen = See(middle, out center) && middle.Length() <= View.Sight;
            (min, max) = (center, center);
            if (!seen) return false;
            foreach (var point in EntityModels.Outline(shape))
            {
                if (!See(Vector3.Transform(point, model), out var p)) continue;
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return true;
        }

        /// <summary>The part of a line that is in front of the camera.</summary>
        public bool See(Vector3 a, Vector3 b, out Vector2 from, out Vector2 to)
        {
            (from, to) = (default, default);
            float da = Vector3.Dot(a, View.Forward) - Near, db = Vector3.Dot(b, View.Forward) - Near;
            if (da < 0 && db < 0) return false;
            if (da < 0) a = Vector3.Lerp(a, b, da / (da - db) + 1e-4f);
            else if (db < 0) b = Vector3.Lerp(b, a, db / (db - da) + 1e-4f);
            (from, to) = (Project(a), Project(b));
            return true;
        }
    }
}
