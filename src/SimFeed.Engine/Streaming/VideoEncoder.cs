using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace SimFeed.Engine.Streaming;

/// <summary>Chooses the H.264 encoder: the graphics card's when there is one, otherwise a software one.</summary>
public sealed class EncoderSelector(EngineOptions options, ILogger<EncoderSelector> log)
{
    static readonly string[] Candidates = ["h264_nvenc", "h264_qsv", "h264_amf", "libx264", "libopenh264", "h264_mf"];
    readonly HashSet<string> _failed = [];
    Task<string>? _choice;

    /// <summary>
    /// The encoder to use. Trying them can take many seconds, so it happens on another thread and the caller looks here
    /// again later. Only the render thread uses this class.
    /// </summary>
    public Task<string> Choice => _choice ??= Task.Run(() =>
    {
        try { return Choose(); }
        catch (InvalidOperationException e)
        {
            log.LogError("No video: {Reason}", e.Message);   // here, so that it is known before anyone watches
            throw;
        }
    });

    /// <summary>Empty until one is chosen.</summary>
    public string Name => _choice is { IsCompletedSuccessfully: true } ? _choice.Result : "";

    /// <summary>After an error. The next look at <see cref="Choice"/> starts over.</summary>
    public void TryAgain()
    {
        if (_choice is { IsFaulted: true }) _choice = null;
    }

    /// <summary>Called when an encoder does not start, for example when the card has no free encoding session.</summary>
    public void ReportFailure(string name)
    {
        if (options.Video.Encoder != "auto" || _choice is not { IsCompletedSuccessfully: true } || _choice.Result != name) return;
        log.LogWarning("The encoder {Encoder} does not start, so another one is used from now on.", name);
        _failed.Add(name);
        _choice = null;
    }

    string Choose()
    {
        if (options.Video.Encoder != "auto") return options.Video.Encoder;
        foreach (var name in Candidates.Where(c => !_failed.Contains(c)))
        {
            var start = VideoEncoder.Start(options, ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=640x360:r=30", "-frames:v", "5",
                "-pix_fmt", "nv12", "-c:v", name, "-f", "null", "-"]);
            try
            {
                using var process = Process.Start(start)!;
                process.StandardInput.Close();
                var errors = process.StandardError.ReadToEndAsync();
                if (process.WaitForExit(15000) && process.ExitCode == 0)
                {
                    log.LogInformation("Video encoder: {Encoder}", name);
                    return name;
                }
                if (!process.HasExited) process.Kill(true);
                // The first line says why, for example that the graphics driver is too old.
                log.LogInformation("The encoder {Encoder} does not work here: {Reason}", name, errors.Result.Split('\n')[0].Trim());
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException("ffmpeg was not found. Run tools/get-tools, or set SimFeed:Video:FfmpegPath.");
            }
        }
        _failed.Clear();
        throw new InvalidOperationException("ffmpeg has no working H.264 encoder on this computer.");
    }
}

/// <summary>
/// One ffmpeg process that turns raw frames into H.264. It has threads of its own, because Windows has no asynchronous
/// reading and writing for these pipes: each wait would hold one of the shared threads.
/// </summary>
public sealed class VideoEncoder : IDisposable
{
    readonly Process _process;
    readonly ILogger _log;
    readonly Channel<(byte[] Picture, uint Time)> _frames;
    /// <summary>When the frames that ffmpeg has now were drawn. They leave it in the same order, but it may leave some out.</summary>
    readonly ConcurrentQueue<(long Number, uint Time)> _times = new();
    readonly int _frameSize;
    readonly Thread _writer;
    long _dropped, _written;
    volatile bool _closed;
    volatile string _lastError = "";

    public string Name { get; }
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Written => Interlocked.Read(ref _written);
    public bool Running => !_process.HasExited;
    public string LastError => _lastError;

