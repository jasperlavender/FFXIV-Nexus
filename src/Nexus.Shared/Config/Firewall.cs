using System.Runtime.InteropServices;

namespace Nexus.Shared.Config;

public static class Firewall
{
    public const string SuiteRule = "Nexus Companion (tablet)";
    public const string PluginRule = "Nexus Companion (FFXIV plugin)";
    /// <summary>Each program that serves the tablet has its own rule, because a rule names one program.</summary>
    public static string RuleName { get; set; } = SuiteRule;

    /// <summary>ok, missing, off or unknown. Reading rules doesn't need administrator rights.</summary>
    public static string Status(int port)
    {
        lock (Gate)
        {
            if (_port == port && DateTime.UtcNow < _until) return _last;
            (_port, _until) = (port, DateTime.UtcNow.AddSeconds(10));
            return _last = Check(port);
        }
    }

    private static readonly Lock Gate = new();
    private static string _last = "unknown"; private static int _port; private static DateTime _until;

    private static string Check(int port)
    {
        try
        {
            if (Type.GetTypeFromProgID("HNetCfg.FwPolicy2") is not { } t) return "unknown";
            dynamic policy = Activator.CreateInstance(t)!;
            try
            {
                dynamic rule = policy.Rules.Item(RuleName);
                var mine = (string)rule.LocalPorts == port.ToString() && string.Equals((string)rule.ApplicationName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
                return !mine ? "missing" : (bool)rule.Enabled ? "ok" : "off";
            }
            finally { Marshal.FinalReleaseComObject(policy); }
        }
        catch (FileNotFoundException) { return "missing"; }
        catch (COMException) { return "missing"; }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return "unknown"; }
    }
}
