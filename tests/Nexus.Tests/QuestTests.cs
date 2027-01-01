using System.Text.Json;
using Nexus.Host.Game;
using Nexus.Protocol;

namespace Nexus.Tests;

public class QuestTests
{
    private const string Who = "00000000000000a1";
    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o, Hub.Json);
    private static string Bits(params int[] on) { var b = new byte[1000]; foreach (var i in on) b[i / 8] |= (byte)(1 << (i % 8)); return Convert.ToBase64String(b); }
    private static ProgressMsg P(params QuestProgress[] q) => new(Who, [new(1, 80)], 0, null, null, null, null, null, q, null, new(null, null, null, null, null), []);
    private static GameState On()
    {
        var g = new GameState(); g.Connect(new(1, "t", LinkSource.Game, null, null));
        g.Apply(new("session", Session: new(true))); g.Apply(new("zone", Zone: new(814, 492, "n4f2/00", 100, 0, 0, "Kholusia", null, null, 0)));
        return g;
    }

    [Theory]
    [InlineData("0,1,2,3,4,5,6", "1,2,3,4,255", 1, 1)]
    [InlineData("0,1,2,3,4,5,6", "1,2,3,4,255", 4, 4)]
    [InlineData("0,1,2,3,4,5,6", "1,2,3,4,255", 255, 5)] // entry 6 is written after the quest
    [InlineData("0,1,2", "255", 255, 1)]
    [InlineData("0", "1,2,255", 2, null)]     // newer quests only have a description
    [InlineData("0,1,4,5", "1,2,3,4,255", 3, 1)] // never the next one
    [InlineData("", "255", 255, null)]
    [InlineData("0,1,2", "1,255", 0, null)]
    public void A_step_never_shows_a_later_entry(string written, string steps, int now, int? entry)
    {
        static int[] N(string s) => [.. s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
        Assert.Equal(entry, QuestFacts.Entry(N(written), N(steps), now));
    }

    [Fact]
    public void Texts_that_are_too_long_are_refused()
    {
        var g = On(); var big = new string('x', GameLink.MaxStory + 1);
        Assert.False(g.Apply(new("progress", Progress: P(new QuestProgress(65631, "Q", 1, false, [], 0, big)))));
        Assert.False(g.Apply(new("progress", Progress: P(new QuestProgress(65631, "Q", 1, false, [], 0, null, big)))));
        Assert.False(g.Apply(new("questmarks", QuestMarks: new(814, [], [new(65631, big)]))));
        Assert.True(g.Apply(new("progress", Progress: P(new QuestProgress(65631, "Q", 1, false, [], 0, big[1..], big[1..])))));
    }

    [Fact]
    public void Reads_quests_from_the_installed_game()
    {
        using var t = new TempData(); using var files = new InstalledGame(new ConfigStore(t.Paths), null);
        var d = new GameData(t.Paths, files, null);
        Assert.SkipWhen(d.GameFolder() is null, "FFXIV is not installed");

        // The same numbers as in the official Eorzea Database.
        var q = d.Quest(65631)!;
        Assert.Equal((560L, 128, 7), (q.Exp, q.Gil, q.Level)); Assert.Equal("Level 4 or higher", q.Needs[0]); Assert.Equal("Gridanian Sidequests", q.Kind); Assert.Equal("Eadbert", q.Giver);
        Assert.Contains(q.Items, i => i is { Name: "Potion", Icon: > 0 });
        Assert.Equal((448800L, 615, 80), (d.Quest(69900)!.Exp, d.Quest(69900)!.Gil, d.Quest(69900)!.Level));
        // The game shows "???" here, so the item must not appear anywhere in the answer.
        var hidden = d.Quest(68052)!; Assert.True(hidden.Secret); Assert.Empty(hidden.Items); Assert.Equal(106000, hidden.Exp); Assert.DoesNotContain("Morin", JsonSerializer.Serialize(hidden));
        Assert.Equal(5, d.Quest(65542)!.Choice.Length); Assert.True(d.Quest(65781)!.AnyBefore); Assert.Equal("Level 15 or higher, Archer", d.Quest(65604)!.Needs[0]);
        Assert.Equal("Level 80 or higher, Miner or Botanist", d.Quest(68774)!.Needs[0]); Assert.Equal("Level 66 or higher, Any Disciple of War or Magic (excluding limited jobs)", hidden.Needs[0]);
        Assert.Contains(d.Quest(65604)!.Unlocks, u => u.Name == "Action: Repelling Shot");
        Assert.Null(d.Quest(1)); Assert.Null(d.Quest(999999));

        // Banner and item symbols: only through a quest that names them.
        var fresh = new GameData(t.Paths, files, null); var potion = q.Items.First(i => i.Name == "Potion").Icon;
        Assert.Null(fresh.IconImage(potion)); fresh.Quest(65631); Assert.Equal("PNG"u8.ToArray(), fresh.IconImage(potion)![1..4]);
        Assert.Equal(100186u, d.Quest(66746)!.Banner); var banner = d.QuestBanner(66746)!;
        Assert.Equal([0xFF, 0xD8], banner[..2]); Assert.InRange(banner.Length, 8_000, 150_000); Assert.Null(d.QuestBanner(67094)); // has none

        // The pictures on disk stay limited.
        var cache = Assert.Single(Directory.GetDirectories(t.Paths.Cache, "game-*"));
        for (var i = 0; i < 90; i++) { var f = Path.Combine(cache, $"banner-{i}.jpg"); File.WriteAllText(f, "x"); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30)); }
        Assert.NotNull(d.QuestBanner(65621));
        var left = Directory.GetFiles(cache, "banner-*").Select(Path.GetFileName).ToArray();
        Assert.Equal(GameData.Keep["banner"] * 4 / 5, left.Length); Assert.Contains("banner-100186.jpg", left); Assert.Contains("banner-100004.jpg", left);
    }

    [Fact]
    public void Every_quest_in_the_game_can_be_read()
    {
        using var t = new TempData(); using var files = new InstalledGame(new ConfigStore(t.Paths), null);
        var d = new GameData(t.Paths, files, null); var folder = d.GameFolder();
        Assert.SkipWhen(folder is null, "FFXIV is not installed");
        var g = files.Open(folder); var n = 0;
        foreach (var id in g.GetExcelSheet<Lumina.Excel.Sheets.Quest>(Lumina.Data.Language.English)!.Select(q => q.RowId))
        {
            if (QuestFacts.Read(g, id) is not { } f) continue;
            n++;
            Assert.NotEmpty(f.Needs); Assert.InRange(f.Exp, 0, 10_000_000); Assert.True(f.Banner is 0 or (>= 100000 and < 200000), $"{id}: {f.Banner}");
            Assert.All(f.Items.Concat(f.Choice).Concat(f.Unlocks), r => Assert.False(string.IsNullOrWhiteSpace(r.Name)));
            if (f.Secret) { Assert.Empty(f.Items); Assert.Empty(f.Choice); Assert.Empty(f.Unlocks); }
        }
        Assert.True(n > 5000, $"{n}");
    }

    [Fact]
    public void Only_quests_you_have_or_can_start_are_answered()
    {
        using var t = new TempData(); using var files = new InstalledGame(new ConfigStore(t.Paths), null);
        var d = new GameData(t.Paths, files, null); var g = On(); using var a = new Activities(t.Paths, g, d);
        Assert.SkipWhen(d.GameFolder() is null, "FFXIV is not installed");
        Assert.Null(a.Quest(65631, true)); Assert.Null(a.QuestBanner(66746));

        g.Apply(new("progress", Progress: P(new QuestProgress(66746, "Under way", 1, false, [new("Go there.", [7921981])], 71143, "About it.", "So far.\n\nMore."))));
        g.Apply(new("logs", Logs: new(Who, Bits(66209 - 65536), null, 0, null, null, null, null, null)));
        g.Apply(new("questmarks", QuestMarks: new(814, [new(65631, "Start me", 71021, 4, 492, 100, -100, 0, true)], [new(65631, "Someone needs help.")])));
        // The first answer doesn't open the game's files. It says so, and has the texts already.
        var quick = J(a.Quest(66746, false)!);
        Assert.True(quick.GetProperty("more").GetBoolean()); Assert.False(quick.TryGetProperty("facts", out _)); Assert.Equal("About it.", quick.GetProperty("about").GetString()); Assert.Equal("Go there.", quick.GetProperty("objectives")[0].GetProperty("text").GetString());
        var q = J(a.Quest(66746, true)!); Assert.False(q.GetProperty("more").GetBoolean());
        Assert.Equal(q.GetRawText(), J(a.Quest(66746, false)!).GetRawText());
        Assert.True(q.GetProperty("accepted").GetBoolean()); Assert.Equal("So far.\n\nMore.", q.GetProperty("story").GetString()); Assert.Equal("Kholusia", q.GetProperty("objectives")[0].GetProperty("spots")[0].GetProperty("zone").GetString());
        // Two earlier quests open this one. Only the finished one is named.
        Assert.Equal(1, q.GetProperty("facts").GetProperty("before").GetArrayLength());
        Assert.NotNull(a.QuestBanner(66746));
        var open = J(a.Quest(65631, true)!);
        Assert.False(open.GetProperty("accepted").GetBoolean()); Assert.Equal("Someone needs help.", open.GetProperty("about").GetString()); Assert.False(open.TryGetProperty("story", out _));
        Assert.Null(a.Quest(65781, true)); // exists, but is neither accepted nor startable

        // With the game closed, accepted quests stay readable as saved ones, and startable ones are gone.
        g.Disconnect();
        Assert.Equal("saved", J(a.Quest(66746, true)!).GetProperty("state").GetString()); Assert.Null(a.Quest(65631, true));
    }
}
