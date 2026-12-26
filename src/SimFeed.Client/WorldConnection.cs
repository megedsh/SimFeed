using System;
using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SimFeed.Contracts;

namespace SimFeed.Client
{
    /// <summary>
    /// The live connection to one world: send telemetry and camera movement, receive feedback and events. It connects
    /// again by itself when it is lost. Events are raised on a background thread.
    /// </summary>
    public sealed class WorldConnection : IDisposable
    {
        readonly Uri _address;
        readonly CancellationTokenSource _stop = new CancellationTokenSource();
        readonly SemaphoreSlim _sending = new SemaphoreSlim(1, 1);
        readonly TaskCompletionSource<bool> _first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        volatile ClientWebSocket? _socket;
        int _started;

        /// <summary>Mounts and cameras that changed. After every (re)connection, the first one has them all.</summary>
        public event Action<FeedbackMessage>? Feedback;
        /// <summary>An entity that moved or turned, however it was moved. The newest of each entity comes last.</summary>
        public event Action<EntityFeedbackMessage>? EntityFeedback;
        /// <summary>Something was added to the world or removed from it.</summary>
        public event Action<EventMessage>? Changed;
        /// <summary>The server could not use a message, or one of your handlers of the other events failed.</summary>
        public event Action<string>? Error;
        public event Action<bool>? ConnectedChanged;

        public bool IsConnected => _socket?.State == WebSocketState.Open;

        internal WorldConnection(Uri address) => _address = address;

        /// <summary>Connects. Completes at the first connection, and keeps trying until then.</summary>
        public Task StartAsync()
        {
            if (Interlocked.Exchange(ref _started, 1) == 0) _ = Task.Run(RunAsync);
            return _first.Task;
        }

        /// <summary>Sends movement. False when there is no connection: old positions are not worth keeping.</summary>
        public Task<bool> SendAsync(TelemetryMessage telemetry, CancellationToken ct = default) => SendJsonAsync(telemetry, ct);

        /// <summary>Turns or zooms a camera at a steady speed. Repeat it at least every second for as long as it should go on.</summary>
        public Task<bool> SendAsync(PtzMessage ptz, CancellationToken ct = default) => SendJsonAsync(ptz, ct);

        public Task<bool> MoveEntityAsync(string id, GeoPosition coordinates, Orientation? orientation = null, EnuVector? velocity = null, CancellationToken ct = default) =>
            SendJsonAsync(new TelemetryMessage { Entities = new[] { new EntityTelemetry { Id = id, Coordinates = coordinates, Orientation = orientation, VelocityEnu = velocity } } }, ct);

        public Task<bool> MoveMountAsync(string id, GeoPosition coordinates, Orientation? orientation = null, CancellationToken ct = default) =>
            SendJsonAsync(new TelemetryMessage { Mounts = new[] { new MountTelemetry { Id = id, Coordinates = coordinates, Orientation = orientation } } }, ct);

        public Task<bool> PointCameraAsync(string mountId, double? pan = null, double? tilt = null, double? fieldOfView = null, CancellationToken ct = default) =>
            SendJsonAsync(new TelemetryMessage { Cameras = new[] { new CameraTelemetry { MountId = mountId, Pan = pan, Tilt = tilt, FieldOfView = fieldOfView } } }, ct);

        /// <summary>
        /// Turns a camera to an azimuth, clockwise from north, and an elevation above the horizon. With hold true it stays
        /// there when the mount turns, until hold false.
        /// </summary>
        public Task<bool> AimCameraAsync(string mountId, double? azimuth = null, double? elevation = null, bool? hold = null, double? fieldOfView = null, CancellationToken ct = default) =>
            SendJsonAsync(new TelemetryMessage { Cameras = new[] { new CameraTelemetry { MountId = mountId, Azimuth = azimuth, Elevation = elevation, Hold = hold, FieldOfView = fieldOfView } } }, ct);

        async Task<bool> SendJsonAsync<T>(T message, CancellationToken ct)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(message, SimFeedJson.Options);
            await _sending.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!(_socket is { State: WebSocketState.Open } socket)) return false;
                // Not cancelled half way, because that would close the connection.
                await socket.SendAsync(new ArraySegment<byte>(json), WebSocketMessageType.Text, true, _stop.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (e is WebSocketException || e is ObjectDisposedException || e is OperationCanceledException || e is InvalidOperationException) { return false; }
            finally { _sending.Release(); }
        }

        async Task RunAsync()
        {
            var wait = 250;
            while (!_stop.IsCancellationRequested)
            {
                using (var socket = new ClientWebSocket())
                {
                    try
                    {
                        await socket.ConnectAsync(_address, _stop.Token).ConfigureAwait(false);
                        _socket = socket;
                        wait = 250;
                        _first.TrySetResult(true);
                        Raise(ConnectedChanged, true);
                        await ReceiveAsync(socket).ConfigureAwait(false);
                    }
                    catch (Exception) { }   // whatever it was, a new connection is the way on
                    if (_socket != null)
                    {
                        _socket = null;
                        Raise(ConnectedChanged, false);
                    }
                }
                try { await Task.Delay(wait, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                wait = Math.Min(wait * 2, 5000);
            }
            _first.TrySetCanceled();
        }

        async Task ReceiveAsync(ClientWebSocket socket)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), _stop.Token).ConfigureAwait(false);
                if (part.MessageType == WebSocketMessageType.Close) return;
                message.Write(buffer, 0, part.Count);
                if (!part.EndOfMessage) continue;
                Handle(new ReadOnlyMemory<byte>(message.GetBuffer(), 0, (int)message.Length));
                message.SetLength(0);
            }
        }

        void Handle(ReadOnlyMemory<byte> json)
        {
            using var doc = JsonDocument.Parse(json);
            switch (doc.RootElement.GetProperty("type").GetString())
            {
                case FeedbackMessage.TypeName: Raise(Feedback, doc.RootElement.Deserialize<FeedbackMessage>(SimFeedJson.Options)!); break;
                case EntityFeedbackMessage.TypeName: Raise(EntityFeedback, doc.RootElement.Deserialize<EntityFeedbackMessage>(SimFeedJson.Options)!); break;
                case EventMessage.TypeName:
                    var change = doc.RootElement.Deserialize<EventMessage>(SimFeedJson.Options)!;
                    if (change.Change == WorldChange.WorldRemoved) _stop.Cancel();   // there is nothing to connect to again
                    Raise(Changed, change);
                    break;
                case ErrorMessage.TypeName: Raise(Error, doc.RootElement.Deserialize<ErrorMessage>(SimFeedJson.Options)!.Error); break;
            }
        }

        /// <summary>An exception in a handler must not end the connection, so it is passed on as an error.</summary>
        void Raise<T>(Action<T>? handlers, T value)
        {
            if (handlers == null) return;
            foreach (Action<T> handler in handlers.GetInvocationList())
            {
                try { handler(value); }
                catch (Exception e) when (!ReferenceEquals(handlers, Error)) { Raise(Error, "A handler failed: " + e.Message); }
                catch (Exception) { }
            }
        }

        public void Dispose() => _stop.Cancel();
    }
}
