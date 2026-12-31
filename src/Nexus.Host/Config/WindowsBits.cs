using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Nexus.Host.Game;

namespace Nexus.Host.Config;

public sealed record StartProgram(string Name, string Path, string? Args);

/// <summary>Programs in the Start menu, so the user can pick one instead of typing a path.</summary>
public static class StartMenu
{
    private static List<StartProgram>? _cache; private static DateTime _until;

    public static List<StartProgram> Programs()
    {
        if (_cache is not null && DateTime.UtcNow < _until) return _cache;
        List<StartProgram> found = [];
        var t = new Thread(() => found = Scan()); // shortcut reading needs a single-threaded COM thread
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        _until = DateTime.UtcNow.AddMinutes(2);
        return _cache = found;
    }

    private static List<StartProgram> Scan()
    {
        var list = new List<StartProgram>();
        if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return list;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            foreach (var root in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
                foreach (var lnk in Directory.EnumerateFiles(Environment.GetFolderPath(root), "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        dynamic s = shell.CreateShortcut(lnk);
                        string target = s.TargetPath; string args = s.Arguments;
                        if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) list.Add(new(name, target, args.Length == 0 ? null : args));
                    }
                    catch (COMException) { }
                }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
        return [.. list.DistinctBy(p => (p.Name.ToLowerInvariant(), p.Path.ToLowerInvariant())).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }
}

/// <summary>"Start with Windows", for this account only.</summary>
public static class Startup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Nexus Companion";
    public static bool IsOn { get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) is not null; } }
    public static void Set(bool on)
    {
        if (on == IsOn) return;
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --startup"); else k.DeleteValue(Name, false);
    }
}

public static class Diagnostics
{
    /// <summary>A plain-text report. Leaves out pairing codes, tokens, window titles and the Windows user name.</summary>
    public static string Report(ConfigStore config, TabletServer tablet, GameState game, GamePipe pipe, GameData data, Hub hub)
    {
        var user = Environment.UserName;
        var s = new StringBuilder();
        s.AppendLine($"Nexus {NexusInfo.Version} report, {DateTime.Now:yyyy-MM-dd HH:mm}");
        s.AppendLine($"Windows: {Environment.OSVersion.Version}  .NET: {Environment.Version}");
        s.AppendLine($"App memory: {Environment.WorkingSet / 1048576} MB");
        s.AppendLine($"Tablet server: {tablet.Problem ?? "running"}  adapter: {tablet.Lan?.Adapter ?? "none"}  port: {tablet.Port}  firewall: {Firewall.Status(tablet.Port)}");
        s.AppendLine($"Paired devices: {config.Read(c => c.Devices.Count)}  connected screens: {hub.Count}");
        s.AppendLine($"Game plugin: {(game.Connected ? $"connected ({game.Hello?.Source} {game.Hello?.Plugin})" : "not connected")}  logged in: {game.LoggedIn}  zone: {game.Zone?.TerritoryId}/{game.Zone?.MapId}");
        s.AppendLine($"Game link note: {pipe.LastProblem ?? "none"}");
        s.AppendLine($"Game files: {(data.GameFolder() is null ? "not found" : "found")}  note: {data.Problem ?? "none"}");
        s.AppendLine(); s.AppendLine("Recent log:");
        foreach (var l in Log.Tail()) s.AppendLine(l);
        return s.ToString().Replace(user, "(user)", StringComparison.OrdinalIgnoreCase);
    }
}
