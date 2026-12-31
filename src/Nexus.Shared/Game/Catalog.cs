using Lumina.Data;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Nexus.Shared.Game;

/// <summary>A place on a map picture, in its 2048-pixel coordinates. Area means "around this named place", not an exact point.</summary>
public sealed record Spot(uint Map, double X, double Y, string Place, bool Area);
public sealed record Challenge(uint Id, string Name, string Text, string Category, int Need, uint Quest, int Level, int Gil, int Order);
public sealed record LogTarget(string Name, int Need, Spot[] Spots);
public sealed record LogEntry(uint Key, int Rank, int Index, string Name, uint Exp, LogTarget[] Targets);
public sealed record BillType(int Index, string Name, string Expansion, bool Elite, uint Quest);
public sealed record BillTarget(string Name, int Need, bool Fate, Spot? Spot, uint Exp, int Gil, int Seals);
public sealed record BingoOrder(string Text, string[] Duties);
public sealed record Vista(int Id, string Name, Spot? Spot, string Zone, string Emote, int From, int To, string Hint);
public sealed record LogItem(uint Id, string Name, string Group, int Level, int Stars, Spot[] Spots);
public sealed record Feat(uint Id, string Name, string Text, string Group, int Points, bool Story);
public sealed record FateZone(uint Territory, string Name, string Region, uint Map, int[] Need, int Order);

/// <summary>Names, objectives and places for the activity screens, read from the user's own game files.</summary>
public sealed class Catalog
{
    public List<Challenge> Challenges { get; init; } = [];
    public List<LogEntry> HuntingLog { get; init; } = [];
    public Dictionary<uint, string> LogNames { get; init; } = [];
    public List<BillType> BillTypes { get; init; } = [];
    public Dictionary<uint, List<BillTarget>> Bills { get; init; } = [];
    public Dictionary<uint, BingoOrder> Bingo { get; init; } = [];
    public List<Vista> Vistas { get; init; } = [];
    public List<LogItem> Recipes { get; init; } = [];
    public List<LogItem> Gathering { get; init; } = [];
    public List<LogItem> Fish { get; init; } = [];
    public List<LogItem> Spearfish { get; init; } = [];
    public List<Feat> Achievements { get; init; } = [];
    public List<FateZone> FateZones { get; init; } = [];
    public Dictionary<uint, string> Leves { get; init; } = [];
    /// <summary>Recipes the client has no "crafted" record for (row 30000 and up).</summary>
    public int UntrackedRecipes { get; init; }

