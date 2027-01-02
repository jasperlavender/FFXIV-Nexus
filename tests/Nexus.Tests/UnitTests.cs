using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Nexus.Host.Desktop;
using Nexus.Host.Game;
using Nexus.Protocol;

namespace Nexus.Tests;

public sealed class TempData : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("nexus-test-").FullName;
    public AppPaths Paths => new(Dir);
    public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
}

public sealed class Clock : TimeProvider
{
    public DateTimeOffset Now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}

public class PairingTests
{
    [Fact]
    public void Code_works_once_and_token_authenticates()
    {
        using var t = new TempData();
        var p = new Pairing(new ConfigStore(t.Paths));
        var code = p.NewCode().Code;
        var (o, token) = p.TryPair(code, "Tab\n A");
        Assert.Equal(PairOutcome.Ok, o);
        Assert.Equal("Tab A", p.Authenticate(token)!.Name);
        Assert.Equal(PairOutcome.NoCode, p.TryPair(code, "x").Outcome);
        Assert.DoesNotContain(token!, File.ReadAllText(t.Paths.ConfigFile));
    }

    [Fact]
    public void Expired_code_is_refused()
    {
        using var t = new TempData();
        var c = new Clock();
        var p = new Pairing(new ConfigStore(t.Paths), c);
        var code = p.NewCode().Code;
        c.Now += Pairing.CodeLife;
        Assert.Equal(PairOutcome.NoCode, p.TryPair(code, "x").Outcome);
    }

    [Fact]
    public void Guessing_cancels_the_code()
    {
        using var t = new TempData();
        var p = new Pairing(new ConfigStore(t.Paths));
        var code = p.NewCode().Code;
        var wrong = code == "000000" ? "000001" : "000000";
        for (var i = 1; i < Pairing.MaxAttempts; i++) Assert.Equal(PairOutcome.Wrong, p.TryPair(wrong, "x").Outcome);
        Assert.Equal(PairOutcome.TooMany, p.TryPair(wrong, "x").Outcome);
        Assert.Equal(PairOutcome.NoCode, p.TryPair(code, "x").Outcome);
    }

    [Fact]
    public void Revoked_token_stops_working()
    {
        using var t = new TempData();
        var p = new Pairing(new ConfigStore(t.Paths));
        var (_, token) = p.TryPair(p.NewCode().Code, "x");
        var d = p.Authenticate(token)!;
        Assert.True(p.Revoke(d.Id));
        Assert.Null(p.Authenticate(token));
        Assert.Null(p.Authenticate(""));
        Assert.Null(p.Authenticate(new string('a', 5000)));
    }
}

public class ConfigTests
{
    [Fact]
    public void Damaged_settings_fall_back_to_backup()
    {
        using var t = new TempData();
        var a = new ConfigStore(t.Paths);
        a.Update(c => c.Server.Port = 50001);
        a.Update(c => c.Server.Port = 50002);
        File.WriteAllText(t.Paths.ConfigFile, "{ broken");
        var b = new ConfigStore(t.Paths);
        Assert.True(b.RecoveredFromBackup);
        Assert.Equal(50001, b.Current.Server.Port);
        Assert.True(File.Exists(t.Paths.ConfigFile + ".damaged"));
    }
}

public class CertificateTests
{
    [Fact]
    public void Server_certificate_chains_to_the_private_authority()
    {
        using var t = new TempData();
        var c = new Certificates(t.Paths);
        using var s = c.ServerCertificate(["pc.local"], [IPAddress.Parse("192.168.1.5")]);
        using var ca = X509CertificateLoader.LoadCertificateFromFile(c.PublicCaFile);
        using var chain = new X509Chain { ChainPolicy = { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck } };
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        Assert.True(chain.Build(s));
        Assert.True(s.HasPrivateKey);
        Assert.False(ca.HasPrivateKey);
        Assert.True(s.MatchesHostname("pc.local"));
        Assert.True(s.MatchesHostname("192.168.1.5"));
        Assert.False(s.MatchesHostname("evil.example"));
        using var again = c.Authority();
        Assert.Equal(ca.Thumbprint, again.Thumbprint);
    }

