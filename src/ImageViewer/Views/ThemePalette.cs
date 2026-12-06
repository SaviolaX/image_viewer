param([Parameter(Mandatory = $true)][string]$Config)
$ErrorActionPreference = 'Stop'
$settings = Get-Content -LiteralPath $Config -Raw | ConvertFrom-Json
$work = $settings.Work
$target = $settings.Target
$payload = Join-Path $work 'payload'
$backup = Join-Path $work 'backup'
$log = Join-Path $work 'update.log'
$changed = [System.Collections.Generic.List[string]]::new()
$existing = @{}
$parentExited = $false

# Antivirus scanners and indexers can briefly lock freshly written files,
# so a single sharing violation must not fail the whole update or rollback.
function Copy-FileWithRetry([string]$From, [string]$To) {
    for ($attempt = 1; ; $attempt++) {
        try { [IO.File]::Copy($From, $To, $true); return }
        catch {
            if ($attempt -ge 5) { throw }
            Start-Sleep -Milliseconds (200 * $attempt)
        }
    }
}

try {
    if (!(Test-Path -LiteralPath (Join-Path $target 'ImageViewer.exe') -PathType Leaf)) {
        throw 'Application executable was not found.'
    }
    if (!(Test-Path -LiteralPath (Join-Path $payload 'ImageViewer.exe') -PathType Leaf)) {
        throw 'Update executable was not found.'
    }
    # Refuse links in the installation: copying through them could modify files outside it.
    if ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Linked installation directories are not supported.'
    }
    if (Get-ChildItem -LiteralPath $target -Recurse -Force |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } |
        Select-Object -First 1) {
        throw 'Linked installation files are not supported.'
    }
    $probe = Join-Path $target ('.update-' + [Guid]::NewGuid().ToString('N'))
    [IO.File]::WriteAllText($probe, '')
    Remove-Item -LiteralPath $probe
    [IO.File]::WriteAllText((Join-Path $work 'ready'), '')
    if ($settings.ProcessId -gt 0) {
        $parent = Get-Process -Id $settings.ProcessId -ErrorAction SilentlyContinue
        if ($parent -and !$parent.WaitForExit(60000)) { throw 'Application did not close within 60 seconds.' }
    }
    $parentExited = $true
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName)
    # Back up all affected files before replacing any of them.
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $destination = Join-Path $target $relative
        if (Test-Path -LiteralPath $destination -PathType Container) { throw "A directory conflicts with $relative" }
        $existing[$relative] = Test-Path -LiteralPath $destination -PathType Leaf
        if ($existing[$relative]) {
            $saved = Join-Path $backup $relative
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved)) | Out-Null
            [IO.File]::Copy($destination, $saved, $false)
        }
    }
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $destination = Join-Path $target $relative
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
        $changed.Add($relative)
        Copy-FileWithRetry $file.FullName $destination
    }
    if (!$settings.NoRestart) {
        Start-Process -FilePath (Join-Path $target 'ImageViewer.exe') -WorkingDirectory $target
    }
    [IO.File]::WriteAllText((Join-Path $work 'success'), '')
} catch {
    $_ | Out-String | Set-Content -LiteralPath $log
    $rollbackFailed = $false
    for ($i = $changed.Count - 1; $i -ge 0; $i--) {
        $relative = $changed[$i]
        $destination = Join-Path $target $relative
        try {
            if ($existing[$relative]) {
                $saved = Join-Path $backup $relative
                try { Copy-FileWithRetry $saved $destination }
                catch {
                    # A failed copy may have left the original intact but still locked.
                    $same = $false
                    try {
                        $same = (Test-Path -LiteralPath $destination -PathType Leaf) -and
                            ((Get-FileHash -LiteralPath $saved).Hash -eq (Get-FileHash -LiteralPath $destination).Hash)
                    } catch { }
                    if (!$same) { throw }
                }
            } elseif (Test-Path -LiteralPath $destination -PathType Leaf) {
                Remove-Item -LiteralPath $destination -Force
            }
        } catch {
            $rollbackFailed = $true
            $_ | Out-String | Add-Content -LiteralPath $log
        }
    }
    if (!$settings.NoRestart -and $parentExited) {
        Add-Type -AssemblyName PresentationFramework
        $message = "Не вдалося оновити програму. Попередні файли збережено або відновлено. Журнал: $log"
        if ($rollbackFailed) { $message = "Не вдалося відновити всі файли. Резервні копії: $backup. Журнал: $log" }
        [System.Windows.MessageBox]::Show($message, 'Image Viewer') | Out-Null
        if (!$rollbackFailed) {
            Start-Process -FilePath (Join-Path $target 'ImageViewer.exe') -WorkingDirectory $target
        }
    }
    exit 1
}
# Keep failed transactions and backups for recovery; successful downloads can be removed.
Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
exit 0using System.Windows;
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
