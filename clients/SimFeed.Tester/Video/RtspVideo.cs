using System.Collections.Concurrent;
using System.Diagnostics;
using SharpMediaFoundationInterop.Codecs;
using SharpRTSPClient;

namespace SimFeed.Tester.Video;

/// <summary>A picture as B, G, R and an unused byte, top row first. Rows may be longer than the picture is wide.</summary>
sealed record Picture(byte[] Pixels, int Stride, int Width, int Height);

/// <summary>
/// The H.264 video of an RTSP stream: SharpRTSPClient takes it apart into access units, and Windows' decoder, through
/// SharpMediaFoundationInterop, makes pictures of them on a thread of this stream's own.
/// </summary>
sealed class RtspVideo : IDisposable
{
    const int MostWaiting = 45;   // a second and a half: more, and the video would fall behind
    readonly int _width, _height;
    readonly BlockingCollection<List<byte[]>> _waiting = new();
    readonly RTSPClient _client = new();
    readonly string _address;
    Task _connecting = Task.CompletedTask;
    byte[][]? _parameterSets;
    bool _skipping;
    volatile bool _closed;

    /// <summary>The size is that of the camera's video settings. Nothing happens before <see cref="Start"/>.</summary>
    public RtspVideo(string address, int width, int height)
    {
        (_address, _width, _height) = (address, width, height);
        _client.NewTrack += (_, e) =>
        {
            if (e.StreamConfigurationData is H264StreamConfigurationData h264) _parameterSets = [h264.SPS, h264.PPS];
        };
        _client.ReceivedData += (_, e) =>
        {
            if (e.Kind == TrackKind.Video) Receive(e.Data);
        };
        _client.Stopped += (_, e) => Fail(e.Reason switch
        {
            StoppedReason.ConnectionLost => "the connection was lost",
            StoppedReason.ConnectionFailed or StoppedReason.ConnectTimeout => "the server cannot be reached",
            StoppedReason.NotFound => "the server does not have this camera",
            StoppedReason.RtcpBye => "the server ended the stream",
            var other => other.ToString(),
        });
    }

    /// <summary>Connects. Call it once, from the thread that also disposes this, when the events have their handlers.</summary>
    public void Start()
    {
        new Thread(Decode) { IsBackground = true, Name = "Video decoder" }.Start();
        _connecting = Task.Run(() =>
        {
            if (_closed) return;
            try { _client.Connect(_address, RTPTransport.TCP); }
            catch (Exception e) { Fail(e.Message); }
        });
    }

    /// <summary>A new picture, on the decoder's thread. Its pixels are used again for the next one.</summary>
    public event Action<Picture>? Decoded;

    /// <summary>The video stopped, and why. On a thread of this stream.</summary>
    public event Action<string>? Failed;

    void Fail(string why)
    {
        if (!_closed) Failed?.Invoke(why);
    }

    void Receive(SimpleDataEventArgs data)
    {
        var units = new List<byte[]>();
        foreach (var unit in data.Data) units.Add(unit.ToArray());   // the client uses its buffers again
        if (units.Count == 0 || _closed) return;
        var key = units.Any(IsKeyFrame);
        if (_parameterSets is { } sets)
        {
            units.InsertRange(0, sets);
            _parameterSets = null;
        }

        // A decoder that does not keep up drops what waits, and goes on from a key frame.
        if (_waiting.Count > MostWaiting)
        {
            while (_waiting.TryTake(out _)) { }
            _skipping = true;
        }
        if (_skipping && !key) return;
        _skipping = false;
        try { _waiting.Add(units); }
        catch (InvalidOperationException) { }   // closed in the meantime
    }

    static bool IsKeyFrame(byte[] unit)
    {
        var at = 0;
        while (at < unit.Length && unit[at] == 0) at++;
        if (at > 0) at++;   // the 1 that ends a start code
        return at < unit.Length && (unit[at] & 0x1F) == 5;
    }

    void Decode()
    {
        IMediaVideoTransform? decoder = null, converter = null;
        try
        {
            decoder = MediaCodecs.CreateVideoDecoder(VideoCodec.H264, new() { Width = (uint)_width, Height = (uint)_height, LowLatency = true });
            decoder.Initialize();
            var nv12 = new byte[decoder.OutputSize];
            byte[] bgr = [];
            (uint Width, uint Height) size = default;
            var clock = Stopwatch.StartNew();
            foreach (var units in _waiting.GetConsumingEnumerable())
            {
                if (_closed) break;
                var time = clock.Elapsed.Ticks;
                foreach (var unit in units)
                {
                    if (!decoder.ProcessInput(unit, time)) continue;
                    while (decoder.ProcessOutput(ref nv12, out _, out _))
                    {
                        // The decoder's frame may be larger than the picture: 1088 lines for one of 1080.
                        if (converter is null || size != (decoder.Width, decoder.Height))
                        {
                            size = (decoder.Width, decoder.Height);
                            converter?.Dispose();
                            converter = MediaCodecs.CreateColorConverter(MediaFormats.NV12, MediaFormats.RGB32, new() { Width = size.Width, Height = size.Height, TopDown = true });
                            converter.Initialize();
                            bgr = new byte[converter.OutputSize];
                        }
                        if (converter.ProcessInput(nv12, time) && converter.ProcessOutput(ref bgr, out _))
                            Decoded?.Invoke(new(bgr, (int)size.Width * 4, Math.Min(_width, (int)size.Width), Math.Min(_height, (int)size.Height)));
                    }
                }
            }
        }
        catch (Exception e) { Fail(e.Message); }
        finally
        {
            converter?.Dispose();
            decoder?.Dispose();
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _waiting.CompleteAdding();
        // Not here, as it waits for the server, which may be gone. And not before the client has connected: until then it has
        // nothing to stop, and would go on to connect for good.
        _connecting.ContinueWith(_ => _client.Stop(), TaskScheduler.Default);
    }
}
