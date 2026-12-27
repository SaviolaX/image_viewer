using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using ImageViewer.Services;
using ImageViewer.ViewModels;
using ImageViewer.Views;

namespace ImageViewer.Tests;

internal static class GifTests
{
    public static async Task RunAsync(string root, MainWindow window, MainViewModel model)
    {
        string folder = Path.Combine(root, "animation");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "test.gif");
        WriteGif(path);
        var animation = await GifLoader.LoadAsync(path, CancellationToken.None);
        Check(animation.Frames.Count == 4 && animation.Frames.All(frame => frame.IsFrozen),
            "GIF frames are decoded and frozen");
        Check(Pixel(animation.Frames[0], 0) == 0xffff0000 &&
            Pixel(animation.Frames[1], 0) == 0xff00ff00 &&
            Pixel(animation.Frames[1], 1) == 0xffff0000,
            "GIF partial frames preserve preceding pixels");
        Check(Pixel(animation.Frames[2], 0) == 0xffff0000 &&
            Pixel(animation.Frames[2], 1) == 0xff0000ff &&
            Pixel(animation.Frames[3], 0) == 0xffff0000 &&
            Pixel(animation.Frames[3], 1) == 0,
            "GIF restore-previous, clear and transparency are composited");
        Check(animation.Delays[0] == TimeSpan.FromMilliseconds(100) &&
            animation.Delays[1] == TimeSpan.FromMilliseconds(200), "GIF frame delays are preserved");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await GifLoader.LoadAsync(path, canceled.Token);
            throw new Exception("Canceled GIF unexpectedly loaded");
        }
        catch (OperationCanceledException) { }
        var thumbnail = await model.Loader.LoadAsync(path, true, CancellationToken.None);
        Check(thumbnail.IsFrozen && thumbnail.PixelWidth == 2, "GIF has a static thumbnail");
        await model.OpenAsync(path);
        var viewport = (ImageViewport)window.FindName("Viewport");
        viewport.Zoom(2);
        viewport.Rotate(90);
        var anchor = viewport.ImageToViewport(new Point(1, 0));
        var firstFrame = viewport.DisplayedFrame;
        await WaitUntil(() => !ReferenceEquals(firstFrame, viewport.DisplayedFrame));
        Check(true, "GIF advances in the real viewport");
        Check(viewport.ImageToViewport(new Point(1, 0)) == anchor, "GIF frames preserve zoom and rotation");
        viewport.ToggleAnimation();
        var pausedFrame = viewport.DisplayedFrame;
        await Task.Delay(350);
        Check(ReferenceEquals(pausedFrame, viewport.DisplayedFrame), "GIF can be paused");
        viewport.ToggleAnimation();
        await WaitUntil(() => !ReferenceEquals(pausedFrame, viewport.DisplayedFrame));
        Check(true, "GIF resumes after pause");
        var empty = Path.Combine(folder, "empty");
        Directory.CreateDirectory(empty);
        await model.OpenFolderAsync(empty);
        Check(model.Animation is null && viewport.Animation is null && viewport.DisplayedFrame is null,
            "Leaving GIF releases animation and clears playback");
        var old = model.OpenAsync(path);
        var latest = model.OpenFolderAsync(empty);
        await Task.WhenAll(old, latest);
        Check(model.Animation is null && model.Current is null, "Stale GIF cannot replace a newer folder");

        string broken = Path.Combine(folder, "broken.gif");
        File.WriteAllText(broken, "broken");
        await model.OpenAsync(broken);
        Check(model.Animation is null && model.Status.Contains("Не вдалося"), "Broken GIF is recoverable");
        string huge = Path.Combine(folder, "huge.gif");
        WriteGif(huge, 65535);
        await model.OpenAsync(huge);
        Check(model.Animation is null && model.Status.Contains("Не вдалося"), "Oversized GIF is rejected");
        string tiff = Path.Combine(folder, "image.tiff");
        var encoder = new TiffBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(animation.Frames[0]));
        using (var output = File.Create(tiff)) encoder.Save(output);
        await model.OpenAsync(tiff);
        Check(model.Image?.PixelWidth == 2 && model.Animation is null, "TIFF opens as a static image");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        // DispatcherTimer runs below input/async priorities; allow it to tick on busy CI runners.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new Exception("GIF animation did not advance in time");
            await Task.Delay(20);
        }
    }

    private static uint Pixel(BitmapSource image, int x)
    {
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return BitConverter.ToUInt32(pixels, x * 4);
    }

    // Tiny original fixture with explicit partial frames and disposal modes.
    private static void WriteGif(string path, ushort width = 2)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Encoding.ASCII.GetBytes("GIF89a"));
        writer.Write(width);
        writer.Write(width == 2 ? (ushort)1 : ushort.MaxValue);
        writer.Write(new byte[] { 0x81, 0, 0, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255 });
        Frame(writer, 0, [1, 1], 1, 10);
        Frame(writer, 0, [2], 3, 20);
        Frame(writer, 1, [3], 2, 20);
        Frame(writer, 0, [0], 1, 20);
        writer.Write((byte)0x3b);
    }

    private static void Frame(BinaryWriter writer, ushort left, byte[] pixels, int disposal, ushort delay)
    {
        writer.Write(new byte[] { 0x21, 0xf9, 4, (byte)((disposal << 2) | 1) });
        writer.Write(delay);
        writer.Write(new byte[] { 0, 0, 0x2c });
        writer.Write(left);
        writer.Write((ushort)0);
        writer.Write((ushort)pixels.Length);
        writer.Write((ushort)1);
        writer.Write(new byte[] { 0, 2 });
        var codes = pixels.SelectMany(pixel => new[] { 4, (int)pixel }).Append(5).ToArray();
        var data = new byte[(codes.Length * 3 + 7) / 8];
        for (int i = 0; i < codes.Length; i++)
            for (int bit = 0; bit < 3; bit++)
                if ((codes[i] & (1 << bit)) != 0)
                    data[(i * 3 + bit) / 8] |= (byte)(1 << ((i * 3 + bit) % 8));
        writer.Write((byte)data.Length);
        writer.Write(data);
        writer.Write((byte)0);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
