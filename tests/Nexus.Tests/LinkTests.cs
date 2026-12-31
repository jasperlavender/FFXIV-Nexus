using Nexus.Host.Game;
using Nexus.Plugin;
using Nexus.Protocol;

namespace Nexus.Tests;

/// <summary>The plugin's real sender talking to the app's real receiver.</summary>
public class LinkTests
{
    private static async Task Until(Func<bool> f, string what)
    {
        for (var i = 0; i < 120; i++) { if (f()) return; await Task.Delay(100); }
        Assert.Fail("timed out: " + what);
    }

    [Fact]
    public async Task Plugin_sender_reaches_the_app_and_survives_restarts()
    {
        Environment.SetEnvironmentVariable("NEXUS_PIPE", $"nexus-test-{Environment.ProcessId}");
        using var t = new TempData();
        var cfg = new ConfigStore(t.Paths);
        using var sender = new LinkSender(() => new HelloMsg(GameLink.Version, "1.0.0", LinkSource.Game, null, "English"));
        Assert.False(sender.Connected); // the app isn't running yet, and that must be harmless

        var g = new GameState();
        await using (var pipe = new GamePipe(g, cfg))
        {
            pipe.Start();
            await Until(() => sender.Connected && g.Connected, "first connection");
            Assert.Equal(1, sender.Generation);
            sender.Send(new LinkFrame("session", Session: new(true)));
            sender.Send(new LinkFrame("zone", Zone: new(814, 492, "n4f2/00", 100, 0, 0, "Kholusia", null, "Norvrandt", 0)));
            for (var i = 0; i < 500; i++) sender.Send(new LinkFrame("pos", Pos: new(i, 0, 0, 0)));
            await Until(() => g.Pos?.X == 499, "the newest position");
            Assert.Equal("Kholusia", g.Zone!.Name);
        }
        await Until(() => !sender.Connected, "noticing the app closed");
        Assert.False(g.Connected);

        var g2 = new GameState();
        await using var again = new GamePipe(g2, cfg);
        again.Start();
        await Until(() => sender.Connected && g2.Connected, "second connection");
        Assert.Equal(2, sender.Generation);
    }
}
