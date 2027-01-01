using Lumina.Data;
using Lumina.Excel.Sheets;

namespace Nexus.Shared.Game;

public sealed record QuestReward(string Name, int Count, uint Icon, bool Hq = false);
public sealed record QuestBefore(uint Id, string Name);

/// <summary>
/// The fixed facts of one quest, from the user's own game files: what it asks for and what it gives.
/// Journal texts are not here on purpose. They come from the game, one step at a time.
/// </summary>
public sealed record QuestFacts(
    uint Id, string? Kind, string? Repeats, uint Banner, int Level, string[] Needs, QuestBefore[] Before, bool AnyBefore, string? Giver, string? GiverPlace,
    long Exp, bool ExpGrows, int Gil, QuestReward[] Items, string? ItemsNote, QuestReward[] Choice, QuestReward[] Unlocks, bool Secret)
{
    /// <summary>Every picture this quest names.</summary>
    public IEnumerable<uint> Icons() => Items.Concat(Choice).Concat(Unlocks).Select(r => r.Icon).Where(i => i != 0);

    public static QuestFacts? Read(Lumina.GameData g, uint id)
    {
        if (g.GetExcelSheet<Quest>(Language.English)!.GetRowOrDefault(id) is not { } q || q.Name.ExtractText().Length == 0) return null;
        static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
        static string? Or(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        var genre = q.JournalGenre.RowId == 0 ? null : q.JournalGenre.ValueNullable; var category = genre?.JournalCategory.ValueNullable;
        string?[] names = [Or(category?.Name.ExtractText()), Or(genre?.Name.ExtractText())];
        // "Seventh Umbral Era" adds nothing to "Seventh Umbral Era Main Scenario Quests", but "Daily Quests" does to "Omicron Quests".
        if (names[1]?.EndsWith("Sidequests", StringComparison.Ordinal) == true) names[0] = null;
        var kind = string.Join(" · ", names.Where((n, i) => n is not null && (i == 0 || names[0]?.Contains(n, StringComparison.OrdinalIgnoreCase) != true)));

        // ---- rewards ----
        var items = g.GetExcelSheet<Item>(Language.English)!;
        QuestReward? Thing(uint item, int count, bool hq = false) => item != 0 && count > 0 && items.GetRowOrDefault(item) is { } i && Or(i.Name.ExtractText()) is { } n ? new(n, count, i.Icon, hq) : null;
        // The game itself shows "???" for these, so nothing about the items is passed on.
        var secret = q.QuestRewardOtherDisplay.RowId != 0;
        List<QuestReward?> fixedOnes = [], choice = [], unlocks = []; string? note = null;
        if (!secret)
        {
            // In type 6 and 7 the row numbers are not items: 6 is a table by job, 7 a bonus by society rank.
            if (q.ItemRewardType is 6) note = "The reward depends on your job.";
            else if (q.ItemRewardType is 7) note = "An extra item depends on your society rank.";
            else
            {
                for (var i = 0; i < q.Reward.Count && i < q.ItemCountReward.Count; i++) fixedOnes.Add(Thing(q.Reward[i].RowId, q.ItemCountReward[i]));
                if (q.ItemRewardType is 3 or 5) note = "You may not get all of these. It depends on your character.";
            }
            for (var i = 0; i < q.ItemCatalyst.Count && i < q.ItemCountCatalyst.Count; i++) fixedOnes.Add(Thing(q.ItemCatalyst[i].RowId, q.ItemCountCatalyst[i]));
            fixedOnes.Add(Thing(q.CurrencyReward.RowId, (int)Math.Min(q.CurrencyRewardCount, 1_000_000)));
            if (q.TomestoneReward != 0) fixedOnes.Add(Thing(g.GetExcelSheet<TomestonesItem>(Language.English)!.Where(t => t.Tomestones.RowId == q.TomestoneReward).Select(t => t.Item.RowId).FirstOrDefault(), q.TomestoneCountReward));
            for (var i = 0; i < q.OptionalItemReward.Count && i < q.OptionalItemCountReward.Count; i++) choice.Add(Thing(q.OptionalItemReward[i].RowId, q.OptionalItemCountReward[i], i < q.OptionalItemIsHQReward.Count && q.OptionalItemIsHQReward[i]));

            QuestReward? Learn(string what, string? name, uint icon) => Or(name) is { } n ? new($"{what}{Title(n)}", 1, icon) : null;
            if (q.OtherReward.RowId != 0) unlocks.Add(Learn("", q.OtherReward.ValueNullable?.Name.ExtractText(), q.OtherReward.ValueNullable?.Icon ?? 0));
            if (q.ActionReward.RowId != 0) unlocks.Add(Learn("Action: ", q.ActionReward.ValueNullable?.Name.ExtractText(), q.ActionReward.ValueNullable?.Icon ?? 0));
            foreach (var a in q.GeneralActionReward) if (a.RowId != 0) unlocks.Add(Learn("Action: ", a.ValueNullable?.Name.ExtractText(), (uint)Math.Max(0, a.ValueNullable?.Icon ?? 0)));
            if (q.EmoteReward.RowId != 0) unlocks.Add(Learn("Emote: ", q.EmoteReward.ValueNullable?.Name.ExtractText(), q.EmoteReward.ValueNullable?.Icon ?? 0));
            // In story quests, the name of the duty can give away what is coming.
            if (q.InstanceContentUnlock.RowId != 0) unlocks.Add(category?.JournalSection.RowId is 0 or 1 or 2 ? new("A new duty", 1, 0) : Learn("Duty: ", q.InstanceContentUnlock.ValueNullable?.ContentFinderCondition.ValueNullable?.Name.ExtractText(), 0));
        }

        // The quest's own level sets its EXP. The official database shows the same numbers.
        var level = Math.Clamp(q.ClassJobLevel[0] + q.QuestLevelOffset, 1, 100);
        var grow = g.GetExcelSheet<ParamGrow>(Language.English)!.GetRowOrDefault((uint)level);
        var exp = q.ExpFactor == 0 || grow is not { } p ? 0 : (long)q.ExpFactor * p.ScaledQuestXP * p.QuestExpModifier / 100;

        // ---- requirements ----
        var needs = new List<string>();
        var job = q.ClassJobRequired.RowId != 0 ? Or(q.ClassJobRequired.ValueNullable?.Name.ExtractText()) : null;
        string Who(string? c) => Or(c) is null or "All Classes" ? "" : $", {Jobs(c!)}";
        // Small groups are written as "MIN, BTN", so their names are filled in.
        string Jobs(string c)
        {
            var parts = c.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries); var jobs = g.GetExcelSheet<ClassJob>(Language.English)!;
            var named = parts.Select(p => jobs.Where(j => j.Abbreviation.ExtractText() == p).Select(j => Title(j.Name.ExtractText())).FirstOrDefault()).ToArray();
            return named.Contains(null) ? c : string.Join(named.Length == 2 ? " or " : ", ", named);
        }
        needs.Add($"Level {Math.Max((int)q.ClassJobLevel[0], 1)} or higher{(job is null ? Who(q.ClassJobCategory0.ValueNullable?.Name.ExtractText()) : $", {Title(job)}")}");
        if (q.ClassJobLevel[1] != 0) needs.Add($"Level {q.ClassJobLevel[1]} or higher{Who(q.ClassJobCategory1.ValueNullable?.Name.ExtractText())}");
        if (q.GrandCompany.RowId != 0 && Or(q.GrandCompany.ValueNullable?.Name.ExtractText()) is { } gc) needs.Add(gc);
        if (q.GrandCompanyRank.RowId is > 0 and var r && Rank(r) is { } rank) needs.Add($"Grand Company rank: {rank} or higher");
        if (q.BeastTribe.RowId != 0 && Or(q.BeastTribe.ValueNullable?.Name.ExtractText()) is { } tribe)
            needs.Add(q.BeastReputationRank.RowId != 0 && Or(q.BeastReputationRank.ValueNullable?.Name.ExtractText()) is { } standing ? $"Standing with the {tribe}: {standing}" : $"Quest of the {tribe}");
        if (q.SatisfactionNpc.RowId != 0 && Or(q.SatisfactionNpc.ValueNullable?.Npc.ValueNullable?.Singular.ExtractText()) is { } client) needs.Add(q.SatisfactionLevel > 0 ? $"Custom deliveries: {client}, level {q.SatisfactionLevel}" : $"Custom deliveries: {client}");
        var duties = q.InstanceContent.Where(i => i.RowId != 0).Select(i => Or(i.ValueNullable?.ContentFinderCondition.ValueNullable?.Name.ExtractText())).OfType<string>().Select(Title).ToArray();
        if (duties.Length > 0) needs.Add($"{(duties.Length == 1 ? "Duty" : q.InstanceContentJoin == 2 ? "One of these duties" : "Duties")} cleared: {string.Join(", ", duties)}");
        if (q.MountRequired.RowId != 0 && Or(q.MountRequired.ValueNullable?.Singular.ExtractText()) is { } mount) needs.Add($"Mount: {Title(mount)}");
        if (q.IsHouseRequired) needs.Add("A house");
        if (q.BellStart != q.BellEnd) needs.Add($"Between {q.BellStart / 100}:{q.BellStart % 100:00} and {q.BellEnd / 100}:{q.BellEnd % 100:00} Eorzea time");
        if (q.Festival.RowId != 0) needs.Add("Only during a seasonal event");

        string? Rank(uint n) => q.GrandCompany.RowId switch
        {
            2 => Or(g.GetExcelSheet<GCRankGridaniaMaleText>(Language.English)!.GetRowOrDefault(n)?.Singular.ExtractText()),
            3 => Or(g.GetExcelSheet<GCRankUldahMaleText>(Language.English)!.GetRowOrDefault(n)?.Singular.ExtractText()),
            _ => Or(g.GetExcelSheet<GCRankLimsaMaleText>(Language.English)!.GetRowOrDefault(n)?.Singular.ExtractText()),
        };

        var npc = q.IssuerStart.Is<ENpcResident>() ? Or(g.GetExcelSheet<ENpcResident>(Language.English)!.GetRowOrDefault(q.IssuerStart.RowId)?.Singular.ExtractText()) : null;
        return new QuestFacts(id, Or(kind), !q.IsRepeatable ? null : q.RepeatIntervalType switch { 1 => "Daily", 2 => "Weekly", _ => "Repeatable" }, q.Icon, level, [.. needs],
            [.. q.PreviousQuest.Where(b => b.RowId != 0).Select(b => (b.RowId, Name: Or(Activities.Clean(b.ValueNullable?.Name.ExtractText() ?? "")))).Where(b => b.Name is not null).Select(b => new QuestBefore(b.RowId, b.Name!))], q.PreviousQuestJoin == 2,
            npc is null ? null : Title(npc), Catalog.FromLevel(g, q.IssuerLocation.RowId)?.Place,
            exp, q.LevelMax != 0, (int)Math.Min(q.GilReward, int.MaxValue), [.. fixedOnes.OfType<QuestReward>()], note, [.. choice.OfType<QuestReward>()], [.. unlocks.OfType<QuestReward>()], secret);
    }

    /// <summary>
    /// Which journal entry belongs to a step. Entries are numbered like the steps, and handing in (255) is the one after
    /// the last numbered step. Newer quests have fewer entries, so the nearest earlier one counts. Never a later one:
    /// that would give away what happens next. Entry 0 is the description, which is kept apart.
    /// </summary>
    public static int? Entry(IEnumerable<int> written, IEnumerable<int> steps, int now)
    {
        var at = now == 255 ? steps.Where(s => s is > 0 and < 255).DefaultIfEmpty(0).Max() + 1 : now;
        return written.Where(s => s >= 1 && s <= at).DefaultIfEmpty(0).Max() is > 0 and var n ? n : null;
    }
}
