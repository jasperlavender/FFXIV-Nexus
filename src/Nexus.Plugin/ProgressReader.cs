using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Achievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using Map = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;
using ContentsNote = FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsNote;
using Nexus.Protocol;
using Nexus.Shared.Game;

namespace Nexus.Plugin;

/// <summary>
/// Reads progress from memory the client already filled. Never calls anything that asks the server for data and
/// never opens a window, so sections the game hasn't loaded stay null.
/// </summary>
internal sealed unsafe class ProgressReader
{
    private readonly IDataManager data; private readonly ISeStringEvaluator text;
    // Order of the game's own table: seven base classes, Arcanist, the three companies, Rogue.
    private static readonly uint[] LogKeys = [1, 2, 3, 4, 5, 6, 7, 26, 100, 200, 300, 29];
    private readonly Dictionary<(uint, int), Step> _steps = [];
    private sealed record Step(QuestObjective[] Objectives, string? About, string? Story);
    private readonly Dictionary<uint, string?> _about = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, Lumina.Text.ReadOnly.ReadOnlySeString?> _read = new();
    private System.Threading.Tasks.Task _reading = System.Threading.Tasks.Task.CompletedTask;
    private uint[] _recipes = [], _gathering = [], _fish = [], _spear = [], _quests = [], _achievements = [];
    private readonly Dictionary<string, (int Hash, string Bits)> _bits = [];
    private readonly System.Threading.Tasks.Task _rows;
    private SharedFateProgress? _shared;
    private string? _who;

    public ProgressReader(IDataManager data, ISeStringEvaluator text)
    {
        this.data = data; this.text = text;
        // Which rows count is worked out once, away from the game's thread.
        _rows = System.Threading.Tasks.Task.Run(() =>
        {
            _recipes = Rows<Recipe>(r => r.RowId is > 0 and < 30000 && r.ItemResult.RowId != 0);
            _gathering = Rows<GatheringItem>(r => r.RowId is > 0 and <= ushort.MaxValue && r.Item.RowId != 0);
            _fish = Rows<FishParameter>(r => r.IsInLog);
            _spear = Rows<SpearfishingItem>(r => r.RowId is >= 20000 and < 30000 && r.Item.RowId != 0);
            _quests = Rows<Quest>(r => r.RowId > 65536);
            _achievements = Rows<Lumina.Excel.Sheets.Achievement>(r => r.RowId > 0);
        });
    }

    public void Finish() { try { System.Threading.Tasks.Task.WaitAll([_rows, _reading], 2000); } catch (AggregateException) { } }
    public bool Ready => _rows.IsCompletedSuccessfully;

    public ProgressMsg Small(string who, long now)
    {
        if (_who != who) { _who = who; _shared = null; _steps.Clear(); _about.Clear(); _bits.Clear(); }
        var bad = new List<string>();
        T? Try<T>(string name, Func<T?> read) where T : class { try { return read(); } catch (Exception) { bad.Add(name); return null; } }
        var ps = PlayerState.Instance();
        var jobs = Try("jobs", () => data.GetExcelSheet<ClassJob>().Where(j => j.RowId != 0 && j.ExpArrayIndex >= 0).Select(j => new JobLevel(j.RowId, ps->ClassJobLevels[j.ExpArrayIndex])).Where(j => j.Level > 0).ToArray()) ?? [];
        return new ProgressMsg(who, jobs, ps->GrandCompany, Try("challenge", Challenge), Try("huntinglog", () => HuntingLog(jobs, ps->GrandCompany)), Try("bills", Bills), Try("bingo", Bingo),
            Try("sharedfates", () => SharedFates(now)), Try("quests", Quests), Try("leves", Leves), Try("timers", Timers) ?? new TimerInfo(null, null, null, null, null), [.. bad]);
    }

    private static ChallengeProgress? Challenge()
    {
        var c = ContentsNote.Instance();
        if (c == null) return null;
        var done = new List<uint>();
        for (var i = 1; i <= c->CompletionFlagsBitArray.BitCount; i++) if (c->IsContentNoteComplete(i)) done.Add((uint)i);
        var loaded = c->State == ContentsNote.ContentsNoteState.Loaded;
        var counts = new List<CountOf>();
        if (loaded) for (var k = 0; k < Math.Min((int)c->DisplayCount, c->DisplayIds.Length); k++) if (c->DisplayIds[k] > 0) counts.Add(new((uint)c->DisplayIds[k], c->DisplayStatuses[k]));
        return new(loaded, [.. done], [.. counts]);
    }

