$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

# Render each icon size from vector artwork rather than scaling a small bitmap.
$artwork = @'
<Viewbox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
    <Canvas Width="256" Height="256">
        <Rectangle Canvas.Left="8" Canvas.Top="8" Width="240" Height="240" RadiusX="52" RadiusY="52">
            <Rectangle.Fill>
                <LinearGradientBrush StartPoint="0,0" EndPoint="1,1">
                    <GradientStop Color="#384353" Offset="0"/>
                    <GradientStop Color="#171D28" Offset="1"/>
                </LinearGradientBrush>
            </Rectangle.Fill>
        </Rectangle>
        <Rectangle Canvas.Left="44" Canvas.Top="56" Width="168" Height="144"
                   RadiusX="20" RadiusY="20" Stroke="#DDEDF5" StrokeThickness="10"/>
        <Ellipse Canvas.Left="154" Canvas.Top="82" Width="28" Height="28" Fill="#FFD080"/>
        <Path Data="M 49,172 L 100,111 Q 104,106 109,112 L 165,190 L 62,190 Q 49,190 49,177 Z"
              Fill="#60CDE8"/>
        <Path Data="M 119,190 L 160,139 Q 164,134 169,140 L 207,175 L 207,179 Q 207,195 190,195 L 119,195 Z"
              Fill="#4593C8"/>
    </Canvas>
</Viewbox>
'@

$assetDirectory = Join-Path $PSScriptRoot '../src/ImageViewer/Assets'
[IO.Directory]::CreateDirectory($assetDirectory) | Out-Null
$sizes = @(16, 20, 24, 32, 48, 64, 128, 256)
$frames = @()
foreach ($size in $sizes) {
    $visual = [Windows.Markup.XamlReader]::Parse($artwork)
    $visual.Measure([Windows.Size]::new($size, $size))
    $visual.Arrange([Windows.Rect]::new(0, 0, $size, $size))
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(
        $size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        $frames += ,$stream.ToArray()
    } finally {
        $stream.Dispose()
    }
}

$file = [IO.File]::Create((Join-Path $assetDirectory 'App.ico'))
$writer = [IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = $sizes[$i] % 256
        $writer.Write([byte]$dimension)
        $writer.Write([byte]$dimension)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
} finally {
    $writer.Dispose()
}
