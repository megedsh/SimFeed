using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using MapControl;

namespace SimFeed.Tester;

/// <summary>The markers on the map, and adding things by double-clicking on it.</summary>
public partial class MainWindow
{
    // Seen from above, looking north: the body of a camera with its lens in front, and an arrow for everything else.
    const string CameraShape = "M 5,8 H 9 V 5 L 6,0 H 16 L 13,5 V 8 H 17 V 22 H 5 Z", ArrowShape = "M 11,0 L 20,22 L 11,17 L 2,22 Z";
    readonly Dictionary<WorldItem, List<FrameworkElement>> _markers = [];
    Point _pressed;
    bool _doubleClick;

    void AddMarker(WorldItem item)
    {
        var turn = new RotateTransform();
        BindingOperations.SetBinding(turn, RotateTransform.AngleProperty, new Binding(nameof(WorldItem.Direction)) { Source = item });
        var marker = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(item.IsMount ? CameraShape : ArrowShape), Width = 22, Height = 22, Stroke = Brushes.White, StrokeThickness = 1.5,
            Fill = item.IsMount ? Brushes.RoyalBlue : Brushes.Firebrick, Cursor = Cursors.SizeAll, ToolTip = item.Name,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        // The map moves the element itself, so the arrow turns inside a panel.
        marker.RenderTransform = turn;
        marker.RenderTransformOrigin = new(0.5, 0.5);
        var holder = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { marker } };
        holder.SetBinding(MapPanel.LocationProperty, new Binding(nameof(WorldItem.Location)) { Source = item });

        marker.MouseLeftButtonDown += (_, e) =>
        {
            ItemList.SelectedItem = item;
            marker.CaptureMouse();
            e.Handled = true;
        };
        marker.MouseMove += (_, e) =>
        {
            if (marker.IsMouseCaptured && WorldMap.ViewToLocation(e.GetPosition(WorldMap)) is { } at) Send(item, new(at.Latitude, at.Longitude, item.Position.Altitude));
        };
        marker.MouseLeftButtonUp += async (_, e) =>
        {
            marker.ReleaseMouseCapture();
            e.Handled = true;
            if (FlightOf(item) is not null && !JustSent(item)) return;   // only selected, and it flies on
            await Try(() => PlaceAsync(item, item.Position.Latitude, item.Position.Longitude));   // to its height above the ground there
        };
        var shapes = new List<FrameworkElement> { holder };
        if (item.IsMount)
        {
            // Places on the ground, so it keeps its size there when the map is zoomed.
            var sector = new MapPolygon
            {
                Fill = new SolidColorBrush(Color.FromArgb(70, 65, 105, 225)), Stroke = new SolidColorBrush(Color.FromArgb(170, 65, 105, 225)), StrokeThickness = 1,
                IsHitTestVisible = false,
            };
            sector.SetBinding(MapPolygon.LocationsProperty, new Binding(nameof(WorldItem.Sector)) { Source = item });
            shapes.Insert(0, sector);
        }
        _markers[item] = shapes;
        foreach (var shape in shapes) WorldMap.Children.Add(shape);
    }

    void RemoveMarker(WorldItem item)
    {
        if (!_markers.Remove(item, out var shapes)) return;
        foreach (var shape in shapes) WorldMap.Children.Remove(shape);
    }

    void Map_Down(object sender, MouseButtonEventArgs e)
    {
        _pressed = e.GetPosition(WorldMap);
        _doubleClick = e.ClickCount == 2;   // only a press counts the clicks, a release always says 1
    }

    async void Map_Up(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(WorldMap);
        var kind = (string)ToolBox.SelectedItem;
        if (!_doubleClick || kind == "Nothing" || (at - _pressed).Length > 4 || Mouse.Captured is System.Windows.Shapes.Path || WorldMap.ViewToLocation(at) is not { } place) return;
        await Try(async () =>
        {
            if (_worldId.Length == 0) await OpenAsync(null);
            var longitude = Location.NormalizeLongitude(place.Longitude);
            ItemList.SelectedItem = await (kind == FlyTool ? FlyFromAsync(place.Latitude, longitude) : CreateAsync(kind, place.Latitude, longitude));
        });
    }
}
