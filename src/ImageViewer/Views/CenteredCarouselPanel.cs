using System.Windows;
using System.Windows.Controls;

namespace ImageViewer.Views;

// Position relative to the active item, rather than clamping a scroll offset at either end.
public sealed class CenteredCarouselPanel : Panel
{
    public const double ItemWidth = 144;
    public static readonly DependencyProperty ActiveIndexProperty = DependencyProperty.Register(
        nameof(ActiveIndex), typeof(int), typeof(CenteredCarouselPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public int ActiveIndex
    {
        get => (int)GetValue(ActiveIndexProperty);
        set => SetValue(ActiveIndexProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(ItemWidth, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? ItemWidth : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            double x = (finalSize.Width - ItemWidth) / 2 + (i - ActiveIndex) * ItemWidth;
            InternalChildren[i].Arrange(new Rect(x, 0, ItemWidth, finalSize.Height));
        }
        return finalSize;
    }
}