    private static HuntingLogProgress[]? HuntingLog(JobLevel[] jobs, int company)
    {
        var m = MonsterNoteManager.Instance();
        if (m == null) return null;
        var list = new List<HuntingLogProgress>();
        for (var i = 0; i < LogKeys.Length && i < m->RankData.Length; i++)
        {
            var key = LogKeys[i];
            if (key >= 100 ? key != company * 100 : !jobs.Any(j => j.Job == key)) continue;
            ref var r = ref m->RankData[i];
            if (r.Rank is < 0 or > 5) continue; // locked classes can hold leftovers
            var counts = new int[r.RankData.Length][];
            for (var e = 0; e < counts.Length; e++) { counts[e] = new int[r.RankData[e].Counts.Length]; for (var t = 0; t < counts[e].Length; t++) counts[e][t] = r.RankData[e].Counts[t]; }
            list.Add(new(key, r.Rank, counts));
        }
        return [.. list];
    }

    private static HuntBill[]? Bills()
    {
        var h = MobHunt.Instance();
        if (h == null) return null;
        var list = new List<HuntBill>();
        for (byte i = 0; i < h->CurrentKills.Length; i++)
            list.Add(new(i, h->IsMarkBillUnlocked(i), h->IsMarkBillObtained(i), Row(h->ObtainedMarkId[i] == 0 ? 0 : h->GetObtainedHuntOrderRowId(i)), Row(h->AvailableMarkId[i] == 0 ? 0 : h->GetAvailableHuntOrderRowId(i)), h->CurrentKills[i].Counts.ToArray()));
        return [.. list];
        static uint Row(int r) => r > 0 ? (uint)r : 0;
    }

    private static BingoProgress? Bingo()
    {
        var p = PlayerState.Instance();
        if (!p->HasWeeklyBingoJournal) return new(false, false, 0, 0, 0, [], null);
        var tasks = new BingoTask[16]; var grid = new bool[16];
        for (var i = 0; i < 16; i++) { tasks[i] = new(p->WeeklyBingoOrderData[i], (int)p->GetWeeklyBingoTaskStatus(i)); grid[i] = p->IsWeeklyBingoStickerPlaced(i); }
        // The sticker positions are only passed on when they agree with the game's own count.
        var placed = p->WeeklyBingoNumPlacedStickers;
        return new(true, p->IsWeeklyBingoExpired(), p->GetWeeklyBingoExpireUnixTimestamp(), placed, (int)p->WeeklyBingoNumSecondChancePoints, tasks, grid.Count(g => g) == placed ? grid : null);
    }

    private SharedFateProgress? SharedFates(long now)
    {
        var a = AgentFateProgress.Instance();
        if (a == null || !a->IsAgentActive()) return _shared; // only read while the player has the window open
        var zones = new List<SharedFateZone>();
        foreach (ref var tab in a->Tabs) foreach (ref var z in tab.Zones) if (z.TerritoryTypeId != 0) zones.Add(new(z.TerritoryTypeId, z.CurrentRank, z.FateProgress));
        if (zones.All(z => z.Rank == 0) || // the window is open but its data hasn't arrived
             (_shared is { } old && old.Zones.Length > zones.Count)) return _shared;
        if (_shared is null || !_shared.Zones.SequenceEqual(zones) || now - _shared.At > 60) _shared = new(now, [.. zones]);
        return _shared;
    }

    private static uint[]? Leves()
    {
        var q = QuestManager.Instance(); var list = new List<uint>();
        foreach (ref var l in q->LeveQuests) if (l.LeveId != 0 && !l.IsHidden) list.Add(l.LeveId);
        return [.. list];
    }

    private static TimerInfo Timers()
    {
        var q = QuestManager.Instance(); var ui = UIState.Instance();
        static long? T(long v) => v > 1_000_000_000 ? v : null;
        return new(q->NumLeveAllowances, T(QuestManager.GetNextLeveAllowancesUnixTimestamp()), (int)q->GetBeastTribeAllowance(), T(ui->NextMapAllowanceTimestamp), T(ui->NextChallengeLogResetTimestamp));
    }

    // ---- quests -----------------------------------------------------------------------------------

    private QuestProgress[]? Quests()
    {
        var list = new List<QuestProgress>();
        foreach (ref var w in QuestManager.Instance()->NormalQuests)
        {
            if (w.QuestId == 0 || w.IsHidden) continue;
            var id = w.QuestId + 65536u;
            if (!data.GetExcelSheet<Quest>().TryGetRow(id, out var q)) continue;
            if (!_steps.TryGetValue((id, w.Sequence), out var s)) { if (_steps.Count > 200) _steps.Clear(); _steps[(id, w.Sequence)] = s = ReadStep(q, w.Sequence); }
            // Each kind of quest has a row of map symbols: 3 is under way, 5 is ready to hand in.
            var icons = q.EventIconType.ValueNullable?.MapIconAvailable ?? 0;
            list.Add(new(id, Plain(q.Name), w.Sequence, w.IsPriority, s.Objectives, icons is >= 71000 and < 72000 ? icons + (w.Sequence == 255 ? 5u : 3u) : 0, s.About, s.Story));
        }
        return [.. list];
    }

