using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Nexus.Host.Desktop;

/// <summary>
/// Updates Nexus Suite, only when the user presses the button. It downloads the release from this project's own GitHub
/// page, checks it against the published checksum, and lets the normal installer do the rest. That one keeps settings,
/// tablets and certificates, and puts the old version back if the new one doesn't start.
/// </summary>
public sealed class Updater
{
    private const string Releases = "https://github.com/jasperlavender/FFXIV-Nexus/releases/download";
    private const long MaxZip = 400_000_000, MaxFiles = 1_500_000_000;
    private readonly AppPaths _paths; private readonly string _installed; private readonly string[] _extra; private readonly HttpMessageHandler? _handler;
    private readonly Lock _gate = new();
    private bool _busy;
    private string Folder => Path.Combine(_paths.Data, "update");
    private string Wanted => Path.Combine(Folder, "wanted.txt");
    private string InstallLog => Path.Combine(Folder, "install.log");

    public sealed record Progress(string Phase, int Percent = 0, string? Problem = null);
    /// <summary>"idle", "download", "install" or "failed".</summary>
    public Progress Now { get; private set; } = new("idle");
    /// <summary>How the last update ended, told once after it: the version and whether it is the one running now.</summary>
    public (string Version, bool Ok)? Last { get; }

    public Updater(AppPaths paths) : this(paths, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Nexus"), [], null) { }

    /// <summary>For tests: another place to install to, extra installer options and a stand-in for the network.</summary>
    internal Updater(AppPaths paths, string installed, string[] extra, HttpMessageHandler? handler)
    {
        (_paths, _installed, _extra, _handler) = (paths, installed, extra, handler);
        try
        {
            if (!File.Exists(Wanted)) return;
            var v = File.ReadAllText(Wanted).Trim();
            Last = (v, v == NexusInfo.Version);
            if (Last is { Ok: true }) Log.Info($"Updated to {v}."); else Log.Warn($"The update to {v} didn't work, so this is still {NexusInfo.Version}.{Said()}");
            File.Delete(Wanted);
            // The installer may still be finishing, so its files are removed a little later.
            _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => { lock (_gate) if (!_busy) try { Clear(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }, TaskScheduler.Default);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"The last update's result couldn't be read: {e.Message}"); }
    }

    /// <summary>Only the installed copy can be replaced, not one that was started from some other folder.</summary>
    public bool Possible => string.Equals(Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'), Path.Combine(_installed, "app"), StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(_installed, "setup", "install.ps1"));

    public bool Start(string version)
    {
        lock (_gate) { if (_busy) return false; _busy = true; }
        Now = new("download");
        _ = Task.Run(async () =>
        {
            try { await Run(version); }
            catch (Exception e)
            {
                Log.Error($"The update to {version} failed before anything was changed", e);
                Now = new("failed", 0, e is UpdateException ? e.Message : e is HttpRequestException or TaskCanceledException ? "The download didn't finish. Check the internet connection and try again." : "The update couldn't be prepared. The log has the details.");
                try { Clear(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                lock (_gate) _busy = false;
            }
        });
        return true;
    }

    private sealed class UpdateException(string message) : Exception(message);

    internal async Task Run(string version)
    {
        if (!Version.TryParse(version, out var v) || v.Build < 0 || v.ToString(3) != version) throw new UpdateException("That version number isn't valid.");
        Clear(); Directory.CreateDirectory(Folder);
        var name = $"Nexus-Suite-{version}.zip"; var zip = Path.Combine(Folder, name);
        using var http = _handler is null ? new HttpClient() : new HttpClient(_handler, false);
        http.Timeout = TimeSpan.FromMinutes(20); http.DefaultRequestHeaders.UserAgent.ParseAdd("Nexus");

        var sums = await http.GetStringAsync($"{Releases}/v{version}/SHA256SUMS.txt");
        var want = sums.Split('\n').Select(l => l.Trim().Split("  ", 2)).FirstOrDefault(p => p.Length == 2 && p[1] == name)?[0];
        if (want is not { Length: 64 }) throw new UpdateException("This release has no checksum for the download, so it wasn't installed.");

        using (var r = await http.GetAsync($"{Releases}/v{version}/{name}", HttpCompletionOption.ResponseHeadersRead))
        {
            r.EnsureSuccessStatusCode();
            var size = r.Content.Headers.ContentLength ?? 0;
            await using var from = await r.Content.ReadAsStreamAsync(); await using var to = File.Create(zip);
            var buf = new byte[128 * 1024]; long done = 0;
            while (true)
            {
                // A download that stops moving fails instead of waiting for the whole time limit.
                using var still = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var n = await from.ReadAsync(buf, still.Token);
                if (n == 0) break;
                if ((done += n) > MaxZip) throw new UpdateException("The download is larger than it should be, so it wasn't installed.");
                await to.WriteAsync(buf.AsMemory(0, n));
                if (size > 0) Now = new("download", (int)Math.Min(100, done * 100 / size));
            }
        }
        string got;
        await using (var f = File.OpenRead(zip)) got = Convert.ToHexString(await SHA256.HashDataAsync(f));
        if (!got.Equals(want, StringComparison.OrdinalIgnoreCase)) throw new UpdateException("The download doesn't match its published checksum, so it wasn't installed.");

        Now = new("install", 100);
        var files = Path.Combine(Folder, "files");
        using (var z = ZipFile.OpenRead(zip)) if (z.Entries.Sum(e => e.Length) > MaxFiles) throw new UpdateException("The download is larger than it should be, so it wasn't installed.");
        ZipFile.ExtractToDirectory(zip, files);
        File.Delete(zip);
        var script = Path.Combine(files, "Nexus", "setup", "install.ps1");
        if (!File.Exists(script)) throw new UpdateException("The download has no installer in it, so nothing was changed.");
        Log.Info($"Installing {version}. Nexus restarts by itself.");
        File.WriteAllText(Wanted, version);
        using var installer = Launch(script);
        // The installer closes this copy, so getting any further means that it stopped before that.
        using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3))) try { await installer.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { }
        File.Delete(Wanted);
        Log.Warn($"The installer didn't finish.{Said()}");
        throw new UpdateException("The installer couldn't finish, so nothing was changed. Diagnostics has the details.");
    }

    private string Said()
    {
        try { return File.Exists(InstallLog) ? " It said: " + string.Join(" | ", File.ReadLines(InstallLog).Where(l => l.Trim().Length > 0).TakeLast(6)) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private Process Launch(string script)
    {
        static string Q(string s) => $"'{s.Replace("'", "''")}'";
        var options = string.Concat(_extra.Select(o => " " + (o.StartsWith('-') ? o : Q(o))));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"try {{ & {Q(script)}{options} *>&1 | Out-File -Encoding utf8 {Q(InstallLog)} }} catch {{ \"Stopped: $_\" | Out-File -Encoding utf8 -Append {Q(InstallLog)}; exit 1 }}" }) start.ArgumentList.Add(a);
        return Process.Start(start) ?? throw new UpdateException("Windows didn't start the installer.");
    }

    private void Clear() { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
}
