using Nexus.Host.Config;

namespace Nexus.Host.Desktop;

/// <summary>Runs tiles. Callers pass a tile ID only; what it does is looked up in the PC's own settings.</summary>
public sealed class Deck(ConfigStore config, WindowList windows, AudioService audio, IconStore icons)
{
    public static readonly string[] Types = ["none", "app", "focus", "url", "hotkey", "media", "volup", "voldown", "mute", "mic", "muteapp", "output", "view", "page"];

    public DeckTile? Find(string id) => config.Read(c => c.Pages.SelectMany(p => p.Tiles).FirstOrDefault(t => t.Id == id));

    public async Task<ActResult> Run(string tileId)
    {
        if (Find(tileId) is not { } tile) return new(false, "That button no longer exists.");
        return await Run(tile.Action);
    }

    public async Task<ActResult> Run(DeckAction a)
    {
        switch (a.Type)
        {
            case "app":
                var process = string.IsNullOrWhiteSpace(a.Process) ? WindowList.Normalize(a.Path ?? "") : a.Process;
                if (process.Length > 0 && windows.FindByProcess(process) is { } open) return Focus(open);
                return Launcher.Run(a.Path, a.Args) is { } e ? new(false, e) : new(true, "Starting…");
            case "focus":
                return windows.FindByProcess(a.Process ?? "") is { } w ? Focus(w) : new(false, "Not running.");
            case "url":
                return Launcher.OpenUrl(a.Url) is { } u ? new(false, u) : new(true);
            case "hotkey":
                if (Hotkeys.Validate(a.Keys) is { } bad) return new(false, bad);
                if (!a.AllowInGame && GameInFront()) return new(false, "Held back: FFXIV is in front.");
                return Hotkeys.Press(a.Keys!) ? new(true) : new(false, "Windows blocked the shortcut. The app in front may be running as administrator.");
            case "media": return Hotkeys.PressMedia(a.Media ?? "") ? new(true) : new(false, "Windows blocked the media key.");
            case "volup": return Did(await audio.StepMaster(5));
            case "voldown": return Did(await audio.StepMaster(-5));
            case "mute": return Did(await audio.ToggleMaster());
            case "mic": return await audio.ToggleMic() ? new(true) : new(false, "No microphone found.");
            case "muteapp": return await audio.ToggleApp((a.Process ?? "").ToLowerInvariant()) ? new(true) : new(false, "That app isn't playing sound.");
            case "output": return await audio.SetOutput(a.DeviceId ?? "") ? new(true) : new(false, "That output isn't available.");
            default: return new(false, "This button has nothing to do yet.");
        }
    }

    public bool GameInFront()
    {
        var pid = Foreground.CurrentProcess();
        return pid != 0 && windows.ProcessInfo(pid).Name.StartsWith("ffxiv", StringComparison.OrdinalIgnoreCase);
    }

    private static ActResult Focus(AppWindow w) => Foreground.TryActivate(w.Handle)
        ? new(true) : new(false, "Windows wouldn't switch. The app may be running as administrator.");

    private static ActResult Did(bool ok) => ok ? new(true) : new(false, "No sound output found.");

    /// <summary>What the tablet needs to draw the buttons. Paths, arguments and key combinations stay on the PC.</summary>
    public object Public() => config.Read(c => new
    {
        pages = c.Pages.Select(p => new
        {
            p.Id, p.Name,
            tiles = p.Tiles.Select(t => new
            {
                t.Id, t.Label, t.Icon, t.Color, kind = t.Action.Type,
                app = t.Icon is null && IconFile(t.Action) is { } f ? icons.Register(f) : null,
                view = t.Action.Type == "view" ? t.Action.View : null,
                page = t.Action.Type == "page" ? t.Action.PageId : null,
            }).ToArray(),
        }).ToArray(),
    });

    private string? IconFile(DeckAction a) => a.Path ?? (a.Type is "focus" or "muteapp" && a.Process is { } p ? windows.FindByProcess(p)?.ExePath : null);

    public bool NeedsAudio() => config.Read(c => c.Pages.Any(p => p.Tiles.Any(t => t.Action.Type is "mute" or "mic" or "muteapp" or "output")));
    public bool NeedsWindows() => config.Read(c => c.Pages.Any(p => p.Tiles.Any(t => t.Action.Type is "app" or "focus")));

