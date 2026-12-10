using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ImageViewer.Services;

namespace ImageViewer.Views;

public partial class VideoViewer : UserControl
{
    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath), typeof(string), typeof(VideoViewer),
        new PropertyMetadata(null, (obj, _) => ((VideoViewer)obj).OpenSource()));

    public string? SourcePath
    {
        get => (string?)GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private MediaElement? media;
    private bool playing;
    private bool ended;
    private bool updatingSeek;
    private bool muted;
    private CancellationTokenSource? previewRequest;
    public bool IsPlaying => playing;

    public void Rotate(int degrees)
    {
        if (SourcePath is null) return;
        // LayoutTransform swaps available dimensions at quarter turns, keeping the frame fitted.
        // The existing decoder, playback position and controls are unaffected.
        VideoRotation.Angle = ((VideoRotation.Angle + degrees) % 360 + 360) % 360;
    }

    public VideoViewer()
    {
        InitializeComponent();
        timer.Tick += (_, _) => UpdatePosition();
        Loaded += (_, _) => OpenSource();
        Unloaded += (_, _) => Close();
    }

    private void OpenSource()
    {
        Close();
        if (!IsLoaded || SourcePath is null) return;
        Message.Text = "Відкриття відео…";
        CenterPlay.Visibility = Visibility.Visible;
        Poster.Visibility = Visibility.Visible;
        var request = previewRequest = new CancellationTokenSource();
        _ = LoadPosterAsync(SourcePath, request.Token);
        // A fresh element isolates delayed media events from a previously selected file.
        var player = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = System.Windows.Media.Stretch.Uniform,
            Volume = Volume.Value,
            IsMuted = muted
        };
        media = player;
        MediaHost.Children.Add(player);
        player.MediaOpened += (_, _) =>
        {
            if (!ReferenceEquals(media, player)) return;
            Message.Text = "";
            PlayButton.IsEnabled = true;
            Seek.IsEnabled = player.NaturalDuration.HasTimeSpan && player.NaturalDuration.TimeSpan.TotalSeconds > 0;
            Seek.Maximum = Seek.IsEnabled ? player.NaturalDuration.TimeSpan.TotalSeconds : 1;
            UpdatePosition();
        };
        player.MediaEnded += (_, _) =>
        {
            if (!ReferenceEquals(media, player)) return;
            playing = false;
            ended = true;
            player.Pause();
            PlayButton.Content = "▶";
            CenterPlay.Visibility = Visibility.Visible;
            UpdatePosition();
            timer.Stop();
        };
        player.MediaFailed += (_, args) =>
        {
            if (!ReferenceEquals(media, player)) return;
            Fail(args.ErrorException.Message);
        };
        try
        {
            player.Source = new Uri(SourcePath, UriKind.Absolute);
            // Pause opens the decoder and prepares its first frame without starting playback.
            player.Pause();
            playing = false;
            PlayButton.Content = "▶";
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private async Task LoadPosterAsync(string path, CancellationToken token)
    {
        try
        {
            var image = await VideoThumbnailService.Shared.LoadAsync(path, 960, token);
            if (!token.IsCancellationRequested) Poster.Source = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* The paused media decoder can still provide a first-frame fallback. */ }
    }

    private void Fail(string detail)
    {
        Close();
        Message.Text = "Не вдалося відтворити відео. Файл пошкоджений або Windows не має потрібного кодека.";
        Message.ToolTip = detail;
    }

    public void Close()
    {
        VideoRotation.Angle = 0;
        timer.Stop();
        previewRequest?.Cancel();
        previewRequest?.Dispose();
        previewRequest = null;
        Poster.Source = null;
        CenterPlay.Visibility = Visibility.Collapsed;
        var old = media;
        media = null;
        if (old is not null)
        {
            old.Close();
            old.Source = null;
        }
        MediaHost.Children.Clear();
        playing = false;
        ended = false;
        PlayButton.IsEnabled = false;
        PlayButton.Content = "▶";
        Seek.IsEnabled = false;
        updatingSeek = true;
        Seek.Value = 0;
        updatingSeek = false;
        TimeLabel.Text = "0:00 / —";
        Message.Text = "";
        Message.ToolTip = null;
    }

    public void TogglePlayback()
    {
        if (media is null || !PlayButton.IsEnabled) return;
        if (playing)
        {
            media.Pause();
            timer.Stop();
            CenterPlay.Visibility = Visibility.Visible;
        }
        else
        {
            if (ended) { media.Position = TimeSpan.Zero; ended = false; }
            media.Play();
            timer.Start();
            Poster.Visibility = Visibility.Collapsed;
            CenterPlay.Visibility = Visibility.Collapsed;
        }
        playing = !playing;
        PlayButton.Content = playing ? "❚❚" : "▶";
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    private void PlaybackSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        TogglePlayback();
        e.Handled = true;
    }

    private void Seek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingSeek || media is null || !Seek.IsEnabled) return;
        media.Position = TimeSpan.FromSeconds(Seek.Value);
        Poster.Visibility = Visibility.Collapsed;
        ended = false;
        UpdateTimeLabel();
    }

    private void UpdatePosition()
    {
        if (media is null) return;
        if (!Seek.IsMouseCaptureWithin)
        {
            updatingSeek = true;
            Seek.Value = Math.Clamp(media.Position.TotalSeconds, 0, Seek.Maximum);
            updatingSeek = false;
        }
        UpdateTimeLabel();
    }

    private void UpdateTimeLabel()
    {
        if (media is null) return;
        var duration = media.NaturalDuration.HasTimeSpan ? FormatTime(media.NaturalDuration.TimeSpan) : "—";
        TimeLabel.Text = $"{FormatTime(media.Position)} / {duration}";
    }

    private static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:00}";

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (media is not null) media.Volume = e.NewValue;
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        muted = !muted;
        if (media is not null) media.IsMuted = muted;
        MuteButton.Content = muted ? "Без звуку" : "Звук";
    }
}
