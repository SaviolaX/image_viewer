using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ImageViewer.Services;

namespace ImageViewer.Tests;

internal static class UpdateTests
{
    public static void Run(string directory)
    {
        const string name = "ImageViewer-0.2.0-win-x64.zip";
        string Release(string tag = "v0.2.0", bool prerelease = false, bool checksum = true, string? url = null) =>
            JsonSerializer.Serialize(new
            {
                tag_name = tag, draft = false, prerelease,
                assets = (checksum ? new[] { name, name + ".sha256" } : new[] { name })
                    .Select(asset => new { name = asset, browser_download_url = url ??
                        $"https://github.com/{UpdateService.Repository}/releases/download/{tag}/{asset}" })
            });
        Check(UpdateService.ParseRelease(Release(), new Version(0, 1, 0))?.Version == new Version(0, 2, 0),
            "Updater finds newer stable portable release");
        Check(UpdateService.ParseRelease(Release(), new Version(0, 2, 0)) is null &&
            UpdateService.ParseRelease(Release(), new Version(0, 3, 0)) is null &&
            UpdateService.ParseRelease(Release(prerelease: true), new Version(0, 1, 0)) is null,
            "Updater rejects equal versions, downgrades and prereleases");
        Reject(() => UpdateService.ParseRelease(Release(checksum: false), new Version(0, 1, 0)),
            "Release without checksum is rejected");
        Reject(() => UpdateService.ParseRelease(Release(tag: "v2-preview"), new Version(0, 1, 0)),
            "Malformed release version is rejected");
        Reject(() => UpdateService.ParseRelease(Release(url: "https://example.org/update.zip"), new Version(0, 1, 0)),
            "Assets outside the configured release are rejected");
        var archive = Archive(new Dictionary<string, string>
        {
            ["ImageViewer.exe"] = "exe", ["ImageViewer.dll"] = "dll",
            ["ImageViewer.deps.json"] = "{}", ["ImageViewer.runtimeconfig.json"] = "{}",
            ["coreclr.dll"] = "runtime", ["uk/nested.dll"] = "nested"
        });
        var release = UpdateService.ParseRelease(Release(), new Version(0, 1, 0))!;
        var handler = new DownloadHandler(archive, $"{Convert.ToHexString(SHA256.HashData(archive))}  {name}");
        using var client = new HttpClient(handler);
        var service = new UpdateService(client);
        var progress = new Progress<int>();
        var work = service.PrepareAsync(release, progress, CancellationToken.None).GetAwaiter().GetResult();
        Check(File.ReadAllText(Path.Combine(work, "payload", "uk", "nested.dll")) == "nested",
            "Verified update downloads and extracts nested files");
        UpdateService.DeleteWorkDirectory(work);
        handler.Checksum = $"{new string('0', 64)}  {name}";
        Reject(() => service.PrepareAsync(release, progress, CancellationToken.None).GetAwaiter().GetResult(),
            "Checksum mismatch prevents preparation");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try
            {
                service.PrepareAsync(release, progress, canceled.Token).GetAwaiter().GetResult();
                throw new Exception("Canceled update completed");
            }
            catch (OperationCanceledException) { Check(true, "Canceled update does not proceed to installation"); }
        }
        string unsafeZip = Path.Combine(directory, "unsafe.zip");
        File.WriteAllBytes(unsafeZip, Archive(new() { ["../escaped.txt"] = "escape" }));
        Reject(() => UpdateService.ExtractArchive(unsafeZip, Path.Combine(directory, "unsafe"), CancellationToken.None),
            "Archive traversal cannot escape staging");
        Check(!File.Exists(Path.Combine(directory, "escaped.txt")), "Traversal writes no outside file");
        string incompleteZip = Path.Combine(directory, "incomplete.zip");
        File.WriteAllBytes(incompleteZip, Archive(new() { ["ImageViewer.exe"] = "incomplete" }));
        Reject(() => UpdateService.ExtractArchive(incompleteZip, Path.Combine(directory, "incomplete"), CancellationToken.None),
            "Incomplete portable package is rejected");
        CheckInstaller(directory, false);
        CheckInstaller(directory, true);
    }

    private static void CheckInstaller(string root, bool locked)
    {
        string directory = Path.Combine(root, locked ? "rollback" : "install");
        string target = Path.Combine(directory, "app with spaces '");
        string work = Path.Combine(directory, "work");
        string payload = Path.Combine(work, "payload");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(target, "ImageViewer.exe"), "old executable");
        File.WriteAllText(Path.Combine(target, "user-file.txt"), "preserve me");
        File.WriteAllText(Path.Combine(target, "z-locked.dll"), "old library");
        File.WriteAllText(Path.Combine(payload, "ImageViewer.exe"), "new executable");
        File.WriteAllText(Path.Combine(payload, "a-new.dll"), "new library");
        File.WriteAllText(Path.Combine(payload, "z-locked.dll"), "new library");
        string script = Path.Combine(work, "apply.ps1");
        using (var stream = typeof(UpdateService).Assembly.GetManifestResourceStream("ImageViewer.Services.ApplyUpdate.ps1")!)
        using (var reader = new StreamReader(stream))
            File.WriteAllText(script, reader.ReadToEnd(), new UTF8Encoding(true));
        string config = Path.Combine(work, "update.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new { Target = target, Work = work, ProcessId = 0, NoRestart = true }));
        using var fileLock = locked ? File.Open(Path.Combine(target, "z-locked.dll"), FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Config", config })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(30000)) { process.Kill(); throw new Exception("Installer test timed out"); }
        Check(process.ExitCode == (locked ? 1 : 0), locked ? "Locked update fails cleanly" : "Installer succeeds with quoted and spaced paths");
        Check(File.ReadAllText(Path.Combine(target, "ImageViewer.exe")) == (locked ? "old executable" : "new executable"),
            locked ? "Failed install restores previously replaced executable" : "Installer replaces executable");
        Check(File.Exists(Path.Combine(target, "a-new.dll")) != locked,
            locked ? "Rollback removes newly introduced files" : "Installer adds new files");
        Check(File.ReadAllText(Path.Combine(target, "user-file.txt")) == "preserve me",
            "Updater preserves unrelated files");
        if (locked) Check(File.Exists(Path.Combine(work, "update.log")), "Failed update retains recovery log and backup");
    }

    private static byte[] Archive(Dictionary<string, string> files)
    {
        using var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true))
            foreach (var (path, text) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
        return result.ToArray();
    }

    private sealed class DownloadHandler(byte[] archive, string checksum) : HttpMessageHandler
    {
        public string Checksum { get; set; } = checksum;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith(".sha256")
                    ? new StringContent(Checksum) : new ByteArrayContent(archive)
            });
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, message); return; }
        throw new Exception(message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