    /// <summary>Lit state per tile: 1 = running or available, 2 = active (in front, muted, or selected).</summary>
    public Dictionary<string, int> States(AudioState? a)
    {
        var open = NeedsWindows() ? windows.Windows() : [];
        var by = open.GroupBy(w => w.Process, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Any(w => w.Active) ? 2 : 1, StringComparer.OrdinalIgnoreCase);
        return config.Read(c => c.Pages.SelectMany(p => p.Tiles).Select(t => (t.Id, S: t.Action.Type switch
        {
            "app" or "focus" => by.GetValueOrDefault(WindowList.Normalize(string.IsNullOrWhiteSpace(t.Action.Process) ? t.Action.Path ?? "" : t.Action.Process)),
            "mute" => a?.Master?.Muted == true ? 2 : 0,
            "mic" => a?.MicMuted == true ? 2 : 0,
            "muteapp" => a?.Apps.Find(x => x.Id.Equals(t.Action.Process, StringComparison.OrdinalIgnoreCase)) is { } s ? s.Muted ? 2 : 1 : 0,
            "output" => a?.Outputs.Find(o => o.Id == t.Action.DeviceId)?.Current == true ? 2 : 0,
            _ => 0,
        })).Where(x => x.S != 0).ToDictionary(x => x.Id, x => x.S));
    }

    /// <summary>Checks a whole deck sent by the settings page. Returns the first problem, or null.</summary>
    public static string? Validate(List<DeckPage> pages)
    {
        if (pages.Count > 12) return "Use at most 12 pages.";
        var ids = new HashSet<string>();
        foreach (var p in pages)
        {
            if (!IdOk(p.Id) || !ids.Add(p.Id)) return "Two pages share an ID.";
            if (p.Name.Length is 0 or > 30) return "Page names need 1 to 30 characters.";
            if (p.Tiles.Count > 40) return $"\"{p.Name}\" has more than 40 buttons.";
            foreach (var t in p.Tiles)
            {
                if (!IdOk(t.Id) || !ids.Add(t.Id)) return "Two buttons share an ID.";
                if (t.Label.Length > 40) return $"\"{t.Label[..20]}…\" has a label over 40 characters.";
                if (t.Icon is { } i && !i.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')) return "Unknown symbol.";
                if (t.Color is { } col && !System.Text.RegularExpressions.Regex.IsMatch(col, "^#[0-9a-fA-F]{6}$")) return "Unknown color.";
                var a = t.Action;
                var problem = a.Type switch
                {
                    "app" => Launcher.ValidatePath(a.Path),
                    "url" => Launcher.ValidateUrl(a.Url),
                    "hotkey" => Hotkeys.Validate(a.Keys),
                    "focus" or "muteapp" => string.IsNullOrWhiteSpace(a.Process) ? "Choose an app." : null,
                    "media" => a.Media is "playpause" or "next" or "prev" or "stop" ? null : "Choose a media key.",
                    "output" => string.IsNullOrEmpty(a.DeviceId) ? "Choose an output." : null,
                    "view" => LayoutRules.Views.Contains(a.View) ? null : "Choose a screen.",
                    "page" => pages.Exists(x => x.Id == a.PageId) ? null : "Choose a page.",
                    _ => Types.Contains(a.Type) ? null : "Unknown button type.",
                };
                if (problem is not null) return $"{(t.Label.Length > 0 ? t.Label : "A button")}: {problem}";
            }
        }
        return null;
    }

    private static bool IdOk(string id) => id.Length is > 0 and <= 40 && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>First-run deck, using only programs that are really installed.</summary>
    public static List<DeckPage> Defaults()
    {
        static DeckTile T(string label, string? icon, DeckAction a, string? color = null) => new() { Label = label, Icon = icon, Action = a, Color = color };
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var main = new DeckPage { Name = "Main" };
        void App(string label, string process, string? args, params string[] paths)
        {
            if (paths.FirstOrDefault(File.Exists) is { } p) main.Tiles.Add(T(label, null, new DeckAction { Type = "app", Path = p, Args = args, Process = process }));
        }
        App("FFXIV", "ffxiv_dx11", null, Path.Combine(local, "XIVLauncher", "XIVLauncher.exe"));
        App("Steam", "steamwebhelper", null, Path.Combine(x86, "Steam", "steam.exe"));
        App("Discord", "Discord", "--processStart Discord.exe", Path.Combine(local, "Discord", "Update.exe"));
        App("Firefox", "firefox", null, Path.Combine(pf, "Mozilla Firefox", "firefox.exe"));
        App("Chrome", "chrome", null, Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"), Path.Combine(x86, "Google", "Chrome", "Application", "chrome.exe"));
        App("Spotify", "Spotify", null, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe"));
        App("OBS", "obs64", null, Path.Combine(pf, "obs-studio", "bin", "64bit", "obs64.exe"));
        App("File Explorer", "explorer", null, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        main.Tiles.AddRange([
            T("Previous", "skip-back", new() { Type = "media", Media = "prev" }),
            T("Play / pause", "play", new() { Type = "media", Media = "playpause" }),
            T("Next", "skip-forward", new() { Type = "media", Media = "next" }),
            T("Mute sound", "volume-x", new() { Type = "mute" }),
            T("Mute mic", "mic-off", new() { Type = "mic" }),
        ]);
        return [main];
    }
}
