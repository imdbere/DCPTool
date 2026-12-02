using Avalonia;
using Avalonia.Controls;

namespace DcpTool.App.Views.Controls;

/// <summary>
/// A table (the first child) with a footer (the second child) directly below its last row. When the rows need more
/// height than there is, the table gets what is left after the footer and scrolls, so the footer stays in reach at the
/// bottom. Further children are laid over the whole area.
/// </summary>
public sealed class TableWithFooter : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2)
        {
            return base.MeasureOverride(availableSize);
        }

        var footer = Children[1];
        footer.Measure(availableSize);
        var tableHeight = double.IsInfinity(availableSize.Height)
            ? double.PositiveInfinity
            : Math.Max(0, availableSize.Height - footer.DesiredSize.Height);
        Children[0].Measure(availableSize.WithHeight(tableHeight));

        for (var i = 2; i < Children.Count; i++)
        {
            Children[i].Measure(availableSize);
        }

        var width = Math.Max(Children[0].DesiredSize.Width, footer.DesiredSize.Width);
        var height = Children[0].DesiredSize.Height + footer.DesiredSize.Height;
        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? height : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2)
        {
            return base.ArrangeOverride(finalSize);
        }

        var footer = Children[1];
        var footerHeight = Math.Min(footer.DesiredSize.Height, finalSize.Height);
        var tableHeight = Math.Min(Children[0].DesiredSize.Height, finalSize.Height - footerHeight);
        Children[0].Arrange(new Rect(0, 0, finalSize.Width, tableHeight));
        footer.Arrange(new Rect(0, tableHeight, finalSize.Width, footerHeight));

        for (var i = 2; i < Children.Count; i++)
        {
            Children[i].Arrange(new Rect(finalSize));
        }

        return finalSize;
    }
}
