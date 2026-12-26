using System.Net.WebSockets;
using System.Text.Json;
using EcsSharp;
using SimFeed.Contracts;
using SimFeed.Engine;
using SimFeed.Engine.Worlds;

namespace SimFeed.Server;

/// <summary>The WebSocket of a world: telemetry and camera movement come in, feedback and events go out.</summary>
public sealed class WorldSocket(WorldManager worlds, EngineOptions engine, ServerOptions options, Throughput throughput, IHostApplicationLifetime lifetime, ILogger<WorldSocket> log)
{
    const int MaxMessage = 1024 * 1024;
    int _clients;

    public async Task HandleAsync(string worldId, HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest) throw new WorldException(400, "This address is for WebSocket connections.");
        // Browsers let any page open a WebSocket, so the page's address is checked here.
        if (http.Request.Headers.Origin.ToString() is { Length: > 0 } origin && !options.Allows(origin, engine.Streaming.LocalOnly) &&
            !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Authority == http.Request.Host.Value))
            throw new WorldException(403, "This web page's address is not in SimFeed:Server:AllowedOrigins.");
        var world = worlds.Get(worldId);
        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping, http.RequestAborted);
        var outgoing = new Outbox();
        using var meter = throughput.Meter($"Messages to client {Interlocked.Increment(ref _clients)} of world {world.Name}", () => (outgoing.Sent, outgoing.Replaced), "replaced by newer ones");
        log.LogInformation("A client connected to world {World}", world.Name);
        void OnChanged(EventMessage m) => outgoing.TryWrite(m);
        world.Changed += OnChanged;
        try
        {
            var sending = SendAsync(socket, outgoing, stop.Token);
            var feedback = FeedbackAsync(world, outgoing, stop.Token);
            var receiving = ReceiveAsync(socket, world, outgoing, stop.Token);
            await await Task.WhenAny(sending, feedback, receiving);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
        finally
        {
            world.Changed -= OnChanged;
            log.LogInformation("A client left world {World}", world.Name);
            stop.Cancel();
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, new CancellationTokenSource(1000).Token); }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
        }
    }

    static async Task SendAsync(WebSocket socket, Outbox messages, CancellationToken ct)
    {
        // The weather this client has of each mount. It is only sent again when it changes. That is decided here, after
        // newer messages took the place of older ones, so that a change cannot get lost.
        var weather = new Dictionary<string, object>();
        await foreach (var message in messages.ReadAllAsync(ct))
        {
            if (message is EventMessage { Change: WorldChange.MountAdded or WorldChange.MountRemoved } changed) weather.Remove(changed.Id!);
            if (message is FeedbackMessage feedback)
                foreach (var mount in feedback.Mounts)
                {
                    if (mount.Camera.Weather is not { } w) continue;
                    var values = (w.CloudCover, w.CloudAltitude, w.CloudSpeed, w.CloudHeading, w.Sunlight, w.SunAzimuth, w.SunElevation, w.Shadows);
                    if (weather.TryGetValue(mount.Id, out var sent) && sent.Equals(values)) mount.Camera.Weather = null;
                    else weather[mount.Id] = values;
                }
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), SimFeedJson.Options), WebSocketMessageType.Text, true, ct);
            if (message is EventMessage { Change: WorldChange.WorldRemoved }) return;
        }
    }

    /// <summary>Empties a collector at a steady pace and sends the mounts and cameras that changed.</summary>
    async Task FeedbackAsync(WorldSession world, Outbox outgoing, CancellationToken ct)
    {
        using var changes = world.Collect(typeof(Pose), typeof(CameraPointing), typeof(Weather));
        foreach (var mount in world.Repo.QueryByTags(WorldSession.MountTag)) Send(mount);
        foreach (var entity in world.Repo.QueryByTags(WorldSession.EntityTag)) SendEntity(entity);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(20, options.FeedbackMilliseconds)));
        while (await timer.WaitForNextTickAsync(ct))
        {
            world.Touch();
            foreach (var changed in changes.Pop().Updated.Select(u => u.Entity))
            {
                if (changed.HasTag(WorldSession.MountTag)) Send(changed);
                else if (changed.HasTag(WorldSession.EntityTag)) SendEntity(changed);
            }
        }

        void Send(IEntity mount)
        {
            if (WorldSession.Feedback(mount) is { } state) outgoing.TryWrite(new FeedbackMessage { Time = DateTimeOffset.UtcNow, Mounts = [state] });
        }

        void SendEntity(IEntity entity)
        {
            if (WorldSession.EntityFeedback(entity) is { } state) outgoing.TryWrite(state);
        }
    }

    async Task ReceiveAsync(WebSocket socket, WorldSession world, Outbox outgoing, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            message.SetLength(0);
            ValueWebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (part.MessageType == WebSocketMessageType.Close) return;
                if (message.Length + part.Count > MaxMessage)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "Messages can be up to 1 MB.", ct);
                    return;
                }
                message.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);

            foreach (var error in Handle(world, message.GetBuffer().AsMemory(0, (int)message.Length)))
                outgoing.TryWrite(new ErrorMessage { Error = error });
        }
    }

    IEnumerable<string> Handle(WorldSession world, ReadOnlyMemory<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var type = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case TelemetryMessage.TypeName:
                    return world.Apply(doc.RootElement.Deserialize<TelemetryMessage>(SimFeedJson.Options)!);
                case PtzMessage.TypeName:
                    world.Apply(doc.RootElement.Deserialize<PtzMessage>(SimFeedJson.Options)!);
                    return [];
                default:
                    return [$"Unknown message type '{type}'."];
            }
        }
        catch (WorldException e) { return [e.Message]; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ["The message is not valid: " + e.Message]; }
        catch (Exception e)
        {
            log.LogError(e, "A message could not be handled");
            return ["The message could not be handled."];
        }
    }
}
