using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Nexus.Shared.Web;

/// <summary>A web server that can carry the tablet page.</summary>
public interface ITabletListener : IAsyncDisposable
{
    /// <summary>Listens on this PC itself and, when given, on the home network. Throws if the port is taken.</summary>
    Task Start(LanInfo? lan, int port, X509Certificate2 cert, TabletApi api);
}

/// <summary>
/// Decides where to listen: the home-network adapter and this PC itself, never every address. Starts again
/// when the PC's address changes. Can be stopped and started, so the plugin and the PC app can take turns.
/// </summary>
public sealed class TabletServer(ConfigStore config, Certificates certs, TabletApi api, AppPaths paths, Func<ITabletListener> make, string firewallHelp, Action taken) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITabletListener? _app;
    private X509Certificate2? _cert;
    private System.Threading.Timer? _recheck;
    private bool _on, _fresh, _busyLogged;
    public LanInfo? Lan { get; private set; }
    public string? Problem { get; private set; }
    /// <summary>True when the home network can connect, not just this PC.</summary>
    public bool Reachable { get; private set; }
    public int Port { get; private set; }
    public bool Running => _app is not null;

    public static string HostName => Dns.GetHostName().ToLowerInvariant();
    public string? Url => Lan is null ? null : $"https://{Lan.Address}:{Port}/";
    /// <summary>The same address without encryption, where a new tablet gets the certificate.</summary>
    public string? SetupUrl => Lan is null ? null : $"http://{Lan.Address}:{Port}";
    public string NameUrl => $"https://{HostName}.local:{Port}/";

    public async Task Start()
    {
        _on = _fresh = true;
        _recheck = new System.Threading.Timer(_ => _ = Restart(false), null, Timeout.Infinite, Timeout.Infinite);
        NetworkChange.NetworkAddressChanged += OnNetwork;
        await Restart(force: true);
    }

    /// <summary>Frees the port, for example because the other half of Nexus takes over.</summary>
    public async Task Stop()
    {
        _on = false;
        NetworkChange.NetworkAddressChanged -= OnNetwork;
        await _gate.WaitAsync();
        try { _recheck?.Dispose(); _recheck = null; await StopApp(); Problem = null; Reachable = false; }
        finally { _gate.Release(); }
    }

    private void OnNetwork(object? s, EventArgs e) => Again(3);
    private void Again(int seconds) { try { _recheck?.Change(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(30)); } catch (ObjectDisposedException) { } }

    public async Task Restart(bool force)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_on) return;
            var next = 30;
            var lan = LanAddress.Pick(config.Read(c => c.Server.Adapter));
            var port = config.Read(c => c.Server.Port);
            // Listening before the firewall rule exists would make Windows show a popup over the game, so until
            // then only this PC can connect (which still allows a tablet on a USB cable).
            var open = lan is not null && (Reachable && Equals(lan, Lan) && port == Port || Firewall.Status(port) is "ok" or "unknown");
            if (!force && _app is not null && Equals(lan, Lan) && port == Port && open == Reachable) return;
            await StopApp();
            Lan = lan; Port = port; Reachable = open;
            try
            {
                _cert = certs.ServerCertificate([HostName, $"{HostName}.local", "localhost"], lan is null ? [IPAddress.Loopback] : [lan.Address, IPAddress.Loopback]);
                api.Hold([$"{HostName}:{port}", $"{HostName}.local:{port}", $"localhost:{port}", $"127.0.0.1:{port}", .. lan is null ? [] : new[] { $"{lan.Address}:{port}" }]);
                _app = make();
                await _app.Start(open ? lan : null, port, _cert, api);
                // Holding the port means the other half of Nexus has stopped, so its last changes are on disk now.
                if (_fresh) { _fresh = false; taken(); }
                api.Open();
                _busyLogged = false;
                Problem = lan is null ? "No home network connection found. The tablet can't connect until there is one." : !open ? firewallHelp : null;
            }
            catch (Exception e) when (e is IOException or SocketException)
            {
                Problem = $"Port {port} is already in use by another program.";
                if (!_busyLogged) Log.Warn($"{Problem} Trying again until it is free.");
                _busyLogged = _fresh = true; next = 2;
                await StopApp();
            }
            // Read by the tablet setup script, so the address never has to be typed.
            if (lan is not null && _app is not null) await File.WriteAllLinesAsync(Path.Combine(paths.Data, "address.txt"), [Url!, NameUrl]);
            if (Problem is null) Log.Info($"Tablet server is listening on {lan!.Adapter}, port {port}.");
            Again(next);
        }
        catch (Exception e) { Problem = "The tablet server couldn't start. See the log."; Log.Error("Tablet server failed to start", e); await StopApp(); Again(30); }
        finally { _gate.Release(); }
    }

    private async Task StopApp()
    {
        if (_app is null) return;
        await _app.DisposeAsync();
        _app = null; _cert?.Dispose(); _cert = null;
    }

    public async ValueTask DisposeAsync() => await Stop();
}
