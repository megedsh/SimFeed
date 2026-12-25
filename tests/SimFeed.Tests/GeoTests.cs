using System.Numerics;
using NavigationToolkit.Model;
using NavigationToolkit.Model.LocalTangentPlane;
using NavigationToolkit.Utils;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;

namespace SimFeed.Tests;

public class GeoTests
{
    [Theory]
    [InlineData(0, 0, 17.16)]          // the published EGM96 values
    [InlineData(38.6281550, 269.7791550, -31.628)]
    public void Undulation_matches_the_published_model(double latitude, double longitude, double expected) =>
        Assert.Equal(expected, Geoid.Undulation(latitude, longitude), 0.1);

    [Theory]
    [InlineData(47.14, 9.52)]
    [InlineData(-33.86, 151.21)]
    public void Tiles_and_coordinates_go_back_and_forth(double latitude, double longitude)
    {
        for (var z = 0; z <= 14; z++)
        {
            var key = TileKey.At(latitude, longitude, z);
            var (u, v) = key.FromGeo(latitude, longitude);
            Assert.InRange(u, 0, 1);
            Assert.InRange(v, 0, 1);
            var (lat, lon) = key.ToGeo(u, v);
            Assert.Equal(latitude, lat, 1e-9);
            Assert.Equal(longitude, lon, 1e-9);
        }
    }

    [Theory]
    [InlineData(47.14, 9.52)]
    [InlineData(10, 179.999)]   // the target is on the other side of the date line
    public void A_frame_matrix_gives_the_same_place_as_the_toolkit(double latitude, double longitude)
    {
        var camera = LocalFrames.At(latitude, longitude, 500);
        var other = LocalFrames.At(latitude + 0.05, longitude + 0.08 - (longitude > 179.9 ? 360 : 0), 900);
        var local = new Vector3(12, -7, 30);
        var direct = camera.EcefToLtp(other.LtpToEcef(new LtpPosition { East = local.X, North = local.Y, Up = local.Z })).ToVector3();
        Assert.True(Vector3.Distance(direct, Vector3.Transform(local, other.MatrixTo(camera))) < 0.01);
    }

    [Fact]
    public void Attitude_follows_compass_and_aircraft_rules()
    {
        void Same(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-5, $"{expected} is not {actual}");
        Same(Vector3.UnitY, Attitude.From(new(0)).Forward);                       // north
        Same(Vector3.UnitX, Attitude.From(new(90)).Forward);                      // east
        Same(Vector3.UnitZ, Attitude.From(new(0, 90)).Forward);                   // nose up
        Same(-Vector3.UnitZ, Attitude.From(new(0, 0, 90)).Right);                 // right side down
        Same(Vector3.UnitX, Attitude.From(new(45)).PanTilt(45, 0).Forward);
        Same(-Vector3.UnitZ, Attitude.From(new(123)).PanTilt(0, -90).Forward);    // straight down
        var a = Attitude.From(new(200, 30, 40)).PanTilt(-70, 20);
        Same(a.Up, Vector3.Cross(a.Right, a.Forward));
    }
}
