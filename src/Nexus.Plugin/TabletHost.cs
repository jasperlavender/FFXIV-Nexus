using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Nexus.Protocol;
using Nexus.Shared;
using Nexus.Shared.Config;
using Nexus.Shared.Game;
using Nexus.Shared.Web;

namespace Nexus.Plugin;

/// <summary>Serves the tablet page from inside the game, without the PC screens, while the Nexus app isn't running.</summary>
public sealed class TabletHost(string webRoot, Func<IGameFiles> files) : IStandIn, IAsyncDisposable
{
    private long _lastSeen = -100_000;
    private volatile Companion? _tabs;
    /// <summary>Null until the first time this side serves.</summary>
    public Companion? Tabs => _tabs;
    public bool Serving { get; private set; }

    public async Task Take(HelloMsg hello)
    {
        var tabs = _tabs ??= new Companion(new AppPaths(), webRoot, "Your home network can't connect yet. Press \"Allow through Windows Firewall\" below.",
            () => new SmallServer(), (_, _) => files());
        tabs.Game.Connect(hello);
        await tabs.Tablet.Start();
        Serving = true;
    }

    public async Task Release()
    {
        Serving = false;
        if (_tabs is not { } tabs) return;
        await tabs.Release();
        tabs.Game.Disconnect();
    }

    public bool Wanted
    {
        get
        {
            var now = Environment.TickCount64;
            if (_tabs?.Hub.Count > 0) _lastSeen = now;
            return now - _lastSeen < 60_000; // a tablet that comes straight back finds everything still there
        }
    }

    public void Apply(LinkFrame f) => _tabs?.Game.Apply(f);

    public async ValueTask DisposeAsync() { if (_tabs is { } t) { _tabs = null; await t.DisposeAsync(); } }
}