    /// <summary>The game keeps each quest's texts in a sheet of its own. The keys tell what a line is for.</summary>
    private Dictionary<string, Lumina.Text.ReadOnly.ReadOnlySeString>? Texts(string name)
    {
        var under = name.LastIndexOf('_');
        if (under < 0 || name.Length < under + 4) return null;
        var texts = new Dictionary<string, Lumina.Text.ReadOnly.ReadOnlySeString>();
        foreach (var r in data.GetExcelSheet<RawRow>(name: $"quest/{name.Substring(under + 1, 3)}/{name}")) texts.TryAdd(r.ReadStringColumn(0).ExtractText(), r.ReadStringColumn(1));
        return texts;
    }

    private Step ReadStep(Quest q, int sequence)
    {
        var name = q.Id.ExtractText();
        if (Texts(name) is not { } texts) return new([], null, null);
        var entry = $"TEXT_{name.ToUpperInvariant()}_SEQ_";
        var written = texts.Where(t => t.Key.StartsWith(entry, StringComparison.Ordinal) && !t.Value.IsEmpty && t.Value.ExtractText().Trim().Length > 0).Select(t => int.TryParse(t.Key.AsSpan(entry.Length), out var n) ? n : -1).ToArray();
        string? Entry(int? n) => n is { } i && texts.TryGetValue($"{entry}{i:00}", out var s) ? Story(s) : null;
        return new(Objectives(q, name, texts, sequence), Entry(0), Entry(QuestFacts.Entry(written, q.TodoParams.Select(t => (int)t.ToDoCompleteSeq), sequence)));
    }

    private QuestObjective[] Objectives(Quest q, string name, Dictionary<string, Lumina.Text.ReadOnly.ReadOnlySeString> texts, int sequence)
    {
        var list = new List<QuestObjective>();
        for (var i = 0; i < q.TodoParams.Count; i++)
        {
            var t = q.TodoParams[i];
            if (t.ToDoCompleteSeq != sequence || t.ToDoCompleteSeq == 0) continue;
            if (!texts.TryGetValue($"TEXT_{name.ToUpperInvariant()}_TODO_{i:00}", out var s) || Plain(s) is not { Length: > 0 } line) continue;
            list.Add(new(line, [.. t.ToDoLocation.Where(l => l.RowId != 0).Select(l => l.RowId).Distinct()]));
        }
        return [.. list];
    }

    private string Plain(Lumina.Text.ReadOnly.ReadOnlySeString s)
    {
        var t = Filled(s).Replace('\n', ' ').Trim();
        return t.Length > 300 ? t[..300] : t;
    }

    private string? Story(Lumina.Text.ReadOnly.ReadOnlySeString s)
    {
        var t = Filled(s).Trim();
        return t.Length == 0 ? null : t.Length > GameLink.MaxStory ? t[..GameLink.MaxStory] : t;
    }

    /// <summary>The game fills in the character's name and picks the wording that fits them.</summary>
    private string Filled(Lumina.Text.ReadOnly.ReadOnlySeString s)
    {
        string t;
        try { t = text.Evaluate(s, default, null).ExtractText(); } catch (Exception) { t = s.ExtractText(); }
        return t.Replace("\r", "");
    }

