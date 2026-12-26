using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MapControl;
using Microsoft.Web.WebView2.Core;
using SimFeed.Client;
using SimFeed.Contracts;
using SimFeed.Tester.Samples;
using Path = System.IO.Path;

namespace SimFeed.Tester;

public partial class MainWindow : Window
{
    const string CameraTool = "Camera";
    readonly ObservableCollection<WorldItem> _items = [];
    readonly DispatcherTimer _motion = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(100) };
    readonly DispatcherTimer _slow = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Task _webReady;
    internal IReadOnlyCollection<WorldItem> Items => _items;
    SimFeedClient? _client;
    WorldConnection? _live;
    string _worldId = "";
    WorldItem? _watched;
    double[]? _ptz;
    long _lastMotion = Stopwatch.GetTimestamp();

    public MainWindow()
    {
        InitializeComponent();
        ToolBox.ItemsSource = new[] { "Nothing", CameraTool, FlyTool }.Concat(Enum.GetNames<EntityModel>());
        ToolBox.SelectedIndex = 0;
        ItemList.ItemsSource = _items;
        SampleList.ItemsSource = Sample.All;
        StartAiming();
        StartKeyboard();
        if (App.Option("--server") is { } server) ServerBox.Text = server;
        ShowMap();

        _webReady = StartWebViewAsync();

        foreach (Button b in PtzPad.Children)
        {
            var rates = ((string)b.Tag).Split(',').Select(v => double.Parse(v)).ToArray();
            b.PreviewMouseLeftButtonDown += (_, _) => { _ptz = rates; b.CaptureMouse(); SendPtz(); };
            b.PreviewMouseLeftButtonUp += (_, _) => { _ptz = null; b.ReleaseMouseCapture(); SendPtz(); };
        }
        _motion.Tick += (_, _) => Move();
        _slow.Tick += async (_, _) => await EverySecondAsync();
        _motion.Start();
        _slow.Start();
        if (App.Option("--demo") is { } folder) Loaded += async (_, _) => await new Demo(this, folder).RunAsync();
        else if (App.Option("--sample") is { } name && Sample.All.FirstOrDefault(x => x.Name == name) is { } sample) Loaded += async (_, _) => await Try(() => StartAsync(sample));
        Closed += (_, _) =>
        {
            _live?.Dispose();
            foreach (var tile in _tiles.Values) tile.Dispose();
        };
    }

    async Task StartWebViewAsync()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimFeed.Tester");
        await WebRtcView.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(userDataFolder: data));
        // Ctrl is held to go down, and must not reload the page or open the search bar of the browser.
        WebRtcView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
    }

    // ---- messages

    internal void Say(string text)
    {
        App.Log(text);
        LogList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss} {text}");
        while (LogList.Items.Count > 200) LogList.Items.RemoveAt(200);
    }

    /// <summary>Runs an action of the user, and shows what went wrong if it fails.</summary>
    async Task Try(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (e is SimFeedException or System.Net.Http.HttpRequestException or UriFormatException or IOException or WebView2RuntimeNotFoundException or TimeoutException) { Say(e.Message); }
    }

    // ---- the world

    async void NewWorld_Click(object sender, RoutedEventArgs e) => await Try(() => OpenAsync(null));
    async void OpenWorld_Click(object sender, RoutedEventArgs e) => await Try(() => OpenAsync(WorldBox.Text.Trim()));

    internal async Task OpenAsync(string? worldId)
    {
        await LeaveAsync();
        Connect();
        await ShowWorldAsync(string.IsNullOrEmpty(worldId) ? (await _client!.CreateWorldAsync("Tester")).Id : worldId);
    }

    void Connect()
    {
        _client = new(ServerBox.Text.Trim());
        ShowMap();
    }

    /// <summary>The map comes through the SimFeed server, which keeps the tiles the way OpenStreetMap asks for.</summary>
    void ShowMap()
    {
        var tiles = $"{ServerBox.Text.Trim().TrimEnd('/')}/api/tiles/streets/{{z}}/{{x}}/{{y}}";
        if (Uri.IsWellFormedUriString(ServerBox.Text.Trim(), UriKind.Absolute))
            WorldMap.MapLayer = new MapTileLayer { TileSource = new TileSource { UriTemplate = tiles }, SourceName = "OpenStreetMap", MaxZoomLevel = 19 };
    }

    async Task ShowWorldAsync(string worldId)
    {
        var world = await _client!.GetWorldAsync(worldId);
        WorldBox.Text = _worldId = world.Id;
        foreach (var m in world.Mounts) await AddAsync(new WorldItem(m));
        foreach (var x in world.Entities) await AddAsync(new WorldItem(x));
        if (_items.Count > 0) WorldMap.Center = _items[0].Location;

        var live = _live = _client.Connect(world.Id);
        live.Feedback += f => Dispatcher.BeginInvoke(() => { if (_live == live) Show(f); });
        // Hundreds of entities send thousands of messages a second, so the window gets only the newest of each, all at once.
        var moved = new ConcurrentDictionary<string, EntityFeedbackMessage>();
        var showing = 0;
        live.EntityFeedback += f =>
        {
            moved[f.Id] = f;
            if (Interlocked.Exchange(ref showing, 1) == 0) Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Interlocked.Exchange(ref showing, 0);   // what comes from now on is shown the next time
                foreach (var id in moved.Keys)
                    if (moved.TryRemove(id, out var newest) && _live == live) ShowEntity(newest);
            });
        };
        live.Changed += c => Dispatcher.BeginInvoke(async () => { if (_live == live) await Try(() => ChangedAsync(c)); });
        live.Error += text => Dispatcher.BeginInvoke(() => Say("The server says: " + text));
        live.ConnectedChanged += on => Dispatcher.BeginInvoke(() => Say(on ? "Connected to the world." : "The live connection was lost."));
        await live.StartAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (_items.FirstOrDefault(i => i.IsMount) is not { } first) return;
        ItemList.SelectedItem = first;
        await WatchAsync(first);
    }

    async Task ChangedAsync(EventMessage change)
    {
        switch (change.Change)
        {
            case WorldChange.MountAdded when Find(change.Id) is null: await AddAsync(new(await _client!.GetMountAsync(_worldId, change.Id))); break;
            case WorldChange.EntityAdded when Find(change.Id) is null: await AddAsync(new(await _client!.GetEntityAsync(_worldId, change.Id))); break;
            case WorldChange.MountRemoved or WorldChange.EntityRemoved: Forget(change.Id); break;
            case WorldChange.WorldRemoved: Say("This world was removed."); break;
        }
    }

    WorldItem? Find(string id) => _items.FirstOrDefault(i => i.Id == id);

    async Task AddAsync(WorldItem item)
    {
        if (Find(item.Id) is not null) return;   // the event and the answer to the request both bring it
        _items.Add(item);
        AddMarker(item);
        if (item.IsMount) AddTile(item);
        item.Height = item.Position.Altitude - (await _client!.GetTerrainAsync(item.Position.Latitude, item.Position.Longitude)).GroundAltitude;
    }

    void Forget(string id)
    {
        EndFlight(id);
        if (Find(id) is not { } item) return;
        _items.Remove(item);
        RemoveMarker(item);
        RemoveTile(item);
        if (_watched == item) StopWatching();
    }

    void Show(FeedbackMessage feedback)
    {
        foreach (var m in feedback.Mounts)
        {
            if (Find(m.Id) is not { } item) continue;
            item.Camera = m.Camera;
            item.TrackedId = m.TrackedEntityId;
            if (Drives(item) || Flown(item) || JustSent(item)) continue;   // this program is the one that moves it
            item.Position = m.Coordinates;
            item.Heading = m.Orientation.Heading;
        }
    }

    /// <summary>Entities move on the map however they were moved: by a sample, by a program or by the REST API.</summary>
    void ShowEntity(EntityFeedbackMessage feedback)
    {
        if (Find(feedback.Id) is not { } item) return;
        if (Drives(item) || Flown(item) || JustSent(item)) return;   // this program is the one that moves it
        item.Position = feedback.Coordinates;
        item.Heading = feedback.Orientation.Heading;
        if (!Typing && FlightOf(item) is { } flight) item.Height = flight.Height;
    }

    internal async Task<WorldItem> CreateAsync(string kind, double latitude, double longitude, double? height = null)
    {
        var ground = (await _client!.GetTerrainAsync(latitude, longitude)).GroundAltitude;
        var name = $"{kind} {_items.Count(i => i.Kind == kind) + 1}";
        if (kind == CameraTool)
        {
            var mount = new CreateMountRequest { Name = name, Coordinates = new(latitude, longitude, ground + (height ?? 60)), Camera = new() { Tilt = -15, FieldOfView = 60 } };
            await AddAsync(new(await _client.AddMountAsync(_worldId, mount)));
        }
        else
        {
            var model = Enum.Parse<EntityModel>(kind);
            var flies = model is EntityModel.Aircraft or EntityModel.Drone or EntityModel.Boeing737 or EntityModel.FixedWingDrone or EntityModel.BigBird or EntityModel.SmallBird;
            var entity = new CreateEntityRequest { Name = name, Model = model, Coordinates = new(latitude, longitude, ground + (height ?? (flies ? 40 : 0))), StickToGround = !flies };
            await AddAsync(new(await _client.AddEntityAsync(_worldId, entity)));
        }
        return _items.First(i => i.Name == name);
    }

    // ---- movement

    void Move()
    {
        var seconds = Stopwatch.GetElapsedTime(_lastMotion).TotalSeconds;
        _lastMotion = Stopwatch.GetTimestamp();
        foreach (var item in _items.Where(Drives)) Send(item, item.After(seconds));
        if (_ptz is not null) SendPtz();   // it has to be repeated for as long as the button is held
    }

    /// <summary>The server's feedback runs behind, so it must not pull back what is being dragged on the map.</summary>
    static bool JustSent(WorldItem item) => item.SentAt != 0 && Stopwatch.GetElapsedTime(item.SentAt).TotalSeconds < 0.7;

    void Send(WorldItem item, GeoPosition position)
    {
        var flight = FlightOf(item);
        if (flight is not null && item.IsMount) return;   // it stays behind its drone
        item.Position = position;
        item.SentAt = Stopwatch.GetTimestamp();
        if (flight is not null)
        {
            flight.Place(position, item.Heading);
            return;
        }
        if (_live is not { } live) return;
        _ = item.IsMount ? live.MoveMountAsync(item.Id, position, new(item.Heading)) : live.MoveEntityAsync(item.Id, position, new(item.Heading));
    }

    void SendPtz()
    {
        if (_live is not { } live || ItemList.SelectedItem is not WorldItem { Camera: { } camera } item || Played is not null) return;
        var speed = camera.FieldOfView / 3;   // slower when zoomed in, so that it feels the same
        var r = _ptz ?? _keyPtz ?? [0, 0, 0];
        _ = live.SendAsync(new PtzMessage { MountId = item.Id, PanRate = r[0] * speed, TiltRate = r[1] * speed, ZoomRate = r[2] });
    }

    async Task PlaceAsync(WorldItem item, double latitude, double longitude)
    {
        var ground = (await _client!.GetTerrainAsync(latitude, longitude)).GroundAltitude;
        Send(item, new(latitude, longitude, ground + item.Height));
    }

    async Task EverySecondAsync()
    {
        if (_client is not { } client) return;
        try
        {
            foreach (var item in _items.Where(i => i.Speed != 0 && i.FollowsGround).ToList())
            {
                var ground = (await client.GetTerrainAsync(item.Position.Latitude, item.Position.Longitude)).GroundAltitude;
                item.Position = new(item.Position.Latitude, item.Position.Longitude, ground + item.Height);
            }
            var s = await client.GetStatusAsync();
            var streams = string.Join(", ", s.Streams.Select(x => $"{x.MountName} {x.FramesPerSecond:0} fps, GPU {x.GpuMilliseconds:0.0} ms, CPU {x.CpuMilliseconds:0.0} ms, {x.Viewers} viewers"));
            StatusText.Text = $"{s.Gpu}   {s.Encoder}   load {s.RenderLoad:P0}{(s.QualityReduction > 0 ? $", quality reduced by {s.QualityReduction}" : "")}{(s.AtLimit ? ", at its limit" : "")}   {s.ActiveStreams} of {s.MaxActiveStreams} cameras on   {streams}";
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or SimFeedException or TaskCanceledException or ObjectDisposedException) { StatusText.Text = "The server does not answer."; }
    }

    // ---- the list and the form

    async void Item_Selected(object sender, SelectionChangedEventArgs e)
    {
        var item = ItemList.SelectedItem as WorldItem;
        Details.DataContext = item;
        Details.Visibility = item is null ? Visibility.Hidden : Visibility.Visible;
        CameraDetails.Visibility = item is { IsMount: true } ? Visibility.Visible : Visibility.Collapsed;
        ShowSize(item);
        ShowPaint(item);
        ShowOverlays(item);
        if (item is { IsMount: true }) await Try(() => WatchAsync(item));
    }

    /// <summary>The handlers of a field run before its binding does its own work, so they store what was typed first.</summary>
    static void StoreTyped(object field)
    {
        if (((TextBox)field).GetBindingExpression(TextBox.TextProperty) is { IsDirty: true } typed) typed.UpdateSource();
    }

    async void Height_Changed(object sender, RoutedEventArgs e)
    {
        StoreTyped(sender);
        if (Details.DataContext is WorldItem item) await Try(() => PlaceAsync(item, item.Position.Latitude, item.Position.Longitude));
    }

    void Heading_Changed(object sender, RoutedEventArgs e)
    {
        StoreTyped(sender);
        if (Details.DataContext is WorldItem item) Send(item, item.Position);
    }

    void Field_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).MoveFocus(new(FocusNavigationDirection.Next));   // this also stores the value
        e.Handled = true;
    }

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Details.DataContext is WorldItem item) await DeleteAsync(item);
    }

    // The delete icon on a row of "In this world". The row's item is the button's data context.
    async void ListRemove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is WorldItem item) await DeleteAsync(item);
    }

    Task DeleteAsync(WorldItem item)
    {
        EndFlight(item.Id);   // before the server gets telemetry for something that is gone
        return Try(() => item.IsMount ? _client!.DeleteMountAsync(_worldId, item.Id) : _client!.DeleteEntityAsync(_worldId, item.Id));
    }

    // ---- the video

    internal async Task WatchAsync(WorldItem mount)
    {
        if (_watched == mount) return;
        _watched = mount;
        _aim = null;
        SelectTile(mount);
        await _webReady;
        WebRtcView.CoreWebView2.Navigate($"{ServerBox.Text.Trim().TrimEnd('/')}/player.html#world={_worldId}&mount={Uri.EscapeDataString(mount.Id)}");
    }

    void StopWatching()
    {
        _watched = null;
        WebRtcView.CoreWebView2?.Navigate("about:blank");
    }

    async void Save_Click(object sender, RoutedEventArgs e) =>
        await Try(() => SaveAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SimFeed")));

    /// <summary>Saves what the selected camera shows now, in the grid and in the WebRTC player.</summary>
    internal async Task SaveAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var name = Path.Combine(folder, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var saved = new List<string>();
        if (_watched is not null && _tiles.TryGetValue(_watched, out var tile) && tile.Save(name + "-rtsp.png")) saved.Add("RTSP");
        await _webReady;
        await using (var file = File.Create(name + "-webrtc.png")) await WebRtcView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        saved.Add("WebRTC");
        Say($"Saved {string.Join(" and ", saved)} to {folder}");
    }
}
