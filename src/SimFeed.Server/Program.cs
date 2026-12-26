using System.Text.Json;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;
using SimFeed.Contracts;
using SimFeed.Engine;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Streaming;
using SimFeed.Engine.Terrain;
using SimFeed.Engine.Worlds;
using SimFeed.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true);   // for this computer only, not in the repository
var engine = builder.Configuration.GetSection("SimFeed").Get<EngineOptions>() ?? new();
var server = builder.Configuration.GetSection("SimFeed:Server").Get<ServerOptions>() ?? new();
engine.Streaming.BindAddress = server.BindAddress;
engine.DataDirectory = Path.GetFullPath(engine.DataDirectory, builder.Environment.ContentRootPath);

builder.WebHost.ConfigureKestrel(k =>
{
    if (engine.Streaming.Address.Equals(IPAddress.Any)) k.ListenAnyIP(server.Port);   // and IPv6
    else k.Listen(engine.Streaming.Address, server.Port);
    k.Limits.MaxRequestBodySize = 1024 * 1024;
});
builder.Services.AddSimFeedEngine(engine);
builder.Services.AddSingleton(server);
builder.Services.AddSingleton<WorldSocket>();
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);   // so that a wrong body gets an explanation
builder.Services.ConfigureHttpJsonOptions(o => SimFeedJson.Configure(o.SerializerOptions));
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.SetIsOriginAllowed(origin => server.Allows(origin, engine.Streaming.LocalOnly)).AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Location", "ETag", "Link")));
// Nobody can make this server ask the tile servers for hundreds of tiles at once. A map asks for a few dozen, and they wait their turn.
builder.Services.AddRateLimiter(o => o.AddConcurrencyLimiter("tiles", l => (l.PermitLimit, l.QueueLimit) = (16, 500)));

var app = builder.Build();

app.UseExceptionHandler(e => e.Run(async context =>
{
    var (status, message) = context.Features.Get<IExceptionHandlerFeature>()?.Error switch
    {
        WorldException w => (w.Status, w.Message),
        BadHttpRequestException b => (b.StatusCode, b.InnerException?.Message ?? b.Message),
        _ => (500, "Something went wrong on the server. Its log has the details."),
    };
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(new ApiError { Error = message }, SimFeedJson.Options);
}));
app.UseCors();
app.UseRateLimiter();
app.UseWebSockets(new() { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseDefaultFiles();
// The skills in the documentation have an example in Python, to read in the browser.
var fileTypes = new FileExtensionContentTypeProvider { Mappings = { [".py"] = "text/plain; charset=utf-8" } };
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = fileTypes });

app.MapGet("/api/status", (RenderService render) => render.Status);
app.MapGet("/api/terrain", (double latitude, double longitude, TileBuilder ground, CancellationToken ct) =>
    Math.Abs(latitude) <= 85 && Math.Abs(longitude) <= 180
        ? ground.GroundAsync(latitude, longitude, ct)
        : throw new WorldException(400, "Latitude must be between -85 and 85, and longitude between -180 and 180."));

// Map tiles for clients, from the server's own store. They may keep a tile for as long as the server itself may.
app.MapGet("/api/tiles/{kind}/{z:int:range(0,22)}/{x:int:min(0)}/{y:int:min(0)}", async (string kind, int z, int x, int y, ServedTiles tiles, HttpContext http) =>
{
    if (tiles.Find(kind) is not { } found || x >= 1 << z || y >= 1 << z) return Results.NotFound();
    (byte[] Bytes, TimeSpan FreshFor)? tile;
    try { tile = await found.Sources.GetExactAsync(new(z, x, y), http.RequestAborted); }
    catch (IOException e) { return Results.Json(new ApiError { Error = e.Message }, statusCode: 503); }
    if (tile is not { } t) return Results.NotFound();
    http.Response.Headers.CacheControl = $"public, max-age={(long)Math.Min(t.FreshFor.TotalSeconds, TimeSpan.FromDays(365).TotalSeconds)}";
    return Results.Bytes(t.Bytes, found.ContentType, entityTag: new EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(t.Bytes), 0, 8)}\""));
}).RequireRateLimiting("tiles");

