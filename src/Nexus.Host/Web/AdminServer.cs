using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Nexus.Host.Desktop;
using Nexus.Host.Game;

namespace Nexus.Host.Web;

/// <summary>
/// The settings page. Reachable from this PC only, and only through the tray icon: each opening uses a
/// one-time key, so other programs and websites can't use it.
/// </summary>
public sealed class AdminServer(Companion tabs, UpdateCheck updates, Updater updater, GamePipe pipe, Deck deck, WindowList windows, AudioService audio, IconStore icons) : IAsyncDisposable
{
    private readonly ConfigStore config = tabs.Config; private readonly Certificates certs = tabs.Certs; private readonly Pairing pairing = tabs.Pairing; private readonly Hub hub = tabs.Hub;
    private readonly TabletServer tablet = tabs.Tablet; private readonly GameState game = tabs.Game; private readonly GameData data = tabs.Data;
    private const string Cookie = "nexus-admin";
    private readonly string _session = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly Lock _gate = new();
    private string? _ticket; private DateTime _ticketUntil;
    private WebApplication? _app;
    public int Port { get; private set; }
    public bool Running => _app is not null;

    public string TicketUrl()
    {
        lock (_gate)
        {
            _ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)); _ticketUntil = DateTime.UtcNow.AddSeconds(60);
            return $"http://127.0.0.1:{Port}/enter?k={_ticket}";
        }
    }

    public async Task Start()
    {
        Port = config.Read(c => c.Server.AdminPort);
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => { k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 512 * 1024; k.Listen(IPAddress.Loopback, Port); });
        var app = b.Build();
        var host = $"127.0.0.1:{Port}";
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Host.Value != host) { ctx.Response.StatusCode = 421; return; }
            if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers.Origin != $"http://{host}") { ctx.Response.StatusCode = 403; return; }
            foreach (var (name, value) in TabletApi.SecurityHeaders("")) ctx.Response.Headers[name] = value;
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Request.Path == "/enter")
            {
                if (!Redeem(ctx.Request.Query["k"])) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("This link has expired. Open settings again from the Nexus tray icon."); return; }
                ctx.Response.Cookies.Append(Cookie, _session, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
                // A page load, not a redirect: strict cookies aren't sent on a redirect that began outside the browser.
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.WriteAsync("<!doctype html><meta http-equiv=refresh content=\"0;url=/\"><title>Nexus</title>");
                return;
            }
            if (!Same(ctx.Request.Cookies[Cookie], _session)) { ctx.Response.StatusCode = 401; await ctx.Response.WriteAsync("Open settings from the Nexus tray icon."); return; }
            await next();
        });
        var shared = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "wwwroot", "shared"));
        var files = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "wwwroot", "admin"));
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });

        app.UseStaticFiles(new StaticFileOptions { FileProvider = shared, RequestPath = "/shared" });

        app.MapGet("/api/state", () => Results.Json(State()));
        app.MapPost("/api/pair", () => { pairing.NewCode(); return Results.Json(State()); });
        app.MapPost("/api/pair/cancel", () => { pairing.CancelCode(); return Results.Json(State()); });
        app.MapPost("/api/devices/{id}/remove", (string id) => pairing.Revoke(id) ? Results.Json(State()) : Results.NotFound());
        // The public half only. The key never leaves this PC.
        app.MapGet("/api/certificate", () => File.Exists(certs.PublicCaFile) ? Results.File(File.ReadAllBytes(certs.PublicCaFile), "application/x-x509-ca-cert", "nexus-certificate.crt") : Results.NotFound());
        app.MapPost("/api/update/check", async () => await updates.Look(true) ? Results.Json(State()) : Results.Json(new { problem = "GitHub couldn't be reached. Try again later." }, statusCode: 502));
        // Installs the version found by the check, never one named by the page.
        app.MapPost("/api/update/install", () =>
        {
            if (updates.Newer is not { } v) return Results.Json(new { problem = "There is no newer version." }, statusCode: 400);
            if (!updater.Possible) return Results.Json(new { problem = "This copy of Nexus wasn't installed with its installer, so it can't update itself." }, statusCode: 400);
            updater.Start(v);
            return Results.Json(State());
        });
        app.MapGet("/api/deck", () => Results.Json(config.Read(c => c.Pages)));
        app.MapPost("/api/deck", (List<DeckPage> pages) =>
        {
            if (Deck.Validate(pages) is { } p) return Results.Json(new { problem = p }, statusCode: 400);
            config.Update(c => c.Pages = pages);
            return Results.Ok();
        });
        app.MapPost("/api/try", async (DeckAction a) => Results.Json(await deck.Run(a)));
        app.MapGet("/api/choices", async () =>
        {
            var a = await audio.Snapshot();
            return Results.Json(new
            {
                programs = StartMenu.Programs().Select(p => new { p.Name, p.Path, p.Args, icon = icons.Register(p.Path) }),
                running = windows.Windows().GroupBy(w => w.Process).Select(g => g.First()).Select(w => new { name = WindowList.FriendlyName(w), w.Process, path = w.ExePath, icon = w.ExePath is null ? null : icons.Register(w.ExePath) }),
                sounds = a.Apps.Where(x => x.Process.Length > 0).Select(x => new { x.Name, x.Process }),
                outputs = a.Outputs, keys = Hotkeys.Names,
                adapters = LanAddress.All().Select(x => new { name = x.Info.Adapter, address = x.Info.Address.ToString(), recommended = x.Gateway && !x.IsVirtual, x.IsVirtual }),
            });
        });
        app.MapPost("/api/settings", async (SettingsRequest s) =>
        {
            if (s.Port is < 1024 or > 65535 || s.Port == Port) return Results.Json(new { problem = "Choose a port from 1024 to 65535 that isn't the settings port." }, statusCode: 400);
            if (!string.IsNullOrWhiteSpace(s.GamePath) && GameData.Resolve(s.GamePath) is null) return Results.Json(new { problem = "FFXIV isn't in that folder." }, statusCode: 400);
            if (s.Adapter is not null && LanAddress.All().All(x => x.Info.Adapter != s.Adapter)) return Results.Json(new { problem = "That network adapter isn't connected." }, statusCode: 400);
            config.Update(c => { c.Server.Port = s.Port; c.Server.Adapter = s.Adapter; c.GamePath = string.IsNullOrWhiteSpace(s.GamePath) ? null : s.GamePath; c.CheckForUpdates = s.CheckForUpdates; });
            Startup.Set(s.StartWithWindows);
            await tablet.Restart(false);
            return Results.Json(State());
        });
        app.MapGet("/img/app/{id}", (string id) => icons.Png(id) is { } p ? Results.Bytes(p, "image/png") : Results.NotFound());
        app.MapGet("/api/report", () => Results.Text(Diagnostics.Report(config, tablet, game, pipe, data, hub), "text/plain", Encoding.UTF8));
        await app.StartAsync();
        _app = app;
    }

    private sealed record SettingsRequest(int Port, string? Adapter, string? GamePath, bool StartWithWindows, bool CheckForUpdates = true);

    private object State() => new
    {
        version = NexusInfo.Version,
        update = updates.Newer is { } v ? new { version = v, page = UpdateCheck.Page, possible = updater.Possible, updater.Now.Phase, updater.Now.Percent, updater.Now.Problem } : null,
        updated = updater.Last is { } last ? new { version = last.Version, ok = last.Ok } : null,
        code = pairing.Active is { } a ? new { a.Code, a.Expires } : null,
        devices = config.Read(c => c.Devices.Select(d => new { d.Id, d.Name, d.PairedAt, d.LastSeen, online = hub.IsOnline(d.Id) }).ToArray()),
        tablet = new { tablet.Url, tablet.SetupUrl, tablet.NameUrl, adapter = tablet.Lan?.Adapter, tablet.Problem, fingerprint = certs.Fingerprint(), firewall = Firewall.Status(tablet.Port) },
        game = new { game.Connected, simulated = game.Hello is { Source: not Protocol.LinkSource.Game }, plugin = game.Hello?.Plugin, game.LoggedIn, zone = game.Zone?.Name, problem = pipe.LastProblem ?? data.Problem, folder = data.GameFolder() },
        settings = config.Read(c => new { port = c.Server.Port, adapter = c.Server.Adapter, gamePath = c.GamePath, checkForUpdates = c.CheckForUpdates, startWithWindows = Startup.IsOn }),
    };

    private bool Redeem(string? k)
    {
        lock (_gate)
        {
            var ok = _ticket is not null && DateTime.UtcNow < _ticketUntil && Same(k, _ticket);
            if (ok) _ticket = null;
            return ok;
        }
    }

    private static bool Same(string? a, string b) => a is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public async ValueTask DisposeAsync()
    {
        if (_app is null) return;
        using var t = new CancellationTokenSource(2000);
        try { await _app.StopAsync(t.Token); } catch (OperationCanceledException) { }
        await _app.DisposeAsync();
    }
}
