using System.Diagnostics;
using System.Numerics;
using NavigationToolkit.Model;
using NavigationToolkit.Utils;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Rendering;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>The weather of one camera over time, as the render thread needs it. It keeps track of the drifting clouds.</summary>
sealed class Sky
{
    /// <summary>The noise of the clouds repeats after this many metres. The shader has the same number.</summary>
    const double Period = 96000;
    const double HeightAboveGround = 1500;
    static readonly long Start = Stopwatch.GetTimestamp();

    Weather _weather = null!;
    Vector3 _sun;
    // Metres east and north that the clouds have drifted at the time of the last change.
    double _east, _north, _since;
    double _autoAltitude;
    LlaPosition? _autoAt;

    public void Set(Weather weather, long now)
    {
        if (ReferenceEquals(weather, _weather)) return;
        var time = Stopwatch.GetElapsedTime(Start, now).TotalSeconds;
        if (_weather is null) (_east, _north) = Drift(weather, time);   // cameras with the same wind see the same clouds
        else
        {
            var (east, north) = Drift(_weather, time - _since);
            (_east, _north) = (_east + east, _north + north);
        }
        (_weather, _since) = (weather, time);
        _sun = LocalFrames.Direction(weather.SunAzimuth, Math.Max(weather.SunElevation, 1));
    }

    static (double East, double North) Drift(Weather w, double seconds)
    {
        var (sin, cos) = Math.SinCos(AngleUtils.DegToRad(w.CloudHeading));
        return (sin * w.CloudSpeed * seconds, cos * w.CloudSpeed * seconds);
    }

    /// <summary>For a camera at this place, above ground of this height.</summary>
    public Atmosphere At(LlaPosition camera, double? ground, long now)
    {
        var (driftEast, driftNorth) = Drift(_weather, Stopwatch.GetElapsedTime(Start, now).TotalSeconds - _since);
        driftEast += _east;
        driftNorth += _north;
        var (sinLat, cosLat) = Math.SinCos(AngleUtils.DegToRad(camera.Latitude));
        var (sinLon, cosLon) = Math.SinCos(AngleUtils.DegToRad(camera.Longitude));
        var east = new Vector3((float)-sinLon, (float)cosLon, 0);
        var north = new Vector3((float)(-sinLat * cosLon), (float)(-sinLat * sinLon), (float)cosLat);
        var up = new Vector3((float)(cosLat * cosLon), (float)(cosLat * sinLon), (float)sinLat);
        // Where the camera is from the centre of the earth, near enough for noise. Wrapped, so that a float can hold it.
        const double radius = 6371000;
        double r = radius + camera.Altitude;
        var origin = new Vector3(
            Wrap(r * cosLat * cosLon - driftEast * east.X - driftNorth * north.X),
            Wrap(r * cosLat * sinLon - driftEast * east.Y - driftNorth * north.Y),
            Wrap(r * sinLat - driftNorth * north.Z));

        // The height of automatic clouds stays until the camera has gone far, so that they do not ride up and down.
        if (_weather.CloudAltitude is null && ground is { } g &&
            (_autoAt is not { } at || Math.Abs(at.Latitude - camera.Latitude) + Math.Abs(at.Longitude - camera.Longitude) > 0.2))
            (_autoAltitude, _autoAt) = (g + HeightAboveGround, camera);
        var altitude = _weather.CloudAltitude ?? (_autoAt is null ? camera.Altitude + HeightAboveGround : _autoAltitude);
        return new(_sun, (float)_weather.Sunlight, (float)_weather.Shadows, (float)_weather.CloudCover, (float)(altitude - camera.Altitude), origin, east, north, up);

        static float Wrap(double metres) => (float)(metres - Math.Floor(metres / Period) * Period);
    }
}
