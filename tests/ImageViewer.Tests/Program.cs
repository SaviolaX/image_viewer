using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageViewer;
using ImageViewer.Services;
using ImageViewer.ViewModels;
using ImageViewer.Views;

namespace ImageViewer.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string directory = Path.Combine(Path.GetTempPath(), "opencode", "viewer-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            UpdateTests.Run(directory);
            var pixels = new byte[400 * 200 * 4];
            Array.Fill<byte>(pixels, 180);
            var bitmap = BitmapSource.Create(400, 200, 96, 96, PixelFormats.Bgra32, null, pixels, 400 * 4);
            bitmap.Freeze();
            var viewport = new ImageViewport { Source = bitmap };
            viewport.Measure(new Size(800, 600));
            viewport.Arrange(new Rect(0, 0, 800, 600));
            viewport.UpdateLayout();
            viewport.Fit();
            Near(viewport.ImageToViewport(new Point(200, 100)), new Point(400, 300), "Fit centers image");
            Near(viewport.ImageToViewport(new Point(0, 0)), new Point(0, 100), "Fit preserves aspect ratio");

            var cursor = new Point(137, 263);
            var anchored = viewport.ViewportToImage(cursor);
            viewport.ZoomAt(2.3, cursor);
            Near(viewport.ImageToViewport(anchored), cursor, "Zoom anchors cursor");
            var center = new Point(400, 300);
            var centralPixel = viewport.ViewportToImage(center);
            var before = viewport.ImageToViewport(new Point(43, 67));
            var unitBefore = (viewport.ImageToViewport(new Point(1, 0)) - viewport.ImageToViewport(new Point())).Length;
            viewport.Rotate(90);
            Near(viewport.ImageToViewport(centralPixel), center, "Rotation anchors center");
            var unitAfter = (viewport.ImageToViewport(new Point(1, 0)) - viewport.ImageToViewport(new Point())).Length;
            Check(Math.Abs(unitBefore - unitAfter) < 1e-8, "Rotation preserves zoom");
            for (int i = 0; i < 3; i++) viewport.Rotate(90);
            Near(viewport.ImageToViewport(new Point(43, 67)), before, "Four rotations restore transform");
            viewport.Measure(new Size(1000, 700));
            viewport.Arrange(new Rect(0, 0, 1000, 700));
            viewport.UpdateLayout();
            Near(viewport.ImageToViewport(centralPixel), new Point(500, 350), "Resize preserves central image point");

            foreach (var name in new[] { "10.png", "2.png", "1.png" })
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(directory, name));
                encoder.Save(output);
            }
            File.WriteAllText(Path.Combine(directory, "ignored.txt"), "not an image");
            var files = FolderService.Read(Path.Combine(directory, "1.png"), CancellationToken.None);
            Check(files.Select(f => f.Name).SequenceEqual(new[] { "1.png", "2.png", "10.png" }),
                "Folder uses natural ordering and filters extensions");

            var loader = new ImageLoader();
            CheckFileSorting(directory);
            var path = Path.Combine(directory, "1.png");
            var loaded = loader.LoadAsync(path, false, CancellationToken.None).GetAwaiter().GetResult();
            Check(loaded.IsFrozen && loaded.PixelWidth == 400 && loaded.PixelHeight == 200,
                "Decoded image is cross-thread safe and full resolution");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Console.WriteLine("PASS: Decoder releases file handle");
            var thumb = loader.LoadAsync(path, true, CancellationToken.None).GetAwaiter().GetResult();
            Check(thumb.PixelWidth <= 180 && thumb.PixelHeight <= 180, "Thumbnail decoding is bounded");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                loader.LoadAsync(path, false, cancellation.Token).GetAwaiter().GetResult();
                throw new Exception("Canceled decode unexpectedly completed");
            }
            catch (OperationCanceledException) { Console.WriteLine("PASS: Canceled load is rejected"); }

            var corrupt = Path.Combine(directory, "broken.png");
            File.WriteAllText(corrupt, "broken");
            bool rejected = false;
            try { loader.LoadAsync(corrupt, false, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception) { rejected = true; }
            Check(rejected, "Corrupt image is rejected");
            var metadata = new BitmapMetadata("jpg");
            metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
            var jpeg = new JpegBitmapEncoder();
            jpeg.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
            string rotatedPath = Path.Combine(directory, "oriented.jpg");
            using (var output = File.Create(rotatedPath)) jpeg.Save(output);
            var oriented = loader.LoadAsync(rotatedPath, false, CancellationToken.None).GetAwaiter().GetResult();
            Check(oriented.PixelWidth == 200 && oriented.PixelHeight == 400, "EXIF orientation is applied");

            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            CheckVideoRotation(bitmap);
            var formatsFolder = Path.Combine(directory, "formats");
            Directory.CreateDirectory(formatsFolder);
            var addedFormats = new[] { "3gp", "3g2", "mkv", "webm", "ts", "m2ts", "mts", "asf" };
            foreach (var extension in addedFormats)
                File.WriteAllText(Path.Combine(formatsFolder, $"clip.{extension.ToUpperInvariant()}"), "invalid media");
            var formatEntries = FolderService.ReadDirectory(formatsFolder, CancellationToken.None);
            Check(formatEntries.Length == addedFormats.Length && formatEntries.All(entry => entry.IsVideo),
                "Additional video containers are discovered case-insensitively as video");
            var filterParts = FolderService.OpenFileFilter.Split('|');
            Check(addedFormats.All(extension => filterParts[1].Split(';').Contains("*." + extension)
                && filterParts[5].Split(';').Contains("*." + extension)),
                "Combined and video file dialogs include additional containers");
            var window = new MainWindow();
            window.Show();
            window.SetCarouselVisibility(true, false);
            var model = (MainViewModel)window.DataContext;
            Pump(async () =>
            {
                await GifTests.RunAsync(directory, window, model);
                await model.OpenAsync(path);
                Check(model.Image?.PixelWidth == 400, "Window opens image and binds viewport");
                var first = model.MoveAsync(1);
                var second = model.MoveAsync(1);
                await Task.WhenAll(first, second);
                Check(model.Current?.Name == "10.png" && model.Image?.PixelWidth == 400,
                    "Rapid navigation retains latest selection");
                await model.SelectAsync(new ImageViewer.Models.ImageEntry(corrupt));
                Check(model.Image is null && model.Status.Contains("Не вдалося"),
                    "Corrupt file produces recoverable UI error");
                await model.OpenAsync(path);
                Check(model.Image is not null, "Viewer recovers after decode error");

                var carouselFolder = Path.Combine(directory, "carousel");
                Directory.CreateDirectory(carouselFolder);
                for (int i = 1; i <= 25; i++) File.Copy(path, Path.Combine(carouselFolder, $"{i}.png"));
                await model.OpenFolderAsync(carouselFolder);
                Check(model.Current?.Name == "1.png" && model.Rows.Sum(row => row.Length) == 25,
                    "Open folder selects first naturally sorted image");
                await CheckCentered(window, model, "First image stays centered");
                await model.MoveAsync(12);
                await CheckCentered(window, model, "Middle image stays centered");
                Check(model.Neighbors.Count == 15, "Carousel bounds thumbnails around active image");
                await model.MoveAsync(12);
                await CheckCentered(window, model, "Last image stays centered");
                window.Width = 850;
                await CheckCentered(window, model, "Active thumbnail stays centered after resize");
                window.Width = 1200;
                await CheckCentered(window, model, "Active thumbnail stays centered after enlarging window");
                var emptyFolder = Path.Combine(directory, "empty");
                Directory.CreateDirectory(emptyFolder);
                await model.OpenFolderAsync(emptyFolder);
                Check(model.Current is null && model.Image is null && model.Rows.Count == 0 &&
                    model.Neighbors.Count == 0 && model.Status.Contains("немає"),
                    "Empty folder clears previous image and reports empty state");
                await model.OpenAsync(carouselFolder);
                Check(model.Current?.Name == "1.png", "Dropped folder uses same opening path");
                var outdated = model.OpenFolderAsync(emptyFolder);
                var latest = model.OpenFolderAsync(carouselFolder);
                await Task.WhenAll(outdated, latest);
                Check(model.Current?.Name == "1.png" && model.Image is not null,
                    "Stale folder request cannot overwrite latest selection");
                await CheckSortingNavigation(window, model, directory, path);
                await CheckDeletionNavigation(window, model, directory, path);
                await CheckLargeFolder(window, model, directory, path);
                await model.OpenFolderAsync(carouselFolder);

                var originalColor = ((SolidColorBrush)app.Resources["CanvasBrush"]).Color;
                foreach (var color in new[] { "#090909", "#555555", "#ECEEF2", "#00FF00" })
                {
                    ThemePalette.Apply(app.Resources, color);
                    var background = ((SolidColorBrush)window.Background).Color;
                    var foreground = ((SolidColorBrush)window.Foreground).Color;
                    Check(background == ThemePalette.Parse(color) &&
                        ThemePalette.IsDark(foreground) != ThemePalette.IsDark(background),
                        $"Theme {color} updates window and contrasting text");
                }
                ThemePalette.Apply(app.Resources, $"#{originalColor.R:X2}{originalColor.G:X2}{originalColor.B:X2}");
                var themeButton = (Button)window.FindName("ThemeButton");
                themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(themeButton.ContextMenu is { IsOpen: true } menu && menu.Items.Count >= 4,
                    "Theme dropdown opens with choices");
                themeButton.ContextMenu!.IsOpen = false;

                var mixedFolder = Path.Combine(directory, "mixed");
                Directory.CreateDirectory(mixedFolder);
                File.Copy(path, Path.Combine(mixedFolder, "1.png"));
                string brokenVideo = Path.Combine(mixedFolder, "2.mp4");
                File.WriteAllText(brokenVideo, "not a valid video");
                await model.OpenFolderAsync(mixedFolder);
                Check(model.Neighbors.Count == 2 && model.Neighbors[1].IsVideo,
                    "Mixed folder includes photos and videos in natural order");
                await model.MoveAsync(1);
                Check(model.Image is null && model.VideoPath == brokenVideo && !model.IsBusy,
                    "Video selection bypasses image decoder");
                await CheckCentered(window, model, "Video stays centered in carousel");
                var videoView = (VideoViewer)window.FindName("VideoPlayer");
                var mediaHost = (Grid)videoView.FindName("MediaHost");
                var mediaMessage = (TextBlock)videoView.FindName("Message");
                if (!mediaMessage.Text.Contains("Не вдалося"))
                {
                    var failed = new TaskCompletionSource();
                    var badMedia = (MediaElement)mediaHost.Children[0];
                    badMedia.MediaFailed += (_, _) => failed.TrySetResult();
                    await failed.Task.WaitAsync(TimeSpan.FromSeconds(15));
                }
                Check(mediaMessage.Text.Contains("кодека") && mediaHost.Children.Count == 0,
                    "Unsupported video shows recoverable error and closes player");
                await model.MoveAsync(-1);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Check(model.VideoPath is null && model.Image is not null && mediaHost.Children.Count == 0,
                    "Navigation from video restores photo and releases player");

                string? sampleVideo = Environment.GetEnvironmentVariable("IMAGEVIEWER_TEST_VIDEO");
                if (!string.IsNullOrEmpty(sampleVideo))
                {
                    string validVideo = Path.Combine(mixedFolder, "3" + Path.GetExtension(sampleVideo));
                    File.Copy(sampleVideo, validVideo);
                    await model.OpenAsync(validVideo);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    Check(mediaHost.Children.Count == 1, "Video selection creates media player");
                    var player = (MediaElement)mediaHost.Children[0];
                    if (!player.NaturalDuration.HasTimeSpan)
                    {
                        var opened = new TaskCompletionSource();
                        player.MediaOpened += (_, _) => opened.TrySetResult();
                        player.MediaFailed += (_, args) => opened.TrySetException(args.ErrorException);
                        await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    }
                    Check(player.NaturalVideoWidth > 0 && player.NaturalDuration.HasTimeSpan,
                        "Windows decoder opens sample video with duration and video track");
                    await Task.Delay(350);
                    Check(!videoView.IsPlaying && player.Position.TotalMilliseconds < 100 &&
                        ((Button)videoView.FindName("PlayButton")).Content.Equals("▶"),
                        "Opening video remains paused at start");
                    var videoPreview = await VideoThumbnailService.Shared.LoadAsync(validVideo, 240, CancellationToken.None);
                    Check(videoPreview is { IsFrozen: true, PixelWidth: > 0 },
                        "Shell extracts a real cross-thread-safe video thumbnail");
                    var poster = await VideoThumbnailService.Shared.LoadAsync(validVideo, 960, CancellationToken.None);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    Check(poster is not null && ((Image)videoView.FindName("Poster")).Source is not null,
                        "Video poster is shown before pressing play");
                    var carousel = (ItemsControl)window.FindName("Carousel");
                    var videoButton = Descendants<Button>(carousel).First(button =>
                        button.DataContext is ImageViewer.Models.ImageEntry entry && entry.Path == validVideo);
                    Check(((Image)((StackPanel)videoButton.Content).Children[0]).Source is BitmapSource,
                        "Carousel shows a decoded video frame rather than a generic icon");
                    var panel = (Border)window.FindName("FolderPanel");
                    panel.Visibility = Visibility.Visible;
                    await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
                    await VideoThumbnailService.Shared.LoadAsync(validVideo, 240, CancellationToken.None);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    var folderButton = Descendants<Button>(panel).First(button =>
                        button.DataContext is ImageViewer.Models.ImageEntry entry && entry.Path == validVideo);
                    Check(((Image)((StackPanel)folderButton.Content).Children[0]).Source is BitmapSource &&
                        !videoView.IsPlaying, "Folder panel uses static video previews without autoplay");
                    panel.Visibility = Visibility.Collapsed;
                    string? videoScreenshotDir = Environment.GetEnvironmentVariable("IMAGEVIEWER_SCREENSHOT_DIR");
                    if (!string.IsNullOrEmpty(videoScreenshotDir))
                    {
                        Directory.CreateDirectory(videoScreenshotDir);
                        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
                        SaveScreenshot(window, Path.Combine(videoScreenshotDir, "video-paused.png"));
                    }
                    videoView.TogglePlayback();
                    Check(videoView.IsPlaying && ((Image)videoView.FindName("Poster")).Visibility == Visibility.Collapsed,
                        "Only explicit play starts video and hides poster");
                    videoView.TogglePlayback();
                    Check(((Button)videoView.FindName("PlayButton")).Content.Equals("▶"),
                        "Video pauses through playback control");
                    var seek = (Slider)videoView.FindName("Seek");
                    seek.Value = Math.Min(1, seek.Maximum / 2);
                    Check(player.Position.TotalSeconds > 0, "Timeline seeks video");
                    var pausedPosition = player.Position;
                    videoView.Rotate(90);
                    videoView.UpdateLayout();
                    Check(ReferenceEquals(mediaHost.Children[0], player) && !videoView.IsPlaying
                        && Math.Abs((player.Position - pausedPosition).TotalMilliseconds) < 100,
                        "Rotating paused video retains decoder and seek position without autoplay");
                    videoView.TogglePlayback();
                    videoView.Rotate(-90);
                    Check(videoView.IsPlaying && ReferenceEquals(mediaHost.Children[0], player),
                        "Rotating playing video retains active playback and decoder");
                    Check(((Button)videoView.FindName("PlayButton")).Content.Equals("❚❚"),
                        "Video resumes through playback control");
                    ((Slider)videoView.FindName("Volume")).Value = 0.25;
                    Check(Math.Abs(player.Volume - 0.25) < 0.001, "Volume reaches media player");
                    await model.SortAsync([model.Current!], Path.Combine(directory, "sorting-target"));
                    Check(!File.Exists(validVideo) && player.Source is null,
                        "Moving active video releases decoder and removes original file");
                    await model.SortAsync([], null, undo: true);
                    Check(File.Exists(validVideo), "Undo restores moved video");
                    await model.OpenAsync(validVideo);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    await model.DeleteAsync([model.Current!]);
                    Check(!File.Exists(validVideo) && model.VideoPath != validVideo,
                        "Deleting active video releases decoder and advances selection");
                    await model.OpenFolderAsync(emptyFolder);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    Check(mediaHost.Children.Count == 0 && player.Source is null && model.VideoPath is null,
                        "Opening empty folder closes active video");
                }
                await model.OpenFolderAsync(carouselFolder);
                window.SetCarouselVisibility(false, false);
                Check(((FrameworkElement)window.FindName("CarouselPanel")).Visibility == Visibility.Collapsed,
                    "Carousel can be hidden without changing current media");
                window.SetCarouselVisibility(true, false);
                await CheckCentered(window, model, "Restored carousel keeps selected image centered");
                var screenshotDirectory = Environment.GetEnvironmentVariable("IMAGEVIEWER_SCREENSHOT_DIR");
                if (!string.IsNullOrEmpty(screenshotDirectory))
                {
                    Directory.CreateDirectory(screenshotDirectory);
                    await model.MoveAsync(12);
                    await Task.WhenAll(model.Neighbors.Select(entry =>
                        model.Loader.LoadAsync(entry.Path, true, CancellationToken.None)));
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    SaveScreenshot(window, Path.Combine(screenshotDirectory, "viewer-dark.png"));
                    ThemePalette.Apply(app.Resources, "#ECEEF2");
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    SaveScreenshot(window, Path.Combine(screenshotDirectory, "viewer-light.png"));
                    themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    SaveVisual(themeButton.ContextMenu!, Path.Combine(screenshotDirectory, "theme-menu.png"));
                    themeButton.ContextMenu!.IsOpen = false;
                }
            });
            window.Close();
            app.Shutdown();
            Console.WriteLine("All checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void CheckVideoRotation(BitmapSource bitmap)
    {
        var view = new VideoViewer { SourcePath = @"C:\rotation-test.mp4" };
        var surface = (Grid)view.FindName("VideoSurface");
        var poster = (Image)view.FindName("Poster");
        poster.Source = bitmap;
        void Layout()
        {
            view.Measure(new Size(800, 600));
            view.Arrange(new Rect(0, 0, 800, 600));
            view.UpdateLayout();
        }
        Layout();
        var original = surface.RenderSize;
        var play = (Button)view.FindName("PlayButton");
        var controlsPosition = play.TranslatePoint(new Point(), view);
        view.Rotate(90);
        Layout();
        Check(Math.Abs(surface.ActualWidth - original.Height) < 1
            && Math.Abs(surface.ActualHeight - original.Width) < 1,
            "Quarter-turn video swaps available dimensions to fit without clipping");
        Near(play.TranslatePoint(new Point(), view), controlsPosition, "Video rotation leaves playback controls fixed");
        var posterDirection = poster.TranslatePoint(new Point(1, 0), view) - poster.TranslatePoint(new Point(), view);
        Check(Math.Abs(posterDirection.X) < 0.001 && posterDirection.Y > 0,
            "Video poster rotates clockwise with the frame");
        for (int i = 0; i < 3; i++) view.Rotate(90);
        Layout();
        Near(surface.TranslatePoint(new Point(), view), new Point(), "Four video rotations restore frame origin");
        view.Rotate(-90);
        Check(((RotateTransform)surface.LayoutTransform).Angle == 270, "Counterclockwise rotation wraps correctly");
        view.SourcePath = @"C:\next-video.mp4";
        Check(((RotateTransform)surface.LayoutTransform).Angle == 0 && poster.Source is null,
            "Changing video resets rotation and stale poster");
        view.Close();
    }

    private static void CheckFileSorting(string directory)
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "sorting-service")).FullName;
        var target = FileSortingService.CreateFolderAsync(source, "target").GetAwaiter().GetResult();
        var missing = SettingsService.FindMissingFoldersAsync([source, target, Path.Combine(source, "removed")])
            .GetAwaiter().GetResult();
        Check(missing.SequenceEqual(new[] { Path.Combine(source, "removed") }),
            "Startup folder scan keeps existing targets and finds removed paths");
        var photo = Path.Combine(source, "photo.png");
        var video = Path.Combine(source, "video.mp4");
        File.WriteAllText(photo, "photo bytes and metadata");
        File.WriteAllText(video, "video bytes");
        File.WriteAllText(Path.Combine(target, "photo.png"), "existing");
        var service = new FileSortingService();
        var result = service.MoveAsync([photo, video, Path.Combine(source, "missing.png")], target).GetAwaiter().GetResult();
        Check(result.Moved.Count == 2 && result.Failed.Count == 1 && !File.Exists(photo) && !File.Exists(video),
            "Batch move removes successful sources and reports individual failures");
        Check(File.ReadAllText(Path.Combine(target, "photo.png")) == "existing" &&
            File.ReadAllText(Path.Combine(target, "photo (1).png")) == "photo bytes and metadata",
            "Collision renames without overwriting or changing file bytes");
        File.WriteAllText(photo, "new source file");
        var restored = service.UndoAsync().GetAwaiter().GetResult();
        Check(restored.Moved.Count == 2 && !service.CanUndo && File.Exists(video) &&
            File.ReadAllText(photo) == "new source file" &&
            File.ReadAllText(Path.Combine(source, "photo (1).png")) == "photo bytes and metadata",
            "Undo restores entire batch and preserves source name collisions");
        result = service.MoveAsync([video], source).GetAwaiter().GetResult();
        Check(result.Moved.Count == 0 && result.Failed.Count == 1 && File.Exists(video),
            "Moving into the same folder is rejected without changing files");
        result = service.MoveAsync([video], Path.Combine(source, "unavailable")).GetAwaiter().GetResult();
        Check(result.Failed.Count == 1 && File.Exists(video), "Unavailable target leaves source intact");
        service.MoveAsync([video, photo], target).GetAwaiter().GetResult();
        using (File.Open(Path.Combine(target, "video.mp4"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            restored = service.UndoAsync().GetAwaiter().GetResult();
            Check(restored.Moved.Count == 1 && restored.Failed.Count == 1 && service.CanUndo,
                "Partial undo retains failed files for retry");
        }
        restored = service.UndoAsync().GetAwaiter().GetResult();
        Check(restored.Moved.Count == 1 && !service.CanUndo, "Undo retry restores remaining file");
    }

    private static async Task CheckSortingNavigation(MainWindow window, MainViewModel model, string directory, string sample)
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "sorting-navigation")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(directory, "sorting-target")).FullName;
        for (int i = 1; i <= 5; i++) File.Copy(sample, Path.Combine(source, $"{i}.png"));
        await model.OpenFolderAsync(source);
        await model.MoveAsync(1);
        var batch = model.Files.Skip(1).Take(2).ToArray();
        var panel = (Border)window.FindName("FolderPanel");
        panel.Visibility = Visibility.Visible;
        model.IsMultiSelect = true;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
        foreach (var entry in batch)
        {
            var button = Descendants<Button>(panel).First(button => ReferenceEquals(button.DataContext, entry));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Check(batch.All(entry => entry.IsSelected) && panel.Visibility == Visibility.Visible &&
            model.Current?.Name == "2.png", "Multi-select clicks keep folder panel open and current image unchanged");
        var selectedButton = Descendants<Button>(panel).First(button => ReferenceEquals(button.DataContext, batch[0]));
        selectedButton.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Right)
        { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent });
        Check(batch.All(entry => entry.IsSelected) && selectedButton.ContextMenu is { IsOpen: true },
            "Right-click preserves group selection and opens move menu");
        selectedButton.ContextMenu!.IsOpen = false;
        var sorting = model.SortAsync(batch, target);
        await model.OpenFolderAsync(target);
        await model.MoveAsync(1);
        await sorting;
        Check(model.Current?.Name == "4.png" && model.Files.Count == 3 && model.FolderPath == source,
            "Batch move selects next surviving file and blocks concurrent navigation");
        Check(panel.Visibility == Visibility.Visible, "Batch move leaves folder panel open");
        panel.Visibility = Visibility.Collapsed;
        model.IsMultiSelect = false;
        await model.SortAsync([], null, undo: true);
        Check(model.Files.Count == 5 && model.Current?.Name == "4.png", "Undo refreshes grid and preserves current file");
        var locked = model.Files.First(entry => entry.Name == "2.png");
        locked.IsSelected = true;
        using (File.Open(locked.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            await model.SortAsync([locked, model.Current!], target);
        Check(model.Current?.Name == "5.png" && model.Files.Contains(locked) && locked.IsSelected &&
            model.Status.Contains("Не вдалося: 1"), "Partial batch failure stays selected while current advances");
        await model.SortAsync([model.Current!], target);
        Check(model.Current?.Name == "3.png", "Moving last file selects previous survivor");
        await model.SortAsync(model.Files.ToArray(), target);
        Check(model.Current is null && model.Image is null && model.VideoPath is null &&
            model.Rows.Count == 0 && model.Neighbors.Count == 0, $"Moving all files clears viewer ({model.Status})");
        await model.SortAsync([], null, undo: true);
        Check(model.Files.Count == 3 && model.Current?.Name == "1.png", "Undo restores empty folder in natural order");
    }

    private static async Task CheckDeletionNavigation(MainWindow window, MainViewModel model, string directory, string sample)
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "recycle-navigation")).FullName;
        for (int i = 1; i <= 3; i++) File.Copy(sample, Path.Combine(source, $"{i}.png"));
        await model.OpenFolderAsync(source);
        var locked = model.Files[0];
        locked.IsSelected = true;
        model.Files[1].IsSelected = true;
        model.IsMultiSelect = true;
        var panel = (Border)window.FindName("FolderPanel");
        panel.Visibility = Visibility.Visible;
        using (File.Open(locked.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            await model.DeleteAsync(model.Files.Take(2).ToArray());
        Check(model.Files.Count == 2 && model.Current == locked && locked.IsSelected &&
            File.Exists(locked.Path) && model.Status.Contains("Не вдалося: 1"),
            "Partial deletion preserves locked file, current selection and failed checkbox");
        Check(panel.Visibility == Visibility.Visible, "Deleting group leaves folder panel open");
        Check(RecycleBinContainsFolder(source), "Deleted file exists in Windows Recycle Bin");
        await model.DeleteAsync([locked]);
        Check(model.Current?.Name == "3.png" && !File.Exists(locked.Path),
            "Deleting current photo advances to next surviving file");
        var deletion = model.DeleteAsync(model.Files.ToArray());
        await model.OpenFolderAsync(directory);
        await model.MoveAsync(-1);
        await deletion;
        Check(model.FolderPath == source && model.Current is null && model.Image is null &&
            model.Rows.Count == 0 && model.Neighbors.Count == 0,
            "Deleting last file clears viewer and blocks conflicting navigation");
        panel.Visibility = Visibility.Collapsed;
        model.IsMultiSelect = false;
    }

    private static bool RecycleBinContainsFolder(string source)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        dynamic folder = shell.NameSpace(10);
        dynamic items = folder.Items();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                dynamic item = items.Item(i);
                try
                {
                    if (string.Equals((string?)item.ExtendedProperty("System.Recycle.DeletedFrom"),
                        source, StringComparison.OrdinalIgnoreCase)) return true;
                }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(item); }
            }
            return false;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject(items);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(folder);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
        }
    }

    private static async Task CheckLargeFolder(MainWindow window, MainViewModel model, string directory, string sample)
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "large-folder")).FullName;
        await Task.Run(() =>
        {
            for (int i = 1; i <= 1500; i++) File.Copy(sample, Path.Combine(source, $"{i}.png"));
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int rowChanges = 0;
        System.ComponentModel.PropertyChangedEventHandler changed = (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Rows)) rowChanges++;
        };
        model.PropertyChanged += changed;
        await model.OpenFolderAsync(source);
        model.PropertyChanged -= changed;
        Check(model.Files.Count == 1500 && model.Rows.Count == 300 && rowChanges == 1,
            "1500-file folder opens with a single grid reset");
        Console.WriteLine($"PERF: Open 1500 files: {watch.ElapsedMilliseconds} ms");
        var panel = (Border)window.FindName("FolderPanel");
        panel.Visibility = Visibility.Visible;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        int realized = Descendants<Button>(panel).Count(button => button.DataContext is ImageViewer.Models.ImageEntry);
        Check(realized is > 0 and < 150, $"Large grid virtualizes off-screen thumbnails ({realized} realized)");
        var rows = (ListBox)window.FindName("FolderRows");
        rows.ScrollIntoView(model.Rows[^1]);
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        realized = Descendants<Button>(panel).Count(button => button.DataContext is ImageViewer.Models.ImageEntry);
        Check(realized is > 0 and < 150, "Scrolling to end keeps thumbnail containers bounded");
        await model.SelectAsync(model.Files[^1]);
        Check(model.Current?.Name == "1500.png" && model.Neighbors.Count <= 15,
            "Large-folder navigation keeps carousel bounded and natural order");
        panel.Visibility = Visibility.Collapsed;

        var loader = new ImageLoader();
        var sharedPath = model.Files[0].Path;
        var requests = Enumerable.Range(0, 20).Select(_ => loader.LoadAsync(sharedPath, true, CancellationToken.None)).ToArray();
        await Task.WhenAll(requests);
        Check(loader.DecodeCount == 1 && requests.All(task => ReferenceEquals(task.Result, requests[0].Result)),
            "Concurrent thumbnail requests share one decode");
        using var canceled = new CancellationTokenSource();
        var old = loader.LoadAsync(model.Files[1].Path, true, canceled.Token);
        var retained = loader.LoadAsync(model.Files[1].Path, true, CancellationToken.None);
        canceled.Cancel();
        try { await old; } catch (OperationCanceledException) { }
        Check((await retained).IsFrozen, "Canceling recycled thumbnail does not cancel another visible reader");
        foreach (var file in model.Files.Take(600))
            await loader.LoadAsync(file.Path, true, CancellationToken.None);
        Check(loader.ThumbnailCacheCount <= 512 && loader.ThumbnailCacheBytes <= 32 * 1024 * 1024,
            "Thumbnail cache stays bounded while scrolling hundreds of files");
        int before = loader.DecodeCount;
        var cachedThumbnail = await loader.LoadAsync(model.Files[599].Path, true, CancellationToken.None);
        await loader.LoadAsync(sharedPath, false, CancellationToken.None);
        var stillCached = await loader.LoadAsync(model.Files[599].Path, true, CancellationToken.None);
        Check(ReferenceEquals(cachedThumbnail, stillCached) && loader.DecodeCount == before + 1,
            "Full-image loads do not evict the thumbnail cache");
        var stale = loader.LoadAsync(model.Files[700].Path, true, CancellationToken.None);
        loader.ClearCache();
        await stale;
        Check(loader.ThumbnailCacheCount == 0, "Stale decode cannot repopulate cleared cache");
    }

    private static async Task CheckCentered(MainWindow window, MainViewModel model, string message)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
        var carousel = (ItemsControl)window.FindName("Carousel");
        var container = (FrameworkElement)carousel.ItemContainerGenerator.ContainerFromItem(model.Current);
        var center = container.TranslatePoint(new Point(container.ActualWidth / 2, 0), carousel).X;
        Check(Math.Abs(center - carousel.ActualWidth / 2) <= 1, message);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void SaveScreenshot(Window window, string path)
        => SaveVisual(window, path);

    private static void SaveVisual(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Pump(Func<Task> action)
    {
        var frame = new DispatcherFrame();
        Exception? failure = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            try { await action(); }
            catch (Exception ex) { failure = ex; }
            finally { frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
        if (failure is not null) throw failure;
    }

    private static void Near(Point actual, Point expected, string name) =>
        Check((actual - expected).Length < 1e-7, name);

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
