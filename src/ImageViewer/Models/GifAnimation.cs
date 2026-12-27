using System.Windows.Media.Imaging;

namespace ImageViewer.Models;

public sealed record GifAnimation(IReadOnlyList<BitmapSource> Frames, IReadOnlyList<TimeSpan> Delays);
