using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>Swatches that paint the selected entity: a main colour, and a second one for its details.</summary>
public partial class MainWindow
{
    void ShowPaint(WorldItem? item)
    {
        PaintPanel.Children.Clear();
        SecondaryPaintPanel.Children.Clear();
        PaintSection.Visibility = item is { IsMount: false } ? Visibility.Visible : Visibility.Collapsed;
        if (item is not { IsMount: false }) return;
        Swatches(PaintPanel, "Model's own", "Own", c => new() { Color = c, SecondaryColor = c == "" ? "" : null });
        Swatches(SecondaryPaintPanel, "The model's own details", "Own", c => new() { SecondaryColor = c });

        void Swatches(Panel panel, string without, string label, Func<string, UpdateEntityRequest> change)
        {
            Add(without, "", new Button { Content = label, Padding = new(4, 0, 4, 0) });
            foreach (var field in typeof(EntityPalette).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var color = (string)field.GetRawConstantValue()!;
                Add(field.Name, color, new Button { Width = 22, Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) });
            }

            void Add(string name, string color, Button button)
            {
                (button.ToolTip, button.Height, button.Margin) = (name, 22, new(1));
                button.Click += async (_, _) => await Try(async () => { await _client!.UpdateEntityAsync(_worldId, item.Id, change(color)); });
                panel.Children.Add(button);
            }
        }
    }
}
