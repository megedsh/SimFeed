using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SimFeed.Contracts;

namespace SimFeed.Engine.Worlds;

/// <summary>All worlds, in memory. Also moves the cameras that have a steady pan, tilt or zoom.</summary>
public sealed class WorldManager(EngineOptions options, ILogger<WorldManager> log) : BackgroundService
{
    readonly ConcurrentDictionary<string, WorldSession> _worlds = new();

    public int Count => _worlds.Count;
    public event Action<WorldSession>? Created, Removed;

    public WorldSession Create(string? name)
    {
        if (_worlds.Count >= options.Limits.MaxWorlds) throw new WorldException(503, "The server has reached its limit of worlds.");
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();   // the id is the key to the world
        var world = _worlds[id] = new(id, string.IsNullOrWhiteSpace(name) ? "World" : name.Trim(), options);
        world.Changed += change =>
        {
            // Not the entities: there can be thousands. The world's id is a secret, so it is never logged.
            if (change.Change is WorldChange.MountAdded or WorldChange.MountRemoved) log.LogInformation("{Change} in world {World}: {Mount}", change.Change, world.Name, change.Id);
        };
        Created?.Invoke(world);
        log.LogInformation("World {World} was created. There are {Count}", world.Name, _worlds.Count);
        return world;
    }

    public WorldSession? Find(string id)
    {
        var world = _worlds.GetValueOrDefault(id);
        world?.Touch();
        return world;
    }

    public WorldSession Get(string id) => Find(id) ?? throw new WorldException(404, "There is no such world.");

    public void Remove(string id)
    {
        if (!TryRemove(id, "on request")) throw new WorldException(404, "There is no such world.");
    }

    bool TryRemove(string id, string reason)
    {
        if (!_worlds.TryRemove(id, out var world)) return false;
        Removed?.Invoke(world);
        world.Dispose();
        log.LogInformation("World {World} was removed {Reason}. There are {Count}", world.Name, reason, _worlds.Count);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        var last = Stopwatch.GetTimestamp();
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var seconds = Math.Min(Stopwatch.GetElapsedTime(last).TotalSeconds, 0.25);
                last = Stopwatch.GetTimestamp();
                foreach (var world in _worlds.Values)
                {
                    world.Tick(seconds);
                    if (options.Limits.IdleWorldHours > 0 && world.Idle.TotalHours > options.Limits.IdleWorldHours) TryRemove(world.Id, "because nobody used it");
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
