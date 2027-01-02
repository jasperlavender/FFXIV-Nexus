using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Nexus.Shared;
using Nexus.Shared.Config;
using Nexus.Shared.Security;

namespace Nexus.Plugin;

/// <summary>The plugin's only window: status, pairing and tablets. It opens only when asked for.</summary>
public sealed class NexusWindow : Window
{
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.55f, 1), Wait = new(0.95f, 0.75f, 0.35f, 1), Dim = new(0.65f, 0.68f, 0.72f, 1);
    private readonly LinkSender _link; private readonly TabletHost _host;
    private string? _note, _confirm; private bool _browser;
    // Read at most once a second, off the game's thread, because these touch disk and network settings.
    private long _next; private volatile Facts? _facts; private volatile bool _reading;
    private sealed record Facts(PairedDevice[] Devices, string[] Adapters, string? Adapter, string Firewall, string? Fingerprint);

    public NexusWindow(LinkSender link, TabletHost host) : base("Nexus###nexus-main")
    {
        (_link, _host) = (link, host);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new(420, 260), MaximumSize = new(900, 1200) };
    }

    public override void Draw()
    {
        if (_link.Connected)
        {
            ImGui.TextColored(Good, "Nexus Suite, the Windows program, is running on this PC.");
            ImGui.TextWrapped("It looks after your tablets while it runs, so pairing happens there. If you close it, you can pair from this window instead.");
            ImGui.Spacing();
            if (ImGui.Button("Pair or manage tablets")) Try(OpenApp, "Nexus Suite is opening its settings.");
            if (_note is { } note) ImGui.TextColored(Dim, note);
            ShowCost();
            return;
        }
        if (_host is not { Serving: true, Tabs: { } tabs }) { ImGui.TextColored(Wait, "Starting…"); return; }
        Refresh(tabs);

        var n = tabs.Hub.Count;
        if (tabs.Tablet.Problem is { } problem) { ImGui.PushStyleColor(ImGuiCol.Text, Wait); ImGui.TextWrapped(problem); ImGui.PopStyleColor(); }
        else ImGui.TextColored(Good, n > 0 ? $"Ready. {n} {(n == 1 ? "screen" : "screens")} connected." : "Ready. Waiting for a tablet.");
        if (_facts is { Firewall: "missing" or "off" })
        {
            if (ImGui.Button("Allow through Windows Firewall")) Try(() => AllowFirewall(tabs.Tablet.Port), "Windows asks for approval, then this updates by itself.");
            ImGui.PushStyleColor(ImGuiCol.Text, Dim); ImGui.TextWrapped("Lets devices on your own home network open Nexus. Nothing is opened to the internet."); ImGui.PopStyleColor();
        }

        Title("1. New tablet: open this address on it and follow the steps");
        if (tabs.Tablet.SetupUrl is { } setup)
        {
            ImGui.TextUnformatted(setup); ImGui.SameLine();
            if (ImGui.SmallButton("Copy##setup")) ImGui.SetClipboardText(setup);
            if (_facts?.Fingerprint is { } print && ImGui.IsItemHovered()) ImGui.SetTooltip($"The page shows a certificate fingerprint. It should be:\n{print}");
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            ImGui.TextWrapped("It begins with http, without an s. Use Safari on an iPad and Chrome on Android, on the same Wi-Fi as this PC. The tablet gets this PC's certificate there, so you don't have to send it a file.");
            ImGui.PopStyleColor();
        }
        Title("2. Nexus itself, on the tablet or in a browser on this PC");
        if (tabs.Tablet.Url is { } url)
        {
            ImGui.TextUnformatted(url); ImGui.SameLine();
            if (ImGui.SmallButton("Copy")) ImGui.SetClipboardText(url);
            ImGui.SameLine();
            if (ImGui.SmallButton("Open in browser")) { _browser = true; Try(() => Open(url, ""), null); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens Nexus as a tab in this PC's own browser, for example on a second screen.\nPair it once, like a tablet.");
            if (_browser)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Dim);
                ImGui.TextWrapped("The browser may warn that this address isn't private, because its certificate was made on this PC. For this address, you can choose to go on. Then pair it below, like a tablet.");
                ImGui.PopStyleColor();
            }
        }
        else ImGui.TextColored(Wait, "No home network connection found.");

        Title("3. Pair it");
        if (tabs.Pairing.Active is { } code)
        {
            ImGui.SetWindowFontScale(2); ImGui.TextUnformatted($"{code.Code[..3]} {code.Code[3..]}"); ImGui.SetWindowFontScale(1);
            ImGui.TextColored(Dim, $"Type this on the tablet. Valid for {Math.Max(0, (int)(code.Expires - DateTimeOffset.UtcNow).TotalSeconds)} seconds.");
            if (ImGui.Button("Cancel")) tabs.Pairing.CancelCode();
        }
        else if (ImGui.Button("Pair a tablet")) tabs.Pairing.NewCode();

        Title("Paired tablets");
        if (_facts is not { Devices.Length: > 0 } f) ImGui.TextColored(Dim, "None yet.");
        else foreach (var d in f.Devices)
        {
            ImGui.PushID(d.Id);
            ImGui.TextUnformatted(d.Name); ImGui.SameLine();
            ImGui.TextColored(Dim, tabs.Hub.IsOnline(d.Id) ? "connected" : $"last seen {d.LastSeen.LocalDateTime:g}"); ImGui.SameLine();
            if (ImGui.SmallButton(_confirm == d.Id ? "Press again to remove" : "Remove"))
            {
                if (_confirm == d.Id) { _confirm = null; Task.Run(() => tabs.Pairing.Revoke(d.Id)); _next = 0; } else _confirm = d.Id;
            }
            ImGui.PopID();
        }

        if (ImGui.CollapsingHeader("Network"))
        {
            var now = _facts?.Adapter;
            ImGui.TextWrapped("Nexus picks your home network by itself. Choose another one only if the address above is wrong.");
            if (ImGui.BeginCombo("Adapter", now ?? "Automatic"))
            {
                if (ImGui.Selectable("Automatic", now is null)) Use(tabs, null);
                foreach (var a in _facts?.Adapters ?? []) if (ImGui.Selectable(a, a == now)) Use(tabs, a);
                ImGui.EndCombo();
            }
        }
        if (ImGui.CollapsingHeader("Certificate file"))
        {
            ImGui.TextWrapped("Only needed if the first address doesn't open on your tablet. Copy this file to it and install it as a CA certificate.");
            if (ImGui.SmallButton("Show certificate file")) Try(() => Open("explorer.exe", $"/select,\"{tabs.Certs.PublicCaFile}\""), null);
        }
        ShowCost();
        ImGui.Separator();
        ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        ImGui.TextWrapped(_note ?? "This is the plugin version. The Deck, Audio, Apps and Monitor screens need Nexus Suite, a separate Windows program from github.com/jasperlavender/FFXIV-Nexus. While it runs, it takes over from this plugin.");
        ImGui.PopStyleColor();
    }

    private void ShowCost()
    {
        if (!_link.Active || !ImGui.CollapsingHeader("Effect on the game")) return;
        var (average, worst) = Plugin.Cost.Now;
        ImGui.TextWrapped($"Time used, 10 times a second: {average:0.00} ms on average, {worst:0.00} ms at most.");
    }

    private static void OpenApp()
    {
        using var signal = EventWaitHandle.OpenExisting(new AppPaths().OpenSignal);
        signal.Set();
    }

    private static void Title(string s) { ImGui.Spacing(); ImGui.Separator(); ImGui.TextUnformatted(s); }

    private void Refresh(Companion tabs)
    {
        if (_reading || Environment.TickCount64 < _next) return;
        _reading = true; _next = Environment.TickCount64 + 1000;
        Task.Run(() =>
        {
            try
            {
                var (devices, adapter) = tabs.Config.Read(c => (c.Devices.Select(d => new PairedDevice { Id = d.Id, Name = d.Name, LastSeen = d.LastSeen }).ToArray(), c.Server.Adapter));
                var state = Firewall.Status(tabs.Tablet.Port);
                _facts = new(devices, [.. LanAddress.All().Select(a => a.Info.Adapter)], adapter, state, tabs.Certs.Fingerprint());
                if (state == "ok" && !tabs.Tablet.Reachable && tabs.Tablet.Lan is not null) _ = tabs.Tablet.Restart(false);
            }
            catch (Exception e) { Log.Error("The Nexus window could not refresh", e); }
            finally { _reading = false; }
        });
    }

    private static void Use(Companion tabs, string? adapter) => Task.Run(async () => { tabs.Config.Update(c => c.Server.Adapter = adapter); await tabs.Tablet.Restart(false); });

    private void Try(Action what, string? after)
    {
        _note = after;
        // Windows' approval prompt blocks the caller, which must not be the game.
        Task.Run(() => { try { what(); } catch (Exception e) { Log.Error("A Nexus button failed", e); _note = "That didn't work, or it was declined. Nothing changed."; } });
    }

    private static void Open(string file, string args) { using var _ = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }

    /// <summary>Adds one inbound rule: only this game, only this port, only devices on the same local network.</summary>
    private static void AllowFirewall(int port)
    {
        var exe = Environment.ProcessPath!.Replace("'", "''");
        var script = $"$n='{Firewall.PluginRule}'; Get-NetFirewallRule -DisplayName $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule; "
            + $"New-NetFirewallRule -DisplayName $n -Direction Inbound -Action Allow -Protocol TCP -LocalPort {port} -RemoteAddress LocalSubnet -Program '{exe}' -Profile Any -Description 'Lets your tablet reach the Nexus plugin from your own network only.'";
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using var _ = Process.Start(new ProcessStartInfo(shell, "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
    }
}
