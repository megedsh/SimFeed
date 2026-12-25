using System.Windows;
using System.Windows.Controls;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>Fields for the size of the selected entity, in metres.</summary>
public partial class MainWindow
{
    /// <summary>Asks the server for the size, because another program may have changed it.</summary>
    async void ShowSize(WorldItem? item)
    {
        SizeSection.Visibility = item is { IsMount: false } ? Visibility.Visible : Visibility.Collapsed;
        if (item is not { IsMount: false }) return;
        var known = item.Size;
        await Try(async () =>
        {
            var size = (await _client!.GetEntityAsync(_worldId, item.Id)).Size;
            if (item.Size == known && !SizeSection.IsKeyboardFocusWithin) item.ShowSize(item.Size = size);   // not over what was typed meanwhile
        });
    }

    async void Size_Changed(object sender, RoutedEventArgs e)
    {
        StoreTyped(sender);
        if (((TextBox)sender).DataContext is not WorldItem { Size: { } old } item) return;
        var usual = UsualSize.Of(item.Model);
        var size = new EntitySize { Length = item.SizeLength ?? usual.Length, Width = item.SizeWidth ?? usual.Width, Height = item.SizeHeight ?? usual.Height };
        item.ShowSize(size);   // at once, because the next field may be left before the server answers
        if ((size.Length, size.Width, size.Height) == (old.Length, old.Width, old.Height)) return;
        var taken = false;
        await Try(async () =>
        {
            item.Size = (await _client!.UpdateEntityAsync(_worldId, item.Id, new() { Size = size })).Size;
            taken = true;
        });
        if (!taken) item.ShowSize(item.Size);   // back to what the server has
    }
}
