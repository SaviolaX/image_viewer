using System.IO;
using System.Text.Json;

namespace ImageViewer.Services;

public sealed class ViewerSettings
{
    public string Background { get; set; } = "#202124";
    public bool Checkerboard { get; set; }
    public bool ShowCarousel { get; set; } = true;
    public List<string> SortingFolders { get; set; } = [];
}

public static class SettingsService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ImageViewer", "settings.json");
    private static readonly SemaphoreSlim SaveGate = new(1);

    public static ViewerSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<ViewerSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public static async Task SaveAsync(ViewerSettings settings)
    {
        await SaveGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(settings));
            File.Move(temp, FilePath, overwrite: true);
        }
        finally { SaveGate.Release(); }
    }

    public static Task<string[]> FindMissingFoldersAsync(IEnumerable<string> paths)
    {
        var snapshot = paths.ToArray();
        return Task.Run(() => snapshot.Where(path => !Directory.Exists(path)).ToArray());
    }
}
