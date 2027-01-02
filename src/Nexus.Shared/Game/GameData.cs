using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;

namespace Nexus.Shared.Game;

public sealed record MapInfo(uint Id, string Path, int SizeFactor, int OffsetX, int OffsetY, string Name, string Sub, string Region, uint TerritoryId, List<Landmark> Landmarks);
/// <summary>X/Y are pixels on the 2048 px map. Link opens another map; Aetheryte ties to a teleport.</summary>
public sealed record Landmark(int X, int Y, uint Icon, string Text, int Side, uint? Link, uint? Aetheryte, bool Shard);
public sealed record MapSummary(uint Id, string Name, string Sub, string Region, uint TerritoryId);
public sealed record AetheryteSpot(uint MapId, int X, int Y);

/// <summary>
/// Reads maps, landmarks and icons from the installed game, read-only, and keeps the results on disk.
/// </summary>
public sealed class GameData
{
    private const int CacheFormat = 3;
    private readonly AppPaths _paths;
    private readonly IGameFiles _files;
    private readonly GameState? _state;
    private readonly Lock _open = new();
    private Tables? _tables;
    private string? _cacheDir;
    private string? _loadedFor;

    public string? Problem { get; private set; }

    private sealed record Tables(Dictionary<uint, MapInfo> Maps, Dictionary<uint, AetheryteSpot> Aetherytes);
    private sealed record TablesFile(int Format, List<MapInfo> Maps, Dictionary<uint, AetheryteSpot> Aetherytes);

    public GameData(AppPaths paths, IGameFiles files, GameState? state)
    {
        _paths = paths; _files = files; _state = state;
    }

    // ---- finding the game -------------------------------------------------------------------------

    public string? GameFolder() => _files.Folder();