    // The authority may only vouch for home-network addresses, so trusting it on a tablet is low-risk.
    [Theory]
    [InlineData("192.168.1.5", null, true)]
    [InlineData("10.0.0.5", "pc.local", true)]
    [InlineData("8.8.8.8", null, false)]
    [InlineData(null, "bank.example", false)]
    [InlineData(null, "notlocal", false)]
    public void Authority_is_limited_to_the_home_network(string? ip, string? name, bool ok)
    {
        using var t = new TempData();
        var c = new Certificates(t.Paths);
        using var ca = c.Authority();
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=x", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        if (ip is not null) san.AddIpAddress(IPAddress.Parse(ip));
        if (name is not null) san.AddDnsName(name);
        req.CertificateExtensions.Add(san.Build());
        using var leaf = req.Create(ca, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), [1, 2, 3]);
        using var chain = new X509Chain { ChainPolicy = { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck } };
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        Assert.Equal(ok, chain.Build(leaf));
    }

    [Fact]
    public void Names_the_authority_may_not_vouch_for_are_left_out()
    {
        using var t = new TempData();
        var c = new Certificates(t.Paths);
        using var s = c.ServerCertificate(["mypc", "mypc.local", "localhost"], [IPAddress.Parse("192.168.1.5"), IPAddress.Loopback]);
        Assert.True(s.MatchesHostname("mypc.local")); Assert.True(s.MatchesHostname("localhost")); Assert.False(s.MatchesHostname("mypc"));
        Assert.Matches("^([0-9A-F]{4} ){15}[0-9A-F]{4}$", c.Fingerprint()!);
    }
}

public class NetworkTests
{
    [Theory]
    [InlineData("192.168.1.10", true)]
    [InlineData("10.4.4.4", true)]
    [InlineData("172.20.0.1", true)]
    [InlineData("100.64.1.1", false)]
    [InlineData("100.101.2.3", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("172.32.0.1", false)]
    public void Only_home_ranges_are_used(string ip, bool ok) => Assert.Equal(ok, LanAddress.IsPrivate(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("192.168.1.9", 24, true)]
    [InlineData("192.168.2.9", 24, false)]
    [InlineData("192.168.2.9", 22, true)]
    public void Subnet_check(string other, int prefix, bool same) =>
        Assert.Equal(same, LanAddress.SameSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse(other), prefix));

    [Fact]
    public void Real_pick_is_not_virtual()
    {
        var p = LanAddress.Pick(null);
        Assert.SkipWhen(p is null, "No home network on this PC");
        Assert.DoesNotContain("tailscale", p!.Adapter, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vmware", p.Adapter, StringComparison.OrdinalIgnoreCase);
    }
}

public class ActionTests
{
    [Theory]
    [InlineData(new[] { "Ctrl", "Shift", "M" }, true)]
    [InlineData(new[] { "F13" }, true)]
    [InlineData(new[] { "A", "B" }, false)]
    [InlineData(new[] { "Ctrl" }, false)]
    [InlineData(new[] { "Ctrl", "Ctrl", "A" }, false)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "Ctrl", "Nope" }, false)]
    public void Shortcuts_are_one_combination(string[] keys, bool ok) => Assert.Equal(ok, Hotkeys.Validate(keys) is null);

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("steam://rungameid/39210", true)]
    [InlineData("file:///c:/windows/system32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ms-msdt:/id", false)]
    [InlineData("calc.exe", false)]
    public void Links_are_limited(string url, bool ok) => Assert.Equal(ok, Launcher.ValidateUrl(url) is null);

    [Fact]
    public void Paths_must_be_local_and_exist()
    {
        Assert.NotNull(Launcher.ValidatePath("calc.exe"));
        Assert.NotNull(Launcher.ValidatePath(@"\\server\share\x.exe"));
        Assert.NotNull(Launcher.ValidatePath(@"C:\nope\x.exe"));
        Assert.Null(Launcher.ValidatePath(Path.Combine(Environment.SystemDirectory, "notepad.exe")));
    }

    [Fact]
    public void Default_deck_is_valid() => Assert.Null(Deck.Validate(Deck.Defaults()));

    [Fact]
    public void Bad_decks_are_refused()
    {
        static List<DeckPage> P(DeckAction a) => [new DeckPage { Name = "x", Tiles = [new DeckTile { Label = "t", Action = a }] }];
        Assert.NotNull(Deck.Validate(P(new() { Type = "powershell" })));
        Assert.NotNull(Deck.Validate(P(new() { Type = "url", Url = "file:///c:/" })));
        Assert.NotNull(Deck.Validate(P(new() { Type = "page", PageId = "gone" })));
        Assert.NotNull(Deck.Validate(P(new() { Type = "teleport" })));
    }
}

