using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ImageViewer.Services;

// Shell thumbnail extraction never starts an audible video player or runs on the UI thread.
public sealed class VideoThumbnailService
{
    public static VideoThumbnailService Shared { get; } = new();
    private readonly SemaphoreSlim slot = new(1);
    private readonly Dictionary<string, BitmapSource> cache = new();
    private readonly Queue<string> order = new();
    private long bytes;
    private const long Limit = 48 * 1024 * 1024;

    public async Task<BitmapSource?> LoadAsync(string path, int size, CancellationToken token)
    {
        await slot.WaitAsync(token);
        try
        {
            // File identity invalidates a preview when the file is replaced.
            var file = new FileInfo(path);
            var key = $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{size}";
            if (cache.TryGetValue(key, out var cached)) return cached;
            var completion = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { completion.TrySetResult(Extract(path, size)); }
                catch (Exception ex) { completion.TrySetException(ex); }
            }) { IsBackground = true, Name = "Video thumbnail" };
            thread.SetApartmentState(ApartmentState.STA);
            token.ThrowIfCancellationRequested();
            thread.Start();
            var image = await completion.Task;
            token.ThrowIfCancellationRequested();
            if (image is null) return null;
            long cost = (long)image.PixelWidth * image.PixelHeight * 4;
            if (cost <= Limit)
            {
                while (order.Count > 0 && (bytes + cost > Limit || order.Count >= 128))
                {
                    var old = cache[order.Peek()];
                    bytes -= (long)old.PixelWidth * old.PixelHeight * 4;
                    cache.Remove(order.Dequeue());
                }
                cache[key] = image;
                order.Enqueue(key);
                bytes += cost;
            }
            return image;
        }
        finally { slot.Release(); }
    }

    private static BitmapSource? Extract(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        IShellItemImageFactory? factory = null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory));
            // THUMBNAILONLY: never mistake a generic file icon for a decoded frame.
            int result = factory.GetImage(new NativeSize { Width = size, Height = size }, 0x8, out bitmap);
            if (result < 0 || bitmap == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width; public int Height; }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, uint flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context,
        ref Guid iid, out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