app.MapPost("/api/worlds", (CreateWorldRequest request, WorldManager worlds) =>
{
    var world = worlds.Create(request.Name);
    return Results.Created($"/api/worlds/{world.Id}", new World { Id = world.Id, Name = world.Name, CreatedAt = world.CreatedAt });
});

var one = app.MapGroup("/api/worlds/{worldId}");
one.MapGet("", (string worldId, WorldManager worlds, HttpContext http) =>
{
    var w = worlds.Get(worldId);
    return new World { Id = w.Id, Name = w.Name, CreatedAt = w.CreatedAt, Entities = w.GetEntities(), Mounts = [.. w.GetMounts().Select(m => WithStreams(m, worldId, http))] };
});
one.MapDelete("", (string worldId, WorldManager worlds) => { worlds.Remove(worldId); return Results.NoContent(); });

one.MapGet("/entities", (string worldId, WorldManager worlds) => worlds.Get(worldId).GetEntities());
one.MapPost("/entities", (string worldId, CreateEntityRequest r, WorldManager worlds) =>
{
    var e = worlds.Get(worldId).AddEntity(r);
    return Results.Created($"/api/worlds/{worldId}/entities/{e.Id}", e);
});
one.MapGet("/entities/{id}", (string worldId, string id, WorldManager worlds) => worlds.Get(worldId).GetEntity(id));
one.MapPatch("/entities/{id}", (string worldId, string id, UpdateEntityRequest r, WorldManager worlds) => worlds.Get(worldId).UpdateEntity(id, r));
one.MapDelete("/entities/{id}", (string worldId, string id, WorldManager worlds) => { worlds.Get(worldId).RemoveEntity(id); return Results.NoContent(); });
one.MapPut("/entities/{id}/overlays/{overlay}", (string worldId, string id, string overlay, string? mountId, OverlayLook? look, WorldManager worlds) =>
    worlds.Get(worldId).AddOverlay(id, Named<EntityOverlay>(overlay), look, mountId));
one.MapDelete("/entities/{id}/overlays/{overlay}", (string worldId, string id, string overlay, string? mountId, WorldManager worlds) =>
    worlds.Get(worldId).RemoveOverlay(id, Named<EntityOverlay>(overlay), mountId));

one.MapGet("/mounts", (string worldId, WorldManager worlds, HttpContext http) => worlds.Get(worldId).GetMounts().Select(m => WithStreams(m, worldId, http)));
one.MapPost("/mounts", (string worldId, CreateMountRequest r, WorldManager worlds, HttpContext http) =>
{
    var m = worlds.Get(worldId).AddMount(r);
    return Results.Created($"/api/worlds/{worldId}/mounts/{m.Id}", WithStreams(m, worldId, http));
});
one.MapGet("/mounts/{id}", (string worldId, string id, WorldManager worlds, HttpContext http) => WithStreams(worlds.Get(worldId).GetMount(id), worldId, http));
one.MapPatch("/mounts/{id}", (string worldId, string id, UpdateMountRequest r, WorldManager worlds, HttpContext http) =>
    WithStreams(worlds.Get(worldId).UpdateMount(id, r), worldId, http));
one.MapPatch("/mounts/{id}/camera", (string worldId, string id, UpdateCameraRequest r, WorldManager worlds, HttpContext http) =>
    WithStreams(worlds.Get(worldId).UpdateCamera(id, r), worldId, http));
