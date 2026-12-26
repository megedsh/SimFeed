using SimFeed.Contracts;
using SimFeed.Engine.Coalescing;
using SimFeed.Engine.Worlds;

namespace SimFeed.Tests;

public class OutboxTests
{
    static FeedbackMessage Mount(string id, double height) => new() { Mounts = [new() { Id = id, Coordinates = new(47, 9, height) }] };
    static EventMessage Event(WorldChange change, string id) => new() { Change = change, Id = id };

    static async Task<List<object>> ReadAsync(Outbox box, int count)
    {
        using var ct = new CancellationTokenSource(5000);
        var read = new List<object>();
        await foreach (var m in box.ReadAllAsync(ct.Token))
        {
            read.Add(m);
            if (read.Count == count) break;
        }
        return read;
    }

    [Fact]
    public async Task An_entity_that_moved_is_sent_newest_only_and_does_not_replace_its_events()
    {
        var box = new Outbox();
        box.TryWrite(Event(WorldChange.EntityAdded, "car"));
        for (var i = 0; i < 1000; i++) box.TryWrite(new EntityFeedbackMessage { Id = "car", Coordinates = new(9, 47, i) });
        var read = await ReadAsync(box, 2);
        Assert.Equal(WorldChange.EntityAdded, Assert.IsType<EventMessage>(read[0]).Change);
        Assert.Equal(999, Assert.IsType<EntityFeedbackMessage>(read[1]).Coordinates.Altitude);
    }

    [Fact]
    public async Task A_slow_client_gets_the_newest_state_and_loses_no_event()
    {
        var box = new Outbox();
        box.TryWrite(Event(WorldChange.EntityRemoved, "car"));
        for (var i = 0; i < 100_000; i++)
        {
            box.TryWrite(Mount("a", i));
            box.TryWrite(Mount("b", -i));
        }
        box.TryWrite(Event(WorldChange.EntityAdded, "car"));   // the last event about an entity counts
        box.TryWrite(Event(WorldChange.MountRemoved, "car"));  // a mount with the same id is something else
        var read = await ReadAsync(box, 4);
        Assert.Equal(WorldChange.EntityAdded, Assert.IsType<EventMessage>(read[0]).Change);
        Assert.Equal(99_999, Assert.IsType<FeedbackMessage>(read[1]).Mounts[0].Coordinates.Altitude);
        Assert.Equal(-99_999, Assert.IsType<FeedbackMessage>(read[2]).Mounts[0].Coordinates.Altitude);
        Assert.Equal(WorldChange.MountRemoved, Assert.IsType<EventMessage>(read[3]).Change);
    }
}
