using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageViewer.Models;

namespace ImageViewer.Views;

public sealed class ImageViewport : FrameworkElement
{
    public static readonly DependencyProperty AnimationProperty = DependencyProperty.Register(
        nameof(Animation), typeof(GifAnimation), typeof(ImageViewport),
        new PropertyMetadata(null, (obj, _) => ((ImageViewport)obj).ResetAnimation()));
    public GifAnimation? Animation
    {
        get => (GifAnimation?)GetValue(AnimationProperty);
        set => SetValue(AnimationProperty, value);
    }
    private readonly DispatcherTimer animationTimer = new();
    private int frameIndex;
    private bool animationPaused;
    internal BitmapSource? DisplayedFrame => Animation?.Frames[frameIndex] ?? Source;

    private void ResetAnimation()
    {
        animationTimer.Stop();
        frameIndex = 0;
        animationPaused = false;
        StartAnimation();
        InvalidateVisual();
    }

    private void StartAnimation()
    {
        if (IsLoaded && !animationPaused && Animation is { Frames.Count: > 1 } animation)
        {
            animationTimer.Interval = animation.Delays[frameIndex];
            animationTimer.Start();
        }
    }

    public void ToggleAnimation()
    {
        animationPaused = !animationPaused;
        animationTimer.Stop();
        StartAnimation();
    }

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(BitmapSource), typeof(ImageViewport),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            (obj, _) => ((ImageViewport)obj).Reset()));
    public static readonly DependencyProperty BackdropProperty = DependencyProperty.Register(
        nameof(Backdrop), typeof(Brush), typeof(ImageViewport),
        new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public BitmapSource? Source
    {
        get => (BitmapSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }
    public Brush Backdrop
    {
        get => (Brush)GetValue(BackdropProperty);
        set => SetValue(BackdropProperty, value);
    }

    private Matrix matrix = Matrix.Identity;
    private Point last;
    private bool fitting = true;
    private int rotation;
    public event EventHandler? ZoomChanged;
    public double ZoomPercent => Source is null ? 0 : Scale * VisualTreeHelper.GetDpi(this).DpiScaleX * 100;

    public void Zoom(double factor) => ZoomAt(factor, new Point(ActualWidth / 2, ActualHeight / 2));

    public ImageViewport()
    {
        ClipToBounds = true;
        Focusable = true;
        animationTimer.Tick += (_, _) =>
        {
            if (Animation is not { } animation) return;
            frameIndex = (frameIndex + 1) % animation.Frames.Count;
            animationTimer.Interval = animation.Delays[frameIndex];
            InvalidateVisual();
        };
        Loaded += (_, _) => StartAnimation();
        Unloaded += (_, _) => animationTimer.Stop();
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    private void Reset()
    {
        rotation = 0;
        Fit();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Fit()
    {
        fitting = true;
        if (Source is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        double width = rotation % 180 == 0 ? Source.PixelWidth : Source.PixelHeight;
        double height = rotation % 180 == 0 ? Source.PixelHeight : Source.PixelWidth;
        double scale = Math.Min(ActualWidth / width, ActualHeight / height);
        matrix = Matrix.Identity;
        matrix.Translate(-Source.PixelWidth / 2.0, -Source.PixelHeight / 2.0);
        matrix.Rotate(rotation);
        matrix.Scale(scale, scale);
        matrix.Translate(ActualWidth / 2, ActualHeight / 2);
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ActualSize()
    {
        if (Source is null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        ZoomAt((1 / dpi.DpiScaleX) / Scale, new Point(ActualWidth / 2, ActualHeight / 2));
    }

    private double Scale => Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12);

    internal Point ImageToViewport(Point point) => matrix.Transform(point);

    internal Point ViewportToImage(Point point)
    {
        var inverse = matrix;
        inverse.Invert();
        return inverse.Transform(point);
    }

    public void Rotate(int angle)
    {
        if (Source is null) return;
        fitting = false;
        rotation = (rotation + angle + 360) % 360;
        // A viewport-centered rotation keeps the image point under its center fixed.
        matrix.RotateAt(angle, ActualWidth / 2, ActualHeight / 2);
        InvalidateVisual();
    }

    internal void ZoomAt(double factor, Point anchor)
    {
        if (Source is null) return;
        fitting = false;
        factor = Math.Clamp(Scale * factor, 0.0001, 128) / Scale;
        matrix.ScaleAt(factor, factor, anchor.X, anchor.Y);
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Backdrop, null, new Rect(RenderSize));
        if (Source is null) return;
        dc.PushTransform(new MatrixTransform(matrix));
        dc.DrawImage(DisplayedFrame, new Rect(0, 0, Source.PixelWidth, Source.PixelHeight));
        dc.Pop();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (fitting) Fit();
        else
        {
            matrix.Translate((info.NewSize.Width - info.PreviousSize.Width) / 2,
                (info.NewSize.Height - info.PreviousSize.Height) / 2);
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ZoomAt(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Source is null) return;
        if (e.ClickCount == 2) { Fit(); return; }
        fitting = false;
        last = e.GetPosition(this);
        CaptureMouse();
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var point = e.GetPosition(this);
        matrix.Translate(point.X - last.X, point.Y - last.Y);
        last = point;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) => Cursor = Cursors.Arrow;
}
