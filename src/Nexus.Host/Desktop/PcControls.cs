using System.Text.Json;
using Nexus.Host.Monitor;

namespace Nexus.Host.Desktop;

/// <summary>Deck, sound, apps and monitoring for the tablet. The tablet sends IDs only; what they do is looked up here.</summary>
public sealed class PcControls(Deck deck, WindowList windows, AudioService audio, HardwareMonitor hw, IconStore icons) : IPcControls
{
    private AudioState? _lastAudio;

    public async Task<object?> Build(string topic) => topic switch
    {
        "deck" => new { t = "deck", deck = deck.Public() },
        "tiles" => new { t = "tiles", on = deck.States(deck.NeedsAudio() ? _lastAudio = await audio.Snapshot() : null) },
        "audio" => new { t = "audio", state = _lastAudio = await audio.Snapshot() },
        "apps" => new { t = "apps", list = windows.List() },
        "monitor" => new { t = "monitor", s = hw.Sample() },
        _ => null,
    };

    public async Task<(bool Known, ActResult? Result)> Handle(string kind, JsonElement m)
    {
        switch (kind)
        {
            case "act": return (true, await deck.Run(Hub.Text(m, "id")));
            case "focus": return (true, windows.Focus(Hub.Text(m, "id")) ? new(true) : new(false, "Windows wouldn't switch. The app may have closed or be running as administrator."));
            case "volume":
                var level = m.TryGetProperty("v", out var v) ? v.GetInt32() : (int?)null;
                var mute = m.TryGetProperty("mute", out var mu) ? mu.GetBoolean() : (bool?)null;
                var id = Hub.Text(m, "id");
                var ok = id == "master" ? await audio.SetMaster(level, mute) : id == "mic" ? await audio.ToggleMic() : await audio.SetApp(id, level, mute);
                return (true, ok ? null : new(false, "That app isn't playing sound any more."));
            case "output": return (true, await audio.SetOutput(Hub.Text(m, "id")) ? new(true) : new(false, "That output isn't available."));
            default: return (false, null);
        }
    }

    public byte[]? Icon(string id) => icons.Png(id);
}
