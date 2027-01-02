using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Nexus.Host.Desktop;

namespace Nexus.Tests;

public class UpdaterTests
{
    private sealed class Site(Func<string, byte[]?> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Asked) Asked.Add(r.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(r.RequestUri!.AbsoluteUri) is { } b ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(b) } : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static byte[] Package(string script)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) using (var w = new StreamWriter(z.CreateEntry("Nexus/setup/install.ps1").Open())) w.Write(script);
        return ms.ToArray();
    }
    private static Site With(byte[] zip, string? sum = null) => new(u => u.EndsWith("SHA256SUMS.txt") ? Encoding.ASCII.GetBytes($"{new string('0', 64)}  NexusBridge.zip\n{sum ?? Convert.ToHexString(SHA256.HashData(zip)).ToLower()}  Nexus-Suite-9.8.7.zip\n") : u.EndsWith("/Nexus-Suite-9.8.7.zip") ? zip : null);

    private static async Task<Updater.Progress> Finish(Updater u)
    {
        for (var i = 0; i < 300 && u.Now.Phase != "failed"; i++) await Task.Delay(100, TestContext.Current.CancellationToken);
        return u.Now;
    }

    [Fact]
    public async Task Runs_the_installer_from_a_checked_download()
    {
        // Names with a space and an apostrophe must reach the installer in one piece.
        using var t = new TempData(); var paths = new AppPaths(Path.Combine(t.Dir, "Pat O'Neil data")); var mark = Path.Combine(t.Dir, "it's done.txt");
        var site = With(Package("param([string]$Target, [switch]$Isolated)\nSet-Content -LiteralPath $Target \"$Isolated\"\nWrite-Host 'hello from the installer'"));
        var u = new Updater(paths, t.Dir, ["-Target", mark, "-Isolated"], site);
        Assert.Null(u.Last); Assert.True(u.Start("9.8.7")); Assert.False(u.Start("9.8.7"));
        var end = await Finish(u); // this copy isn't closed by the stand-in, which counts as a failure
        Assert.Equal("True", File.ReadAllText(mark).Trim()); Assert.Contains("nothing was changed", end.Problem);
        Assert.All(site.Asked, a => Assert.StartsWith("https://github.com/jasperlavender/FFXIV-Nexus/releases/download/v9.8.7/", a));
        Assert.Contains(Log.Tail(), l => l.Contains("hello from the installer"));
        Assert.True(u.Start("9.8.7")); await Finish(u);
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000", "checksum")]
    [InlineData("none", "no checksum")]
    public async Task Refuses_a_download_that_does_not_match(string sum, string why)
    {
        using var t = new TempData(); var mark = Path.Combine(t.Dir, "ran.txt");
        var u = new Updater(t.Paths, t.Dir, ["-Target", mark], With(Package("param($Target) Set-Content $Target 1"), sum));
        u.Start("9.8.7"); Assert.Contains(why, (await Finish(u)).Problem); Assert.False(File.Exists(mark)); Assert.False(Directory.Exists(Path.Combine(t.Dir, "update")));
    }

    [Fact]
    public async Task Says_when_the_download_fails()
    {
        using var t = new TempData(); var u = new Updater(t.Paths, t.Dir, [], new Site(_ => null));
        u.Start("9.8.7"); Assert.Contains("didn't finish", (await Finish(u)).Problem);
        foreach (var bad in new[] { "../1.2.3", "1.2", "1.2.3.4", "v1.2.3", "" }) { var x = new Updater(t.Paths, t.Dir, [], new Site(_ => throw new InvalidOperationException("must not be asked"))); x.Start(bad); Assert.Contains("version number", (await Finish(x)).Problem); }
    }

    [Fact]
    public void Tells_once_how_the_last_update_ended()
    {
        using var t = new TempData(); Directory.CreateDirectory(Path.Combine(t.Dir, "update")); var f = Path.Combine(t.Dir, "update", "wanted.txt");
        File.WriteAllText(f, NexusInfo.Version); Assert.Equal((NexusInfo.Version, true), new Updater(t.Paths, t.Dir, [], null).Last);
        Assert.Null(new Updater(t.Paths, t.Dir, [], null).Last);
        File.WriteAllText(f, "9.8.7"); Assert.Equal(("9.8.7", false), new Updater(t.Paths, t.Dir, [], null).Last);
        Assert.False(new Updater(t.Paths).Possible); // the tests don't run from the installed folder
    }
}
