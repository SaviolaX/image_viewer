using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using ImageViewer.Models;
using ImageViewer.Services;
using ImageViewer.ViewModels;
using ImageViewer.Views;

namespace ImageViewer;

public partial class MainWindow : Window
{
    private readonly MainViewModel model = new();
    private readonly ViewerSettings settings = SettingsService.Load();
    private readonly Dictionary<Button, CancellationTokenSource> thumbnailRequests = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        RebuildSortingTargets();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Current)) UpdateSelectionCount();
        };
        Closing += (_, e) => { if (model.IsSorting) e.Cancel = true; };
        if (settings.Background == "checker")
        {
            settings.Background = "#202124";
            settings.Checkerboard = true;
        }
        try { ThemePalette.Parse(settings.Background); }
        catch (Exception) { settings.Background = "#202124"; }
        ApplyTheme();
        SetCarouselVisibility(settings.ShowCarousel, false);
        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        Viewport.ZoomChanged += (_, _) =>
            ZoomButton.ToolTip = Viewport.Source is null ? "Вписати у вікно (F)"
                : $"Масштаб {Viewport.ZoomPercent:0.#}% · Вписати у вікно (F)";
        Loaded += async (_, _) =>
        {
            var cleanup = RemoveMissingSortingFoldersAsync();
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1) await model.OpenAsync(args[1]);
            await cleanup;
            if (UpdateService.CanInstall) await CheckUpdatesAsync(false);
        };
        Closed += (_, _) =>
        {
            updateLifetime.Cancel();
            model.Dispose();
            VideoPlayer.Close();
            foreach (var request in thumbnailRequests.Values) { request.Cancel(); request.Dispose(); }
            thumbnailRequests.Clear();
        };
    }

    private void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        AddOpenItems(menu.Items);
        ShowDropdown(menu, (Button)sender);
    }

    private void AddOpenItems(ItemCollection items)
    {
        items.Add(ActionItem("Відкрити файл…", Open_Click, "Ctrl+O", "\uE8A5"));
        items.Add(ActionItem("Відкрити папку…", OpenFolder_Click, "Ctrl+Shift+O", "\uE8B7"));
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = FolderService.OpenFileFilter,
            Title = "Відкрити фото або відео"
        };
        if (dialog.ShowDialog(this) == true)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            await model.OpenAsync(dialog.FileName);
        }
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Відкрити папку з фото та відео" };
        if (dialog.ShowDialog(this) == true)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            await model.OpenFolderAsync(dialog.FolderName);
        }
    }

    private async void Previous_Click(object sender, RoutedEventArgs e) => await model.MoveAsync(-1);
    private async void Next_Click(object sender, RoutedEventArgs e) => await model.MoveAsync(1);
    private void Fit_Click(object sender, RoutedEventArgs e) => Viewport.Fit();
    private void Actual_Click(object sender, RoutedEventArgs e) => Viewport.ActualSize();
    private void Left_Click(object sender, RoutedEventArgs e) => RotateCurrent(-90);
    private void Right_Click(object sender, RoutedEventArgs e) => RotateCurrent(90);

    private void RotateCurrent(int degrees)
    {
        if (model.VideoPath is not null) VideoPlayer.Rotate(degrees);
        else Viewport.Rotate(degrees);
    }
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Viewport.Zoom(1.2);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Viewport.Zoom(1 / 1.2);

    private async void Carousel_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (e.Delta != 0) await model.MoveAsync(e.Delta > 0 ? -1 : 1);
    }

    private async void CarouselToggle_Click(object sender, RoutedEventArgs e)
    {
        settings.ShowCarousel = !settings.ShowCarousel;
        SetCarouselVisibility(settings.ShowCarousel, true);
        await SaveSettingsAsync();
    }

    internal void SetCarouselVisibility(bool visible, bool animate)
    {
        CarouselPanel.BeginAnimation(OpacityProperty, null);
        CarouselToggle.ToolTip = visible ? "Приховати карусель (C)" : "Показати карусель (C)";
        CarouselToggle.SetResourceReference(Button.ForegroundProperty,
            visible ? "AccentBrush" : "TextBrush");
        CarouselPanel.IsHitTestVisible = visible;
        if (!animate)
        {
            CarouselPanel.Opacity = visible ? 1 : 0;
            CarouselPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        CarouselPanel.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(visible ? 0 : 1, visible ? 1 : 0, TimeSpan.FromMilliseconds(180));
        if (!visible) fade.Completed += (_, _) => CarouselPanel.Visibility = Visibility.Collapsed;
        CarouselPanel.BeginAnimation(OpacityProperty, fade);
    }

    private void CarouselPanel_SizeChanged(object sender, SizeChangedEventArgs e) =>
        CarouselPanel.Clip = new RectangleGeometry(new Rect(e.NewSize), 20, 20);

    private void ViewingArea_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ((FrameworkElement)sender).Clip = new RectangleGeometry(new Rect(e.NewSize), 18, 18);

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        FolderPanel.Visibility = FolderPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        if (FolderPanel.Visibility == Visibility.Visible)
        {
            SortingPanel.Visibility = Visibility.Collapsed;
            var slide = new TranslateTransform();
            FolderPanel.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(160)));
            var row = model.Rows.FirstOrDefault(items => model.Current is { } current && items.Contains(current));
            if (row is not null) FolderRows.ScrollIntoView(row);
            FolderRows.Focus();
        }
        else Viewport.Focus();
    }

    private async void Thumbnail_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not ImageEntry entry) return;
        if (IsFolderThumbnail((DependencyObject)sender) && model.IsMultiSelect)
        {
            SelectThumbnail(entry);
            return;
        }
        FolderPanel.Visibility = Visibility.Collapsed;
        Viewport.Focus();
        await model.SelectAsync(entry);
    }

    private async void Thumbnail_Loaded(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (button.DataContext is not ImageEntry entry) return;
        Thumbnail_Unloaded(button, e);
        button.ToolTip = entry.Name;
        var request = new CancellationTokenSource();
        thumbnailRequests[button] = request;
        var image = (Image)((StackPanel)button.Content).Children[0];
        image.ClearValue(Image.SourceProperty);
        button.ToolTip = entry.Name;
        try
        {
            var result = entry.IsVideo
                ? await VideoThumbnailService.Shared.LoadAsync(entry.Path, 240, request.Token)
                : await model.Loader.LoadAsync(entry.Path, true, request.Token);
            if (!request.IsCancellationRequested && Equals(button.DataContext, entry) && result is not null)
                image.Source = result;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!request.IsCancellationRequested) button.ToolTip = $"{entry.Name} — мініатюра недоступна";
        }
    }

    private void Thumbnail_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Button { IsLoaded: true } button)
            Thumbnail_Loaded(button, new RoutedEventArgs());
    }

    private void Thumbnail_Unloaded(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (thumbnailRequests.Remove(button, out var request))
        {
            request.Cancel();
            request.Dispose();
        }
        if (button.Content is StackPanel panel && panel.Children[0] is Image image)
            image.ClearValue(Image.SourceProperty);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            await model.OpenAsync(paths[0]);
        }
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (model.IsSorting) { e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control
            && FolderPanel.IsKeyboardFocusWithin && model.IsMultiSelect)
        {
            foreach (var entry in model.Files) entry.IsSelected = true;
            UpdateSelectionCount();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.O && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            OpenFolder_Click(sender, e);
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
            Open_Click(sender, e);
        else if (e.Key == Key.Escape)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            SortingPanel.Visibility = Visibility.Collapsed;
            Viewport.Focus();
        }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
            Folder_Click(sender, e);
        else if (FolderPanel.Visibility == Visibility.Visible) return;
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.None)
            CarouselToggle_Click(sender, e);
        else if (e.Key == Key.Space && model.Animation is not null)
        {
            if (Keyboard.FocusedElement is Button or Slider) return;
            Viewport.ToggleAnimation();
        }
        else if (e.Key == Key.Space && model.VideoPath is not null)
        {
            // Sliders and buttons keep their own keyboard interaction.
            if (Keyboard.FocusedElement is Button or Slider) return;
            VideoPlayer.TogglePlayback();
        }
        else if (Keyboard.FocusedElement is Slider) return;
        else if (e.Key == Key.Right) await model.MoveAsync(1);
        else if (e.Key == Key.Left) await model.MoveAsync(-1);
        else if (e.Key == Key.F) Viewport.Fit();
        else if (e.Key == Key.D1 || e.Key == Key.NumPad1) Viewport.ActualSize();
        else if (e.Key is Key.Add or Key.OemPlus) Viewport.Zoom(1.2);
        else if (e.Key is Key.Subtract or Key.OemMinus) Viewport.Zoom(1 / 1.2);
        else if (e.Key == Key.R) RotateCurrent(Keyboard.Modifiers == ModifierKeys.Shift ? -90 : 90);
        else return;
        e.Handled = true;
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        AddThemeItems(menu.Items);
        ShowDropdown(menu, (Button)sender);
    }

    private static void ShowDropdown(ContextMenu menu, Button target)
    {
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = 6;
        target.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void AddThemeItems(ItemCollection items)
    {
        foreach (var (name, color) in ThemePalette.Presets)
        {
            var item = new MenuItem
            {
                Header = name,
                ToolTip = color,
                IsChecked = string.Equals(settings.Background, color, StringComparison.OrdinalIgnoreCase),
                Icon = new Border
                {
                    Width = 18, Height = 18, CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(ThemePalette.Parse(color)),
                    BorderThickness = new Thickness(1),
                    BorderBrush = (Brush)FindResource("OutlineBrush")
                }
            };
            item.Click += async (_, _) => await SetThemeAsync(color);
            items.Add(item);
        }
        var custom = ActionItem("Власний колір…", CustomTheme_Click, "", "\uE790");
        custom.IsChecked = !ThemePalette.Presets.Any(p =>
            string.Equals(p.Color, settings.Background, StringComparison.OrdinalIgnoreCase));
        items.Add(custom);
        items.Add(new Separator());
        var checker = new MenuItem
        {
            Header = "Шахівниця прозорості",
            IsCheckable = true, IsChecked = settings.Checkerboard
        };
        checker.Click += async (_, _) =>
        {
            settings.Checkerboard = checker.IsChecked;
            ApplyTheme();
            await SaveSettingsAsync();
        };
        items.Add(checker);
    }

    private void Viewport_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = new ContextMenu();
        AddOpenItems(menu.Items);
        menu.Items.Add(new Separator());
        var zoom = new MenuItem { Header = "Масштаб", Icon = Glyph("\uE721"), IsEnabled = model.Image is not null };
        zoom.Items.Add(ActionItem("Збільшити", ZoomIn_Click, "+"));
        zoom.Items.Add(ActionItem("Зменшити", ZoomOut_Click, "−"));
        zoom.Items.Add(ActionItem("Вписати у вікно", Fit_Click, "F"));
        zoom.Items.Add(ActionItem("100%", Actual_Click, "1"));
        menu.Items.Add(zoom);
        var rotation = new MenuItem { Header = "Поворот", Icon = Glyph("\uE7AD"),
            IsEnabled = model.Image is not null || model.VideoPath is not null };
        rotation.Items.Add(ActionItem("Вліво на 90°", Left_Click, "Shift+R"));
        rotation.Items.Add(ActionItem("Вправо на 90°", Right_Click, "R"));
        menu.Items.Add(rotation);
        if (model.VideoPath is not null)
            menu.Items.Add(ActionItem("Відтворити / пауза", (_, _) => VideoPlayer.TogglePlayback(), "Пробіл", "\uE768"));
        menu.Items.Add(ActionItem("Файли в папці", Folder_Click, "Ctrl+G", "\uE8B7"));
        menu.Items.Add(BuildMoveMenu(model.Current is { } current ? [current] : []));
        menu.Items.Add(ActionItem("Сортування", Sorting_Click));
        var undo = ActionItem("Скасувати переміщення", UndoMove_Click);
        undo.IsEnabled = model.CanUndoMove;
        menu.Items.Add(undo);
        var carouselItem = ActionItem("Карусель", CarouselToggle_Click, "C", "\uE8A9");
        carouselItem.IsChecked = settings.ShowCarousel;
        menu.Items.Add(carouselItem);
        var theme = new MenuItem { Header = "Тема", Icon = Glyph("\uE790") };
        AddThemeItems(theme.Items);
        menu.Items.Add(theme);
        var target = (FrameworkElement)sender;
        target.ContextMenu = menu;
        // Explicitly open the rebuilt menu so the first right-click uses the new items.
        e.Handled = true;
        menu.PlacementTarget = target;
        menu.Placement = e.CursorLeft < 0 ? PlacementMode.Center : PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static TextBlock Glyph(string text) => new()
    {
        Text = text, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = 16, VerticalAlignment = VerticalAlignment.Center
    };

    private static MenuItem ActionItem(string name, RoutedEventHandler handler, string shortcut = "", string icon = "")
    {
        var item = new MenuItem { Header = name, InputGestureText = shortcut };
        if (icon.Length > 0) item.Icon = Glyph(icon);
        item.Click += handler;
        return item;
    }

    private void ApplyTheme()
    {
        ThemePalette.Apply(Application.Current.Resources, settings.Background);
        if (settings.Checkerboard) Viewport.Backdrop = ThemePalette.Checkerboard(settings.Background);
        else Viewport.SetResourceReference(ImageViewport.BackdropProperty, "CanvasBrush");
        ApplyTitleBarTheme();
    }

    private async Task SetThemeAsync(string color)
    {
        settings.Background = color;
        ApplyTheme();
        await SaveSettingsAsync();
    }

    private async Task SaveSettingsAsync()
    {
        try { await SettingsService.SaveAsync(settings); }
        catch (Exception) { model.Status = "Не вдалося зберегти налаштування."; }
    }

    private void ApplyTitleBarTheme()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = ThemePalette.IsDark(ThemePalette.Parse(settings.Background)) ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        // Windows 11 supports custom caption colors; older Windows ignores these attributes.
        var caption = ((SolidColorBrush)FindResource("PanelBrush")).Color;
        int captionColor = caption.R | caption.G << 8 | caption.B << 16;
        DwmSetWindowAttribute(handle, 35, ref captionColor, sizeof(int));
        var text = ((SolidColorBrush)FindResource("TextBrush")).Color;
        int textColor = text.R | text.G << 8 | text.B << 16;
        DwmSetWindowAttribute(handle, 36, ref textColor, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void CustomTheme_Click(object sender, RoutedEventArgs e)
    {
        var field = new TextBox
        {
            Text = settings.Background, Margin = new Thickness(0, 12, 0, 12), Padding = new Thickness(8)
        };
        field.SetResourceReference(BackgroundProperty, "ControlBrush");
        field.SetResourceReference(ForegroundProperty, "TextBrush");
        field.SetResourceReference(TextBox.BorderBrushProperty, "OutlineBrush");
        var apply = new Button { Content = "Застосувати", IsDefault = true };
        var error = new TextBlock();
        error.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Основний колір теми: #RRGGBB" });
        panel.Children.Add(field);
        panel.Children.Add(apply);
        panel.Children.Add(error);
        var dialog = new Window
        {
            Owner = this, Title = "Власна тема", Width = 360, Height = 235,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        dialog.SetResourceReference(BackgroundProperty, "PanelBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextBrush");
        apply.Click += async (_, _) =>
        {
            string color = field.Text.Trim();
            if (color.Length != 7 || color[0] != '#' || !color[1..].All(Uri.IsHexDigit))
            {
                error.Text = "Введіть шість HEX-цифр, наприклад #202124.";
                return;
            }
            await SetThemeAsync(color);
            dialog.Close();
        };
        dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        dialog.ShowDialog();
    }
}
