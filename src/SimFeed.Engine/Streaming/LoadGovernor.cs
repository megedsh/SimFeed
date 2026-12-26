using SimFeed.Contracts;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// Keeps the video smooth when the server is busy. It gives up quality step by step: lighting first, then
/// antialiasing, then sharpness, then frame rate. When nothing is left to give up, new streams are refused.
/// </summary>
public sealed class LoadGovernor
{
    public readonly record struct Quality(LightingMode Lighting, int Samples, double Scale, double FrameRate);

    readonly LimitOptions _limits;
    readonly List<Quality> _steps = [];
    int _busySeconds, _calmSeconds;
    /// <summary>
    /// On a processor, a smaller picture is not much less work, so the load says little about whether the next step up
    /// fits. It is tried sooner, and after each time that it did not fit, later.
    /// </summary>
    readonly bool _tries;
    readonly double _lowLoad;
    int _patience = 8, _sinceUp = int.MaxValue / 2;

    public int Step { get; private set; }
    public double Load { get; private set; }
    public Quality Current => _steps[Step];
    public bool AtLimit => Step == _steps.Count - 1 && Load > _limits.HighLoad;

    public LoadGovernor(EngineOptions options)
    {
        _limits = options.Limits;
        _tries = options.Render.DrawsSimply;
        _lowLoad = _tries ? Math.Max(_limits.LowLoad, 0.75 * _limits.HighLoad) : _limits.LowLoad;
        var q = new Quality(options.Render.BestLighting, options.Render.MostSamples, 1, 1);
        _steps.Add(q);
        while (q.Lighting > LightingMode.Sun) _steps.Add(q = q with { Lighting = q.Lighting - 1 });
        if (q.Samples > 1) _steps.Add(q = q with { Samples = 1 });
        _steps.Add(q = q with { Scale = 0.75 });
        _steps.Add(q = q with { Scale = 0.5 });
        _steps.Add(q with { FrameRate = 0.5 });
    }

    /// <summary>Called once per second with the share of the time that rendering took.</summary>
    public bool Report(double load)
    {
        Load = load;
        if (_sinceUp < int.MaxValue / 2) _sinceUp++;
        _busySeconds = load > _limits.HighLoad ? _busySeconds + 1 : 0;
        _calmSeconds = load < _lowLoad ? _calmSeconds + 1 : 0;
        if (_busySeconds >= 2 && Step < _steps.Count - 1)
        {
            Step++;
            _busySeconds = 0;
            if (_tries) _patience = _sinceUp < 20 ? Math.Min(_patience * 2, 120) : 8;
            return true;
        }
        // Slower on the way up, so that the picture does not flicker between two steps.
        if (_calmSeconds >= _patience && Step > 0)
        {
            Step--;
            _calmSeconds = _sinceUp = 0;
            return true;
        }
        return false;
    }
}
