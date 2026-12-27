using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageViewer.Models;
using ImageViewer.Services;

namespace ImageViewer.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    public ImageLoader Loader { get; } = new();
    public ObservableCollection<ImageEntry> Neighbors { get; } = new();
    [ObservableProperty] private IReadOnlyList<ImageEntry[]> rows = [];
    private ImageEntry[] files = [];
    private CancellationTokenSource? imageRequest;
    private CancellationTokenSource? folderRequest;
    private int index = -1;
    private readonly FileSortingService sorting = new();
    public IReadOnlyList<ImageEntry> Files => files;
    public string? FolderPath { get; private set; }
    public bool CanUndoMove => sorting.CanUndo;
    [ObservableProperty] private bool isSorting;
    [ObservableProperty] private bool isMultiSelect;

    [ObservableProperty] private BitmapSource? image;
    [ObservableProperty] private GifAnimation? animation;
    [ObservableProperty] private ImageEntry? current;
    [ObservableProperty] private string status = "Відкрийте зображення, щоб почати";
    [ObservableProperty] private string title = "Image Viewer";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private int neighborIndex;
    [ObservableProperty] private string? videoPath;

    public Task OpenAsync(string path) => OpenLocationAsync(path, Directory.Exists(path));
    public Task OpenFolderAsync(string path) => OpenLocationAsync(path, true);

    private async Task OpenLocationAsync(string path, bool isFolder)
    {
        if (IsSorting) return;
        if (!isFolder && !FolderService.IsSupported(path))
        {
            Status = "Підтримуються JPEG, PNG, BMP, GIF, TIFF та відео.";
            return;
        }
        folderRequest?.Cancel();
        folderRequest?.Dispose();
        var request = folderRequest = new CancellationTokenSource();
        var token = request.Token;
        imageRequest?.Cancel();
        Animation = null;
        VideoPath = null;
        IsBusy = true;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var result = await Task.Run(() => isFolder
                ? FolderService.ReadDirectory(fullPath, token) : FolderService.Read(fullPath, token), token);
            if (request.IsCancellationRequested) return;
            files = result;
            FolderPath = isFolder ? fullPath : Path.GetDirectoryName(fullPath);
            Loader.ClearCache();
            Neighbors.Clear();
            Rows = files.Chunk(5).ToArray();
            var selected = isFolder ? (files.Length == 0 ? -1 : 0) : Array.FindIndex(files, entry =>
                string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase));
            if (selected < 0)
            {
                Image = null;
                Current = null;
                Neighbors.Clear();
                index = -1;
                NeighborIndex = 0;
                Title = "Image Viewer";
                Status = isFolder ? "У цій папці немає підтримуваних фото або відео."
                    : "Файл більше не доступний у цій папці.";
                return;
            }
            await SelectAsync(selected);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!request.IsCancellationRequested)
                Status = $"Не вдалося відкрити папку: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(folderRequest, request)) IsBusy = false;
        }
    }

    public Task MoveAsync(int delta) => IsSorting ? Task.CompletedTask : SelectAsync(index + delta);
    public Task SelectAsync(ImageEntry entry) => IsSorting ? Task.CompletedTask : SelectAsync(Array.IndexOf(files, entry));

    public Task SortAsync(IEnumerable<ImageEntry> entries, string? destination, bool undo = false) =>
        ChangeFilesAsync(entries, destination, undo, false);

    public Task DeleteAsync(IEnumerable<ImageEntry> entries) => ChangeFilesAsync(entries, null, false, true);

    private async Task ChangeFilesAsync(IEnumerable<ImageEntry> entries, string? destination, bool undo, bool delete)
    {
        if (IsSorting) return;
        var selected = entries.ToArray();
        if (!undo && selected.Length == 0) return;
        IsSorting = true;
        Status = delete ? $"Видалення в Кошик: {selected.Length}…"
            : undo ? "Повернення файлів…" : $"Переміщення файлів: {selected.Length}…";
        folderRequest?.Cancel();
        imageRequest?.Cancel();
        Animation = null;
        VideoPath = null;
        var oldCurrent = Current;
        var oldIndex = index;
        try
        {
            MoveResult? result = null;
            DeleteResult? deletion = null;
            if (delete) deletion = await RecycleBinService.DeleteAsync(selected.Select(entry => entry.Path));
            else result = undo ? await sorting.UndoAsync()
                : await sorting.MoveAsync(selected.Select(entry => entry.Path), destination!);
            var removed = (deletion?.Deleted ?? result!.Moved.Select(move => move.Source).ToArray())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var failures = deletion?.Failed ?? result!.Failed;
            var remaining = files.Where(entry => !removed.Contains(entry.Path)).ToList();
            foreach (var move in result?.Moved ?? [])
                if (string.Equals(Path.GetDirectoryName(move.Destination), FolderPath, StringComparison.OrdinalIgnoreCase))
                    remaining.Add(new ImageEntry(move.Destination));
            remaining.Sort((a, b) => FolderService.NaturalCompare(a.Path, b.Path));
            // Prefer the next surviving file, then the previous one at the end of a folder.
            var next = oldCurrent is not null && !removed.Contains(oldCurrent.Path) ? oldCurrent
                : files.Skip(oldIndex + 1).FirstOrDefault(entry => !removed.Contains(entry.Path))
                    ?? files.Take(Math.Max(0, oldIndex)).LastOrDefault(entry => !removed.Contains(entry.Path));
            files = remaining.ToArray();
            Loader.ClearCache();
            Rows = files.Chunk(5).ToArray();
            Neighbors.Clear();
            if (files.Length > 0)
                await SelectAsync(next is null ? 0 : Math.Max(0, Array.IndexOf(files, next)));
            else
            {
                index = -1;
                Current = null;
                Image = null;
                NeighborIndex = 0;
                Title = "Image Viewer";
            }
            Status = $"{(delete ? "Видалено в Кошик" : undo ? "Повернуто" : "Переміщено")}: {removed.Count}."
                + (failures.Count == 0 ? "" :
                    $" Не вдалося: {failures.Count}. {Path.GetFileName(failures[0].Path)}: {failures[0].Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (index >= 0 && index < files.Length) await SelectAsync(index);
            Status = $"Не вдалося {(delete ? "видалити" : "перемістити")} файли: {ex.Message}";
        }
        finally
        {
            IsSorting = false;
            IsBusy = false;
            OnPropertyChanged(nameof(CanUndoMove));
        }
    }

    private async Task SelectAsync(int next)
    {
        if (next < 0 || next >= files.Length) return;
        imageRequest?.Cancel();
        imageRequest?.Dispose();
        var request = imageRequest = new CancellationTokenSource();
        Animation = null;
        VideoPath = null;
        index = next;
        Current = files[index];
        Title = $"{Current.Name} — Image Viewer";
        NeighborIndex = Math.Min(index, 7);
        var neighbors = files.Skip(Math.Max(0, index - 7))
            .Take(Math.Min(files.Length, index + 8) - Math.Max(0, index - 7)).ToArray();
        // Keep existing thumbnail containers and decoded images when advancing one file.
        foreach (var old in Neighbors.Where(item => !neighbors.Contains(item)).ToArray())
            Neighbors.Remove(old);
        for (int i = 0; i < neighbors.Length; i++)
        {
            if (i >= Neighbors.Count || Neighbors[i] != neighbors[i])
                Neighbors.Insert(i, neighbors[i]);
        }
        Image = null;
        if (Current.IsVideo)
        {
            IsBusy = false;
            Status = $"{index + 1} / {files.Length}  •  {Current.Name}  •  Відео";
            VideoPath = Current.Path;
            return;
        }
        IsBusy = true;
        Status = $"Завантаження {Current.Name}…";
        try
        {
            var gif = FolderService.IsGif(Current.Path)
                ? await GifLoader.LoadAsync(Current.Path, request.Token) : null;
            var loaded = gif?.Frames[0] ?? await Loader.LoadAsync(Current.Path, false, request.Token);
            if (request.IsCancellationRequested) return;
            Image = loaded;
            Animation = gif;
            Status = $"{index + 1} / {files.Length}  •  {Current.Name}  •  {loaded.PixelWidth} × {loaded.PixelHeight}";
            if (index + 1 < files.Length && !files[index + 1].IsVideo && !FolderService.IsGif(files[index + 1].Path))
                _ = PrefetchAsync(files[index + 1].Path, request.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
                Status = $"Не вдалося прочитати зображення: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(imageRequest, request)) IsBusy = false;
        }
    }

    private async Task PrefetchAsync(string path, CancellationToken token)
    {
        try { await Loader.LoadAsync(path, false, token); }
        catch (Exception) { /* Prefetch failure must not replace the current image status. */ }
    }

    public void Dispose()
    {
        Animation = null;
        imageRequest?.Cancel();
        folderRequest?.Cancel();
        imageRequest?.Dispose();
        folderRequest?.Dispose();
    }
}
