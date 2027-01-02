using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Nexus.Host.Web;

/// <summary>Carries the tablet page over .NET's own web server. What it answers is decided by <see cref="TabletApi"/>.</summary>
public sealed class KestrelListener : ITabletListener
{
    private WebApplication? _app;

    public async Task Start(LanInfo? lan, int port, X509Certificate2 cert, TabletApi api)
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.UseKestrelHttpsConfiguration();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxConcurrentConnections = 64;
            k.Limits.MaxConcurrentUpgradedConnections = 8;
            k.Limits.MaxRequestBodySize = TabletApi.MaxBody;
            void Tls(ListenOptions o) { o.Protocols = HttpProtocols.Http1; o.Use(next => c => Sort(c, next, lan, api)); o.UseHttps(cert); }
            k.Listen(IPAddress.Loopback, port, Tls);
            if (lan is not null) k.Listen(lan.Address, port, Tls);
        });
        var app = _app = b.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(15) });
        app.Run(async ctx =>
        {
            var ip = ctx.Connection.RemoteIpAddress ?? IPAddress.None;
            if (!IPAddress.IsLoopback(ip) && (lan is null || !LanAddress.SameSubnet(ip, lan.Address, lan.Prefix))) { ctx.Abort(); return; }
            using var body = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(body, ctx.RequestAborted);
            var q = ctx.Request;
            var r = new TabletRequest(q.Method, q.Path.Value ?? "", q.QueryString.Value ?? "", q.Host.Value ?? "", One(q.Headers.Origin), One(q.Headers.Cookie), One(q.Headers.IfNoneMatch), body.ToArray());
            if (ctx.WebSockets.IsWebSocketRequest)
            {
                var (status, device) = await api.Live(r);
                if (device is null) { ctx.Response.StatusCode = status; return; }
                using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
                await api.Hub.Run(ws, device, ctx.RequestAborted);
                return;
            }
            var a = await api.Handle(r);
            ctx.Response.StatusCode = a.Status;
            foreach (var (name, value) in TabletApi.Headers(r, a)) ctx.Response.Headers[name] = value;
            if (a.Status == 304) return;
            ctx.Response.ContentLength = a.Body?.Length ?? 0;
            if (a.Body is { Length: > 0 } && q.Method != "HEAD") await ctx.Response.Body.WriteAsync(a.Body, ctx.RequestAborted);
        });
        await app.StartAsync();
    }

    /// <summary>Encrypted connections go on to the web server. Others only ever get the set-up page.</summary>
    private static async Task Sort(ConnectionContext c, ConnectionDelegate next, LanInfo? lan, TabletApi api)
    {
        var ip = (c.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
        if (!IPAddress.IsLoopback(ip) && (lan is null || !LanAddress.SameSubnet(ip, lan.Address, lan.Prefix))) { c.Abort(); return; }
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(c.ConnectionClosed);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var read = await c.Transport.Input.ReadAsync(limit.Token);
            if (read.Buffer.IsEmpty) return;
            var encrypted = SetupPage.IsEncrypted(read.Buffer.FirstSpan[0]);
            c.Transport.Input.AdvanceTo(read.Buffer.Start); // only looked at, so whoever is next reads it again
            if (!encrypted) { await api.Setup.Serve(c.Transport.Input.AsStream(true), c.Transport.Output.AsStream(true), c.ConnectionClosed); return; }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ConnectionResetException or ConnectionAbortedException) { return; }
        await next(c);
    }

    private static string? One(Microsoft.Extensions.Primitives.StringValues v) => v.Count == 0 ? null : v.ToString();

    public async ValueTask DisposeAsync()
    {
        if (_app is null) return;
        using var t = new CancellationTokenSource(3000);
        try { await _app.StopAsync(t.Token); } catch (OperationCanceledException) { }
        await _app.DisposeAsync();
    }
}