    /// <summary>Accepts the install folder, its "game" folder or "sqpack", and returns the "game" folder.</summary>
    internal static string? Resolve(string path)
    {
        try
        {
            for (var d = new DirectoryInfo(path); d is not null; d = d.Parent)
                foreach (var g in new[] { d.FullName, Path.Combine(d.FullName, "game") })
                    if (File.Exists(Path.Combine(g, "ffxivgame.ver")) && Directory.Exists(Path.Combine(g, "sqpack", "ffxiv"))) return g;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    // ---- public reads -----------------------------------------------------------------------------

    public MapInfo? Map(uint id) => Load()?.Maps.GetValueOrDefault(id);
    public AetheryteSpot? Aetheryte(uint id) => Load()?.Aetherytes.GetValueOrDefault(id);

    public List<MapSummary> Search() => Load() is not { } t ? [] :
        [.. t.Maps.Values.Where(m => m.Name.Length > 0 && m.Region.Length > 0 && m.TerritoryId != 0 && m.Landmarks.Count > 0)
            .GroupBy(m => m.Path).Select(g => g.OrderBy(m => m.Id).First())
            .OrderBy(m => m.Region, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Path)
            .Select(m => new MapSummary(m.Id, m.Name, m.Sub, m.Region, m.TerritoryId))];

    /// <summary>Other floors of the same place.</summary>
    public List<MapSummary> Floors(uint id) => Load() is not { } t || !t.Maps.TryGetValue(id, out var m) || m.TerritoryId == 0 ? [] :
        [.. t.Maps.Values.Where(o => o.TerritoryId == m.TerritoryId && o.Path.Length > 0).GroupBy(o => o.Path).Select(g => g.FirstOrDefault(o => o.Id == id) ?? g.First())
            .OrderBy(o => o.Path).Select(o => new MapSummary(o.Id, o.Name, o.Sub, o.Region, o.TerritoryId))];

    public byte[]? MapImage(uint id)
    {
        if (Load() is null) return null;
        var path = Map(id)?.Path ?? (_state?.Zone is { } z && z.MapId == id ? z.MapPath : null);
        if (path is null || !SafeMapPath(path)) return null;
        return Cached($"map2-{path.Replace('/', '-')}.jpg", () => RenderMap(path));
    }

    // 60000 to 69999 are map, FATE and job symbols, 71000 to 71999 the quest markers. Anything else only if an opened quest names it.
    public byte[]? IconImage(uint id) => id is not (>= 60000 and < 70000 or >= 71000 and < 72000) && !_named.ContainsKey(id) || Load() is null ? null : Cached($"icon-{id}.png", () => RenderIcon(id));
    private readonly ConcurrentDictionary<uint, bool> _named = new();

    /// <summary>The fixed facts of a quest, read when someone opens it and then kept on disk.</summary>
    /// <param name="unread">Set when they would have to be read from the game's files, and those aren't to be opened now.</param>
    public QuestFacts? Quest(uint id, ref bool unread, bool open)
    {
        if (!open && Load() is not null && !File.Exists(Path.Combine(_cacheDir!, $"quest1-{id}.json"))) { unread = true; return null; }
        return Quest(id);
    }

    public QuestFacts? Quest(uint id)
    {
        try
        {
            if (Load() is null || Cached($"quest1-{id}.json", () => QuestFacts.Read(Open(), id) is { } q ? JsonSerializer.SerializeToUtf8Bytes(q, JsonSerializerOptions.Web) : null) is not { } json) return null;
            var f = JsonSerializer.Deserialize<QuestFacts>(json, JsonSerializerOptions.Web);
            if (f is not null) { if (_named.Count > 5000) _named.Clear(); foreach (var i in f.Icons()) _named[i] = true; }
            return f;
        }
        catch (Exception e) when (e is JsonException or IOException) { Log.Warn($"A quest's details could not be read: {e.Message}"); return null; }
    }

    /// <summary>The picture from the quest's journal page.</summary>
    public byte[]? QuestBanner(uint id) => Quest(id) is { Banner: >= 100000 and < 200000 and var b } ? Cached($"banner-{b}.jpg", () => RenderBanner(b)) : null;

    public string? CacheFolder => _cacheDir;

    // ---- loading ----------------------------------------------------------------------------------

    internal static bool SafeMapPath(string p) => p.Length is > 3 and <= 32 && p.Count(c => c == '/') == 1 && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_');

    private Tables? Load()
    {
        lock (_open)
        {
            var game = GameFolder();
            if (game is null) { Problem = _files.Missing; return null; }
            var ver = File.ReadAllText(Path.Combine(game, "ffxivgame.ver")).Trim();
            var key = $"{game}|{ver}";
            if (_tables is not null && _loadedFor == key) return _tables;

            _cacheDir = Path.Combine(_paths.Cache, new string([.. $"game-{ver}-f{CacheFormat}".Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')]));
            foreach (var old in Directory.GetDirectories(_paths.Cache, "game-*").Where(d => d != _cacheDir))
                try { Directory.Delete(old, true); } catch (IOException) { }
            Directory.CreateDirectory(_cacheDir);
            // Up to 0.2.3 some maps were saved as an all-black picture. Maps are now saved under another name.
            foreach (var old in Directory.GetFiles(_cacheDir, "map-*.jpg")) try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

            var file = Path.Combine(_cacheDir, "tables.json");
            try
            {
                if (File.Exists(file) && JsonSerializer.Deserialize<TablesFile>(File.ReadAllText(file), JsonSerializerOptions.Web) is { Format: CacheFormat } f)
                    _tables = new Tables(f.Maps.ToDictionary(m => m.Id), f.Aetherytes);
                else
                {
                    _tables = Build(Open(game));
                    File.WriteAllText(file, JsonSerializer.Serialize(new TablesFile(CacheFormat, [.. _tables.Maps.Values], _tables.Aetherytes), JsonSerializerOptions.Web));
                }
                _loadedFor = key; Problem = null;
            }
            catch (Exception e)
            {
                // After a big patch the table layout can change. The map image and player position still work,
                // because the plugin sends what they need; only landmarks and the map list go missing.
                Log.Error("Could not read the game's map tables", e);
                Problem = "Landmarks are unavailable: the game's data format changed. Nexus needs an update.";
                _tables = new Tables([], []); _loadedFor = key;
            }
            return _tables;
        }
    }

    private Lumina.GameData Open(string? game = null) => _files.Open(game ?? GameFolder() ?? throw new IOException("FFXIV's files can't be found."));

    private static Tables Build(Lumina.GameData g)
    {
        var maps = new Dictionary<uint, MapInfo>();
        var spots = new Dictionary<uint, AetheryteSpot>();
        var markers = g.GetSubrowExcelSheet<MapMarker>(Language.English)!;
        var aetherytes = g.GetExcelSheet<Aetheryte>(Language.English)!;
        foreach (var m in g.GetExcelSheet<Map>(Language.English)!)
        {
            var path = m.Id.ExtractText();
            if (!SafeMapPath(path)) continue;
            var marks = new List<Landmark>();
            if (m.MapMarkerRange != 0 && markers.TryGetRow(m.MapMarkerRange, out var rows))
                foreach (var r in rows)
                {
                    var text = r.PlaceNameSubtext.ValueNullable?.Name.ExtractText().Replace("\r", "") ?? "";
                    if (r.Icon == 0 && text.Length == 0) continue;
                    var key = r.DataKey.RowId;
                    if (r.DataType == 3 && text.Length == 0) text = aetherytes.GetRowOrDefault(key)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
                    marks.Add(new Landmark(r.X, r.Y, r.Icon, text, r.SubtextOrientation, r.DataType == 1 && key != 0 ? key : null, r.DataType == 3 ? key : null, r.DataType == 4));
                    if (r.DataType == 3) spots.TryAdd(key, new AetheryteSpot(m.RowId, r.X, r.Y));
                }
            maps[m.RowId] = new MapInfo(m.RowId, path, m.SizeFactor == 0 ? 100 : m.SizeFactor, m.OffsetX, m.OffsetY,
                m.PlaceName.ValueNullable?.Name.ExtractText() ?? "", m.PlaceNameSub.ValueNullable?.Name.ExtractText() ?? "",
                m.PlaceNameRegion.ValueNullable?.Name.ExtractText() ?? "", m.TerritoryType.RowId, marks);
        }
        return new Tables(maps, spots);
    }

    // ---- activity names and places ------------------------------------------------------------------

    private const int CatalogVersion = 1;
    private readonly WeakReference<Catalog> _catalog = new(null!);
    private string? _catalogFor; private bool _catalogBroken;
    private readonly ConcurrentDictionary<uint, Spot?> _levels = new(); private string? _levelsFrom;

    /// <summary>Built once per game version, then kept on disk and only held in memory while something uses it.</summary>
    public Catalog? Catalog()
    {
        lock (_open)
        {
            if (Load() is null || _cacheDir is null) return null;
            if (_catalogFor != _cacheDir) { _catalogFor = _cacheDir; _catalogBroken = false; _catalog.SetTarget(null!); }
            if (_catalogBroken) return null;
            if (_catalog.TryGetTarget(out var c) && c is not null) return c;
            var file = Path.Combine(_cacheDir, $"catalog-{CatalogVersion}.json");
            try
            {
                if (File.Exists(file)) { using var s = File.OpenRead(file); c = JsonSerializer.Deserialize<Catalog>(s, JsonSerializerOptions.Web); }
                if (c is null)
                {
                    c = Game.Catalog.Build(Open());
                    using (var s = File.Create(file + ".tmp")) JsonSerializer.Serialize(s, c, JsonSerializerOptions.Web);
                    File.Move(file + ".tmp", file, true);
                }
                _catalog.SetTarget(c);
                return c;
            }
            catch (Exception e)
            {
                Log.Error("Could not read the game's activity tables", e);
                _catalogBroken = true;
                return null;
            }
        }
    }

    /// <summary>
    /// The place behind an objective. Answers are kept on disk, because in the PC app a single new lookup means
    /// opening the game's files again, which takes seconds.
    /// </summary>
    /// <param name="unread">Set when the answer would need the game's files, and those aren't to be opened now.</param>
    public Spot? Level(uint id, ref bool unread, bool open)
    {
        if (open) return Level(id);
        lock (_open) if (Load() is not null && _cacheDir is not null) KnownLevels();
        if (_levels.TryGetValue(id, out var spot)) return spot;
        unread = true;
        return null;
    }

    private string KnownLevels()
    {
        var file = Path.Combine(_cacheDir!, $"places-{CatalogVersion}.json");
        if (_levelsFrom == file) return file;
        _levels.Clear(); _levelsFrom = file;
        try { if (File.Exists(file)) foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<uint, Spot?>>(File.ReadAllText(file), JsonSerializerOptions.Web) ?? []) _levels[k] = v; }
        catch (JsonException) { /* looked up again */ }
        return file;
    }

    public Spot? Level(uint id)
    {
        if (_levels.TryGetValue(id, out var known)) return known;
        lock (_open)
        {
            try
            {
                if (Load() is null || _cacheDir is null) return null;
                var file = KnownLevels();
                if (_levels.TryGetValue(id, out known)) return known;
                var spot = _levels[id] = Game.Catalog.FromLevel(Open(), id);
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Dictionary<uint, Spot?>(_levels), JsonSerializerOptions.Web));
                File.Move(file + ".tmp", file, true);
                return spot;
            }
            catch (Exception e) { Log.Error("Could not read an objective's place", e); return null; }
        }
    }

    // ---- images -----------------------------------------------------------------------------------

    private readonly ConcurrentDictionary<string, Lock> _fileLocks = new();

    private byte[]? Cached(string name, Func<byte[]?> render)
    {
        var file = Path.Combine(_cacheDir!, name);
        lock (_fileLocks.GetOrAdd(name, _ => new Lock()))
        {
            if (File.Exists(file))
            {
                // Remembers what is in use, so Trim removes what hasn't been looked at for longest.
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return File.ReadAllBytes(file);
            }
            byte[]? data;
            lock (_open)
            {
                try { data = render(); }
                catch (Exception e) { Log.Error($"Could not read {name} from the game", e); return null; }
            }
            if (data is null) return null;
            File.WriteAllBytes(file + ".tmp", data);
            File.Move(file + ".tmp", file, true);
            Trim(name[..name.IndexOf('-')]);
            return data;
        }
    }

    /// <summary>How many files of each kind stay on disk: about 5 MB of banners, and a few MB of symbols.</summary>
    internal static readonly Dictionary<string, int> Keep = new() { ["banner"] = 80, ["quest1"] = 400, ["icon"] = 1500 };
    private void Trim(string kind)
    {
        if (!Keep.TryGetValue(kind, out var most)) return;
        try
        {
            var files = new DirectoryInfo(_cacheDir!).GetFiles($"{kind}-*");
            if (files.Length <= most) return;
            foreach (var f in files.Where(f => f.Extension != ".tmp").OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - most * 4 / 5)) try { f.Delete(); } catch (IOException) { /* being read */ }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Old pictures could not be removed: {e.Message}"); }
    }

    private byte[]? RenderMap(string path)
    {
        var g = Open();
        var flat = path.Replace("/", "");
        if (g.GetFile<TexFile>($"ui/map/{path}/{flat}_m.tex") is not { } top) return null;
        var px = top.ImageData;
        // Outdoor maps are drawn on a separate parchment layer that the game multiplies in.
        if (g.GetFile<TexFile>($"ui/map/{path}/{flat}m_m.tex") is { } under && under.Header.Width == top.Header.Width && under.Header.Height == top.Header.Height)
        {
            var b = under.ImageData;
            // A few maps, such as The Pillars, have this layer but it is entirely black. The game shows them without it.
            if (HasLight(b)) for (var i = 0; i < px.Length; i += 4)
            {
                px[i] = (byte)(px[i] * b[i] / 255);
                px[i + 1] = (byte)(px[i + 1] * b[i + 1] / 255);
                px[i + 2] = (byte)(px[i + 2] * b[i + 2] / 255);
            }
        }
        using var bmp = ToBitmap(px, top.Header.Width, top.Header.Height, PixelFormat.Format32bppRgb);
        return Jpeg(bmp);
    }

    private static bool HasLight(byte[] bgra)
    {
        for (var i = 0; i < bgra.Length; i += 4) if (bgra[i] > 8 || bgra[i + 1] > 8 || bgra[i + 2] > 8) return true;
        return false;
    }

    private static byte[] Jpeg(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        using var q = new EncoderParameters(1);
        q.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 86L);
        bmp.Save(ms, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), q);
        return ms.ToArray();
    }

