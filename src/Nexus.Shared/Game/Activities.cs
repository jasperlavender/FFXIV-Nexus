using System.Text.Json;
using Nexus.Protocol;

namespace Nexus.Shared.Game;

/// <summary>What was last known about one character. Kept on disk so the tablet can show it, marked as saved, while the game is closed.</summary>
public sealed class Remembered
{
    public DateTimeOffset At { get; set; }
    public ProgressMsg? Progress { get; set; }
    public LogsMsg? Logs { get; set; }
    /// <summary>The game only loads achievements when their window opens, so they keep their own time.</summary>
    public DateTimeOffset? AchievementsAt { get; set; }
    /// <summary>Zones with an attuned aetheryte. Everything elsewhere counts as a spoiler.</summary>
    public uint[] Zones { get; set; } = [];
}

/// <summary>Turns raw progress into what the tablet shows. Adds nothing the game didn't say.</summary>
public sealed class Activities : IDisposable
{
    public static readonly string[] LogKinds = ["vistas", "crafting", "gathering", "fishing", "spearfishing", "achievements"];
    private readonly GameState _game; private readonly GameData _data; private readonly AppPaths _paths;
    private readonly Lock _gate = new();
    private Dictionary<string, Remembered> _all = [];
    private string? _last; private bool _unsaved;
    private readonly System.Threading.Timer _saver;
    private Catalog? _catalog; private Task? _loading; private long _used;
    /// <summary>The activity tables finished loading.</summary>
    public event Action? Ready;

