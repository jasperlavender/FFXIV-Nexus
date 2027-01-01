// Development tool: pretends to be the game plugin. Nexus refuses it unless "allowSimulator" is on in its
// settings file, and the tablet shows a permanent SIMULATED DATA label while it is connected.
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Nexus.Protocol;

var seconds = args.Length > 0 ? int.Parse(args[0]) : int.MaxValue;
var zoneEvery = args.Length > 1 ? int.Parse(args[1]) : 40;
var hz = args.Length > 2 ? int.Parse(args[2]) : 10;

// Real map rows, so real images and landmarks are used.
ZoneMsg[] zones =
[
    new(814, 492, "n4f2/00", 100, 0, 0, "Kholusia", null, "Norvrandt", 0),
    new(813, 491, "n4f1/00", 100, 0, 0, "Lakeland", null, "Norvrandt", 0),
    new(956, 695, "k5f1/00", 100, 0, 0, "Labyrinthos", null, "The Northern Empty", 0),
    new(132, 2, "f1t1/00", 200, 0, 0, "New Gridania", null, "The Black Shroud", 0),
];

using var pipe = new NamedPipeClientStream(".", GameLink.PipeName, PipeDirection.Out);
await pipe.ConnectAsync(10000);

async Task Send(LinkFrame f)
{
    await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(f, GameLink.Json) + "\n"));
    await pipe.FlushAsync();
}

await Send(new("hello", Hello: new(GameLink.Version, "sim", LinkSource.Simulator, null, "English")));
await Send(new("session", Session: new(true)));
await Send(new("teleports", Teleports: new([
    new("8:0:0:0", 8, "Limsa Lominsa Lower Decks", "Limsa Lominsa Lower Decks", "La Noscea", 129, 12, 999, true, null),
    new("2:0:0:0", 2, "New Gridania", "New Gridania", "The Black Shroud", 132, 2, 999, true, null),
    new("132:0:0:0", 132, "Fort Jobb", "Lakeland", "Norvrandt", 813, 491, 312, false, null),
    new("137:0:0:0", 137, "Stilltide", "Kholusia", "Norvrandt", 814, 492, 385, false, null),
    new("166:0:0:0", 166, "The Archeion", "Labyrinthos", "The Northern Empty", 956, 695, 640, false, null),
    new("61:0:5:12", 61, "Estate Hall", "The Goblet", "Thanalan", 341, 0, 100, false, "Ward 5, plot 12"),
])));

// Made-up progress on real rows, so names and places come from the game files.
string Set(Func<int, bool> on, int n) { var b = new byte[n / 8 + 1]; for (var i = 0; i < n; i++) if (on(i)) b[i / 8] |= (byte)(1 << (i % 8)); return Convert.ToBase64String(b); }
long Unix(int plus) => DateTimeOffset.UtcNow.ToUnixTimeSeconds() + plus;
const string Me = "00000000000000a1";
ProgressMsg Progress(int kills) => new(Me, [new(1, 80), new(6, 30), new(8, 52), new(16, 80), new(17, 45), new(18, 80)], 2,
    new(true, [1, 3], [new(2, 3), new(4, 10)]),
    [new(1, 1, [.. Enumerable.Range(0, 10).Select(i => new[] { i < 4 ? 3 : 0, 0, 0, 0 })]), new(200, 0, [.. Enumerable.Range(0, 10).Select(_ => new int[4])])],
    [.. Enumerable.Range(0, 22).Select(i => new HuntBill(i, i < 14, i is 10 or 13, i == 10 ? 168u : i == 13 ? 208u : 0, i == 10 ? 169u : i == 13 ? 208u : 0, i == 10 ? [kills, 3, 0, 1, 1] : [0, 0, 0, 0, 0]))],
    new(true, false, Unix(400_000), 3, 4, [.. Enumerable.Range(0, 16).Select(i => new BingoTask((uint)(i + 1), i < 3 ? 2 : i == 3 ? 1 : 0))], [.. Enumerable.Range(0, 16).Select(i => i is 0 or 5 or 10)]),
    new(Unix(-7200), [new(813, 3, 20), new(814, 2, 5)]),
    [new(68774, "Simulated: The Myth Takes Form", 1, true, [new("Simulated objective: speak with someone.", [7921981])], 71003, "Simulated description of the first quest.", "Simulated journal entry for step one.\n\nIt has a second paragraph, long enough to wrap over more than one line on a tablet."), new(68777, "Simulated: Morsel of the Deep", 255, false, [new("Simulated objective: hand in.", [7925242])], 71025, "Simulated description of the second quest.")],
    [500], new(87, Unix(9000), 9, Unix(-60), null), []);
