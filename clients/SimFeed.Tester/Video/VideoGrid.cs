using System.Windows;
using System.Windows.Controls;

namespace SimFeed.Tester.Video;

/// <summary>Equal cells, in as many columns as give the largest 16:9 pictures for the shape the panel has.</summary>
sealed class VideoGrid : Panel
{
    int _columns = 1;

    (int Columns, Size Cell) Layout(Size size)
    {
        var count = InternalChildren.Count;
        var (best, width) = (1, 0.0);
        for (var columns = 1; columns <= count; columns++)
        {
            var rows = (count + columns - 1) / columns;
            var w = Math.Min(size.Width / columns, size.Height / rows * 16 / 9);
            if (w > width) (best, width) = (columns, w);
        }
        var lines = Math.Max(1, (count + best - 1) / best);
        return (best, new(size.Width / best, size.Height / lines));
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsInfinity(available.Width) ? 640 : available.Width, double.IsInfinity(available.Height) ? 360 : available.Height);
        (_columns, var cell) = Layout(size);
        foreach (UIElement child in InternalChildren) child.Measure(cell);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        (_columns, var cell) = Layout(final);
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new(new Point(i % _columns * cell.Width, i / _columns * cell.Height), cell));
        return final;
    }
}