    public Activities(AppPaths paths, GameState game, GameData data)
    {
        (_paths, _game, _data) = (paths, game, data);
        Reload();
        game.Changed += OnChanged;
        _saver = new(_ => { Save(); Rest(); }, null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
    }

    /// <summary>Reads saved progress again, because the other half of Nexus may have added to it.</summary>
    internal void Reload()
    {
        lock (_gate)
        {
            if (_unsaved) return; // newer than the file
            try { if (File.Exists(_paths.ProgressFile)) _all = JsonSerializer.Deserialize<Dictionary<string, Remembered>>(File.ReadAllText(_paths.ProgressFile), JsonSerializerOptions.Web) ?? []; }
            catch (Exception e) when (e is JsonException or IOException) { Log.Warn($"Saved progress could not be read: {e.Message}"); }
            _last = _all.OrderByDescending(p => p.Value.At).Select(p => p.Key).FirstOrDefault();
        }
    }

    private void OnChanged(string topic)
    {
        if (topic is not ("activities" or "teleports")) return;
        lock (_gate)
        {
            // The game may come back as a newer version, so its tables are read again (and failures tried again).
            if (!_game.Connected) { _catalog = null; _maps.Clear(); if (_loading is { IsCompleted: true }) _loading = null; }
            // A test source never mixes with saved progress.
            if (_game.Hello?.Source != LinkSource.Game || (_game.Progress?.Who ?? _game.Logs?.Who) is not { } who) return;
            if (!_all.TryGetValue(who, out var r)) { while (_all.Count >= 12) _all.Remove(_all.MinBy(p => p.Value.At).Key); _all[who] = r = new(); }
            r.At = DateTimeOffset.UtcNow; _last = who; _unsaved = true;
            if (_game.Progress is { } p && p.Who == who) r.Progress = p with { SharedFates = p.SharedFates ?? r.Progress?.SharedFates };
            if (_game.Logs is { } l && l.Who == who)
            {
                if (l.Achievements is not null) r.AchievementsAt = r.At;
                r.Logs = l with { Achievements = l.Achievements ?? r.Logs?.Achievements };
            }
            if (_game.Teleports is { } t) r.Zones = [.. t.List.Select(x => x.TerritoryId).Distinct()];
        }
    }

    internal void Save()
    {
        string json;
        lock (_gate) { if (!_unsaved) return; _unsaved = false; json = JsonSerializer.Serialize(_all, JsonSerializerOptions.Web); }
        try { File.WriteAllText(_paths.ProgressFile + ".tmp", json); File.Move(_paths.ProgressFile + ".tmp", _paths.ProgressFile, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Progress could not be saved: {e.Message}"); }
    }

    /// <summary>live = from the running game; saved = last known; none = never seen.</summary>
    private (string State, Remembered? R) Now()
    {
        lock (_gate)
        {
            if (_game is { Connected: true, LoggedIn: true, Progress: { } p })
            {
                if (_game.Hello?.Source == LinkSource.Game && _all.TryGetValue(p.Who, out var live)) return ("live", live);
                return ("live", new() { At = DateTimeOffset.UtcNow, Progress = p, Logs = _game.Logs, AchievementsAt = _game.Logs?.Achievements is null ? null : DateTimeOffset.UtcNow, Zones = [.. (_game.Teleports?.List ?? []).Select(x => x.TerritoryId).Distinct()] });
            }
            // While logged in as someone, another character's saved progress would be misleading.
            if (_game is { Connected: true, LoggedIn: true }) return ("none", null);
            return _last is not null && _all.TryGetValue(_last, out var r) ? ("saved", r) : ("none", null);
        }
    }

    /// <summary>
    /// The tables are read in the background, because the first time after a game update takes a few seconds,
    /// and let go again when no tablet has shown them for a while.
    /// </summary>
    private Catalog? Tables(bool wait = false)
    {
        Task task;
        lock (_gate)
        {
            _used = Environment.TickCount64;
            if (_catalog is not null) return _catalog;
            task = _loading ??= Task.Run(() => { var c = _data.Catalog(); lock (_gate) { _catalog = c; if (c is not null) _loading = null; } Ready?.Invoke(); });
        }
        if (wait) task.Wait(TimeSpan.FromSeconds(15));
        lock (_gate) return _catalog;
    }
    private void Rest() { lock (_gate) if (_catalog is not null && Environment.TickCount64 - _used > 300_000) { _catalog = null; lock (_sums) _sums.Clear(); } }

    // ---- resets -----------------------------------------------------------------------------------

    internal static DateTimeOffset NextDaily(DateTimeOffset now, int hour) { var t = new DateTimeOffset(now.UtcDateTime.Date.AddHours(hour), TimeSpan.Zero); return t > now ? t : t.AddDays(1); }
    internal static DateTimeOffset NextWeekly(DateTimeOffset now) { var t = NextDaily(now, 8); while (t.DayOfWeek != DayOfWeek.Tuesday) t = t.AddDays(1); return t; }

    // Thousands of places are looked up per request, and each direct lookup checks the game folder again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, MapInfo> _maps = new();
    private MapInfo? Map(uint id) { if (_maps.TryGetValue(id, out var m)) return m; if (_data.Map(id) is { } n) return _maps[id] = n; return null; }

    // ---- the overview -----------------------------------------------------------------------------

    private bool Hidden(Remembered r, uint? map) => map is null || Map(map.Value) is not { } m || !(r.Zones.Contains(m.TerritoryId) || (_game.Zone?.TerritoryId == m.TerritoryId && m.TerritoryId != 0));
    private object? Place(Spot? s) => s is null ? null : new { s.Map, x = s.X, y = s.Y, place = s.Place, zone = Map(s.Map)?.Name, area = s.Area };

    public object Overview()
    {
        var now = DateTimeOffset.UtcNow; var weekly = NextWeekly(now); var daily = NextDaily(now, 15);
        var (state, r) = Now(); var p = r?.Progress; var c = p is null ? null : Tables();
        var timers = state == "live" ? p?.Timers : null;
        var resets = new { now = now.ToUnixTimeSeconds(), daily = daily.ToUnixTimeSeconds(), weekly = weekly.ToUnixTimeSeconds(), supply = NextDaily(now, 20).ToUnixTimeSeconds(), leves = timers?.Leves, nextLeves = timers?.NextLeves, societies = timers?.Societies, nextMap = timers?.NextMap };
        if (p is null || c is null || r is null) return new { t = "activities", state = p is null ? "none" : _loading is { IsCompleted: false } ? "loading" : "error", resets, problem = p is null ? null : _data.Problem ?? "The game's activity tables couldn't be read. Nexus may need an update." };
        var quests = Bits.From(r.Logs?.Quests);
        var top = p.Jobs.Length == 0 ? 0 : p.Jobs.Max(j => j.Level);

        object? challenge = null;
        if (p.Challenge is { } ch)
        {
            var done = ch.Done.ToHashSet(); var counts = ch.Counts.ToDictionary(x => x.Id, x => x.Count);
            challenge = new
            {
                // An all-empty log can also mean the game hasn't loaded it.
                sure = ch.Loaded || done.Count > 0, past = r.At < weekly.AddDays(-7),
                list = c.Challenges.OrderBy(x => x.Order).Select(x => new { x.Id, x.Name, x.Text, x.Category, x.Need, x.Gil, done = done.Contains(x.Id), count = counts.TryGetValue(x.Id, out var n) ? Math.Min(n, x.Need) : (int?)null, locked = x.Level > top || (x.Quest > 65536 && !quests.Has(x.Quest - 65536)) }),
            };
        }

        var log = p.HuntingLog?.Where(h => c.LogNames.ContainsKey(h.Key)).Select(h =>
        {
            var ranks = c.HuntingLog.Where(e => e.Key == h.Key).Max(e => e.Rank) + 1;
            return new
            {
                h.Key, name = c.LogNames[h.Key], rank = Math.Min(h.Rank + 1, ranks), ranks, finished = h.Rank >= ranks,
                list = c.HuntingLog.Where(e => e.Key == h.Key && e.Rank == h.Rank).OrderBy(e => e.Index).Select(e => new { e.Index, exp = e.Exp, targets = Targets(h, e).Select(t => new { t.T.Name, t.T.Need, have = t.Have, spots = t.T.Spots.Select(Place), locked = t.T.Spots.Length > 0 && t.T.Spots.All(s => Hidden(r, s.Map)) }) }),
            };
        });

        var bills = p.Bills?.Select(b => (b, type: c.BillTypes.Find(t => t.Index == b.Index))).Where(x => x.type is not null).Select(x =>
        {
            var t = x.b.Held && c.Bills.TryGetValue(x.b.HeldOrder, out var l) ? l : [];
            var list = t.Select((q, i) => new { q.Name, q.Need, have = Math.Min(q.Need, i < x.b.Kills.Length ? x.b.Kills[i] : 0), q.Fate, spot = Place(q.Spot), exp = q.Exp, q.Gil, q.Seals }).ToArray();
            return new { index = x.b.Index, name = x.type!.Name, expansion = x.type.Expansion, elite = x.type.Elite, unlocked = x.b.Unlocked, held = x.b.Held, newer = x.b.Held && x.b.AvailableOrder != 0 && x.b.AvailableOrder != x.b.HeldOrder, list };
        });

        object? bingo = null;
        if (p.Bingo is { } w)
            bingo = new
            {
                held = w.Held, expired = w.Expired || (w.Expires > 0 && w.Expires < now.ToUnixTimeSeconds()), w.Expires, w.Stickers, w.SecondChance, w.Grid,
                tasks = w.Tasks.Select(t => { var o = c.Bingo.GetValueOrDefault(t.Order); return new { text = o?.Text is { Length: > 0 } x ? x : "Unknown duty", duties = o?.Duties ?? [], state = t.State }; }),
            };

        var fates = new
        {
            at = p.SharedFates?.At,
            list = c.FateZones.OrderBy(z => z.Order).Select(z =>
            {
                var s = p.SharedFates?.Zones.FirstOrDefault(q => q.Territory == z.Territory);
                int max = 1 + z.Need.Count(n => n > 0); int? need = s is { Rank: > 0 } && s.Rank < max ? z.Need[s.Rank - 1] : null;
                return new { z.Name, z.Region, z.Map, rank = s?.Rank, max, progress = s?.Progress, need, done = s is not null && s.Rank >= max, locked = Hidden(r, z.Map) };
            }),
        };

        return new
        {
            t = "activities", state, at = r.At.ToUnixTimeSeconds(), resets, challenge, log, bills, billsPast = r.At < daily.AddDays(-1), bingo, fates,
            quests = p.Quests?.Select(q => new { q.Id, name = Clean(q.Name), q.Priority, ready = q.Sequence == 255, objectives = q.Objectives.Select(o => new { text = Clean(o.Text), spots = o.Levels.Select(l => Place(_data.Level(l))).Where(s => s is not null) }) }),
            open = state != "live" ? null : Live(null).Where(m => m.Mark.Available).DistinctBy(m => m.Mark.Id).OrderBy(m => m.Mark.Level).Select(m => new { m.Mark.Id, name = Clean(m.Mark.Name), m.Mark.Icon, m.Mark.Level, spots = new[] { Place(m.Spot) } }),
            leves = p.Leves?.Select(l => c.Leves.GetValueOrDefault(l, "Unknown levequest")),
            logs = LogKinds.Select(k => Summary(k, r, c)), p.Problems,
        };
    }

    /// <summary>The game's own font has symbols (repeatable quest and so on) that show as empty boxes elsewhere.</summary>
    internal static string Clean(string s) => string.Concat(s.Where(c => c is < '\uE000' or > '\uF8FF')).Trim();

    // 255 fills slots the game doesn't use.
    private static IEnumerable<(LogTarget T, int Have)> Targets(HuntingLogProgress h, LogEntry e) =>
        e.Targets.Select((t, i) => (T: t, Have: Math.Min(t.Need, e.Index < h.Counts.Length && i < h.Counts[e.Index].Length && h.Counts[e.Index][i] < 255 ? h.Counts[e.Index][i] : 0))).Where(x => x.T.Need > 0);

    // ---- the large logs ---------------------------------------------------------------------------

    private sealed record Row(uint Id, string Name, string Group, string? Text, int? Level, int? Stars, int? Points, bool Done, bool Locked, IEnumerable<Spot> Spots);

    private IEnumerable<Row> Rows(string kind, Remembered r, Catalog c, bool all = false)
    {
        var l = r.Logs; var jobs = r.Progress?.Jobs ?? [];
        int Level(params uint[] ids) => jobs.Where(j => ids.Contains(j.Job)).Select(j => j.Level).DefaultIfEmpty(0).Max();
        // The game opens its crafting and gathering logs in steps of five levels.
        static bool Above(int need, int have) => need > (have + 4) / 5 * 5;
        IEnumerable<Row> Items(List<LogItem> items, string? bits, uint offset, Func<LogItem, bool> locked) { var b = Bits.From(bits); return items.Select(i => { var d = b.Has(i.Id - offset); return new Row(i.Id, i.Name, i.Group.Length > 0 ? i.Group : ZoneOf(i), null, i.Level, i.Stars, null, d, !d && locked(i), i.Spots); }); }
        string ZoneOf(LogItem i) => i.Spots.Length > 0 ? Map(i.Spots[0].Map)?.Name ?? "Other" : "Other";
        bool Far(LogItem i) => i.Spots.Length > 0 && i.Spots.All(s => Hidden(r, s.Map));
        string[] crafts = [.. c.Recipes.Select(x => x.Group).Distinct()]; var craftJob = new Dictionary<string, uint> { ["Woodworking"] = 8, ["Smithing"] = 9, ["Armorcraft"] = 10, ["Goldsmithing"] = 11, ["Leatherworking"] = 12, ["Clothcraft"] = 13, ["Alchemy"] = 14, ["Cooking"] = 15 };
        int[] levels = [Level(16), Level(17), Level(18)];
        var levelOf = crafts.ToDictionary(g => g, g => craftJob.TryGetValue(g, out var j) ? Level(j) : 0);
        return kind switch
        {
            // An undiscovered vista's name and spot are the answer to its riddle.
            "vistas" => c.Vistas.Select(v => { var d = Bits.From(l?.Vistas).Has((uint)v.Id); return new Row((uint)v.Id, v.Name, v.Zone, d || (!all && Hidden(r, v.Spot?.Map)) ? null : $"{v.Hint}{(v.Emote.Length > 0 ? $" Emote: {v.Emote}." : "")}{Hours(v)}", null, null, null, d, !d, v.Spot is null ? [] : [v.Spot]); }),
            "crafting" => Items(c.Recipes, l?.Recipes, 0, i => Above(i.Level, levelOf[i.Group])),
            "gathering" => Items(c.Gathering, l?.Gathering, 0, i => Above(i.Level, i.Group == "Mining" ? levels[0] : levels[1]) || Far(i)),
            "fishing" => Items(c.Fish, l?.Fish, 0, i => Above(i.Level, levels[2]) || Far(i)),
            "spearfishing" => Items(c.Spearfish, l?.Spearfish, 20000, i => Above(i.Level, levels[2]) || Far(i)),
            "achievements" => Feats(),
            _ => [],
        };
        IEnumerable<Row> Feats() { var b = Bits.From(l?.Achievements); return c.Achievements.Select(a => { var d = b.Has(a.Id); return new Row(a.Id, a.Name, a.Group, a.Text, null, null, a.Points, d, a.Story && !d, []); }); }
        static string Hours(Vista v) => v.From == v.To ? "" : $" Between {v.From / 100}:{v.From % 100:00} and {v.To / 100}:{v.To % 100:00} Eorzea time.";
    }

    private static bool Loaded(string kind, Remembered r) => kind switch
    {
        "vistas" => r.Logs?.Vistas is not null, "crafting" => r.Logs?.Recipes is not null, "gathering" => r.Logs?.Gathering is not null,
        "fishing" => r.Logs?.Fish is not null, "spearfishing" => r.Logs?.Spearfish is not null, "achievements" => r.Logs?.Achievements is not null, _ => false,
    };

    private readonly Dictionary<string, (Remembered R, LogsMsg? L, int Done, int Total)> _sums = [];
    private object Summary(string kind, Remembered r, Catalog c)
    {
        var loaded = Loaded(kind, r);
        lock (_sums)
        {
            if (!_sums.TryGetValue(kind, out var s) || s.R != r || !Equals(s.L, r.Logs)) { var rows = Rows(kind, r, c).ToList(); _sums[kind] = s = (r, r.Logs, rows.Count(x => x.Done), rows.Count); }
            return new { kind, loaded, done = loaded ? s.Done : (int?)null, total = s.Total, at = kind == "achievements" ? r.AchievementsAt?.ToUnixTimeSeconds() : null, untracked = kind == "crafting" ? c.UntrackedRecipes : (int?)null, stage = kind == "vistas" ? r.Logs?.VistaStage : null };
        }
    }

    public object? LogPage(string kind, string? group, bool missing, bool all, string? search)
    {
        if (!LogKinds.Contains(kind)) return null;
        var (state, r) = Now();
        if (r is null || Tables(true) is not { } c || !Loaded(kind, r)) return new { state, loaded = false };
        var rows = Rows(kind, r, c, all).ToList();
        // Even a zone's name can be a spoiler, so groups of unreached zones are only counted.
        var byGroup = rows.GroupBy(x => x.Group).ToList();
        var far = all || kind is not ("vistas" or "spearfishing") ? [] : byGroup.Where(g => !g.Any(x => x.Done) && g.All(x => x.Spots.All(s => Hidden(r, s.Map)))).Select(g => g.Key).ToHashSet();
        var groups = byGroup.Where(g => !far.Contains(g.Key)).Select(g => new { name = g.Key, done = g.Count(x => x.Done), total = g.Count() }).ToList();
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6).ToArray();
        // Hidden entries never match a search, or searching would reveal them.
        var found = rows.Where(x => (string.IsNullOrEmpty(group) || x.Group == group) && (!missing || !x.Done) && (words.Length == 0 || ((all || !x.Locked) && words.All(w => x.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase))))).ToList();
        return new
        {
            state, loaded = true, groups, hiddenGroups = far.Count, count = found.Count,
            list = found.OrderBy(x => x.Locked).Take(200).Select(x => new { x.Id, x.Name, group = far.Contains(x.Group) ? null : x.Group, x.Text, x.Level, x.Stars, x.Points, x.Done, x.Locked, spots = x.Spots.Select(Place) }),
        };
    }

    /// <summary>The game's quest markers for one map, or for all maps, in map-picture coordinates.</summary>
    private List<(QuestMark Mark, Spot Spot, double Radius)> Live(uint? map)
    {
        var l = new List<(QuestMark, Spot, double)>();
        if (_game.QuestMarks is not { } q || q.TerritoryId != _game.Zone?.TerritoryId) return l;
        foreach (var m in q.List)
        {
            if ((map is not null && m.MapId != map) || Map(m.MapId) is not { } i) continue;
            var k = i.SizeFactor / 100.0;
            l.Add((m, new(m.MapId, Math.Round((m.X + i.OffsetX) * k + 1024), Math.Round((m.Z + i.OffsetY) * k + 1024), i.Name, false), Math.Round(m.Radius * k)));
        }
        return l;
    }

    // ---- map markers ------------------------------------------------------------------------------

    /// <summary>The full-size quest symbols. The game also uses rings and small dots, which say nothing at this size.</summary>
    private static bool QuestIcon(uint id) => id is > 71000 and < 72000 && id % 10 is (1 or 2 or 3 or 5 or 6);

    public object Marks(uint map)
    {
        var (state, r) = Now(); var list = new List<object>();
        if (r?.Progress is not { } p || Tables(true) is not { } c) return new { state, list };
        bool On(Spot? s) => s is not null && s.Map == map && s.X >= 0;
        void Add(string layer, Spot s, string name, string? text, bool locked = false, uint icon = 0, uint? quest = null) => list.Add(new { layer, x = s.X, y = s.Y, name, text, s.Area, place = s.Place, locked, icon, quest });
        // The game's own markers come first. The quest files fill in where it has none, such as on maps being browsed.
        var own = state == "live" ? Live(map) : [];
        foreach (var (m, s, r2) in own.OrderByDescending(x => x.Mark.Available))
        {
            var text = m.Available ? $"You can start this quest. Level {m.Level}." : p.Quests?.FirstOrDefault(q => q.Id == m.Id)?.Objectives.Select(o => o.Text).FirstOrDefault();
            list.Add(new { layer = m.Available ? "open" : "quest", x = s.X, y = s.Y, name = Clean(m.Name), text = text is null ? null : Clean(text), area = false, place = s.Place, locked = false, radius = r2, quest = m.Id, icon = QuestIcon(m.Icon) ? m.Icon : p.Quests?.FirstOrDefault(q => q.Id == m.Id)?.Icon ?? 0 });
        }
        foreach (var q in p.Quests ?? []) if (!own.Any(m => !m.Mark.Available && m.Mark.Id == q.Id)) foreach (var o in q.Objectives) foreach (var s in o.Levels.Select(_data.Level).Where(On)) Add("quest", s!, Clean(q.Name), Clean(o.Text), icon: q.Icon, quest: q.Id);
        foreach (var b in p.Bills ?? [])
            if (b.Held && c.Bills.TryGetValue(b.HeldOrder, out var targets))
                for (var i = 0; i < targets.Count; i++) { var have = i < b.Kills.Length ? b.Kills[i] : 0; if (have < targets[i].Need && On(targets[i].Spot)) Add("bill", targets[i].Spot!, targets[i].Name, $"{c.BillTypes.Find(t => t.Index == b.Index)?.Name}: {have} of {targets[i].Need}"); }
        foreach (var h in p.HuntingLog ?? [])
            foreach (var e in c.HuntingLog.Where(e => e.Key == h.Key && e.Rank == h.Rank))
                foreach (var (t, have) in Targets(h, e)) if (have < t.Need) foreach (var s in t.Spots.Where(On)) Add("log", s, t.Name, $"{c.LogNames[h.Key]} hunting log: {have} of {t.Need}");
        foreach (var (layer, kinds) in new[] { ("vista", new[] { "vistas" }), ("gather", ["gathering"]), ("fish", ["fishing", "spearfishing"]) })
        {
            // Many items share a spot, so each spot is one marker that lists what's still missing there.
            var here = kinds.Where(k => Loaded(k, r)).SelectMany(k => Rows(k, r, c)).Where(x => !x.Done).SelectMany(x => x.Spots.Where(On).Select(s => (s, x)));
            foreach (var g in here.GroupBy(q => (q.s.X, q.s.Y)))
            {
                var open = g.Where(q => !q.x.Locked).Select(q => q.x.Name).Distinct().ToList(); var hidden = g.Count(q => q.x.Locked);
                if (layer == "vista") { foreach (var q in g) Add(layer, q.s, q.x.Name, q.x.Text, true); continue; }
                if (open.Count > 0) Add(layer, g.First().s, g.First().s.Place, string.Join(", ", open.Take(8)) + (open.Count > 8 ? $" and {open.Count - 8} more" : "") + (hidden > 0 ? $" ({hidden} hidden)" : ""));
            }
        }
        return new { state, list };
    }

    // ---- one quest --------------------------------------------------------------------------------

    /// <summary>Only quests the character has accepted or can start right now. Asking for any other gives nothing away.</summary>
    private (string State, Remembered? R, QuestProgress? Taken, QuestMark? Open) Known(uint id)
    {
        var (state, r) = Now();
        var taken = r?.Progress?.Quests?.FirstOrDefault(q => q.Id == id);
        return (state, r, taken, taken is null && state == "live" ? Live(null).Where(m => m.Mark.Available && m.Mark.Id == id).Select(m => m.Mark).FirstOrDefault() : null);
    }

    public byte[]? QuestBanner(uint id) => Known(id) is { Taken: null, Open: null } ? null : _data.QuestBanner(id);

    /// <summary>
    /// In Nexus Suite, opening the game's files takes seconds. Without <paramref name="open"/> the answer comes at once,
    /// with everything already known, and "more" says that the rest is worth asking for.
    /// </summary>
    public object? Quest(uint id, bool open)
    {
        var (state, r, taken, start) = Known(id);
        if (taken is null && start is null) return null;
        var more = false; var f = _data.Quest(id, ref more, open); var done = Bits.From(r?.Logs?.Quests);
        var todo = new List<object>();
        foreach (var o in taken?.Objectives ?? []) { var spots = new List<object>(); foreach (var l in o.Levels) if (Place(_data.Level(l, ref more, open)) is { } place) spots.Add(place); todo.Add(new { text = Clean(o.Text), spots }); }
        static string? Text(string? s) => s is null || Clean(s) is not { Length: > 0 } t ? null : t;
        return new
        {
            id, state, more, accepted = taken is not null, ready = taken?.Sequence == 255, name = Clean(taken?.Name ?? start!.Name), icon = taken is not null ? taken.Icon : QuestIcon(start!.Icon) ? start.Icon : 0,
            about = Text(taken is not null ? taken.About : _game.QuestMarks?.Notes?.FirstOrDefault(n => n.Id == id)?.About), story = Text(taken?.Story),
            objectives = todo,
            facts = f is null ? null : new
            {
                f.Kind, f.Repeats, banner = f.Banner != 0, f.Level, f.Needs, f.Giver, f.GiverPlace, f.Exp, f.ExpGrows, f.Gil, f.Items, f.ItemsNote, f.Choice, f.Unlocks, f.Secret,
                // Only earlier quests this character has finished, so no other story is named.
                before = f.Before.Where(b => b.Id > 65536 && done.Has(b.Id - 65536)).Select(b => b.Name).Distinct(),
            },
        };
    }

    public void Dispose() { _game.Changed -= OnChanged; Ready = null; _saver.Dispose(); Save(); }
}

/// <summary>Reads a base64 bit set where bit n is row n.</summary>
internal readonly struct Bits(byte[] data)
{
    public static Bits From(string? s) { try { return new(s is null ? [] : Convert.FromBase64String(s)); } catch (FormatException) { return new([]); } }
    public bool Has(uint n) => n / 8 < data.Length && (data[n / 8] & (1 << (int)(n % 8))) != 0;
}
