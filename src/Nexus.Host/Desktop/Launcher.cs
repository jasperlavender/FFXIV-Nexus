using System.ComponentModel;
using System.Diagnostics;

namespace Nexus.Host.Desktop;

public static class Launcher
{
    private static readonly HashSet<string> Schemes = new(StringComparer.OrdinalIgnoreCase) { "http", "https", "steam", "spotify", "discord", "ms-settings" };

    public static string? ValidateUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && Schemes.Contains(u.Scheme) ? null : "Use a web address, or a steam:, spotify:, discord: or ms-settings: link.";

    public static string? ValidatePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "Choose a program." : !Path.IsPathFullyQualified(path) ? "Use a full path." : path.StartsWith(@"\\") ? "Network paths aren't allowed." : !File.Exists(path) && !Directory.Exists(path) ? "That file doesn't exist." : null;

    public static string? OpenUrl(string? url) => ValidateUrl(url) ?? Start(new ProcessStartInfo(url!) { UseShellExecute = true });

    public static string? Run(string? path, string? args) => ValidatePath(path) ?? Start(new ProcessStartInfo(path!)
    {
        UseShellExecute = true, Arguments = args ?? "", WorkingDirectory = File.Exists(path) ? Path.GetDirectoryName(path)! : "",
    });

    private static string? Start(ProcessStartInfo info)
    {
        try { using var _ = Process.Start(info); return null; }
        catch (Win32Exception e) { return e.NativeErrorCode == 1223 ? "Cancelled on the PC." : "Windows couldn't open it."; }
        catch (InvalidOperationException) { return "Windows couldn't open it."; }
    }
}
