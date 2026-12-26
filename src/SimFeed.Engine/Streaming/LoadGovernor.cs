using SimFeed.Contracts;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// Keeps the video smooth when the server is busy. It gives up quality step by step: lighting first, then
/// antialiasing, then sharpness, then frame rate. When nothing is left to give up, new streams are refused.
/// </summary>
public sealed class LoadGovernor
{
    public readonly record struct Quality(LightingMode Lighting, int Samples, double Scale, double FrameRate, SimpleLevel Level = SimpleLevel.Detailed);

    readonly LimitOptions _limits;
    readonly List<Quality> _steps = [];
    int _busySeconds, _calmSeconds;
    /// <summary>
    /// On a processor, a smaller picture is not much less work, so the load says little about whether the next step up
    /// fits. It is tried sooner, and after each time that it did not fit, later.
    /// </summary>
    readonly bool _tries;
    int _patience = 8, _sinceUp = int.MaxValue / 2;

    public int Step { get; private set; }
    public double Load { get; private set; }
    public Quality Current => _steps[Step];
    public bool AtLimit => Step == _steps.Count - 1 && Load > _limits.HighLoad;

    public LoadGovernor(EngineOptions options)
    {
        _limits = options.Limits;
        _tries = options.Render.DrawsSimply;
        var q = new Quality(options.Render.BestLighting, options.Render.MostSamples, 1, 1, options.Render.SimpleLevel);
        _steps.Add(q);
        while (q.Lighting > LightingMode.Sun) _steps.Add(q = q with { Lighting = q.Lighting - 1 });
        if (q.Samples > 1) _steps.Add(q = q with { Samples = 1 });
        while (_tries && q.Level < SimpleLevel.LargeBoxes) _steps.Add(q = q with { Level = q.Level + 1 });
        _steps.Add(q = q with { Scale = 0.75 });
        if (_tries && q.Level < SimpleLevel.Ground) _steps.Add(q = q with { Level = SimpleLevel.Ground });
        _steps.Add(q = q with { Scale = 0.5 });
        _steps.Add(q with { FrameRate = 0.5 });
    }

    /// <summary>
    /// Below this load, the next step up may fit. On a processor, a scene with everything in it takes at least three
    /// times as long as one with boxes, but a larger picture only a little longer. All frames take twice as long as half of them.
    /// </summary>
    double LowLoad => !_tries ? _limits.LowLoad : _limits.HighLoad * (Step == _steps.Count - 1 ? 0.45 : Step == 0 || _steps[Step - 1].Level == Current.Level ? 0.75 : _steps[Step - 1].Level switch
    {
        SimpleLevel.Detailed => 0.28,
        SimpleLevel.Boxes => 0.6,
        _ => 0.65,
    });

    /// <summary>Called once per second with the share of the time that rendering took.</summary>
    public bool Report(double load)
    {
        Load = load;
        if (_sinceUp < int.MaxValue / 2) _sinceUp++;
        _busySeconds = load > _limits.HighLoad ? _busySeconds + 1 : 0;
        _calmSeconds = load < LowLoad ? _calmSeconds + 1 : 0;
        // On a processor, loading a new place takes a few seconds of its time. That alone is no reason to halve the frame rate.
        if (_busySeconds >= (_tries && Step == _steps.Count - 2 ? 6 : 2) && Step < _steps.Count - 1)
        {
            Step++;
            _busySeconds = 0;
            if (_tries) _patience = _sinceUp < 20 ? Math.Min(_patience * 2, 120) : 8;
            return true;
        }
        // Slower on the way up, so that the picture does not flicker between two steps.
        if (_calmSeconds >= (_tries && Step == _steps.Count - 1 ? 3 : _patience) && Step > 0)
        {
            Step--;
            _calmSeconds = _sinceUp = 0;
            return true;
        }
        return false;
    }
}