    public VideoEncoder(EngineOptions options, string name, int width, int height, double frameRate, int bitrateKbps, Action<EncodedFrame> send, ILogger log)
    {
        (Name, _log, _frameSize) = (name, log, width * height * 3 / 2);
        // When the encoder is behind, the oldest waiting frame makes room: live video wants the newest.
        _frames = Channel.CreateBounded<(byte[], uint)>(new BoundedChannelOptions(2) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true }, f => Drop(f.Item1));
        List<string> a =
        [
            "-hide_banner", "-loglevel", "error", "-fflags", "nobuffer", "-probesize", "32", "-analyzeduration", "0",
            // Said for the input too. Otherwise ffmpeg assumes other colours and converts them, which makes red darker.
            "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-f", "rawvideo", "-pix_fmt", "nv12", "-s", $"{width}x{height}", "-r", Number(frameRate), "-i", "pipe:0",
            "-an", "-fps_mode", "passthrough", "-c:v", name,
            "-b:v", $"{bitrateKbps}k", "-maxrate", $"{bitrateKbps}k", "-bufsize", $"{bitrateKbps}k", "-g", $"{Math.Max(1, (int)Math.Round(frameRate * 2))}",
            "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
        ];
        a.AddRange(name switch
        {
            // No B-frames anywhere: WebRTC does not support them, and they add delay.
            "h264_nvenc" => ["-preset", "p5", "-tune", "ll", "-rc", "cbr", "-spatial-aq", "1", "-bf", "0", "-delay", "0", "-zerolatency", "1", "-profile:v", "high", "-forced-idr", "1"],
            // When the processor also draws, it has no time for the best compression.
            "libx264" => ["-preset", options.Render.DrawsSimply ? "superfast" : "veryfast", "-tune", "zerolatency", "-bf", "0", "-pix_fmt", "yuv420p", "-profile:v", "high"],
            "h264_qsv" => ["-preset", "veryfast", "-bf", "0", "-async_depth", "1"],
            "h264_amf" => ["-usage", "ultralowlatency", "-bf", "0"],
            "libopenh264" => ["-pix_fmt", "yuv420p"],
            _ => [],
        });
        a.AddRange(["-flush_packets", "1", "-f", "flv", "-flvflags", "no_duration_filesize", "pipe:1"]);
        var start = Start(options, a);
        start.RedirectStandardOutput = true;
        _process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        _writer = Run("write", Write);
        Run("read", () => Read(Math.Round(frameRate, 3), send));
        Run("errors", ReadErrors);
    }

    static Thread Run(string name, Action work)
    {
        var thread = new Thread(() => work()) { Name = "SimFeed encoder " + name, IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.Start();
        return thread;
    }

    static string Number(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    public static ProcessStartInfo Start(EngineOptions options, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Tools.Resolve(options.Video.FfmpegPath))
        {
            RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        return start;
    }

    /// <summary>A buffer to fill and then pass to <see cref="Submit"/>.</summary>
    public byte[] Rent() => ArrayPool<byte>.Shared.Rent(_frameSize);

    /// <summary>Never waits. The time is when the frame was drawn, in RTP units.</summary>
    public void Submit(byte[] frame, uint time)
    {
        if (!_frames.Writer.TryWrite((frame, time))) Drop(frame);
    }

    void Drop(byte[] frame)
    {
        Interlocked.Increment(ref _dropped);
        ArrayPool<byte>.Shared.Return(frame);
    }

    void Write()
    {
        try
        {
            var pipe = _process.StandardInput.BaseStream;
            // This thread is the encoder's own, so it may wait.
            while (_frames.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            while (_frames.Reader.TryRead(out var frame))
            {
                _times.Enqueue((Written, frame.Time));
                pipe.Write(frame.Picture, 0, _frameSize);
                pipe.Flush();
                ArrayPool<byte>.Shared.Return(frame.Picture);
                Interlocked.Increment(ref _written);
            }
            pipe.Close();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log.LogDebug("The encoder closed its input: {Reason}", e.Message);
        }
    }

    void Read(double frameRate, Action<EncodedFrame> send)
    {
        uint time = 0;
        try
        {
            var reader = new FlvReader(_process.StandardOutput.BaseStream);
            while (reader.Read(DrawnAt) is { } frame)
            {
                if (_closed) continue;   // another encoder may be sending by now
                try { send(frame); }
                catch (Exception e) { _log.LogError(e, "A frame could not be sent."); }
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException)
        {
            _lastError = e.Message;
        }

        // ffmpeg counts every frame as equally long. After a slow moment, or at a lower frame rate, everything would move
        // at the wrong speed and the video would fall behind. So its time only says which frame it is.
        uint DrawnAt(uint milliseconds)
        {
            var number = (long)Math.Round(milliseconds * frameRate / 1000);
            while (_times.TryDequeue(out var frame))
            {
                time = frame.Time;
                if (frame.Number >= number) break;
            }
            return time;
        }
    }

    void ReadErrors()
    {
        try
        {
            while (_process.StandardError.ReadLine() is { } line)
                if (!string.IsNullOrWhiteSpace(line)) _lastError = line;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _closed = true;
        _frames.Writer.TryComplete();
        // Finish on another thread, so that the render thread never waits for ffmpeg.
        Run("stop", () =>
        {
            if (_writer.Join(2000)) _process.WaitForExit(3000);
            Kill();
        });
    }

    public void Kill()
    {
        try { if (!_process.HasExited) _process.Kill(true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
