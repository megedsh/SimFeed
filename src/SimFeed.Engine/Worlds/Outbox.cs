using SimFeed.Contracts;
using SimFeed.Engine.Coalescing;

namespace SimFeed.Engine.Worlds;

/// <summary>
/// Messages that wait to be sent to one client. A client that does not keep up gets the newest state of each mount and
/// the last event of each entity, instead of a growing list of old ones.
/// </summary>
public sealed class Outbox(int limit = 10_000)
{
    readonly CoalescingChannel<(string Kind, string? Id), object> _messages = new(Key);
    long _written;

    public long Sent => _messages.Statistics.TotalDequeued;
    /// <summary>Messages that a newer one took the place of before they were sent.</summary>
    public long Replaced => _messages.Statistics.TotalDropped;

    /// <summary>False when so many different messages wait that the client must be gone.</summary>
    public bool TryWrite(object message)
    {
        var sent = _messages.Statistics;
        if (Interlocked.Increment(ref _written) - sent.TotalDequeued - sent.TotalDropped > limit) _messages.Complete();
        return _messages.TryWrite(message);
    }

    public IAsyncEnumerable<object> ReadAllAsync(CancellationToken ct) => _messages.ReadAllAsync(ct);

    static (string, string?) Key(object message) => message switch
    {
        FeedbackMessage f => ("feedback", f.Mounts[0].Id),
        EntityFeedbackMessage e => ("entity-feedback", e.Id),
        EventMessage { Change: WorldChange.EntityAdded or WorldChange.EntityRemoved } e => ("entity", e.Id),
        EventMessage { Change: WorldChange.MountAdded or WorldChange.MountRemoved } e => ("mount", e.Id),
        EventMessage => ("world", null),
        ErrorMessage e => ("error", e.Error),
        _ => throw new ArgumentOutOfRangeException(nameof(message)),
    };
}
