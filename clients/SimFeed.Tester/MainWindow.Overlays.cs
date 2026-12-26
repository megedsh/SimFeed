using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>Switches for what is written and drawn in the video about the selected camera or entity.</summary>
public partial class MainWindow
{
    static readonly (string Name, string Color)[] OverlayColors =
        [("Green", "#40FF60"), ("Yellow", "#FFD040"), ("Red", "#FF6050"), ("Blue", "#60B0FF"), ("White", "#FFFFFF")];
    string _overlayColor = OverlayColors[0].Color;
    /// <summary>The camera that the switches of an entity are for. Null is all of them.</summary>
    string? _overlayCamera;

    /// <summary>Asks the server which overlays the item has, because another program may have changed them.</summary>
    async void ShowOverlays(WorldItem? item)
    {
        OverlayPanel.Children.Clear();
        if (item is null) return;
        await Try(async () =>
        {
            var switches = new List<UIElement> { new TextBlock { Text = "Show in the video", Margin = new(0, 0, 0, 2) } };
            if (item.IsMount)
            {
                var mount = await _client!.GetMountAsync(_worldId, item.Id);
                var on = mount.Overlays.Select(o => o.Overlay).ToHashSet();
                foreach (var overlay in Enum.GetValues<CameraOverlay>())
                {
                    switches.Add(Switch(overlay == CameraOverlay.Hud ? "HUD" : Words(overlay.ToString()), on.Contains(overlay), show => show
                        ? _client!.AddOverlayAsync(_worldId, item.Id, overlay)
                        : _client!.RemoveOverlayAsync(_worldId, item.Id, overlay)));
                    if (overlay == CameraOverlay.Text)
                        switches.Add(Label(mount.Text, "Any text.", value => _client!.UpdateMountAsync(_worldId, item.Id, new() { Text = value })));
                }
            }
            else
            {
                var entity = await _client!.GetEntityAsync(_worldId, item.Id);
                var shown = entity.Overlays;
                var cameras = await _client!.GetMountsAsync(_worldId);
                if (!cameras.Any(c => c.Id == _overlayCamera)) _overlayCamera = null;
                var where = new ComboBox { Margin = new(0, 0, 0, 4), DisplayMemberPath = "Name", SelectedValuePath = "Id" };
                where.Items.Add(new { Id = (string?)null, Name = "In all cameras" });
                foreach (var c in cameras) where.Items.Add(new { Id = (string?)c.Id, Name = $"Only in {c.Name}" });
                where.SelectedIndex = 1 + Array.FindIndex(cameras, c => c.Id == _overlayCamera);
                where.SelectionChanged += (_, _) =>
                {
                    _overlayCamera = where.SelectedValue as string;
                    ShowOverlays(item);
                };
                switches.Add(where);
                var camera = _overlayCamera;
                var on = shown.Where(o => o.MountId == camera).Select(o => o.Overlay).ToHashSet();
                foreach (var overlay in Enum.GetValues<EntityOverlay>())
                {
                    switches.Add(Switch(Words(overlay.ToString()), on.Contains(overlay), async show =>
                    {
                        if (show) await _client!.AddOverlayAsync(_worldId, item.Id, overlay, new() { Color = _overlayColor }, camera);
                        else await _client!.RemoveOverlayAsync(_worldId, item.Id, overlay, camera);
                        if (show) on.Add(overlay);
                        else on.Remove(overlay);
                    }));
                    if (overlay == EntityOverlay.Classification)
                        switches.Add(Label(entity.Classification, "Empty says what the model is.", value => _client!.UpdateEntityAsync(_worldId, item.Id, new() { Classification = value })));
                    if (overlay == EntityOverlay.Text)
                        switches.Add(Label(entity.Text, "Any text.", value => _client!.UpdateEntityAsync(_worldId, item.Id, new() { Text = value })));
                }
                var colors = new WrapPanel { Margin = new(0, 4, 0, 0) };
                foreach (var (name, color) in OverlayColors)
                {
                    var button = new Button { Width = 22, Height = 18, Margin = new(0, 0, 4, 0), ToolTip = name, Background = (Brush)new BrushConverter().ConvertFrom(color)! };
                    button.Click += async (_, _) => await Try(async () =>
                    {
                        _overlayColor = color;
                        foreach (var overlay in on) await _client!.AddOverlayAsync(_worldId, item.Id, overlay, new() { Color = color }, camera);   // adding it again changes how it looks
                    });
                    colors.Children.Add(button);
                }
                switches.Add(colors);
            }
            if (Details.DataContext != item) return;   // another one was selected meanwhile
            OverlayPanel.Children.Clear();
            foreach (var s in switches) OverlayPanel.Children.Add(s);
        });
    }

    /// <summary>"BoundingBox" becomes "Bounding box".</summary>
    static string Words(string name) => name[0] + string.Concat(name.Skip(1).Select(c => char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString()));

    /// <summary>What an overlay says. Enter or leaving the field sends it.</summary>
    TextBox Label(string? value, string about, Func<string, Task> change)
    {
        var sent = value ?? "";
        var box = new TextBox { Text = sent, MaxLength = 100, Margin = new(18, 1, 0, 4), ToolTip = about };
        box.KeyDown += Field_KeyDown;
        box.LostFocus += async (_, _) =>
        {
            if (box.Text == sent) return;
            sent = box.Text;
            await Try(() => change(sent));
        };
        return box;
    }

    CheckBox Switch(string name, bool on, Func<bool, Task> change)
    {
        var box = new CheckBox { Content = name, IsChecked = on };
        box.Click += async (_, _) => await Try(() => change(box.IsChecked == true));
        return box;
    }
}
