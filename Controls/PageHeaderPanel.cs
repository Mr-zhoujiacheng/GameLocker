using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace GameLocker.Controls;

/// <summary>标题优先保持完整。窄窗口先收紧提示间距，再按需另起一行。</summary>
public sealed class PageHeaderPanel : Panel
{
    private const double InlineGap = 16;
    private const double CompactInlineGap = 4;
    private const double StackedGap = 5;
    private bool _stacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;

        var title = Children[0];
        title.Measure(availableSize);
        var titleSize = title.DesiredSize;
        if (Children.Count < 2 || Children[1].Visibility == Visibility.Collapsed) return titleSize;

        var hints = Children[1];
        hints.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var hintSize = hints.DesiredSize;
        if (hintSize.Width <= 0 || hintSize.Height <= 0) return titleSize;

        var inlineWidth = titleSize.Width + InlineGap + hintSize.Width;
        if (inlineWidth <= availableSize.Width)
        {
            _stacked = false;
            return new Size(inlineWidth, Math.Max(titleSize.Height, hintSize.Height));
        }

        var compactWidth = availableSize.Width - titleSize.Width - CompactInlineGap;
        if (compactWidth > 0)
        {
            hints.Measure(new Size(compactWidth, availableSize.Height));
            var compactSize = hints.DesiredSize;
            // 提示组高度增加表示紧凑布局仍然需要换行。
            if (compactSize.Width <= compactWidth && compactSize.Height <= hintSize.Height)
            {
                _stacked = false;
                return new Size(titleSize.Width + CompactInlineGap + compactSize.Width,
                    Math.Max(titleSize.Height, compactSize.Height));
            }
        }

        _stacked = true;
        hints.Measure(availableSize);
        hintSize = hints.DesiredSize;
        return new Size(Math.Max(titleSize.Width, hintSize.Width), titleSize.Height + StackedGap + hintSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;

        var title = Children[0];
        var titleSize = title.DesiredSize;
        var titleWidth = Math.Min(finalSize.Width, titleSize.Width);
        if (Children.Count < 2 || Children[1].Visibility == Visibility.Collapsed ||
            Children[1].DesiredSize.Width <= 0 || Children[1].DesiredSize.Height <= 0)
        {
            title.Arrange(new Rect(0, 0, titleWidth, titleSize.Height));
            return finalSize;
        }

        var hints = Children[1];
        var hintSize = hints.DesiredSize;
        if (_stacked)
        {
            title.Arrange(new Rect(0, 0, titleWidth, titleSize.Height));
            hints.Arrange(new Rect(0, titleSize.Height + StackedGap, finalSize.Width, hintSize.Height));
        }
        else
        {
            var rowHeight = Math.Max(titleSize.Height, hintSize.Height);
            var hintsX = Math.Max(0, finalSize.Width - hintSize.Width);
            title.Arrange(new Rect(0, (rowHeight - titleSize.Height) / 2, titleWidth, titleSize.Height));
            hints.Arrange(new Rect(hintsX, (rowHeight - hintSize.Height) / 2, hintSize.Width, hintSize.Height));
        }
        return finalSize;
    }
}

/// <summary>每个键帽与其说明作为一个整体换行。</summary>
internal sealed class HeaderHintPanel : Panel
{
    private const double ColumnGap = 10;
    private const double CompactColumnGap = 3;
    private const double RowGap = 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return LayoutRows(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRows(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size LayoutRows(double widthLimit, bool arrange)
    {
        var preferredWidth = Math.Max(0, Children.Count - 1) * ColumnGap;
        foreach (var child in Children)
            preferredWidth += child.DesiredSize.Width;
        var columnGap = preferredWidth <= widthLimit ? ColumnGap : CompactColumnGap;

        var maxWidth = 0d;
        var y = 0d;
        var first = 0;
        while (first < Children.Count)
        {
            var end = first + 1;
            var initial = Children[first].DesiredSize;
            var rowWidth = Math.Min(widthLimit, initial.Width);
            var rowHeight = initial.Height;
            while (end < Children.Count)
            {
                var next = Children[end].DesiredSize;
                if (rowWidth + columnGap + next.Width > widthLimit) break;
                rowWidth += columnGap + next.Width;
                rowHeight = Math.Max(rowHeight, next.Height);
                end++;
            }

            if (arrange)
            {
                var x = 0d;
                for (var i = first; i < end; i++)
                {
                    var child = Children[i];
                    var size = child.DesiredSize;
                    var width = Math.Min(widthLimit, size.Width);
                    child.Arrange(new Rect(x, y + (rowHeight - size.Height) / 2, width, size.Height));
                    x += width + columnGap;
                }
            }

            maxWidth = Math.Max(maxWidth, rowWidth);
            y += rowHeight;
            if (end < Children.Count) y += RowGap;
            first = end;
        }
        return new Size(maxWidth, y);
    }
}
