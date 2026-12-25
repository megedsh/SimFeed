using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rtsp.Messages;
using SharpRTSPServer;
using SimFeed.Contracts;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>Serves every camera over RTSP. A camera starts when the first player asks what its stream contains.</summary>
public sealed class RtspOutput : IHostedService
{
    static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    /// <summary>One camera's address on the RTSP server. It exists as long as the mount does.</summary>
    sealed class Channel : IVideoViewer
    {
        readonly H264Track _track = new();
        volatile int _count;
        volatile TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorldSession World { get; }
        public string MountId { get; }
        public RTSPStreamSource Source { get; }
        public int Count => _count;
        public Task Ready => _ready.Task;

        public Channel(WorldSession world, string mountId)
        {
            (World, MountId) = (world, mountId);
            Source = new(StreamId(world.Id, mountId), _track) { KeepLastKeyFrame = true };
            Source.ConnectionsChanged += (_, _) => _count = Source.ConnectionList.Count;
        }

        public void Send(EncodedFrame frame)
        {
            // At every key frame, because the encoder before a change may still have been sending its last frame.
            if (frame.IsKey)
            {
                (_track.ProfileIdc, _track.ProfileIop, _track.Level) = (frame.Sps[1], frame.Sps[2], frame.Sps[3]);
                _track.SetParameterSets(frame.Sps, frame.Pps);
                _ready.TrySetResult();
            }
            else if (!_ready.Task.IsCompleted) return;
            _track.FeedInRawSamples(frame.Timestamp, frame.Units);
        }

        // The next player has to wait for the new parameter sets. Those who watch find them in the video.
        public void Changed()
        {
            if (_ready.Task.IsCompleted) _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);   // otherwise somebody may be waiting for it
        }

        // The next start may use another encoder.
        public void Ended() => Changed();
    }

    readonly EngineOptions _options;
    readonly RenderService _render;
    readonly ILoggerFactory _logs;
    readonly ILogger<RtspOutput> _log;
    readonly ConcurrentDictionary<string, Channel> _channels = new();
    RTSPServer? _server;

    public RtspOutput(EngineOptions options, WorldManager worlds, RenderService render, ILoggerFactory logs, ILogger<RtspOutput> log)
    {
        (_options, _render, _logs, _log) = (options, render, logs, log);
        worlds.Created += Follow;
        worlds.Removed += world =>
        {
            foreach (var c in _channels.Values.Where(c => c.World == world)) Remove(c.Source.StreamID);
        };
    }

    /// <summary>The name of a camera in an RTSP address. The server only looks at one part of the path, so it has no slash.</summary>
    public static string StreamId(string worldId, string mountId) => $"{worldId}_{mountId}";

    public Task StartAsync(CancellationToken ct)
    {
        var port = _options.Streaming.RtspPort;
        if (port == 0) return Task.CompletedTask;
        try
        {
            // No user names: the world's id in the address is the secret, as it is for the rest of the API.
            _server = new(port, null, _logs) { SessionName = "SimFeed", MaxConnections = _options.Limits.MaxViewers };
            _server.AuthorizeStream += Authorize;
            _server.StartListen();
            _log.LogInformation("RTSP on port {Port}", port);
        }
        catch (SocketException e)
        {
            _server?.Dispose();
            _server = null;
            _log.LogError("No RTSP: port {Port} cannot be used ({Reason}).", port, e.Message);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _server?.Dispose();
        _server = null;
        return Task.CompletedTask;
    }

    void Follow(WorldSession world) => world.Changed += change =>
    {
        if (change.Change == WorldChange.MountAdded)
        {
            var channel = new Channel(world, change.Id);
            if (_channels.TryAdd(channel.Source.StreamID, channel)) _server?.AddStreamSource(channel.Source);
        }
        else if (change.Change == WorldChange.MountRemoved) Remove(StreamId(world.Id, change.Id));
    };

    void Remove(string streamId)
    {
        if (!_channels.TryRemove(streamId, out var channel)) return;
        _server?.RemoveStreamSource(channel.Source);
        channel.Source.Dispose();
    }

    /// <summary>Called for every request, on the thread of that player's connection, so it may wait for the camera to start.</summary>
    void Authorize(object? sender, StreamAuthorizationEventArgs e)
    {
        // The RTSP library always listens on every network, so staying private is up to this check.
        if (_options.Streaming.LocalOnly && !IsLocal(e.RemoteEndPoint?.Address)) e.Deny(403);
        else if (!_channels.TryGetValue(e.StreamID, out var channel)) e.Deny(404);
        else if (e.Request is RtspRequestDescribe or RtspRequestSetup or RtspRequestPlay)
        {
            if (!_render.WatchAsync(channel.World, channel.MountId, channel).GetAwaiter().GetResult()) e.Deny(453);
            else if (!channel.Ready.Wait(StartTimeout)) e.Deny(503);
        }
    }

    static bool IsLocal(IPAddress? address) => address is not null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}
