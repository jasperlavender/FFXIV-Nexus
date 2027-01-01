using Nexus.Protocol;

namespace Nexus.Shared.Game;

/// <summary>The latest facts from the game. Checks and trims everything before other code sees it.</summary>
public sealed class GameState
{
    private readonly Lock _gate = new();
    public bool Connected { get; private set; }
    public HelloMsg? Hello { get; private set; }
    public bool LoggedIn { get; private set; }
    public ZoneMsg? Zone { get; private set; }
    public PosMsg? Pos { get; private set; }
    public FatesMsg? Fates { get; private set; }
    public long FatesClockOffset { get; private set; }
    public TeleportsMsg? Teleports { get; private set; }
    public PartyMsg? Party { get; private set; }
    public ProgressMsg? Progress { get; private set; }
    public LogsMsg? Logs { get; private set; }
    public GroupsMsg? Groups { get; private set; }
    public QuestMarksMsg? QuestMarks { get; private set; }
    private readonly Dictionary<(string, int), SocialMsg> _social = [];
    public SocialMsg[] Social { get { lock (_gate) return [.. _social.Values.OrderBy(s => s.Kind, StringComparer.Ordinal).ThenBy(s => s.Index)]; } }

    /// <summary>Why the game plugin and this app can't talk, for example because one of them needs an update.</summary>
    public string? LinkProblem { get; private set; }
    public void Trouble(string? problem) { if (LinkProblem == problem) return; LinkProblem = problem; Raise("game"); }

    /// <summary>Topic that changed: game, pos, fates or teleports.</summary>
    public event Action<string>? Changed;

    public void Connect(HelloMsg hello) { lock (_gate) { Clear(); Connected = true; Hello = hello; } Raise("game", "fates", "teleports", "party", "activities", "social"); }

    public void Disconnect() { lock (_gate) { Clear(); Connected = false; Hello = null; } Raise("game", "fates", "teleports", "party", "activities", "social"); }

    private void Clear() { LoggedIn = false; Zone = null; Pos = null; Fates = null; Teleports = null; Party = null; Progress = null; Logs = null; Groups = null; QuestMarks = null; _social.Clear(); }

    /// <summary>The position together with the zone it belongs to.</summary>
    public (PosMsg? Pos, uint Territory) Where { get { lock (_gate) return (Pos, Zone?.TerritoryId ?? 0); } }

    public bool Apply(LinkFrame f)
    {
        switch (f.T)
        {
            case "session" when f.Session is { } s:
                lock (_gate) { if (!s.LoggedIn) Clear(); LoggedIn = s.LoggedIn; }
                Raise("game", "fates", "teleports", "party", "activities", "social");
                return true;
            case "zone" when f.Zone is { } z && z.SizeFactor is > 0 and <= 2000 && Short(z.Name) && Short(z.Sub) && Short(z.Region) && z.MapPath.Length <= 32:
                lock (_gate)
                {
                    if (Zone?.TerritoryId != z.TerritoryId) { Fates = null; Pos = null; }
                    Zone = z; LoggedIn = true;
                }
                Raise("game", "fates");
                return true;
            case "pos" when f.Pos is { } p && Finite(p.X, p.Y, p.Z, p.Rot):
                lock (_gate) Pos = p;
                Raise("pos");
                return true;
            case "fates" when f.Fates is { } t && t.List.Length <= 128 && t.List.All(Good):
                lock (_gate) { Fates = t; FatesClockOffset = t.ServerTime - DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }
                Raise("fates");
                return true;
            case "teleports" when f.Teleports is { } a && a.List.Length <= 3000 && a.List.All(e => Short(e.Name) && Short(e.Zone) && Short(e.Region) && e.Key.Length <= 40):
                lock (_gate) Teleports = a;
                Raise("teleports");
                return true;
            case "party" when f.Party is { } g && g.List.Length <= 48 && g.List.All(Good):
                lock (_gate) Party = g;
                Raise("party");
                return true;
            case "progress" when f.Progress is { } p && Good(p):
                lock (_gate) Progress = p;
                Raise("activities");
                return true;
            case "questmarks" when f.QuestMarks is { } q && q.List.Length <= 200 && q.List.All(m => Short(m.Name) && Finite(m.X, m.Z, 0, 0) && m.Radius is >= 0 and <= 500)
                && (q.Notes ?? []).Length <= 200 && (q.Notes ?? []).All(n => n.About.Length <= GameLink.MaxStory):
                lock (_gate) QuestMarks = q;
                Raise("activities");
                return true;
            case "logs" when f.Logs is { } l && Who(l.Who) && new[] { l.Quests, l.Vistas, l.Recipes, l.Gathering, l.Fish, l.Spearfish, l.Achievements }.All(b => b is null || b.Length <= 16_000):
                lock (_gate) Logs = l;
                Raise("activities");
                return true;
            case "social" when f.Social is { } s && s.Kind is "friends" or "fc" or "ls" or "cwls" && f.Social!.Index is >= 0 and < 16 && Short(f.Social.Title) && f.Social.List.Length <= 1024 && f.Social.List.All(Good):
                lock (_gate) _social[(f.Social.Kind, f.Social.Index)] = f.Social;
                Raise("social");
                return true;
            case "groups" when f.Groups is { } g && Short(g.FreeCompany) && g.Linkshells.Length <= 16 && g.CrossLinkshells.Length <= 16 && g.Linkshells.Concat(g.CrossLinkshells).All(Short):
                lock (_gate) Groups = g;
                Raise("social");
                return true;
            case "ping":
                return true;
            default:
                return false;
        }
    }

