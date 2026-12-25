using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SharpICE;
using SharpWebRTC;
using SharpWebRTC.SDP;
using SharpWHIP;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// Serves every camera over WebRTC. A browser sends an offer over HTTP (the WHEP protocol) and gets the answer back.
/// The web server passes those requests to <see cref="HandleAsync"/>.
/// </summary>
public sealed class WebRtcOutput(EngineOptions options, WorldManager worlds, RenderService render, ILogger<WebRtcOutput> log) : IHostedService, IHttpSignalingHandler
{
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    sealed class Viewer(PeerConnection connection, MediaTrack track, Action close) : IVideoViewer
    {
        bool _started;
        volatile bool _closed;

        public PeerConnection Connection => connection;
        public int Count => _closed ? 0 : 1;

        public void Send(EncodedFrame frame)
        {
            if (_closed || connection.State != PeerConnectionState.Connected || !_started && !frame.IsKey || track.Formats.Count == 0) return;
            _started = true;
            connection.SendFrame(track, frame.AnnexB, frame.Timestamp, track.Formats[0].PayloadType);
        }

        public void Changed() { }   // the browser finds the new size in the video

        public void Ended() => close();

        public void Close()
        {
            _closed = true;
            connection.Dispose();
        }
    }

    readonly ConcurrentDictionary<string, (Viewer Viewer, WorldSession World, string MountId)> _viewers = new();
    readonly WhepEndpoint _endpoint = new();
    readonly PeerConnectionCertificate _certificate = PeerConnectionCertificate.Generate(TimeSpan.FromDays(365));
    IceUdpMux? _port;

    public Task StartAsync(CancellationToken ct)
    {
        _endpoint.StunServers.AddRange(options.Streaming.StunServers);
        if (options.Streaming.WebRtcUdpPort == 0) return Task.CompletedTask;
        try
        {
            _port = new(options.Streaming.WebRtcUdpPort);   // all viewers share one port, which is simple to open in a firewall
            log.LogInformation("WebRTC on UDP port {Port}", options.Streaming.WebRtcUdpPort);
        }
        catch (SocketException e)
        {
            log.LogError("UDP port {Port} cannot be used ({Reason}), so each WebRTC viewer gets a port of its own.", options.Streaming.WebRtcUdpPort, e.Message);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        foreach (var id in _viewers.Keys) Remove(id);
        _port?.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Answers a WHEP request. Set Resource to "world/mount" for a new viewer, or Session for one that exists.</summary>
    public Task<HttpSignalingResponse> HandleAsync(HttpSignalingRequest request, CancellationToken ct) => _endpoint.HandleAsync(request, this, ct);

    async Task<HttpSignalingSession> IHttpSignalingHandler.CreateSessionAsync(string resource, string offer, CancellationToken ct)
    {
        if (resource.Split('/') is not [var worldId, var mountId] || worlds.Find(worldId) is not { } world) throw new HttpSignalingException(404, "There is no such world.");
        var bitrate = (world.Repo.QuerySingle(mountId)?.RefreshComponent<MountInfo>() ?? throw new HttpSignalingException(404, "There is no such mount.")).BitrateKbps * 1000L;
        if (_viewers.Count >= options.Limits.MaxViewers) throw new HttpSignalingException(503, "The server has reached its limit of viewers.");

        var connection = new PeerConnection(new()
        {
            Trace = line => log.LogTrace("{Line}", line), Certificate = _certificate, StartBitrate = bitrate, MaxBitrate = options.Video.Maximum.BitrateKbps * 2000L, PaceAtSourceRate = true,   // the encoder's rate is fixed, until the camera gets another quality
            Ice = new()
            {
                Role = IceRole.Controlled, UdpMux = _port, IncludeLoopback = options.Streaming.LocalOnly,
                PublicAddresses = [.. options.Streaming.PublicAddresses.Select(IPAddress.Parse)],
            },
        });
        // Browsers list the profiles they know. The first is what the encoders make; the second is for a browser that only admits to the basic one.
        var track = connection.AddTrack("video", MediaDirection.SendOnly, H264(100, "64001f"), H264(102, "42e01f"));
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var viewer = new Viewer(connection, track, () => Remove(id));
        _viewers[id] = (viewer, world, mountId);
        connection.StateChanged += (_, state) =>
        {
            log.LogInformation("A WebRTC viewer of camera {Mount} is {State}", mountId, state.ToString().ToLowerInvariant());
            if (state is PeerConnectionState.Failed or PeerConnectionState.Closed) Remove(id);
        };
        try
        {
            if (!await render.WatchAsync(world, mountId, viewer)) throw new HttpSignalingException(503, "The server cannot start another camera now.", TimeSpan.FromSeconds(5));
            var answer = await connection.CreateAnswerAsync(offer, ct);
            if (track.Formats.Count == 0 || track.IsRejected) throw new HttpSignalingException(406, "The viewer does not play H.264.");
            _ = CloseUnlessConnectedAsync(id, connection);
            return new() { Location = $"/api/whep-sessions/{id}", Answer = answer };
        }
        catch
        {
            Remove(id);
            throw;
        }
    }

    Task<TrickleIceFragment> IHttpSignalingHandler.TrickleAsync(string session, TrickleIceFragment fragment, string ifMatch, CancellationToken ct)
    {
        var connection = Find(session).Viewer.Connection;
        if (ifMatch == "*") throw new HttpSignalingException(422, "Connect again instead of restarting.");
        foreach (var candidate in fragment.Candidates) connection.AddRemoteCandidate(candidate);
        return Task.FromResult<TrickleIceFragment>(null!);   // the library's way to say that there is nothing to send back
    }

    Task IHttpSignalingHandler.DeleteSessionAsync(string session, CancellationToken ct)
    {
        Find(session);
        Remove(session);
        return Task.CompletedTask;
    }

    (Viewer Viewer, WorldSession World, string MountId) Find(string id) =>
        _viewers.TryGetValue(id, out var v) ? v : throw new HttpSignalingException(404, "There is no such viewer.");

    void Remove(string id)
    {
        if (!_viewers.TryRemove(id, out var v)) return;
        render.Unwatch(v.World, v.MountId, v.Viewer);
        // Not here: this may be running inside one of the connection's own events.
        _ = Task.Run(v.Viewer.Close);
    }

    async Task CloseUnlessConnectedAsync(string id, PeerConnection connection)
    {
        await Task.Delay(ConnectTimeout);
        if (connection.State is not (PeerConnectionState.New or PeerConnectionState.Connecting) || !_viewers.ContainsKey(id)) return;
        log.LogWarning("A WebRTC viewer did not connect. Is UDP port {Port} open?", options.Streaming.WebRtcUdpPort);
        Remove(id);
    }

    static RtpFormat H264(int payloadType, string profile) => new()
    {
        PayloadType = payloadType, Name = "H264", ClockRate = 90000,
        Parameters = $"level-asymmetry-allowed=1;packetization-mode=1;profile-level-id={profile}",
    };
}
