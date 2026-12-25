using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using NavigationToolkit.Interfaces;
using NavigationToolkit.Utils;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Rendering;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>What the flight HUD shows: knots, feet above sea level, and the pitch and roll of the mount in degrees.</summary>
public readonly record struct HudReading(double Knots, double Feet, double Pitch, double Roll)
{
    /// <summary>The indicated airspeed, which is lower than the true one in thin air. There is no wind in the simulation.</summary>
    public static HudReading Of(double metresPerSecond, double metresAboveSea, double pitch, double roll)
    {
        var density = Math.Pow(Math.Max(1 - 2.25577e-5 * metresAboveSea, 0), 4.2559);   // compared with sea level, in the standard atmosphere
        return new(metresPerSecond * Math.Sqrt(density) * 3600 / 1852, metresAboveSea / 0.3048, Around(pitch), Around(roll));
        static double Around(double degrees) => AngleUtils.Normalize(degrees + 180) - 180;   // 355 is 5 down
    }
}

/// <summary>The speed of a mount, from where it is in each frame, because nobody sends it.</summary>
public sealed class Speedometer
{
    const double Smoothing = 0.5;     // seconds
    const double Fastest = 1500;      // metres per second. Anything above is a jump to another place.
    ILtpConversionContext? _last;
    long _lastAt;
    double _speed;

    /// <summary>Metres per second. The first call has nothing to compare with and gives 0.</summary>
    public double At(long now, ILtpConversionContext place)
    {
        var seconds = Stopwatch.GetElapsedTime(_lastAt, now).TotalSeconds;
        if (_last is not null)
        {
            if (seconds <= 0) return _speed;
            var speed = place.EcefToLtp(_last.EcefOrigin).Length() / seconds;
            if (speed < Fastest) _speed += (speed - _speed) * (1 - Math.Exp(-seconds / Smoothing));
        }
        (_last, _lastAt) = (place, now);
        return _speed;
    }
}

/// <summary>
/// A simple flight HUD: a speed tape, an altitude tape, and a horizon with pitch marks around an aircraft symbol. It shows
/// how the mount flies, so panning, tilting and zooming the camera do not move the horizon.
/// </summary>
static class Hud
{
    const float PixelsPerDegree = 13;   // in full HD

    /// <summary>Everything stays below the top, where the text about the camera ends.</summary>
    public static void Draw(OverlayPainter paint, OverlayStyle style, HudReading now, float top)
    {
        var unit = paint.Height / 1080f;
        var middle = new Vector2(paint.Width, paint.Height) / 2;
        var half = Math.Min(290 * unit, middle.Y - top - 2.5f * paint.LineHeight);
        if (half <= 0) return;
        var lines = new List<(Vector2 From, Vector2 To)>();
        var words = new List<(Vector2 At, string Text)>();   // the left end, half way up the letters

        Tape(-1, "KIAS", now.Knots, 5, 20, 5);
        Tape(1, "ALT MSL", now.Feet, 50, 200, 0.5f);
        Horizon();
        Aircraft();

        // First all of the dark edges, so that none of them covers a line.
        foreach (var (from, to) in lines) paint.Line(from, to, style.BackgroundPaint, (float)style.Thickness + 3);
        foreach (var (from, to) in lines) paint.Line(from, to, style.Paint, (float)style.Thickness);
        foreach (var (at, text) in words) paint.Text(at.X, at.Y - paint.LineHeight / 2, text, style.Paint, style.BackgroundPaint);

        // The side is -1 for the left tape and 1 for the right one. Its marks and numbers are on the outside.
        void Tape(int side, string name, double value, int step, int labelled, float pixelsPerUnit)
        {
            var x = middle.X + side * 0.33f * paint.Width;
            lines.Add((new(x, middle.Y - half), new(x, middle.Y + half)));
            foreach (var end in (float[])[-half, half]) lines.Add((new(x, middle.Y + end), new(x + side * 90 * unit, middle.Y + end)));
            var reach = half / (pixelsPerUnit * unit);
            for (var mark = (int)Math.Ceiling((value - reach) / step) * step; mark <= value + reach; mark += step)
            {
                if (side < 0 && mark < 0) continue;   // there is no speed below zero
                var y = middle.Y - (float)(mark - value) * pixelsPerUnit * unit;
                var isLabelled = mark % labelled == 0;
                lines.Add((new(x, y), new(x + side * (isLabelled ? 18 : 10) * unit, y)));
                if (isLabelled && Math.Abs(y - middle.Y) < half - paint.LineHeight / 2) Outside(x + side * 28 * unit, y, Number(mark), side);
            }
            Outside(x, middle.Y - half - 0.8f * paint.LineHeight, name, side);
            // The pointer and the value are on the inside.
            var tip = new Vector2(x - side * 8 * unit, middle.Y);
            Vector2 upper = tip + new Vector2(-side * 20, -11) * unit, lower = tip + new Vector2(-side * 20, 11) * unit;
            lines.AddRange([(tip, upper), (upper, lower), (lower, tip)]);
            Outside(upper.X - side * 14 * unit, middle.Y, Number(value), -side);
        }

        void Outside(float x, float y, string text, int side) => words.Add((new(side < 0 ? x - paint.TextWidth(text) : x, y), text));

        void Horizon()
        {
            var (sin, cos) = MathF.SinCos((float)(now.Roll * Math.PI / 180));
            Vector2 right = new(cos, -sin), down = new(sin, cos);   // of the world. When the aircraft rolls right, the horizon turns left.
            var reach = half / (PixelsPerDegree * unit);
            for (var degrees = -90; degrees <= 90; degrees += 10)
            {
                if (Math.Abs(degrees - now.Pitch) > reach) continue;
                var at = middle + down * (float)(now.Pitch - degrees) * PixelsPerDegree * unit;
                float inner = 70 * unit, outer = (degrees == 0 ? 400 : 150) * unit;
                foreach (var side in (float[])[-1, 1])
                {
                    var end = at + right * side * outer;
                    lines.Add((at + right * side * inner, end));
                    if (degrees != 0) lines.Add((end, end + down * Math.Sign(degrees) * 14 * unit));   // towards the horizon
                }
                if (degrees != 0) words.Add((at + right * (outer + 16 * unit), Number(degrees)));
            }
        }

        void Aircraft()
        {
            const int corners = 20;
            float radius = 11 * unit, wing = 46 * unit;
            Vector2 Around(int i) => middle + radius * new Vector2(MathF.Cos(i * MathF.Tau / corners), MathF.Sin(i * MathF.Tau / corners));
            for (var i = 0; i < corners; i++) lines.Add((Around(i), Around(i + 1)));
            lines.Add((middle - new Vector2(wing, 0), middle - new Vector2(radius, 0)));
            lines.Add((middle + new Vector2(radius, 0), middle + new Vector2(wing, 0)));
            lines.Add((middle - new Vector2(0, radius), middle - new Vector2(0, 2 * radius)));
        }
    }

    static string Number(double value) => Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
}