    private static bool Good(FateMsg f) =>
        Finite(f.X, f.Y, f.Z, f.Radius) && Short(f.Name) && (f.Objective is null || f.Objective.Length < 600)
        && f.Progress is >= 0 and <= 100 && f.Duration is >= 0 and < 86400;

    private static bool Who(string w) => w.Length is > 0 and <= 40 && w.All(char.IsAsciiHexDigit);
    private static bool Good(ProgressMsg p) => Who(p.Who) && p.Jobs.Length <= 100 && p.Problems.Length <= 20 && p.Problems.All(Short)
        && p.Challenge is null or { Done.Length: <= 1000, Counts.Length: <= 100 } && p.HuntingLog is null or { Length: <= 20 } && (p.HuntingLog ?? []).All(h => h.Counts.Length <= 20 && h.Counts.All(c => c.Length <= 8))
        && (p.Bills ?? []).Length <= 64 && (p.Bills ?? []).All(b => b.Kills.Length <= 8) && p.Bingo is null or { Tasks.Length: <= 16, Grid: null or { Length: 16 } }
        && p.SharedFates is null or { Zones.Length: <= 64 } && (p.Leves ?? []).Length <= 64 && (p.Quests ?? []).Length <= 64
        && (p.Quests ?? []).All(q => Short(q.Name) && (q.About ?? "").Length <= GameLink.MaxStory && (q.Story ?? "").Length <= GameLink.MaxStory && q.Objectives.Length <= 32 && q.Objectives.All(o => o.Text.Length <= 400 && o.Levels.Length <= 32));
    private static bool Good(SocialMember m) => Who(m.Key) && Short(m.Name) && Short(m.World) && Short(m.Now) && Short(m.Area) && Short(m.Job) && Short(m.Status) && Short(m.Tag);

    private static bool Good(PartyMember m) =>
        Finite(m.X, m.Y, m.Z) && Short(m.Name) && Short(m.World) && Short(m.Area) && m.Key.Length <= 40 && m.Job.Length <= 8 && m.JobId < 256
        && m.Role is "tank" or "healer" or "dps" or "other" && m.Place is "near" or "party" or "away" or "unknown" && m.Hp is >= 0 and <= 100;

    private static bool Short(string? s) => s is null || s.Length <= 200;
    private static bool Finite(params ReadOnlySpan<float> v) { foreach (var x in v) if (!float.IsFinite(x) || MathF.Abs(x) > 100_000) return false; return true; }
    private void Raise(params ReadOnlySpan<string> topics) { foreach (var t in topics) Changed?.Invoke(t); }
}
