using System.Windows;
using System.Windows.Media;

namespace ImageViewer.Views;

public static class ThemePalette
{
    public static readonly (string Name, string Color)[] Presets =
    [
        ("Графіт", "#202124"),
        ("Чорна", "#090909"),
        ("Сіра", "#555555"),
        ("Світла", "#ECEEF2"),
        ("Gruvbox", "#282828")
    ];

    public static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    public static bool IsDark(Color color)
    {
        static double Linear(byte value) => value / 255.0 <= 0.04045
            ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B) < 0.179;
    }

    public static void Apply(ResourceDictionary resources, string color)
    {
        var background = Parse(color);
        bool dark = IsDark(background);
        var foreground = dark ? Colors.White : Color.FromRgb(17, 20, 26);
        var contrast = dark ? Colors.White : Colors.Black;
        Set("CanvasBrush", background);
        Set("PanelBrush", Blend(background, contrast, 0.055));
        Set("ControlBrush", Blend(background, contrast, 0.10));
        Set("HoverBrush", Blend(background, contrast, 0.12));
        Set("OutlineBrush", Blend(background, contrast, 0.28));
        Set("TextBrush", foreground);
        Set("MutedBrush", Blend(background, foreground, 0.75));
        Set("AccentBrush", dark ? Color.FromRgb(147, 197, 253) : Color.FromRgb(22, 76, 150));
        var tint = Blend(background, Colors.White, dark ? 0.12 : 0.50);
        var baseTint = Blend(background, dark ? Color.FromRgb(124, 147, 185) : Colors.White, 0.04);
        Gradient("GlassBrush", Alpha(tint, 238), Alpha(baseTint, 222), Alpha(background, 230));
        Gradient("SidebarBrush", Alpha(tint, 252), Alpha(baseTint, 249), Alpha(background, 250));
        Gradient("GlassEdgeBrush", Color.FromArgb(dark ? (byte)38 : (byte)100, 255, 255, 255),
            Color.FromArgb(8, contrast.R, contrast.G, contrast.B),
            Color.FromArgb(18, contrast.R, contrast.G, contrast.B));
        Set("GlassButtonBrush", Color.FromArgb(dark ? (byte)9 : (byte)6, contrast.R, contrast.G, contrast.B));

        static Color Alpha(Color value, byte alpha) => Color.FromArgb(alpha, value.R, value.G, value.B);

        void Gradient(string key, Color top, Color middle, Color bottom)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.35, 1) };
            brush.GradientStops.Add(new GradientStop(top, 0));
            brush.GradientStops.Add(new GradientStop(middle, 0.48));
            brush.GradientStops.Add(new GradientStop(bottom, 1));
            brush.Freeze();
            resources[key] = brush;
        }

        void Set(string key, Color value)
        {
            var brush = new SolidColorBrush(value);
            brush.Freeze();
            resources[key] = brush;
        }
    }

    public static Brush Checkerboard(string color)
    {
        var background = Parse(color);
        var alternate = Blend(background, IsDark(background) ? Colors.White : Colors.Black, 0.14);
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(background), null,
            new RectangleGeometry(new Rect(0, 0, 20, 20))));
        var squares = new GeometryGroup();
        squares.Children.Add(new RectangleGeometry(new Rect(0, 0, 10, 10)));
        squares.Children.Add(new RectangleGeometry(new Rect(10, 10, 10, 10)));
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(alternate), null, squares));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 20, 20)
        };
        brush.Freeze();
        return brush;
    }

    private static Color Blend(Color first, Color second, double amount) => Color.FromRgb(
        (byte)Math.Round(first.R + (second.R - first.R) * amount),
        (byte)Math.Round(first.G + (second.G - first.G) * amount),
        (byte)Math.Round(first.B + (second.B - first.B) * amount));
}