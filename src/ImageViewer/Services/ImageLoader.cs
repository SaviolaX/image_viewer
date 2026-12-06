using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageViewer.Services;

public sealed class ImageLoader
{
    private readonly SemaphoreSlim fullSlots = new(2);
    private readonly SemaphoreSlim thumbnailSlots = new(2);
    private readonly object gate = new();
    private readonly DecodeCache fullCache = new(128 * 1024 * 1024, 8);
    private readonly DecodeCache thumbnailCache = new(32 * 1024 * 1024, 512);
    private readonly Dictionary<string, DecodeRequest> pending = new();
    private int generation;
    internal long ThumbnailCacheBytes { get { lock (gate) return thumbnailCache.Bytes; } }
    internal int ThumbnailCacheCount { get { lock (gate) return thumbnailCache.Items.Count; } }
    internal int DecodeCount;

    public async Task<BitmapSource> LoadAsync(string path, bool thumbnail, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string key = (thumbnail ? "thumb:" : "full:") + path;
        DecodeRequest request;
        lock (gate)
        {
            var cache = thumbnail ? thumbnailCache : fullCache;
            if (cache.Get(key) is { } cached) return cached;
            if (!pending.TryGetValue(key, out request!))
            {
                request = new DecodeRequest();
                pending[key] = request;
                request.Task = DecodeAsync(path, key, thumbnail, generation, request.Cancellation.Token);
            }
            request.Readers++;
        }
        try { return await request.Task.WaitAsync(token); }
        finally
        {
            lock (gate)
            {
                if (--request.Readers == 0)
                {
                    if (pending.TryGetValue(key, out var active) && ReferenceEquals(active, request))
                        pending.Remove(key);
                    // A recycled thumbnail must not cancel another visible reader of the same file.
                    request.Cancellation.Cancel();
                    _ = request.Task.ContinueWith(task =>
                    {
                        _ = task.Exception;
                        request.Cancellation.Dispose();
                    }, TaskScheduler.Default);
                }
            }
        }
    }

    private async Task<BitmapSource> DecodeAsync(string path, string key, bool thumbnail, int version, CancellationToken token)
    {
        var slots = thumbnail ? thumbnailSlots : fullSlots;
        await slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var image = await Task.Run(() =>
            {
                Interlocked.Increment(ref DecodeCount);
                return Decode(path, thumbnail);
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                // Results from a previous folder cannot repopulate a cleared cache.
                if (generation == version) (thumbnail ? thumbnailCache : fullCache).Add(key, image);
            }
            return image;
        }
        finally { slots.Release(); }
    }

    public void ClearCache()
    {
        lock (gate)
        {
            generation++;
            fullCache.Clear();
            thumbnailCache.Clear();
            pending.Clear();
        }
    }

    private sealed class DecodeRequest
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<BitmapSource> Task { get; set; } = null!;
        public int Readers;
    }

    private sealed class DecodeCache(long limit, int capacity)
    {
        public Dictionary<string, LinkedListNode<(string Key, BitmapSource Image, long Bytes)>> Items { get; } = new();
        private readonly LinkedList<(string Key, BitmapSource Image, long Bytes)> recent = new();
        public long Bytes { get; private set; }
        public BitmapSource? Get(string key)
        {
            if (!Items.TryGetValue(key, out var node)) return null;
            recent.Remove(node);
            recent.AddFirst(node);
            return node.Value.Image;
        }
        public void Add(string key, BitmapSource image)
        {
            long bytes = (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);
            if (bytes > limit || Items.ContainsKey(key)) return;
            Items[key] = recent.AddFirst((key, image, bytes));
            Bytes += bytes;
            while ((Bytes > limit || Items.Count > capacity) && recent.Last is { } last)
            {
                Bytes -= last.Value.Bytes;
                Items.Remove(last.Value.Key);
                recent.RemoveLast();
            }
        }
        public void Clear()
        {
            Items.Clear();
            recent.Clear();
            Bytes = 0;
        }
    }

    private static BitmapSource Decode(string path, bool thumbnail)
    {
        // OnLoad releases the file before the result reaches the UI thread.
        // Sorting may rename a file while a thumbnail/prefetch is still decoding it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        ushort orientation = 1;
        try
        {
            if (frame.Metadata is BitmapMetadata metadata &&
                metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort value)
                orientation = value;
        }
        catch (NotSupportedException) { }

        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (thumbnail)
        {
            if (frame.PixelWidth >= frame.PixelHeight)
                bitmap.DecodePixelWidth = Math.Min(180, frame.PixelWidth);
            else
                bitmap.DecodePixelHeight = Math.Min(180, frame.PixelHeight);
        }
        bitmap.EndInit();
        bitmap.Freeze();

        var transform = new TransformGroup();
        switch (orientation)
        {
            case 2: transform.Children.Add(new ScaleTransform(-1, 1)); break;
            case 3: transform.Children.Add(new RotateTransform(180)); break;
            case 4: transform.Children.Add(new ScaleTransform(1, -1)); break;
            case 5:
                transform.Children.Add(new ScaleTransform(-1, 1));
                transform.Children.Add(new RotateTransform(270));
                break;
            case 6: transform.Children.Add(new RotateTransform(90)); break;
            case 7:
                transform.Children.Add(new ScaleTransform(-1, 1));
                transform.Children.Add(new RotateTransform(90));
                break;
            case 8: transform.Children.Add(new RotateTransform(270)); break;
        }
        if (transform.Children.Count == 0)
            return bitmap;
        var oriented = new TransformedBitmap(bitmap, transform);
        oriented.Freeze();
        return oriented;
    }
}
