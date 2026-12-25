using System.Diagnostics;
using SimFeed.Engine;
using SimFeed.Engine.Streaming;

namespace SimFeed.Tests;

public class LoadingScreenTests
{
    static long At(double seconds) => (long)((seconds + 1000) * Stopwatch.Frequency);

    [Fact]
    public void Shows_one_message_until_the_view_is_loaded()
    {
        var s = new LoadingScreen(new() { MaximumSeconds = 20 });
        Assert.True(s.Update(48, 11, 100, 100, At(0)));
        Assert.Equal("Loading world", s.Message);
        Assert.True(s.Update(48, 11, 100, 40, At(1)));
        Assert.Equal(0.6, s.Progress, 6);
        Assert.True(s.Update(48, 11, 200, 150, At(2.5)));
        Assert.Equal("Loading world", s.Message);
        Assert.Equal(0.6, s.Progress, 6);
        Assert.False(s.Update(48, 11, 200, 0, At(3)));
        // Turning, zooming and flying ask for new tiles too, but there is a world to see.
        Assert.False(s.Update(48, 11, 200, 150, At(3.03)));
        Assert.False(s.Update(48.0002, 11, 200, 150, At(3.2)));
    }
}
