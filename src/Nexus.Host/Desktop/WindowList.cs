using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Nexus.Host.Desktop;

public sealed record AppWindow(nint Handle, uint Pid, string Title, string Process, string? ExePath, bool Active);
public sealed record AppInfo(string Id, string Title, string Name, string? Icon, bool Active);

/// <summary>
/// Open windows as Alt+Tab would show them. The tablet gets opaque IDs that only work for windows this
/// class listed, so it can't ask for an arbitrary window handle.
/// </summary>
public sealed partial class WindowList(IconStore icons)
{
    private readonly ConcurrentDictionary<uint, (string Name, string? Path, DateTime Start)> _proc = new();
    private readonly byte[] _salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
    private volatile Dictionary<string, nint> _known = [];

    public List<AppInfo> List()
    {
        var known = new Dictionary<string, nint>();
        var list = new List<AppInfo>();
        foreach (var w in Windows())
        {
            var id = OpaqueId(w);
            known[id] = w.Handle;
            list.Add(new AppInfo(id, w.Title, FriendlyName(w), w.ExePath is null ? null : icons.Register(w.ExePath), w.Active));
        }
        _known = known;
        return list;
    }

    public bool Focus(string id) => _known.TryGetValue(id, out var h) && Foreground.TryActivate(h);

    public AppWindow? FindByProcess(string process) =>
        Windows().FirstOrDefault(w => w.Process.Equals(Normalize(process), StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string process)
    {
        var p = Path.GetFileName(process.Trim());
        return p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p;
    }

    public List<AppWindow> Windows()
    {
        var result = new List<AppWindow>();
        var fg = Foreground.GetForegroundWindow();
        var self = (uint)Environment.ProcessId;
        EnumWindows((h, param) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4) != 0) return true; // 4 = owner
            var ex = GetWindowLongPtr(h, -20);
            if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return true; // tool window
            if (DwmGetWindowAttribute(h, 14, out var cloaked, 4) == 0 && cloaked != 0) return true;
            var len = GetWindowTextLength(h);
            if (len == 0) return true;
            var buf = new char[Math.Min(len, 200) + 1];
            var n = GetWindowText(h, buf, buf.Length);
            _ = Foreground.GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            var (name, path) = ProcessInfo(pid);
            if (name is "TextInputHost" or "ShellExperienceHost") return true;
            var title = new string(buf, 0, n);
            if (name == "explorer" && title == "Program Manager") return true;
            result.Add(new AppWindow(h, pid, title, name, path, h == fg));
            return true;
        }, 0);
        return result;
    }

    public (string Name, string? Path) ProcessInfo(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            DateTime start;
            try { start = p.StartTime; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { start = default; }
            if (_proc.TryGetValue(pid, out var hit) && hit.Start == start) return (hit.Name, hit.Path);
            var info = (p.ProcessName, ExePath(pid), start);
            if (_proc.Count > 500) _proc.Clear();
            _proc[pid] = info;
            return (info.ProcessName, info.Item2);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ("", null); }
    }

    private static string? ExePath(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid); // limited information only
        if (h == 0) return null;
        try
        {
            var buf = new char[1024];
            var n = (uint)buf.Length;
            return QueryFullProcessImageName(h, 0, buf, ref n) ? new string(buf, 0, (int)n) : null;
        }
        finally { CloseHandle(h); }
    }

    public static string FriendlyName(AppWindow w) => FriendlyName(w.Process, w.ExePath);

    private static readonly ConcurrentDictionary<string, string> Friendly = new();
    public static string FriendlyName(string process, string? path)
    {
        if (process.StartsWith("ffxiv", StringComparison.OrdinalIgnoreCase)) return "Final Fantasy XIV";
        return Friendly.GetOrAdd(path ?? process, _ =>
        {
            try
            {
                if (path is not null && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 1 and < 60 } d) return d.Trim();
            }
            catch (FileNotFoundException) { }
            return process.Length == 0 ? "App" : char.ToUpperInvariant(process[0]) + process[1..];
        });
    }

    private string OpaqueId(AppWindow w) => Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(_salt, Encoding.ASCII.GetBytes($"{w.Handle}:{w.Pid}")))[..16];

    private delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, nint l);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint h, uint cmd);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint h, int i);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] private static partial int GetWindowTextLength(nint h);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetWindowText(nint h, [Out] char[] s, int n);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint h, int attr, out int value, int size);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryFullProcessImageName(nint h, uint flags, [Out] char[] s, ref uint n);
}
