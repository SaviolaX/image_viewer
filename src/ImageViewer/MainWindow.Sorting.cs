using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ImageViewer.Models;
using ImageViewer.Services;
using Microsoft.Win32;

namespace ImageViewer;

public partial class MainWindow
{
    private ImageEntry? selectionAnchor;

    private void Sorting_Click(object sender, RoutedEventArgs e)
    {
        SortingPanel.Visibility = SortingPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (SortingPanel.Visibility == Visibility.Visible)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            var slide = new TranslateTransform();
            SortingPanel.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty,
                new System.Windows.Media.Animation.DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(160)));
        }
        else Viewport.Focus();
    }

    private async Task RemoveMissingSortingFoldersAsync()
    {
        var missing = await SettingsService.FindMissingFoldersAsync(settings.SortingFolders);
        if (missing.Length == 0) return;
        settings.SortingFolders.RemoveAll(path => missing.Contains(path, StringComparer.OrdinalIgnoreCase));
        RebuildSortingTargets();
        await SaveSettingsAsync();
    }

    private void RebuildSortingTargets()
    {
        settings.SortingFolders = (settings.SortingFolders ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SortingTargets.Children.Clear();
        foreach (var path in settings.SortingFolders)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = FolderLabel(path), TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = path, HorizontalContentAlignment = HorizontalAlignment.Left
            };
            button.Click += async (_, _) => await MoveEntriesAsync(ActiveMoveEntries(), path);
            var menu = new ContextMenu();
            menu.Items.Add(ActionItem("Прибрати зі списку", async (_, _) =>
            {
                settings.SortingFolders.Remove(path);
                RebuildSortingTargets();
                await SaveSettingsAsync();
            }));
            button.ContextMenu = menu;
            SortingTargets.Children.Add(button);
        }
    }

    private static string FolderLabel(string path) =>
        string.IsNullOrEmpty(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)))
            ? path : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));

    private async Task AddSortingFolderAsync(string path)
    {
        if (!settings.SortingFolders.Contains(path, StringComparer.OrdinalIgnoreCase))
            settings.SortingFolders.Add(path);
        RebuildSortingTargets();
        if (FolderPanel.Visibility != Visibility.Visible) SortingPanel.Visibility = Visibility.Visible;
        await SaveSettingsAsync();
    }

    private async void AddSortingFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Додати папку призначення", InitialDirectory = model.FolderPath ?? "" };
        if (dialog.ShowDialog(this) == true) await AddSortingFolderAsync(dialog.FolderName);
    }

    private void CreateSortingFolder_Click(object sender, RoutedEventArgs e)
    {
        var parent = new OpenFolderDialog { Title = "Де створити нову папку?", InitialDirectory = model.FolderPath ?? "" };
        if (parent.ShowDialog(this) != true) return;
        var field = new TextBox { Margin = new Thickness(0, 10, 0, 10), Padding = new Thickness(8) };
        field.SetResourceReference(Control.BackgroundProperty, "ControlBrush");
        field.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var create = new Button { Content = "Створити й додати", IsDefault = true };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Назва нової папки" });
        panel.Children.Add(field);
        panel.Children.Add(create);
        panel.Children.Add(error);
        var dialog = new Window
        {
            Owner = this, Title = "Створення папки", Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel,
            ResizeMode = ResizeMode.NoResize
        };
        dialog.SetResourceReference(BackgroundProperty, "PanelBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextBrush");
        create.Click += async (_, _) =>
        {
            create.IsEnabled = false;
            try
            {
                var path = await FileSortingService.CreateFolderAsync(parent.FolderName, field.Text);
                await AddSortingFolderAsync(path);
                dialog.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { error.Text = $"Не вдалося створити папку: {ex.Message}"; }
            finally { create.IsEnabled = true; }
        };
        dialog.Loaded += (_, _) => field.Focus();
        dialog.ShowDialog();
    }

    private ImageEntry[] ActiveMoveEntries() =>
        FolderPanel.Visibility == Visibility.Visible && model.IsMultiSelect
            ? model.Files.Where(entry => entry.IsSelected).ToArray()
            : model.Current is { } current ? [current] : [];

    private MenuItem BuildMoveMenu(ImageEntry[] entries)
    {
        var menu = new MenuItem { Header = $"Перемістити в ({entries.Length})", IsEnabled = entries.Length > 0 };
        foreach (var path in settings.SortingFolders)
        {
            var item = ActionItem(FolderLabel(path), async (_, _) => await MoveEntriesAsync(entries, path));
            item.ToolTip = path;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionItem("Додати папку…", AddSortingFolder_Click));
        menu.Items.Add(ActionItem("Створити папку…", CreateSortingFolder_Click));
        return menu;
    }

    private async Task MoveEntriesAsync(ImageEntry[] entries, string? path, bool undo = false)
    {
        if (model.IsSorting || (!undo && entries.Length == 0)) return;
        VideoPlayer.Close();
        await model.SortAsync(entries, path, undo);
        UpdateSelectionCount();
    }

    private async void UndoMove_Click(object sender, RoutedEventArgs e) => await MoveEntriesAsync([], null, true);

    private async void DeleteCurrent_Click(object sender, RoutedEventArgs e) =>
        await DeleteEntriesAsync(model.Current is { } current ? [current] : []);

    private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        if (model.IsMultiSelect)
            await DeleteEntriesAsync(model.Files.Where(entry => entry.IsSelected).ToArray());
    }

    private async Task DeleteEntriesAsync(ImageEntry[] entries)
    {
        if (model.IsSorting || entries.Length == 0) return;
        VideoPlayer.Close();
        await model.DeleteAsync(entries);
        UpdateSelectionCount();
    }

    private void MoveSelected_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(BuildMoveMenu(ActiveMoveEntries()));
        ShowDropdown(menu, (Button)sender);
    }

    private static bool IsFolderThumbnail(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ListBox { Tag: "Folder" }) return true;
        return false;
    }

    private void MultiSelect_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in model.Files) entry.IsSelected = false;
        selectionAnchor = null;
        UpdateSelectionCount();
        FolderRows.Focus();
    }

    private void SelectThumbnail(ImageEntry entry)
    {
        var files = model.Files.ToList();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && selectionAnchor is not null && files.Contains(selectionAnchor))
        {
            int start = files.IndexOf(selectionAnchor), end = files.IndexOf(entry);
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                foreach (var file in files) file.IsSelected = false;
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++) files[i].IsSelected = true;
        }
        else
        {
            entry.IsSelected = !entry.IsSelected;
            selectionAnchor = entry;
        }
        UpdateSelectionCount();
    }

    private void UpdateSelectionCount() =>
        SelectionCount.Text = model.IsMultiSelect ? $"Вибрано: {model.Files.Count(entry => entry.IsSelected)}" : "";

    private void Thumbnail_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { DataContext: ImageEntry entry } button) return;
        bool multiple = IsFolderThumbnail(button) && model.IsMultiSelect;
        if (multiple && !entry.IsSelected)
        {
            foreach (var file in model.Files) file.IsSelected = false;
            entry.IsSelected = true;
            selectionAnchor = entry;
            UpdateSelectionCount();
        }
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.MousePoint };
        menu.Items.Add(BuildMoveMenu(multiple ? model.Files.Where(file => file.IsSelected).ToArray() : [entry]));
        button.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }
}
