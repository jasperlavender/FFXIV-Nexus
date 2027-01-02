namespace Nexus.Shared;

/// <summary>Everything behind the tablet page, put together the same way in the PC app and in the game plugin.</summary>
public sealed class Companion : IAsyncDisposable
{
    public ConfigStore Config { get; }
    public Certificates Certs { get; }
    public Pairing Pairing { get; }
    public GameState Game { get; } = new();
    public GameData Data { get; }
    public Hub Hub { get; }
    public TabletServer Tablet { get; }
    private readonly Activities _activities; private readonly IGameFiles _files;

    /// <param name="pc">The PC controls, or null when only the game part is available.</param>
    /// <param name="taken">Runs each time this side starts serving, after the shared settings were read again.</param>
    public Companion(AppPaths paths, string webRoot, string firewallHelp, Func<ITabletListener> listener, Func<ConfigStore, GameState, IGameFiles> files, Func<ConfigStore, IPcControls>? pc = null, Action<ConfigStore>? taken = null)
    {
        Config = new ConfigStore(paths);
        Pairing = new Pairing(Config);
        Certs = new Certificates(paths);
        _files = files(Config, Game);
        Data = new GameData(paths, _files, Game);
        _activities = new Activities(paths, Game, Data);
        var controls = pc?.Invoke(Config);
        Hub = new Hub(Config, Game, Data, Pairing, _activities, controls);
        var api = new TabletApi(webRoot, Certs, Pairing, Hub, Data, _activities, controls);
        Tablet = new TabletServer(Config, Certs, api, paths, listener, firewallHelp, () => { Config.Reload(); _activities.Reload(); taken?.Invoke(Config); });
    }

    /// <summary>Stops serving and writes everything down, so the other half of Nexus can carry on from there.</summary>
    public async Task Release() { _activities.Save(); await Tablet.Stop(); }

    public async ValueTask DisposeAsync()
    {
        _activities.Save();
        await Tablet.DisposeAsync(); await Hub.DisposeAsync();
        _activities.Dispose(); _files.Dispose();
    }
}
