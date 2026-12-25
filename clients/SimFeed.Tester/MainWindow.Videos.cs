using System.Windows.Controls;
using SimFeed.Contracts;
using SimFeed.Tester.Video;

namespace SimFeed.Tester;

/// <summary>The grid with the video of every camera in the world.</summary>
public partial class MainWindow
{
    readonly Dictionary<WorldItem, CameraTile> _tiles = [];

    void AddTile(WorldItem camera)
    {
        var tile = new CameraTile(camera) { Selected = _watched == camera };
        tile.Glass.MouseLeftButtonDown += Video_Down;
        tile.Glass.MouseMove += Video_Move;
        tile.Glass.MouseLeftButtonUp += Video_Up;
        tile.Glass.LostMouseCapture += Video_Up;
        tile.Glass.MouseWheel += Video_Wheel;
        tile.StopTracking.Click += async (_, _) => await Try(() => StopTrackingAsync(camera));
        _tiles[camera] = tile;
        // In the order of the list.
        Videos.Children.Insert(_items.TakeWhile(i => i != camera).Count(_tiles.ContainsKey), tile);
    }

    async void Quality_Chosen(object sender, SelectionChangedEventArgs e)
    {
        // The list also changes by itself, to show the camera that was selected. Then there is nothing to send.
        if (sender is not ComboBox { SelectedValue: VideoQuality quality, DataContext: WorldItem { IsMount: true } camera } || camera.Quality == quality) return;
        await Try(async () =>
        {
            var mount = await _client!.UpdateMountAsync(_worldId, camera.Id, new() { Quality = quality });
            if (!_items.Contains(camera)) return;   // removed in the meantime
            camera.ShowVideo(mount);
            _tiles[camera].VideoChanged();   // the WebRTC video changes by itself
        });
    }

    void RemoveTile(WorldItem camera)
    {
        if (!_tiles.Remove(camera, out var tile)) return;
        Videos.Children.Remove(tile);
        tile.Dispose();
    }

    void SelectTile(WorldItem? camera)
    {
        foreach (var (item, tile) in _tiles) tile.Selected = item == camera;
    }
}