    /// <summary>Banners are 1128 x 360 with about 12 soft pixels around. Those are cut off, and the rest is made small enough for a tablet.</summary>
    private byte[]? RenderBanner(uint id)
    {
        var g = Open();
        var t = g.GetFile<TexFile>($"ui/icon/{id / 1000 * 1000:D6}/{id:D6}_hr1.tex");
        if (t is null || t.Header.Width < 400 || t.Header.Height < 100) return null;
        using var whole = ToBitmap(t.ImageData, t.Header.Width, t.Header.Height, PixelFormat.Format32bppRgb);
        using var small = new Bitmap(736, 224, PixelFormat.Format24bppRgb);
        using (var to = Graphics.FromImage(small))
        {
            to.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; to.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            to.DrawImage(whole, new Rectangle(0, 0, small.Width, small.Height), new Rectangle(12, 12, whole.Width - 24, whole.Height - 24), GraphicsUnit.Pixel);
        }
        return Jpeg(small);
    }

    private byte[]? RenderIcon(uint id)
    {
        var g = Open();
        var dir = $"ui/icon/{id / 1000 * 1000:D6}/{id:D6}";
        var t = g.GetFile<TexFile>($"{dir}_hr1.tex") ?? g.GetFile<TexFile>($"{dir}.tex");
        if (t is null) return null;
        using var bmp = ToBitmap(t.ImageData, t.Header.Width, t.Header.Height, PixelFormat.Format32bppArgb);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static Bitmap ToBitmap(byte[] bgra, int w, int h, PixelFormat f)
    {
        var bmp = new Bitmap(w, h, f);
        var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, f);
        try { for (var y = 0; y < h; y++) Marshal.Copy(bgra, y * w * 4, d.Scan0 + y * d.Stride, w * 4); }
        finally { bmp.UnlockBits(d); }
        return bmp;
    }
}
