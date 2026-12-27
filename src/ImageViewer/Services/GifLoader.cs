using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageViewer.Models;

namespace ImageViewer.Services;

public static class GifLoader
{
    private const long MemoryLimit = 128 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(1);

    public static async Task<GifAnimation> LoadAsync(string path, CancellationToken token)
    {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Decode(path, token), token).ConfigureAwait(false); }
        finally { Slots.Release(); }
    }

    private static GifAnimation Decode(string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        int width = Read(decoder.Metadata as BitmapMetadata, "/logscrdesc/Width", decoder.Frames[0].PixelWidth);
        int height = Read(decoder.Metadata as BitmapMetadata, "/logscrdesc/Height", decoder.Frames[0].PixelHeight);
        long bytes = (long)width * height * 4;
        // Reserve working canvases as well as every retained, composited frame.
        if (width <= 0 || height <= 0 || bytes * (decoder.Frames.Count + 3L) > MemoryLimit)
            throw new NotSupportedException("GIF завеликий: ліміт декодованої анімації — 128 МіБ.");
        var canvas = new byte[(int)bytes];
        int backgroundIndex = Read(decoder.Metadata as BitmapMetadata, "/logscrdesc/BackgroundColorIndex", 0);
        var background = decoder.Palette is { } palette && backgroundIndex < palette.Colors.Count
            ? palette.Colors[backgroundIndex] : default;
        if (Read(decoder.Frames[0].Metadata as BitmapMetadata, "/grctlext/TransparencyFlag", 0) == 0)
            Fill(canvas, 0, width * height, background);
        var frames = new List<BitmapSource>();
        var delays = new List<TimeSpan>();
        foreach (var frame in decoder.Frames)
        {
            token.ThrowIfCancellationRequested();
            var metadata = frame.Metadata as BitmapMetadata;
            int left = Read(metadata, "/imgdesc/Left", 0);
            int top = Read(metadata, "/imgdesc/Top", 0);
            int disposal = Read(metadata, "/grctlext/Disposal", 0);
            int delay = Read(metadata, "/grctlext/Delay", 10);
            if (left < 0 || top < 0 || left + frame.PixelWidth > width || top + frame.PixelHeight > height)
                throw new InvalidDataException("Некоректні межі кадру GIF.");
            var previous = disposal == 3 ? (byte[])canvas.Clone() : null;
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[checked(frame.PixelWidth * frame.PixelHeight * 4)];
            converted.CopyPixels(pixels, frame.PixelWidth * 4, 0);
            for (int y = 0; y < frame.PixelHeight; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < frame.PixelWidth; x++)
                {
                    int source = (y * frame.PixelWidth + x) * 4;
                    int target = ((top + y) * width + left + x) * 4;
                    if (pixels[source + 3] != 0)
                        Buffer.BlockCopy(pixels, source, canvas, target, 4);
                }
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, canvas, width * 4);
            image.Freeze();
            frames.Add(image);
            delays.Add(TimeSpan.FromMilliseconds(delay == 0 ? 100 : Math.Max(20, delay * 10)));
            if (disposal == 2)
            {
                var clear = Read(metadata, "/grctlext/TransparencyFlag", 0) != 0
                    ? default(Color) : background;
                for (int y = 0; y < frame.PixelHeight; y++)
                    Fill(canvas, ((top + y) * width + left) * 4, frame.PixelWidth, clear);
            }
            else if (previous is not null)
                canvas = previous;
        }
        return new GifAnimation(frames, delays);
    }

    private static int Read(BitmapMetadata? metadata, string query, int fallback) =>
        metadata?.GetQuery(query) is { } value ? Convert.ToInt32(value) : fallback;

    private static void Fill(byte[] canvas, int offset, int count, Color color)
    {
        for (int i = offset; i < offset + count * 4; i += 4)
        {
            canvas[i] = color.B;
            canvas[i + 1] = color.G;
            canvas[i + 2] = color.R;
            canvas[i + 3] = color.A;
        }
    }
}
