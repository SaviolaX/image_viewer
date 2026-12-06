using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ImageViewer.Services;

public sealed record UpdateRelease(Version Version, string ArchiveName, Uri ArchiveUrl, Uri ChecksumUrl);

public sealed class UpdateService
{
    internal const string Repository = "SaviolaX/image_viewer";
    private static readonly HttpClient Client = CreateClient();
    private readonly HttpClient client;
    public UpdateService() : this(Client) { }
    internal UpdateService(HttpClient client) => this.client = client;

    public static Version CurrentVersion
    {
        get
        {
            var version = typeof(UpdateService).Assembly.GetName().Version!;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
        }
    }

    public static bool CanInstall => OperatingSystem.IsWindows() && Environment.Is64BitProcess
        && string.Equals(Path.GetFileName(Environment.ProcessPath), "ImageViewer.exe", StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll"));

    private static HttpClient CreateClient()
    {
        var result = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        result.DefaultRequestHeaders.UserAgent.ParseAdd("ImageViewer-Updater/1.0");
        return result;
    }

    public async Task<UpdateRelease?> CheckAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new IOException("Реліз недоступний. Репозиторій має бути публічним і містити опублікований реліз.");
        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            throw new IOException("GitHub тимчасово обмежив перевірки. Спробуйте пізніше.");
        response.EnsureSuccessStatusCode();
        return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token), CurrentVersion);
    }

    internal static UpdateRelease? ParseRelease(string json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$") ||
            !Version.TryParse(tag[1..], out var version))
            throw new InvalidDataException("Реліз має невідомий формат версії.");
        if (version <= current) return null;
        string name = $"ImageViewer-{version}-win-x64.zip";
        Uri FindAsset(string expected)
        {
            var matches = root.GetProperty("assets").EnumerateArray()
                .Where(asset => asset.GetProperty("name").GetString() == expected).ToArray();
            if (matches.Length != 1) throw new InvalidDataException($"У релізі немає однозначного файла {expected}.");
            var url = new Uri(matches[0].GetProperty("browser_download_url").GetString()!);
            var expectedUrl = $"https://github.com/{Repository}/releases/download/{tag}/{expected}";
            if (url.AbsoluteUri != expectedUrl) throw new InvalidDataException("Невідома адреса файла оновлення.");
            return url;
        }
        return new UpdateRelease(version, name, FindAsset(name), FindAsset(name + ".sha256"));
    }

    public async Task<string> PrepareAsync(UpdateRelease release, IProgress<int> progress, CancellationToken token)
    {
        string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ImageViewer", "Updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var checksum = await client.GetStringAsync(release.ChecksumUrl, token);
            var match = Regex.Match(checksum.Trim(), @"^([a-fA-F0-9]{64})[ \t]+\*?([^\r\n]+)$");
            if (!match.Success || match.Groups[2].Value != release.ArchiveName)
                throw new InvalidDataException("Некоректний файл SHA256.");
            string archive = Path.Combine(work, release.ArchiveName);
            using (var response = await client.GetAsync(release.ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                long? length = response.Content.Headers.ContentLength;
                const long maximum = 1024L * 1024 * 1024;
                if (length > maximum) throw new InvalidDataException("Архів оновлення завеликий.");
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                byte[] buffer = new byte[81920];
                long total = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    total += count;
                    if (total > maximum) throw new InvalidDataException("Архів оновлення завеликий.");
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    if (length > 0) progress.Report((int)Math.Min(100, total * 100 / length.Value));
                }
            }
            await using (var stream = File.OpenRead(archive))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
                if (!hash.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA256 не збігається. Оновлення не буде встановлено.");
            }
            await Task.Run(() => ExtractArchive(archive, Path.Combine(work, "payload"), token), token);
            return work;
        }
        catch
        {
            DeleteWorkDirectory(work);
            throw;
        }
    }

    internal static void ExtractArchive(string archive, string destination, CancellationToken token)
    {
        Directory.CreateDirectory(destination);
        var prefix = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(archive);
        long size = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            size += entry.Length;
            if (size > 2L * 1024 * 1024 * 1024 || zip.Entries.Count > 20000)
                throw new InvalidDataException("Розпаковане оновлення завелике.");
            var path = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.Contains(':') || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("Архів містить небезпечний шлях.");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                Directory.CreateDirectory(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path);
            }
        }
        foreach (var name in new[] { "ImageViewer.exe", "ImageViewer.dll", "ImageViewer.deps.json",
                     "ImageViewer.runtimeconfig.json", "coreclr.dll" })
            if (!File.Exists(Path.Combine(destination, name)))
                throw new InvalidDataException("Архів не містить повної portable-збірки.");
    }

    public async Task StartInstallerAsync(string work, CancellationToken token)
    {
        if (!CanInstall) throw new IOException("Автооновлення доступне в portable-збірці Windows x64.");
        string script = Path.Combine(work, "apply-update.ps1");
        using (var resource = typeof(UpdateService).Assembly.GetManifestResourceStream("ImageViewer.Services.ApplyUpdate.ps1")!)
        using (var reader = new StreamReader(resource))
            await File.WriteAllTextAsync(script, await reader.ReadToEndAsync(token), new System.Text.UTF8Encoding(true), token);
        string config = Path.Combine(work, "update.json");
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
        {
            Target = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            Work = work,
            ProcessId = Environment.ProcessId,
            NoRestart = false
        }), token);
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = work
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Config", config })
            start.ArgumentList.Add(argument);
        using var helper = Process.Start(start) ?? throw new IOException("Не вдалося запустити помічник оновлення.");
        // Do not close the viewer until the helper has parsed its configuration and can write to the target.
        try
        {
            for (int i = 0; i < 100; i++)
            {
                token.ThrowIfCancellationRequested();
                if (helper.HasExited) throw new IOException($"Помічник оновлення завершився. Журнал: {Path.Combine(work, "update.log")}");
                if (File.Exists(Path.Combine(work, "ready"))) return;
                await Task.Delay(100, token);
            }
            throw new IOException("Помічник оновлення не відповідає.");
        }
        catch
        {
            if (!helper.HasExited) helper.Kill();
            throw;
        }
    }

    public static void DeleteWorkDirectory(string work)
    {
        try { Directory.Delete(work, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
