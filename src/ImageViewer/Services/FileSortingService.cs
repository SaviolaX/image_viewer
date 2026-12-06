using System.IO;

namespace ImageViewer.Services;

public sealed record FileMove(string Source, string Destination);
public sealed record MoveFailure(string Path, string Message);
public sealed record MoveResult(IReadOnlyList<FileMove> Moved, IReadOnlyList<MoveFailure> Failed);

public sealed class FileSortingService
{
    private List<FileMove> undo = [];
    public bool CanUndo => undo.Count > 0;

    public Task<MoveResult> MoveAsync(IEnumerable<string> paths, string destination)
    {
        var sources = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Task.Run(() =>
        {
            var result = MoveFiles(sources.Select(path => new FileMove(path,
                Path.Combine(destination, Path.GetFileName(path)))));
            if (result.Moved.Count > 0) undo = result.Moved.ToList();
            return result;
        });
    }

    public Task<MoveResult> UndoAsync() => Task.Run(() =>
    {
        var result = MoveFiles(undo.Select(move => new FileMove(move.Destination, move.Source)));
        var restored = result.Moved.Select(move => move.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        undo.RemoveAll(move => restored.Contains(move.Destination));
        return result;
    });

    public static Task<string> CreateFolderAsync(string parent, string name) => Task.Run(() =>
    {
        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
            throw new ArgumentException("Введіть коректну назву папки.");
        var path = Path.Combine(parent, name);
        Directory.CreateDirectory(path);
        return path;
    });

    private static MoveResult MoveFiles(IEnumerable<FileMove> moves)
    {
        var moved = new List<FileMove>();
        var failed = new List<MoveFailure>();
        foreach (var move in moves)
        {
            try
            {
                var source = Path.GetFullPath(move.Source);
                var target = Path.GetFullPath(move.Destination);
                if (string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(target),
                    StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Файл уже в цій папці.");
                if (!Directory.Exists(Path.GetDirectoryName(target)))
                    throw new DirectoryNotFoundException("Папка призначення недоступна.");
                var candidate = target;
                for (int suffix = 1; ; suffix++)
                {
                    try
                    {
                        // Never overwrite, including a collision created after the existence check.
                        File.Move(source, candidate, false);
                        moved.Add(new FileMove(source, candidate));
                        break;
                    }
                    catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
                    {
                        candidate = Path.Combine(Path.GetDirectoryName(target)!,
                            $"{Path.GetFileNameWithoutExtension(target)} ({suffix}){Path.GetExtension(target)}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
            {
                failed.Add(new MoveFailure(move.Source, ex.Message));
            }
        }
        return new MoveResult(moved, failed);
    }
}
