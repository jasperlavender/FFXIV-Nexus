using System.Text.Json;
using Nexus.Host.Game;
using Nexus.Protocol;

namespace Nexus.Tests;

public class ActivityTests
{
    private const string Me = "00000000000000a1", Other = "00000000000000b2";
    private static ProgressMsg P(string who = Me, SharedFateProgress? fates = null, BingoProgress? bingo = null, HuntBill[]? bills = null) =>
        new(who, [new(1, 50)], 1, null, null, bills, bingo, fates, null, null, new(null, null, null, null, null), []);
    private static LogsMsg L(string who = Me, string? feats = null, string? vistas = null) => new(who, null, vistas, 1, null, null, null, null, feats);
    private static GameState On(string source = LinkSource.Game) { var g = new GameState(); g.Connect(new(1, "t", source, null, null)); g.Apply(new("session", Session: new(true))); return g; }
    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o, Hub.Json);
    private static string BitSet(params int[] on) { var b = new byte[64]; foreach (var i in on) b[i / 8] |= (byte)(1 << (i % 8)); return Convert.ToBase64String(b); }

    [Theory]
    [InlineData("2026-12-28T12:00:00Z", "2026-12-28T15:00:00Z", "2026-12-29T08:00:00Z")] // Monday
    [InlineData("2026-12-29T07:59:59Z", "2026-12-29T15:00:00Z", "2026-12-29T08:00:00Z")]
    [InlineData("2026-12-29T08:00:00Z", "2026-12-29T15:00:00Z", "2027-01-05T08:00:00Z")] // exactly at the reset
    [InlineData("2026-12-31T23:00:00Z", "2027-01-01T15:00:00Z", "2027-01-05T08:00:00Z")]
    public void Resets_fall_on_the_right_hour(string now, string daily, string weekly)
    {
        var t = DateTimeOffset.Parse(now, null);
        Assert.Equal(DateTimeOffset.Parse(daily, null), Activities.NextDaily(t, 15));
        Assert.Equal(DateTimeOffset.Parse(weekly, null), Activities.NextWeekly(t));
    }

    [Fact]
    public void Bad_progress_and_people_are_refused()
    {
        var g = On();
        Assert.True(g.Apply(new("progress", Progress: P())));
        Assert.False(g.Apply(new("progress", Progress: P("../x"))));
        Assert.False(g.Apply(new("progress", Progress: P(bingo: new(true, false, 0, 0, 0, new BingoTask[17], null)))));
        Assert.False(g.Apply(new("logs", Logs: L(vistas: new string('A', 20_000)))));
        SocialMember m = new(Me, "A B", "World", null, null, null, true, null, 0, null);
        Assert.True(g.Apply(new("social", Social: new("friends", 0, "Friends", true, 1, [m]))));
        Assert.False(g.Apply(new("social", Social: new("evil", 0, "Friends", true, 1, [m]))));
        Assert.False(g.Apply(new("social", Social: new("ls", 99, "x", true, 1, [m]))));
        Assert.False(g.Apply(new("social", Social: new("ls", 0, "x", true, 1, [m with { Key = "<b>" }]))));
        Assert.Single(g.Social);
        g.Apply(new("session", Session: new(false)));
        Assert.Empty(g.Social); Assert.Null(g.Progress);
    }

    [Fact]
    public void Progress_is_remembered_per_character_and_marked_saved()
    {
        using var t = new TempData(); var d = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        var g = On();
        using (var a = new Activities(t.Paths, g, d))
        {
            Assert.Equal("none", J(a.Overview()).GetProperty("state").GetString());
            g.Apply(new("progress", Progress: P(fates: new(100, [new(813, 2, 5)]))));
            g.Apply(new("logs", Logs: L(feats: BitSet(1))));
            // A later reading without these keeps what was known.
            g.Apply(new("progress", Progress: P())); g.Apply(new("logs", Logs: L()));
            g.Apply(new("session", Session: new(false)));
        }
        var saved = JsonDocument.Parse(File.ReadAllText(t.Paths.ProgressFile)).RootElement.GetProperty(Me);
        Assert.Equal(100, saved.GetProperty("progress").GetProperty("sharedFates").GetProperty("at").GetInt64());
        Assert.Equal(BitSet(1), saved.GetProperty("logs").GetProperty("achievements").GetString());

        var g2 = new GameState();
        using var b = new Activities(t.Paths, g2, d);
        if (d.GameFolder() is not null) { b.LogPage("vistas", null, false, false, null); Assert.Equal("saved", J(b.Overview()).GetProperty("state").GetString()); }
        // Logged in as someone else: the first character's progress must not be shown.
        g2.Connect(new(1, "t", LinkSource.Game, null, null)); g2.Apply(new("session", Session: new(true)));
        Assert.Equal("none", J(b.Overview()).GetProperty("state").GetString());
        g2.Apply(new("progress", Progress: P(Other)));
        g2.Apply(new("logs", Logs: L(Other)));
        Assert.False(J(b.LogPage("achievements", null, false, false, null)!).GetProperty("loaded").GetBoolean());
    }

    [Fact]
    public void Game_only_symbols_are_removed() => Assert.Equal("The Naming of Vath", Activities.Clean("\uE0BE The Naming of Vath"));

    [Fact]
    public void Test_data_is_never_saved()
    {
        using var t = new TempData(); var d = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        var g = On(LinkSource.Simulator);
        using (var a = new Activities(t.Paths, g, d)) g.Apply(new("progress", Progress: P()));
        Assert.False(File.Exists(t.Paths.ProgressFile));
    }

    [Fact]
    public void Real_game_files_give_names_places_and_hidden_entries()
    {
        using var t = new TempData(); var d = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        Assert.SkipWhen(d.GameFolder() is null, "FFXIV is not installed");
        var c = d.Catalog()!;
        Assert.Contains(c.Challenges, x => x is { Id: 2, Name: "Dungeon Master", Need: 5 });
        Assert.Equal(22, c.BillTypes.Count);
        Assert.Equal("Dawntrail", c.BillTypes[^1].Expansion);
        Assert.Contains(c.Bills[168], x => x is { Name: "Hobgoblin", Need: 3, Spot: { Map: 492, X: 1650, Y: 1575, Area: true } });
        Assert.Equal(340, c.Vistas.Count);
        Assert.Contains(c.Fish, x => x.Name == "Crayfish" && x.Spots.Any(s => s.Place == "The Vein"));
        Assert.All(c.Gathering.Concat(c.Fish).Concat(c.Spearfish).SelectMany(x => x.Spots), s => { Assert.InRange(s.X, 0, 2048); Assert.InRange(s.Y, 0, 2048); });
        Assert.Equal(new Spot(492, 1143, 560, "Kholusia", false), d.Level(7921981));

        var g = On(); using var a = new Activities(t.Paths, g, d);
        g.Apply(new("progress", Progress: P(bills: [new(10, true, true, 168, 168, [1, 3, 0, 0, 0])])));
        g.Apply(new("logs", Logs: L(vistas: BitSet(0))));
        var page = J(a.LogPage("vistas", null, false, false, null)!);
        var rows = page.GetProperty("list").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetInt32());
        Assert.False(rows[0].GetProperty("locked").GetBoolean()); Assert.True(rows[1].GetProperty("locked").GetBoolean());
        Assert.Equal(0, J(a.LogPage("vistas", null, false, false, "Astalicia")!).GetProperty("count").GetInt32());
        Assert.Equal(1, J(a.LogPage("vistas", null, false, true, "Astalicia")!).GetProperty("count").GetInt32());
        Assert.DoesNotContain("Living Memory", page.GetRawText()); Assert.Contains("Living Memory", J(a.LogPage("vistas", null, false, true, null)!).GetProperty("groups").GetRawText());
        Assert.Null(a.LogPage("../config", null, false, false, null));
        var marks = J(a.Marks(492)).GetProperty("list").EnumerateArray().Where(m => m.GetProperty("layer").GetString() == "bill").Select(m => m.GetProperty("name").GetString()).ToArray();
        Assert.Contains("Hobgoblin", marks); Assert.DoesNotContain("Sand Mole", marks);

        // Quest markers count only for the zone they were read in.
        g.Apply(new("zone", Zone: new(814, 492, "n4f2/00", 100, 0, 0, "Kholusia", null, null, 0)));
        Assert.True(g.Apply(new("questmarks", QuestMarks: new(814, [new(70001, "Start me", 71021, 79, 492, 100, -100, 0, true)]))));
        int Open() => J(a.Marks(492)).GetProperty("list").EnumerateArray().Count(m => m.GetProperty("layer").GetString() == "open");
        Assert.Equal(1, Open());
        uint Icon(string name) => J(a.Marks(492)).GetProperty("list").EnumerateArray().First(m => m.GetProperty("name").GetString() == name).GetProperty("icon").GetUInt32();
        Assert.Equal(71021u, Icon("Start me"));
        g.Apply(new("progress", Progress: P() with { Quests = [new(70002, "Under way", 1, false, [new("Go there.", [7921981])], 71003)] }));
        Assert.Equal(71003u, Icon("Under way"));
        Assert.True(g.Apply(new("questmarks", QuestMarks: new(814, [new(70001, "Start me", 71021, 79, 492, 100, -100, 0, true), new(70002, "Under way", 60495, 79, 492, 50, -50, 60, false)]))));
        Assert.Equal(71003u, Icon("Under way")); // a ring from the game becomes the quest's own symbol
        Assert.False(g.Apply(new("questmarks", QuestMarks: new(814, [new(70001, "Bad", 1, 1, 492, float.NaN, 0, 0, true)]))));
        g.Apply(new("zone", Zone: new(813, 491, "n4f1/00", 100, 0, 0, "Lakeland", null, null, 0)));
        Assert.Equal(0, Open());

        // The second reading comes from the saved tables.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d2 = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        Assert.Equal(c.Fish.Count, d2.Catalog()!.Fish.Count);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Layouts_from_1_1_show_only_quests_and_bills()
    {
        static string Show(string j) => LayoutRules.Clean(JsonDocument.Parse(j).RootElement)!.Value.GetProperty("mapShow").GetRawText();
        Assert.Equal("[\"quest\",\"open\",\"bill\"]", Show("""{"mapHide":["fates"]}"""));
        Assert.Equal("[]", Show("""{"mapShow":[]}"""));
        Assert.Equal("[\"fish\"]", Show("""{"mapShow":["fish","evil",4]}"""));
        var c = LayoutRules.Clean(JsonDocument.Parse("""{"a":"activities","mode":"split","b":"social"}""").RootElement)!.Value;
        Assert.Equal("social", c.GetProperty("b").GetString()); Assert.False(c.GetProperty("spoilers").GetBoolean());
    }
}