public class LayoutTests
{
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Unknown_values_are_dropped()
    {
        var c = LayoutRules.Clean(J("""{"mode":"split","a":"map","b":"<script>","ratio":9,"accent":"x","evil":1,"presets":[{"name":"Long long long long long long name","a":"fates"},{"a":"map"},5]}"""))!.Value;
        Assert.Equal("fates", c.GetProperty("b").GetString());
        Assert.Equal(0.7, c.GetProperty("ratio").GetDouble());
        Assert.Equal("aether", c.GetProperty("accent").GetString());
        Assert.False(c.TryGetProperty("evil", out _));
        Assert.Equal(1, c.GetProperty("presets").GetArrayLength());
        Assert.Equal(24, c.GetProperty("presets")[0].GetProperty("name").GetString()!.Length);
        Assert.Null(LayoutRules.Clean(J("[1]")));
    }

    [Fact]
    public void Same_view_twice_is_not_a_split() =>
        Assert.Equal("single", LayoutRules.Clean(J("""{"mode":"split","a":"map","b":"map"}"""))!.Value.GetProperty("mode").GetString());
}

public class GameStateTests
{
    private static GameState On() { var g = new GameState(); g.Connect(new(1, "t", "dalamud", null, null)); return g; }
    private static FateMsg F(float x = 1, int progress = 5) => new(1, "f", "running", progress, 0, 900, 1, 2, 60501, true, x, 0, 0, 30, null);

    [Fact]
    public void Bad_numbers_are_refused()
    {
        var g = On();
        Assert.False(g.Apply(new("pos", Pos: new(float.NaN, 0, 0, 0))));
        Assert.False(g.Apply(new("pos", Pos: new(1e9f, 0, 0, 0))));
        Assert.True(g.Apply(new("pos", Pos: new(1, 2, 3, 0))));
        Assert.False(g.Apply(new("fates", Fates: new(0, 1, [F(float.PositiveInfinity)]))));
        Assert.False(g.Apply(new("fates", Fates: new(0, 1, [F(progress: 300)]))));
        Assert.False(g.Apply(new("teleport")));
    }

    [Fact]
    public void Changing_zone_clears_old_fates()
    {
        var g = On();
        static ZoneMsg Z(uint t, uint m) => new(t, m, "f1f1/00", 100, 0, 0, "Z", null, null, 0);
        g.Apply(new("zone", Zone: Z(1, 1)));
        g.Apply(new("fates", Fates: new(0, 1, [F()])));
        g.Apply(new("zone", Zone: Z(1, 2)));
        Assert.NotNull(g.Fates); // another floor of the same place keeps them
        g.Apply(new("zone", Zone: Z(2, 3)));
        Assert.Null(g.Fates);
        g.Apply(new("fates", Fates: new(0, 2, [F()])));
        g.Disconnect();
        Assert.Null(g.Fates);
        Assert.Null(g.Zone);
    }
}

public class GameDataTests
{
    [Theory]
    [InlineData("f1f1/00", true)]
    [InlineData("../../x", false)]
    [InlineData("a/b/c", false)]
    [InlineData("", false)]
    public void Map_paths_are_checked(string p, bool ok) => Assert.Equal(ok, GameData.SafeMapPath(p));

