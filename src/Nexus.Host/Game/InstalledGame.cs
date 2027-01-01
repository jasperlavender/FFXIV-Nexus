using System.Text.Json;
using Lumina;
using Lumina.Data;
using Microsoft.Win32;

namespace Nexus.Host.Game;

/// <summary>
/// Finds the installed game and opens its files. Holding the game's file index open costs about 400 MB, so it is
/// opened on demand and let go soon after.
/// </summary>
public sealed class InstalledGame : IGameFiles
{
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(20);
    private readonly ConfigStore _config; private readonly GameState? _state;
    private readonly Lock _gate = new();
    private readonly System.Threading.Timer _closer;
    private Lumina.GameData? _lumina; private string? _for; private long _lastUse;

    public InstalledGame(ConfigStore config, GameState? state)
    {
        (_config, _state) = (config, state);
        _closer = new System.Threading.Timer(_ => CloseIfIdle(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public string Missing => "FFXIV wasn't found on this PC. Set its folder in Nexus settings.";

    public string? Folder()
    {
        foreach (var c in Candidates())
            if (!string.IsNullOrWhiteSpace(c) && Shared.Game.GameData.Resolve(c) is { } ok) return ok;
        return null;
    }

    private IEnumerable<string?> Candidates()
    {
        yield return _config.Read(c => c.GamePath);
        yield return _state?.Hello?.GamePath;
        yield return LauncherPath();
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (steam is null) yield break;
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        foreach (var line in File.ReadLines(vdf))
        {
            var parts = line.Split('"');
            if (parts.Length >= 5 && parts[1] == "path") yield return Path.Combine(parts[3].Replace(@"\\", @"\"), "steamapps", "common", "FINAL FANTASY XIV Online");
        }
    }

    private static string? LauncherPath()
    {
        var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "launcherConfigV3.json");
        try
        {
            if (!File.Exists(f)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            return doc.RootElement.TryGetProperty("GamePath", out var p) ? p.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    public Lumina.GameData Open(string folder)
    {
        lock (_gate)
        {
            _lastUse = Environment.TickCount64;
            _closer.Change(Linger + TimeSpan.FromSeconds(1), Linger); // a little later, or the check could come a moment too early
            if (_for != folder) { _lumina = null; _for = folder; }
            return _lumina ??= new Lumina.GameData(Path.Combine(folder, "sqpack"), new LuminaOptions { DefaultExcelLanguage = Language.English, CacheFileResources = false, PanicOnSheetChecksumMismatch = true, LoadMultithreaded = true });
        }
    }

    private void CloseIfIdle()
    {
        lock (_gate)
        {
            if (_lumina is null || Environment.TickCount64 - _lastUse < Linger.TotalMilliseconds) return;
            _lumina = null;
            _closer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }

    public void Dispose() => _closer.Dispose();
}
