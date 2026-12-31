using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Shared.Config;

public sealed class NexusConfig
{
    public int Schema { get; set; } = 1;
    public ServerOptions Server { get; set; } = new();
    public string? GamePath { get; set; }
    public bool AllowSimulator { get; set; }
    public List<DeckPage> Pages { get; set; } = [];
    /// <summary>The first deck was made. Settings may exist before that, when only the game plugin was used so far.</summary>
    public bool DeckReady { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    public List<PairedDevice> Devices { get; set; } = [];
    /// <summary>People marked as favorites, by the same made-up keys the game plugin uses. No names are stored.</summary>
    public List<string> Favorites { get; set; } = [];
    /// <summary>Settings from another version of Nexus. Kept as they are, because the plugin and the PC app share this file.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
}

public sealed class ServerOptions
{
    public int Port { get; set; } = 47800;
    public int AdminPort { get; set; } = 47801;
    /// <summary>Network adapter name. Null picks the real adapter that has the internet gateway.</summary>
    public string? Adapter { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
}

public sealed class PairedDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>SHA-256 of the token. The token itself exists only on the tablet.</summary>
    public string TokenHash { get; set; } = "";
    public DateTimeOffset PairedAt { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public JsonElement? Layout { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
}

public sealed class DeckPage
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "Page";
    public List<DeckTile> Tiles { get; set; } = [];
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

public sealed class DeckTile
{
    public string Id { get; set; } = DeckPage.NewId();
    public string Label { get; set; } = "";
    /// <summary>Symbol name, or null to use the app's own icon.</summary>
    public string? Icon { get; set; }
    public string? Color { get; set; }
    public DeckAction Action { get; set; } = new();
}

public sealed class DeckAction
{
    public string Type { get; set; } = "none";
    public string? Path { get; set; }
    public string? Args { get; set; }
    public string? Process { get; set; }
    public string? Url { get; set; }
    public List<string>? Keys { get; set; }
    /// <summary>Shortcuts are held back while FFXIV is in front unless this is set for the tile.</summary>
    public bool AllowInGame { get; set; }
    public string? Media { get; set; }
    public string? DeviceId { get; set; }
    public string? View { get; set; }
    public string? PageId { get; set; }
}

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Lock _gate = new();
    private readonly string _file;
    public NexusConfig Current { get; private set; }
    public bool RecoveredFromBackup { get; private set; }
    public bool IsNew { get; }
    public event Action? Changed;

    public ConfigStore(AppPaths paths)
    {
        _file = paths.ConfigFile;
        IsNew = !File.Exists(_file) && !File.Exists(_file + ".bak");
        Current = Load();
    }

    public T Read<T>(Func<NexusConfig, T> read) { lock (_gate) return read(Current); }

    public void Update(Action<NexusConfig> change, bool notify = true)
    {
        lock (_gate)
        {
            change(Current);
            Save();
        }
        if (notify) Changed?.Invoke();
    }

    /// <summary>Reads the file again, because the other half of Nexus may have changed it while it served the tablet.</summary>
    public void Reload()
    {
        lock (_gate) { if (!File.Exists(_file)) return; Current = Load(); }
        Changed?.Invoke();
    }

    private NexusConfig Load()
    {
        foreach (var f in new[] { _file, _file + ".bak" })
        {
            if (!File.Exists(f)) continue;
            try
            {
                var c = JsonSerializer.Deserialize<NexusConfig>(File.ReadAllText(f), Json);
                if (c is null) continue;
                if (f != _file) { RecoveredFromBackup = true; Log.Warn("Settings file was damaged. Restored the backup."); }
                return c;
            }
            catch (JsonException e)
            {
                Log.Error($"Could not read {Path.GetFileName(f)}", e);
                try { File.Copy(f, f + ".damaged", true); } catch (IOException) { }
            }
        }
        return new NexusConfig();
    }

    private void Save()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        if (File.Exists(_file)) File.Replace(tmp, _file, _file + ".bak", true);
        else File.Move(tmp, _file);
    }
}
