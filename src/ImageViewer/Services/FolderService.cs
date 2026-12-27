using System.IO;
using System.Runtime.InteropServices;
using ImageViewer.Models;

namespace ImageViewer.Services;

public static class FolderService
{
    private static readonly HashSet<string> Extensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };
    private static readonly HashSet<string> VideoExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mpg", ".mpeg",
            ".3gp", ".3g2", ".mkv", ".webm", ".ts", ".m2ts", ".mts", ".asf"
        };

    public static string OpenFileFilter { get; } = BuildOpenFileFilter();

    private static string BuildOpenFileFilter()
    {
        var images = string.Join(";", Extensions.Select(extension => "*" + extension));
        var videos = string.Join(";", VideoExtensions.Select(extension => "*" + extension));
        return $"Фото та відео|{images};{videos}|Зображення|{images}|Відео|{videos}";
    }

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));
    public static bool IsGif(string path) => string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path)) || IsVideo(path);

    public static ImageEntry[] Read(string file, CancellationToken token)
        => ReadDirectory(Path.GetDirectoryName(file)!, token);

    public static ImageEntry[] ReadDirectory(string directory, CancellationToken token)
    {
        var files = new List<string>();
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            token.ThrowIfCancellationRequested();
            if (IsSupported(path))
                files.Add(path);
        }
        files.Sort(NaturalCompare);
        return files.Select(path => new ImageEntry(path)).ToArray();
    }

    public static int NaturalCompare(string? left, string? right) =>
        StrCmpLogicalW(left ?? "", right ?? "");

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string left, string right);
}
