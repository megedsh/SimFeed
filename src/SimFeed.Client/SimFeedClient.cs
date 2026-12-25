using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SimFeed.Contracts;

namespace SimFeed.Client
{
    /// <summary>The server refused a request. The message says why.</summary>
    public sealed class SimFeedException : Exception
    {
        public HttpStatusCode Status { get; }
        public SimFeedException(HttpStatusCode status, string message) : base(message) => Status = status;
    }

    /// <summary>The HTTP part of SimFeed. For live movement, use <see cref="Connect"/>.</summary>
    public sealed class SimFeedClient : IDisposable
    {
        readonly HttpClient _http;
        readonly bool _ownsHttp;
        readonly Uri _server;

        /// <param name="server">Such as http://localhost:8080.</param>
        /// <param name="http">Your own HttpClient. It is not disposed with this object.</param>
        public SimFeedClient(Uri server, HttpClient? http = null)
        {
            _server = new Uri(server.AbsoluteUri.TrimEnd('/') + "/");
            _ownsHttp = http is null;
            _http = http ?? new HttpClient();
        }

        public SimFeedClient(string server) : this(new Uri(server)) { }

        public Task<ServerStatus> GetStatusAsync(CancellationToken ct = default) => SendAsync<ServerStatus>(HttpMethod.Get, "api/status", null, ct);

        /// <summary>The ground height at a place. Add to GroundAltitude to put something above the ground.</summary>
        public Task<TerrainHeight> GetTerrainAsync(double latitude, double longitude, CancellationToken ct = default) =>
            SendAsync<TerrainHeight>(HttpMethod.Get, FormattableString.Invariant($"api/terrain?latitude={latitude:R}&longitude={longitude:R}"), null, ct);

        public Task<World> CreateWorldAsync(string? name = null, CancellationToken ct = default) =>
            SendAsync<World>(HttpMethod.Post, "api/worlds", new CreateWorldRequest { Name = name }, ct);
        public Task<World> GetWorldAsync(string worldId, CancellationToken ct = default) => SendAsync<World>(HttpMethod.Get, Path(worldId), null, ct);
        public Task DeleteWorldAsync(string worldId, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, Path(worldId), null, ct);

        public Task<Entity[]> GetEntitiesAsync(string worldId, CancellationToken ct = default) => SendAsync<Entity[]>(HttpMethod.Get, Path(worldId, "entities"), null, ct);
        public Task<Entity> GetEntityAsync(string worldId, string id, CancellationToken ct = default) => SendAsync<Entity>(HttpMethod.Get, Path(worldId, "entities", id), null, ct);
        public Task<Entity> AddEntityAsync(string worldId, CreateEntityRequest entity, CancellationToken ct = default) => SendAsync<Entity>(HttpMethod.Post, Path(worldId, "entities"), entity, ct);
        public Task<Entity> UpdateEntityAsync(string worldId, string id, UpdateEntityRequest change, CancellationToken ct = default) => SendAsync<Entity>(Patch, Path(worldId, "entities", id), change, ct);
        public Task DeleteEntityAsync(string worldId, string id, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, Path(worldId, "entities", id), null, ct);

        /// <summary>
        /// Shows something about an entity in the video of one camera, or without a mount in every video that sees it.
        /// Adding it again changes how it looks.
        /// </summary>
        public Task<Entity> AddOverlayAsync(string worldId, string entityId, EntityOverlay overlay, OverlayLook? look = null, string? mountId = null, CancellationToken ct = default) =>
            SendAsync<Entity>(HttpMethod.Put, EntityOverlayPath(worldId, entityId, overlay, mountId), look ?? new OverlayLook(), ct);
        /// <summary>With a mount, removes what only that camera shows. Without one, removes what all of them show.</summary>
        public Task<Entity> RemoveOverlayAsync(string worldId, string entityId, EntityOverlay overlay, string? mountId = null, CancellationToken ct = default) =>
            SendAsync<Entity>(HttpMethod.Delete, EntityOverlayPath(worldId, entityId, overlay, mountId), null, ct);
        static string EntityOverlayPath(string worldId, string entityId, EntityOverlay overlay, string? mountId) =>
            Path(worldId, "entities", entityId) + "/overlays/" + overlay + (mountId is null ? "" : "?mountId=" + Uri.EscapeDataString(mountId));

