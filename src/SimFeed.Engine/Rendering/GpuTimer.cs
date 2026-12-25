using Silk.NET.OpenGL;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// Measures how long the graphics card itself works on a frame. The answers come a few frames later and are only
/// picked up when they are there, so measuring never makes the CPU wait.
/// </summary>
public sealed class GpuTimer(GL gl) : IDisposable
{
    readonly uint[] _queries = new uint[6];
    int _next, _open;   // the oldest unanswered query is _next - _open
    bool _running;

    public void Begin()
    {
        if (_open == _queries.Length) return;   // the card is far behind, so this frame is not measured
        ref var query = ref _queries[_next % _queries.Length];
        if (query == 0) query = gl.GenQuery();
        gl.BeginQuery(QueryTarget.TimeElapsed, query);
        _running = true;
    }

    public void End()
    {
        if (!_running) return;
        gl.EndQuery(QueryTarget.TimeElapsed);
        gl.Flush();   // otherwise the driver may hold the end back until the next frame, and the pause would count as work
        _running = false;
        _next++;
        _open++;
    }

    /// <summary>The time of a finished frame in milliseconds, or null when there is no new answer.</summary>
    public double? Take()
    {
        if (_open == 0) return null;
        var query = _queries[(_next - _open) % _queries.Length];
        gl.GetQueryObject(query, QueryObjectParameterName.ResultAvailable, out int ready);
        if (ready == 0) return null;
        gl.GetQueryObject(query, QueryObjectParameterName.Result, out ulong nanoseconds);
        _open--;
        return nanoseconds / 1e6;
    }

    public void Dispose()
    {
        foreach (var q in _queries) if (q != 0) gl.DeleteQuery(q);
    }
}