    /// <summary>
    /// Descriptions of quests that can be started. A zone can have dozens, so their files are read away from the
    /// game's thread and the descriptions follow with the next look at the markers.
    /// </summary>
    private QuestNote[] Notes(List<QuestMark> marks)
    {
        var ids = marks.Where(m => m.Available).Select(m => m.Id).Distinct().ToArray(); var unread = new List<uint>(); var some = 15; // the rest follows at the next look
        if (_about.Count > 500) { _about.Clear(); if (_reading.IsCompleted) _read.Clear(); }
        foreach (var id in ids)
            if (!_about.ContainsKey(id)) { if (!_read.TryGetValue(id, out var s)) unread.Add(id); else if (some-- > 0) _about[id] = s is { } t ? Story(t) : null; }
        if (unread.Count > 0 && _reading.IsCompleted)
            _reading = System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var id in unread)
                    try { _read[id] = data.GetExcelSheet<Quest>().TryGetRow(id, out var q) && q.Id.ExtractText() is var name && Texts(name)?.TryGetValue($"TEXT_{name.ToUpperInvariant()}_SEQ_00", out var s) == true ? s : (Lumina.Text.ReadOnly.ReadOnlySeString?)null; }
                    catch (Exception) { _read[id] = null; } // a quest without a text file
            });
        return [.. ids.Where(id => _about.GetValueOrDefault(id) is not null).Select(id => new QuestNote(id, _about[id]!))];
    }

    /// <summary>The same lists the game's own map draws from. Quests that can be started are known only for areas the client has loaded.</summary>
    public QuestMarksMsg QuestMarks(uint territory)
    {
        var map = Map.Instance(); var list = new List<QuestMark>();
        if (map == null) return new(territory, []);
        foreach (ref var m in map->QuestMarkers) if (m.ObjectiveId != 0 && m.ShouldRender) Add(ref m, false);
        if (map->UnacceptedQuestMarkers.Count is > 0 and < 500)
            foreach (ref var m in map->UnacceptedQuestMarkers) if (m.ObjectiveId != 0) Add(ref m, true);
        if (list.Count > 200) list.RemoveRange(200, list.Count - 200);
        return new(territory, [.. list], Notes(list));

        void Add(ref MarkerInfo m, bool available)
        {
            if (m.MarkerData.Count is < 1 or > 64) return;
            var id = (m.ObjectiveId & 0xFFFF) + 65536; var name = m.Label.ToString();
            var level = data.GetExcelSheet<Quest>().TryGetRow(id, out var q) && q.ClassJobLevel.Count > 0 ? q.ClassJobLevel[0] : m.RecommendedLevel;
            foreach (ref var d in m.MarkerData.AsSpan())
                if (d.MapId != 0 && float.IsFinite(d.Position.X) && float.IsFinite(d.Position.Z))
                    list.Add(new(id, name, d.IconId, level, d.MapId, MathF.Round(d.Position.X, 1), MathF.Round(d.Position.Z, 1), float.IsFinite(d.Radius) ? Math.Clamp(MathF.Round(d.Radius), 0, 500) : 0, available));
        }
    }

    // ---- large logs -------------------------------------------------------------------------------

    public LogsMsg Logs(string who)
    {
        var ps = PlayerState.Instance(); var qm = QuestManager.Instance(); var ac = Achievement.Instance();
        return new LogsMsg(who,
            Bits("quests", qm->CompletedQuests, _quests, i => QuestManager.IsQuestComplete((ushort)(i - 65536)), 65536),
            Bits("vistas", ps->CompletedAdventures, [.. Enumerable.Range(0, ps->CompletedAdventuresBitArray.BitCount).Select(i => (uint)i)], ps->IsAdventureComplete),
            ps->SightseeingLogUnlockState,
            Bits("recipes", qm->CompletedRecipes, _recipes, QuestManager.IsRecipeComplete),
            Bits("gathering", qm->GatheredGatheringItems, _gathering, i => QuestManager.IsGatheringItemGathered((ushort)i)),
            Bits("fish", ps->CaughtFish, _fish, i => i < ps->CaughtFishBitArray.BitCount && ps->IsFishCaught(i)),
            Bits("spear", ps->CaughtSpearfish, _spear, i => i - 20000 < ps->CaughtSpearfishBitArray.BitCount && ps->IsSpearfishCaught(i), 20000),
            ac != null && ac->IsLoaded() ? Bits("achievements", ac->CompletedAchievements, _achievements, i => ac->IsComplete((int)i)) : null);
    }

    private uint[] Rows<T>(Func<T, bool> keep) where T : struct, IExcelRow<T> => [.. data.GetExcelSheet<T>().Where(keep).Select(r => r.RowId)];

    /// <summary>Asks the game's own check for each row, but only when the underlying memory changed.</summary>
    private string? Bits(string name, Span<byte> raw, uint[] rows, Func<uint, bool> done, uint offset = 0)
    {
        var h = new HashCode(); h.AddBytes(raw); var hash = h.ToHashCode();
        if (_bits.TryGetValue(name, out var last) && last.Hash == hash) return last.Bits;
        try
        {
            var bits = new byte[(rows.Length == 0 ? 0 : (rows[^1] - offset) / 8) + 1];
            foreach (var r in rows) if (done(r)) bits[(r - offset) / 8] |= (byte)(1 << (int)((r - offset) % 8));
            var s = Convert.ToBase64String(bits);
            _bits[name] = (hash, s);
            return s;
        }
        catch (Exception) { return null; }
    }
}