    public static Catalog Build(Lumina.GameData g)
    {
        ExcelSheet<T> S<T>() where T : struct, IExcelRow<T> => g.GetExcelSheet<T>(Language.English)!;
        static string Title(string s) => string.Join(' ', s.Split(' ').Select((w, i) => w.Length == 0 || i > 0 && w is "of" or "the" or "and" or "in" or "to" ? w : char.ToUpperInvariant(w[0]) + w[1..]));
        static string Flat(string s) => s.Replace("\r", "").Replace('\n', ' ').Trim();

        // Where named places are written on the maps.
        var maps = S<Map>(); var labels = new Dictionary<(uint Map, uint Place), (short X, short Y)>(); var byZone = new Dictionary<uint, List<uint>>();
        var markers = g.GetSubrowExcelSheet<MapMarker>(Language.English)!;
        foreach (var m in maps)
        {
            if (m.TerritoryType.RowId == 0 || m.Id.ExtractText().Length == 0) continue;
            if (!byZone.TryGetValue(m.PlaceName.RowId, out var l)) byZone[m.PlaceName.RowId] = l = [];
            l.Add(m.RowId);
            if (m.MapMarkerRange != 0 && markers.TryGetRow(m.MapMarkerRange, out var rows))
                foreach (var r in rows) if (r.PlaceNameSubtext.RowId != 0) labels.TryAdd((m.RowId, r.PlaceNameSubtext.RowId), (r.X, r.Y));
        }
        var places = S<PlaceName>();
        string Place(uint id) => places.GetRowOrDefault(id)?.Name.ExtractText() ?? "";
        Spot? Near(uint map, uint place) => map == 0 ? null : labels.TryGetValue((map, place), out var p) ? new(map, p.X, p.Y, Place(place), true) : null;
        Spot Exact(uint map, double x, double y, uint place) => new(map, Math.Round(x), Math.Round(y), Place(place), false);
        double Px(uint map, float w, bool y) { var m = maps.GetRow(map); return (w + (y ? m.OffsetY : m.OffsetX)) * (m.SizeFactor == 0 ? 100 : m.SizeFactor) / 100.0 + 1024; }

        var challenges = S<ContentsNote>().Where(c => c.RowId != 0 && c.Name.ExtractText().Length > 0).Select(c => new Challenge(c.RowId, c.Name.ExtractText(), Flat(c.Description.ExtractText()),
            c.ContentType.ValueNullable?.Name.ExtractText() ?? "", c.RequiredAmount, c.ReqUnlock.RowId, c.LevelUnlock, c.GilRward, c.MenuOrder)).ToList();

        // Hunting log rows are class*10000 + rank*10 + entry + 1.
        var names = S<BNpcName>(); string Mob(uint id) => Title(names.GetRowOrDefault(id)?.Singular.ExtractText() ?? "");
        var jobs = S<ClassJob>(); var logNames = new Dictionary<uint, string>();
        foreach (var k in new uint[] { 1, 2, 3, 4, 5, 6, 7, 26, 29 }) logNames[k] = Title(jobs.GetRow(k).Name.ExtractText());
        foreach (var k in new uint[] { 1, 2, 3 }) logNames[k * 100] = S<GrandCompany>().GetRow(k).Name.ExtractText();
        var log = new List<LogEntry>();
        foreach (var n in S<MonsterNote>())
        {
            var key = n.RowId / 10000; var at = (int)(n.RowId % 10000) - 1;
            if (at < 0 || !logNames.ContainsKey(key)) continue;
            var targets = new List<LogTarget>();
            for (var i = 0; i < n.MonsterNoteTarget.Count; i++)
            {
                if (n.Count[i] == 0 || n.MonsterNoteTarget[i].ValueNullable is not { } t || t.BNpcName.RowId == 0) { targets.Add(new("", 0, [])); continue; }
                var spots = new List<Spot>();
                for (var z = 0; z < t.PlaceNameZone.Count; z++)
                    if (t.PlaceNameZone[z].RowId != 0 && byZone.TryGetValue(t.PlaceNameZone[z].RowId, out var zm) && zm.Select(m => Near(m, t.PlaceNameLocation[z].RowId)).FirstOrDefault(s => s is not null) is { } spot) spots.Add(spot);
                targets.Add(new(Mob(t.BNpcName.RowId), n.Count[i], [.. spots]));
            }
            if (targets.Any(t => t.Need > 0)) log.Add(new(key, at / 10, at % 10, n.Name.ExtractText(), n.Reward, [.. targets]));
        }

        var types = S<MobHuntOrderType>().Where(t => t.OrderStart.RowId != 0 || t.RowId == 0).Select(t => new BillType((int)t.RowId, Title(t.EventItem.ValueNullable?.Name.ExtractText() ?? ""),
            // The bills come in groups of four per expansion; A Realm Reborn has 0 and 4, and Heavensward 1, 2, 3 and 5.
            S<ExVersion>().GetRowOrDefault(t.RowId is 0 or 4 ? 0 : t.RowId < 6 ? 1 : (t.RowId - 6) / 4 + 2)?.Name.ExtractText() ?? "", t.Type == 2, t.Quest.RowId)).ToList();
        var bills = new Dictionary<uint, List<BillTarget>>();
        foreach (var rows in g.GetSubrowExcelSheet<MobHuntOrder>(Language.English)!)
        {
            var l = new List<BillTarget>();
            foreach (var o in rows)
            {
                if (o.Target.ValueNullable is not { } t || o.NeededKills == 0) continue;
                var w = o.MobHuntReward.ValueNullable;
                var spot = Near(t.Map.RowId, t.PlaceName.RowId) ?? (t.Map.RowId != 0 ? new Spot(t.Map.RowId, -1, -1, Place(t.PlaceName.RowId), true) : null);
                l.Add(new(Mob(t.Name.RowId), o.NeededKills, t.FATE.RowId != 0, spot, w?.ExpReward ?? 0, w?.GilReward ?? 0, w?.CurrencyReward ?? 0));
            }
            if (l.Count > 0) bills[rows.RowId] = l;
        }

        var duties = S<ContentFinderCondition>().Where(c => c.Name.ExtractText().Length > 0).ToList();
        string Duty(ContentFinderCondition c) => Title(c.Name.ExtractText());
        var instances = S<InstanceContent>(); var bingo = new Dictionary<uint, BingoOrder>();
        foreach (var o in S<WeeklyBingoOrderData>())
        {
            if (o.RowId == 0) continue;
            uint max = o.Data.RowId, min = o.Unknown2;
            bool In(ContentFinderCondition c) => c.ClassJobLevelRequired >= min && c.ClassJobLevelRequired <= max;
            IEnumerable<ContentFinderCondition> list = o.Type switch
            {
                0 => instances.GetRowOrDefault(max)?.ContentFinderCondition.ValueNullable is { } one ? [one] : [],
                1 => duties.Where(c => c.ContentType.RowId == 2 && c.ClassJobLevelRequired == max),
                2 => duties.Where(c => c.ContentType.RowId == 2 && In(c)),
                4 => S<WeeklyBingoMultipleOrder>().GetRowOrDefault(max)?.Content.Select(c => c.ValueNullable?.ContentFinderCondition.ValueNullable).Where(c => c is { RowId: not 0 }).Select(c => c!.Value) ?? [],
                5 => duties.Where(c => c.ContentType.RowId == 2 && In(c) && !(c.ClassJobLevelRequired >= 50 && c.ClassJobLevelRequired % 10 == 0)),
                6 => duties.Where(c => c.ContentType.RowId == 2 && c.HighLevelRoulette && In(c) && c.ClassJobLevelRequired % 10 == 0),
                7 => duties.Where(c => c.ContentType.RowId == 4 && In(c)),
                8 => duties.Where(c => c.ContentType.RowId == 5 && c.ContentMemberType.RowId == 4 && In(c)),
                9 => duties.Where(c => c.ContentType.RowId == 5 && c.ContentMemberType.RowId == 3 && c.NormalRaidRoulette && In(c)),
                _ => [],
            };
            var d = list.Select(Duty).Distinct().ToArray();
            var text = Flat(o.Text.ValueNullable?.Description.ExtractText() ?? "");
            bingo[o.RowId] = new(o.Type == 0 || text.Length == 0 ? d.FirstOrDefault() ?? "" : text, o.Type == 0 ? [] : d);
        }

        var vistas = S<Adventure>().Where(a => a.Name.ExtractText().Length > 0).Select(a =>
        {
            var l = a.Level.ValueNullable; var map = l?.Map.RowId ?? 0;
            return new Vista((int)(a.RowId - 0x210000), a.Name.ExtractText(), l is { } p && map != 0 ? Exact(map, Px(map, p.X, false), Px(map, p.Z, true), a.PlaceName.RowId) : null,
                l?.Territory.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? "", a.Emote.ValueNullable?.Name.ExtractText() ?? "", a.MinTime, a.MaxTime, Flat(a.Impression.ExtractText()));
        }).ToList();

        var crafts = S<CraftType>();
        LogItem Craft(Recipe r) => new(r.RowId, r.ItemResult.Value.Name.ExtractText(), crafts.GetRow(r.CraftType.RowId).Name.ExtractText(), r.RecipeLevelTable.Value.ClassJobLevel, r.RecipeLevelTable.Value.Stars, []);
        var recipes = S<Recipe>().Where(r => r.RowId != 0 && r.ItemResult.RowId != 0 && r.ItemResult.ValueNullable?.Name.ExtractText().Length > 0).ToList();

        // Gathering: item -> points -> the exported position of each point's group.
        var zoneMap = S<TerritoryType>().ToDictionary(t => t.RowId, t => t.Map.RowId);
        var gpoints = S<GatheringPoint>(); var spotsOfBase = new Dictionary<uint, List<GatheringPoint>>();
        foreach (var p in gpoints) if (p.TerritoryType.RowId > 1 && p.PlaceName.RowId != 0) { if (!spotsOfBase.TryGetValue(p.GatheringPointBase.RowId, out var l)) spotsOfBase[p.GatheringPointBase.RowId] = l = []; l.Add(p); }
        var exported = S<ExportedGatheringPoint>(); var gather = new Dictionary<uint, (string Kind, List<Spot> Spots)>();
        foreach (var b in S<GatheringPointBase>())
        {
            if (!spotsOfBase.TryGetValue(b.RowId, out var ps) || b.GatheringType.RowId > 3) continue;
            var p = ps[0]; var map = zoneMap.GetValueOrDefault(p.TerritoryType.RowId);
            Spot? s = map == 0 ? null : exported.GetRowOrDefault(b.RowId) is { X: not 0 } e ? Exact(map, Px(map, e.X, false), Px(map, e.Y, true), p.PlaceName.RowId) : Near(map, p.PlaceName.RowId);
            foreach (var i in b.Item.Select(i => i.RowId).Where(i => i != 0).Distinct())
            {
                if (!gather.TryGetValue(i, out var e2)) gather[i] = e2 = (b.GatheringType.RowId < 2 ? "Mining" : "Botany", []);
                if (s is not null && e2.Spots.Count < 6 && !e2.Spots.Contains(s)) e2.Spots.Add(s);
            }
        }
        var items = S<Item>();
        LogItem? Named(uint id, uint item, string group, int level, int stars, IEnumerable<Spot> spots) => items.GetRowOrDefault(item)?.Name.ExtractText() is { Length: > 0 } n ? new(id, n, group, level, stars, [.. spots]) : null;
        var gathering = S<GatheringItem>().Where(i => i.RowId != 0 && i.Item.RowId is > 0 and < 1_000_000 && gather.ContainsKey(i.RowId))
            .Select(i => Named(i.RowId, i.Item.RowId, gather[i.RowId].Kind, i.GatheringItemLevel.Value.GatheringItemLevel, i.GatheringItemLevel.Value.Stars, gather[i.RowId].Spots)).OfType<LogItem>().ToList();

        // Fishing spots give map-picture coordinates directly.
        var caughtAt = new Dictionary<uint, List<Spot>>();
        foreach (var f in S<FishingSpot>())
        {
            var map = zoneMap.GetValueOrDefault(f.TerritoryType.RowId);
            if (map == 0 || f.X == 0) continue;
            foreach (var i in f.Item.Where(i => i.RowId != 0)) { if (!caughtAt.TryGetValue(i.RowId, out var l)) caughtAt[i.RowId] = l = []; if (l.Count < 6) l.Add(Exact(map, f.X, f.Z, f.PlaceName.RowId)); }
        }
        var fish = S<FishParameter>().Where(f => f.IsInLog).Select(f => Named(f.RowId, f.Item.RowId, f.FishingRecordType.ValueNullable?.Addon.ValueNullable?.Text.ExtractText() ?? "", f.GatheringItemLevel.Value.GatheringItemLevel, f.GatheringItemLevel.Value.Stars, caughtAt.GetValueOrDefault(f.Item.RowId) ?? [])).OfType<LogItem>().ToList();
        var spearAt = new Dictionary<uint, List<Spot>>(); var bases = S<GatheringPointBase>();
        foreach (var n in S<SpearfishingNotebook>())
        {
            var map = zoneMap.GetValueOrDefault(n.TerritoryType.RowId);
            if (map == 0 || n.X == 0 || n.GatheringPointBase.ValueNullable is not { } b) continue;
            foreach (var i in b.Item.Where(i => i.RowId != 0)) { if (!spearAt.TryGetValue(i.RowId, out var l)) spearAt[i.RowId] = l = []; if (l.Count < 6) l.Add(Exact(map, n.X, n.Y, n.PlaceName.RowId)); }
        }
        var spear = S<SpearfishingItem>().Where(f => f.RowId is >= 20000 and < 30000 && f.Item.RowId != 0)
            .Select(f => Named(f.RowId, f.Item.RowId, f.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? "", f.GatheringItemLevel.Value.GatheringItemLevel, f.GatheringItemLevel.Value.Stars, spearAt.GetValueOrDefault(f.RowId) ?? [])).OfType<LogItem>().ToList();

        var feats = S<Lumina.Excel.Sheets.Achievement>().Where(a => a.RowId != 0 && a.Name.ExtractText().Length > 0 && a.AchievementCategory.ValueNullable is { HideCategory: false }).Select(a =>
        {
            var c = a.AchievementCategory.Value;
            // Anything the game hides, or that names a quest or duty, can give the story away.
            var story = a.AchievementHideCondition.RowId != 0 || a.Key.Is<Quest>() || a.Data.Any(d => d.RowId != 0 && (d.Is<Quest>() || d.Is<ContentFinderCondition>() || d.Is<InstanceContent>()));
            return new Feat(a.RowId, a.Name.ExtractText(), Flat(a.Description.ExtractText()), $"{c.AchievementKind.ValueNullable?.Name.ExtractText()} · {c.Name.ExtractText()}", a.Points, story);
        }).ToList();

        var zones = S<FateProgressUI>().Where(f => f.Location.RowId > 1).Select(f => new FateZone(f.Location.RowId, f.Location.Value.PlaceName.ValueNullable?.Name.ExtractText() ?? "", f.Location.Value.PlaceNameRegion.ValueNullable?.Name.ExtractText() ?? "",
            f.Location.Value.Map.RowId, [f.ReqFatesToRank2, f.ReqFatesToRank3, f.ReqFatesToRank4], f.DisplayOrder)).ToList();

        return new Catalog
        {
            Challenges = challenges, HuntingLog = log, LogNames = logNames, BillTypes = types, Bills = bills, Bingo = bingo, Vistas = vistas,
            Recipes = [.. recipes.Where(r => r.RowId < 30000).Select(Craft)], UntrackedRecipes = recipes.Count(r => r.RowId >= 30000),
            Gathering = gathering, Fish = fish, Spearfish = spear, Achievements = feats, FateZones = zones,
            Leves = S<Leve>().Where(l => l.RowId != 0 && l.Name.ExtractText().Length > 0).ToDictionary(l => l.RowId, l => l.Name.ExtractText()),
        };
    }

    /// <summary>Exact places of quest objectives.</summary>
    public static Spot? FromLevel(Lumina.GameData g, uint id)
    {
        if (g.GetExcelSheet<Level>(Language.English)!.GetRowOrDefault(id) is not { } l || l.Map.ValueNullable is not { RowId: not 0 } m) return null;
        double P(float w, short off) => Math.Round((w + off) * (m.SizeFactor == 0 ? 100 : m.SizeFactor) / 100.0 + 1024);
        return new(m.RowId, P(l.X, m.OffsetX), P(l.Z, m.OffsetY), m.PlaceName.ValueNullable?.Name.ExtractText() ?? "", false);
    }
}