        /// <summary>Writes something about a camera in its own video. Adding it again changes how it looks.</summary>
        public Task<Mount> AddOverlayAsync(string worldId, string mountId, CameraOverlay overlay, OverlayLook? look = null, CancellationToken ct = default) =>
            SendAsync<Mount>(HttpMethod.Put, Path(worldId, "mounts", mountId) + "/overlays/" + overlay, look ?? new OverlayLook(), ct);
        public Task<Mount> RemoveOverlayAsync(string worldId, string mountId, CameraOverlay overlay, CancellationToken ct = default) =>
            SendAsync<Mount>(HttpMethod.Delete, Path(worldId, "mounts", mountId) + "/overlays/" + overlay, null, ct);

        public Task<Mount[]> GetMountsAsync(string worldId, CancellationToken ct = default) => SendAsync<Mount[]>(HttpMethod.Get, Path(worldId, "mounts"), null, ct);
        public Task<Mount> GetMountAsync(string worldId, string id, CancellationToken ct = default) => SendAsync<Mount>(HttpMethod.Get, Path(worldId, "mounts", id), null, ct);
        public Task<Mount> AddMountAsync(string worldId, CreateMountRequest mount, CancellationToken ct = default) => SendAsync<Mount>(HttpMethod.Post, Path(worldId, "mounts"), mount, ct);
        public Task<Mount> UpdateMountAsync(string worldId, string id, UpdateMountRequest change, CancellationToken ct = default) => SendAsync<Mount>(Patch, Path(worldId, "mounts", id), change, ct);
        public Task<Mount> UpdateCameraAsync(string worldId, string mountId, UpdateCameraRequest change, CancellationToken ct = default) => SendAsync<Mount>(Patch, Path(worldId, "mounts", mountId) + "/camera", change, ct);
        public Task DeleteMountAsync(string worldId, string id, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, Path(worldId, "mounts", id), null, ct);

        /// <summary>
        /// Keeps an entity in the middle of the camera's picture. The live feedback has the pan and tilt. It ends with
        /// StopTrackingAsync, when somebody pans or tilts the camera, and when the entity is removed.
        /// </summary>
        public Task<Mount> TrackAsync(string worldId, string mountId, string entityId, CancellationToken ct = default) =>
            SendAsync<Mount>(HttpMethod.Put, Path(worldId, "mounts", mountId) + "/tracking", new TrackRequest { EntityId = entityId }, ct);
        /// <summary>Tracks the entity at a place in the video, such as a double-click: 0, 0 is the upper left corner and 1, 1 the lower right one.</summary>
        public Task<Mount> TrackAtAsync(string worldId, string mountId, double x, double y, CancellationToken ct = default) =>
            SendAsync<Mount>(HttpMethod.Put, Path(worldId, "mounts", mountId) + "/tracking", new TrackRequest { X = x, Y = y }, ct);
        public Task<Mount> StopTrackingAsync(string worldId, string mountId, CancellationToken ct = default) =>
            SendAsync<Mount>(HttpMethod.Delete, Path(worldId, "mounts", mountId) + "/tracking", null, ct);

        /// <summary>A JPEG of what the camera sees now.</summary>
        public async Task<byte[]> GetSnapshotAsync(string worldId, string mountId, CancellationToken ct = default)
        {
            using var response = await RequestAsync(HttpMethod.Get, Path(worldId, "mounts", mountId) + "/snapshot.jpg", null, ct).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }

        /// <summary>Opens the live connection of a world. Subscribe to its events, then call StartAsync.</summary>
        public WorldConnection Connect(string worldId)
        {
            var address = new UriBuilder(new Uri(_server, "ws/worlds/" + Uri.EscapeDataString(worldId)));
            address.Scheme = address.Scheme == "https" ? "wss" : "ws";
            return new WorldConnection(address.Uri);
        }

        public void Dispose()
        {
            if (_ownsHttp) _http.Dispose();
        }

        static readonly HttpMethod Patch = new HttpMethod("PATCH");

        static string Path(string worldId, string? list = null, string? id = null) =>
            "api/worlds/" + Uri.EscapeDataString(worldId) + (list is null ? "" : "/" + list) + (id is null ? "" : "/" + Uri.EscapeDataString(id));

        async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
        {
            using var response = await RequestAsync(method, path, body, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false), SimFeedJson.Options)!;
        }

        async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken ct) =>
            (await RequestAsync(method, path, body, ct).ConfigureAwait(false)).Dispose();

        async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, object? body, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(method, new Uri(_server, path));
            if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType(), SimFeedJson.Options), Encoding.UTF8, "application/json");
            var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                var message = response.ReasonPhrase ?? "";
                try { message = JsonSerializer.Deserialize<ApiError>(await response.Content.ReadAsStringAsync().ConfigureAwait(false), SimFeedJson.Options)?.Error ?? message; }
                catch (JsonException) { }
                throw new SimFeedException(response.StatusCode, message);
            }
        }
    }
}
