using System.Numerics;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using Xunit;

namespace SimFeed.Tests;

public class MapAreaTests
{
    [Fact]
    public void A_small_tile_shows_the_right_part_of_the_map()
    {
        var map = new TileKey(14, 8624, 5745);
        var key = map.Child(3).Child(1);
        var (lat, lon) = map.ToGeo(0.85, 0.6);
        var expected = key.FromGeo(lat, lon);
        var p = MapArea.For(key, 14).ToTile(new(0.85f, 0.6f));
        Assert.Equal(expected.U, p.X, 0.001);
        Assert.Equal(expected.V, p.Y, 0.001);
    }
}
