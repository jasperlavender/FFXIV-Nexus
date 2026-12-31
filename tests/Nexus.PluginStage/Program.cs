// Plays the game's part for tests: takes frames from the simulator and hands them to the real plugin parts.
// Commands on standard input: "code" prints a pairing code, "state" prints one line of JSON, "quit" ends it.
using System.IO.Pipes;
using System.Text.Json;
using Nexus.Plugin;
using Nexus.Protocol;
using Nexus.Shared.Config;
using Nexus.Host.Game;
using Nexus.Shared.Game;

Log.Sink = (level, line) => Console.Error.WriteLine($"{level} {line}");
Firewall.RuleName = Firewall.PluginRule;
var paths = new AppPaths();
var host = new TabletHost(Path.Combine(AppContext.BaseDirectory, "wwwroot"), () => new InstalledGame(new ConfigStore(paths), null));
var link = new LinkSender(() => new HelloMsg(GameLink.Version, NexusInfo.Version, LinkSource.Simulator, null, "English"), host, e => Console.Error.WriteLine($"FAILED {e}"));

var last = new Dictionary<string, LinkFrame>(); var gate = new Lock(); var sent = 0L;
_ = Task.Run(async () =>
{
    while (true)
    {
        await using var pipe = new NamedPipeServerStream(Environment.GetEnvironmentVariable("NEXUS_SIM_PIPE") ?? "nexus-sim-test", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await pipe.WaitForConnectionAsync();
        using var r = new StreamReader(pipe);
        while (await r.ReadLineAsync() is { } line)
        {
            if (JsonSerializer.Deserialize<LinkFrame>(line, GameLink.Json) is not { } f || f.T is "hello" or "ping") continue;
            lock (gate) last[f.Social is { } s ? $"social:{s.Kind}:{s.Index}" : f.T] = f;
            if (link.Active) { link.Send(f); sent++; }
        }
    }
});
_ = Task.Run(async () =>
{
    for (var seen = 0; ; await Task.Delay(50))
    {
        if (!link.Active || link.Generation == seen) continue;
        seen = link.Generation;
        lock (gate) foreach (var f in last.Values) link.Send(f);
    }
});

while (Console.ReadLine() is { } command && command != "quit")
    Console.WriteLine(command == "code" ? host.Tabs?.Pairing.NewCode().Code : JsonSerializer.Serialize(new
    {
        serving = host.Serving, link.Connected, link.Active, link.Generation, sent, problem = host.Tabs?.Tablet.Problem, screens = host.Tabs?.Hub.Count, zone = host.Tabs?.Game.Zone?.Name,
    }, JsonSerializerOptions.Web));
link.Dispose();
await host.DisposeAsync();