await Send(new("progress", Progress: Progress(1)));
await Send(new("logs", Logs: new(Me, Set(_ => true, 6000), Set(i => i % 3 == 0 && i < 150, 340), 2, Set(i => i % 2 == 0, 7000), Set(i => i % 4 == 0, 11000), Set(i => i % 5 == 0, 1600), Set(i => i % 5 == 0, 400), null)));
await Send(new("groups", Groups: new("Simulated Company", ["Simulated Shell"], ["Simulated Crossworld", "Never Opened"])));
SocialMember M(int n, bool on, string? area = null, string? now = null, string? status = null) => new($"{n:x16}", $"Sim Person {n:00}", "Simulated", now, area, on ? "WHM" : null, on, status, 0, n % 2 == 0 ? "SIM" : null);
await Send(new("social", Social: new("friends", 0, "Friends", true, Unix(-600), [M(1, true, "Kholusia"), M(2, false), M(3, true, "The Crystarium", "Elsewhere", "Busy"), M(4, false)])));
await Send(new("social", Social: new("fc", 0, "Simulated Company", false, Unix(-90000), [.. Enumerable.Range(1, 30).Select(i => M(i, i % 3 == 0, "Lakeland"))])));
await Send(new("social", Social: new("ls", 0, "Simulated Shell", true, Unix(-30), [M(3, true, "The Crystarium"), M(9, false)])));

var t0 = Environment.TickCount64;
var killed = false;
var born = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
var last = -1;
for (long tick = 0; ; tick++)
{
    var s = (Environment.TickCount64 - t0) / 1000.0;
    if (s > seconds) break;
    var zi = (int)(s / zoneEvery) % zones.Length;
    var z = zones[zi];
    if (zi != last)
    {
        last = zi; await Send(new("zone", Zone: z));
        await Send(new("questmarks", QuestMarks: new(z.TerritoryId,
        [
            new(68774, "Simulated: The Myth Takes Form", 60495, 78, z.MapId, 119, -464, 60, false),
            new(70001, "Simulated: A Quest to Start", 71021, 79, z.MapId, -150, -60, 0, true),
            new(66746, "Simulated: An Unlock Quest", 71141, 15, z.MapId, 720, -420, 0, true),
            new(65693, "Simulated: A Choice of Rewards", 71021, 10, z.MapId, -720, -380, 0, true),
        ], [new(66746, "Simulated description of a quest you can start.")])));
    }
    if (!killed && s > 15) { killed = true; await Send(new("progress", Progress: Progress(3))); }
    var scale = 100f / z.SizeFactor;
    var a = s * 0.08;
    var x = (float)Math.Cos(a) * 420 * scale;
    var y = (float)Math.Sin(a * 1.4) * 330 * scale;
    var dx = -Math.Sin(a) * 420;
    var dy = Math.Cos(a * 1.4) * 1.4 * 330;
    await Send(new("pos", Pos: new(x, 12 + 8 * (float)Math.Sin(a), y, (float)Math.Atan2(dx, dy))));
    if (tick % Math.Max(1, hz / 2) == 0)
    {
        PartyMember P(string key, string n, uint job, string abbr, string role, int hp, bool leader, bool you, string place, string? area, float px, float pz) =>
            new(key, n, "Simulated", job, abbr, role, 90, hp, leader, you, place, area, px, 10, pz);
        await Send(new("party", Party: new(z.TerritoryId, false,
        [
            P("a1", "Simulated You", 19, "PLD", "tank", 100, true, true, "near", null, x, y),
            P("a2", "Sim Healer", 24, "WHM", "healer", 82, false, false, "near", null, x + 60 * scale, y + 45 * scale),
            P("a3", "Sim Dragoon One", 22, "DRG", "dps", 55, false, false, "party", null, -300 * scale + 40 * (float)Math.Sin(a * 3), -120 * scale),
            P("a4", "Sim Dragoon Two", 22, "DRG", "dps", 0, false, false, "party", null, 500 * scale, 300 * scale) with { Unsure = true },
            P("a5", "Sim Elsewhere", 28, "SCH", "healer", 100, false, false, "away", "Limsa Lominsa Lower Decks", 0, 0),
            P("a6", "Sim No Position", 25, "BLM", "dps", 100, false, false, "unknown", null, 0, 0),
        ])));
    }
    if (tick % hz == 0)
    {
        FateMsg F(uint id, string n, string st, int prog, int start, int dur, int lv, uint icon, bool bonus, float fx, float fz, float r) =>
            new(id, n, st, prog, born + start, dur, lv, lv + 2, icon, bonus, fx * scale, 10, fz * scale, r, "Simulated objective text.");
        await Send(new("fates", Fates: new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), z.TerritoryId, z.SizeFactor > 100 ? [] :
        [
            F(1, "Simulated: Boss fight", "running", (int)(s * 1.5) % 101, -300, 1200, 78, 60502, true, 300, -200, 40),
            F(2, "Simulated: Clear the field", "running", (int)(s * 0.7) % 101, -100, 900, 76, 60501, false, -420, 250, 50),
            F(3, "Simulated: Bring them back", "running", 40, -600, 900, 77, 60503, false, 60, 480, 35),
            F(4, "Simulated: Not started yet", "preparing", 0, 0, 0, 79, 60505, false, -200, -500, 20),
        ])));
    }
    await Task.Delay(1000 / hz);
}