    [Fact]
    public void Reads_the_installed_game()
    {
        using var t = new TempData();
        var d = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        Assert.SkipWhen(d.GameFolder() is null, "FFXIV is not installed");
        var m = d.Map(492)!;
        Assert.Null(d.Problem);
        Assert.Equal("Kholusia", m.Name);
        Assert.Equal(100, m.SizeFactor);
        Assert.Contains(m.Landmarks, l => l is { Aetheryte: 137, Text: "Stilltide", X: 1692, Y: 1313 });
        Assert.Contains(d.Map(4)!.Landmarks, l => l.Link == 2 && l.Text == "New Gridania");
        Assert.Equal(new AetheryteSpot(492, 1692, 1313), d.Aetheryte(137));
        var img = d.MapImage(492)!;
        Assert.Equal(0xFF, img[0]);
        Assert.Equal(0xD8, img[1]);
        Assert.InRange(img.Length, 200_000, 4_000_000);
        Assert.Equal("PNG"u8.ToArray(), d.IconImage(60453)![1..4]);
        foreach (var quest in new uint[] { 71001, 71003, 71005, 71021, 71023, 71025, 71141, 71143, 71145 }) Assert.Equal("PNG"u8.ToArray(), d.IconImage(quest)![1..4]);
        Assert.Null(d.IconImage(1)); Assert.Null(d.IconImage(70500)); Assert.Null(d.IconImage(72000));
        Assert.Null(d.MapImage(999999));
        Assert.True(d.Search().Count > 200);

        // These have a second layer that is entirely black, which must not turn the whole map black. Kholusia's is a real one.
        foreach (var id in new uint[] { 192, 193, 194, 219, 257, 290, 863, 492 })
        {
            using var map = new System.Drawing.Bitmap(new MemoryStream(d.MapImage(id)!));
            var light = 0; for (var x = 0; x < 2048; x += 32) for (var y = 0; y < 2048; y += 32) if (map.GetPixel(x, y).GetBrightness() > .15f) light++;
            Assert.True(light > 300, $"map {id} is dark ({light})");
        }

        // Black pictures saved by older versions are removed and never shown.
        var old = Path.Combine(d.CacheFolder!, "map-r2t2-00.jpg"); File.WriteAllBytes(old, [1]);
        var d3 = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        Assert.Equal(d.MapImage(219), d3.MapImage(219)); Assert.False(File.Exists(old));

        // A second start must come from the cache, without opening the game files again.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d2 = new GameData(t.Paths, new InstalledGame(new ConfigStore(t.Paths), null), null);
        Assert.Equal("Kholusia", d2.Map(492)!.Name);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"{sw.ElapsedMilliseconds} ms");
    }
}

public class PartyTests
{
    private static PartyMember M(string place = "near", string role = "tank", float x = 1, int hp = 50, string name = "A B") =>
        new("ab12", name, "World", 19, "PLD", role, 90, hp, false, false, place, null, x, 2, 3);
    private static GameState In(uint zone)
    {
        var g = new GameState();
        g.Connect(new HelloMsg(1, "t", "dalamud", null, null));
        g.Apply(new LinkFrame("zone", Zone: new ZoneMsg(zone, 1, "a/00", 100, 0, 0, "Z", null, null, 0)));
        return g;
    }

    [Fact]
    public void A_party_is_kept_and_bad_ones_are_refused()
    {
        var g = In(5);
        Assert.True(g.Apply(new LinkFrame("party", Party: new PartyMsg(5, false, [M(), M("away")]))));
        Assert.Equal(2, g.Party!.List.Length);
        foreach (var bad in new[] { M("moon"), M(role: "boss"), M(x: float.NaN), M(hp: 101), M(name: new string('x', 300)) })
            Assert.False(g.Apply(new LinkFrame("party", Party: new PartyMsg(5, false, [bad]))));
        g.Apply(new LinkFrame("session", Session: new SessionMsg(false)));
        Assert.Null(g.Party);
    }

    [Fact]
    public void A_position_is_never_paired_with_another_zone()
    {
        var g = In(5);
        g.Apply(new LinkFrame("pos", Pos: new PosMsg(1, 2, 3, 0)));
        Assert.Equal(5u, g.Where.Territory); Assert.NotNull(g.Where.Pos);
        g.Apply(new LinkFrame("zone", Zone: new ZoneMsg(6, 2, "b/00", 100, 0, 0, "Y", null, null, 0)));
        Assert.Equal(6u, g.Where.Territory); Assert.Null(g.Where.Pos);
    }

    [Fact]
    public void Layouts_from_1_0_get_defaults_and_unknown_values_are_dropped()
    {
        static System.Text.Json.JsonElement Clean(string j) => LayoutRules.Clean(System.Text.Json.JsonDocument.Parse(j).RootElement)!.Value;
        var old = Clean("""{"mode":"split","a":"map","b":"fates","ratio":0.64,"rail":"right","accent":"gold","size":"l","motion":false,"presets":[]}""");
        Assert.Equal("fit", old.GetProperty("zoneView").GetString()); Assert.True(old.GetProperty("partyNames").GetBoolean());
        Assert.Equal("right", old.GetProperty("rail").GetString()); Assert.Equal("gold", old.GetProperty("accent").GetString());
        var x = Clean("""{"zoneView":"follow","partyNames":false,"mapHide":["party","evil",3]}""");
        Assert.Equal("follow", x.GetProperty("zoneView").GetString()); Assert.False(x.GetProperty("partyNames").GetBoolean());
        Assert.Equal("[\"party\"]", x.GetProperty("mapHide").GetRawText());
    }
}