one.MapPut("/mounts/{id}/tracking", async (string worldId, string id, TrackRequest r, WorldManager worlds, RenderService render, HttpContext http) =>
{
    var world = worlds.Get(worldId);
    var entity = r switch
    {
        { EntityId: { } given, X: null, Y: null } => given,
        { EntityId: null, X: >= 0 and <= 1 and var x, Y: >= 0 and <= 1 and var y } => await render.EntityAtAsync(world, id, x, y),
        _ => throw new WorldException(400, "Send either an entityId, or x and y between 0 and 1."),
    };
    return WithStreams(world.Track(id, entity), worldId, http);
});
one.MapDelete("/mounts/{id}/tracking", (string worldId, string id, WorldManager worlds, HttpContext http) => WithStreams(worlds.Get(worldId).StopTracking(id), worldId, http));
one.MapDelete("/mounts/{id}", (string worldId, string id, WorldManager worlds) => { worlds.Get(worldId).RemoveMount(id); return Results.NoContent(); });
one.MapPut("/mounts/{id}/overlays/{overlay}", (string worldId, string id, string overlay, OverlayLook? look, WorldManager worlds, HttpContext http) =>
    WithStreams(worlds.Get(worldId).AddOverlay(id, Named<CameraOverlay>(overlay), look), worldId, http));
one.MapDelete("/mounts/{id}/overlays/{overlay}", (string worldId, string id, string overlay, WorldManager worlds, HttpContext http) =>
    WithStreams(worlds.Get(worldId).RemoveOverlay(id, Named<CameraOverlay>(overlay)), worldId, http));
one.MapGet("/mounts/{id}/snapshot.jpg", async (string worldId, string id, WorldManager worlds, RenderService render) =>
    Results.Bytes(await render.SnapshotAsync(worlds.Get(worldId), id), "image/jpeg"));

app.Map("/ws/worlds/{worldId}", (string worldId, HttpContext http, WorldSocket socket) => socket.HandleAsync(worldId, http));

// WebRTC: the browser posts its offer here (WHEP), and the video then goes directly over UDP.
string[] whep = ["POST", "PATCH", "DELETE", "OPTIONS"];
one.MapMethods("/mounts/{id}/whep", whep, (string worldId, string id, HttpContext http, WebRtcOutput output) => WhepAsync(http, output, $"{worldId}/{id}", null));
app.MapMethods("/api/whep-sessions/{session}", whep, (string session, HttpContext http, WebRtcOutput output) => WhepAsync(http, output, null, session));

app.Lifetime.ApplicationStarted.Register(() => app.Logger.LogInformation("SimFeed is ready on {Addresses}", string.Join(", ", app.Urls)));
app.Run();

static T Named<T>(string name) where T : struct, Enum
{
    foreach (var value in Enum.GetValues<T>())
        if (string.Equals(value.ToString(), name, StringComparison.OrdinalIgnoreCase)) return value;
    throw new WorldException(400, $"There is no overlay '{name}'. There are {string.Join(", ", Enum.GetNames<T>().Select(JsonNamingPolicy.CamelCase.ConvertName))}.");
}

Mount WithStreams(Mount m, string worldId, HttpContext http)
{
    var host = http.Request.Host.Host;
    m.Streams = new()
    {
        Rtsp = engine.Streaming.RtspPort == 0 ? "" : $"rtsp://{host}:{engine.Streaming.RtspPort}/{RtspOutput.StreamId(worldId, m.Id)}",
        WebRtc = $"{http.Request.Scheme}://{http.Request.Host}/api/worlds/{worldId}/mounts/{m.Id}/whep",
    };
    return m;
}

static async Task WhepAsync(HttpContext http, WebRtcOutput output, string? resource, string? session)
{
    using var body = new StreamReader(http.Request.Body);
    var answer = await output.HandleAsync(new()
    {
        Method = http.Request.Method, ContentType = http.Request.ContentType, Body = await body.ReadToEndAsync(http.RequestAborted),
        IfMatch = http.Request.Headers.IfMatch.FirstOrDefault(), Resource = resource, Session = session,
    }, http.RequestAborted);
    http.Response.StatusCode = answer.StatusCode;
    foreach (var header in answer.Headers) http.Response.Headers.Append(header.Key, header.Value);
    if (answer.Body is null) return;
    http.Response.ContentType = answer.ContentType;
    await http.Response.WriteAsync(answer.Body, http.RequestAborted);
}

public partial class Program;
