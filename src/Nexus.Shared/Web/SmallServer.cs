using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Nexus.Shared.Web;

/// <summary>
/// A compact HTTPS server for inside the game, where the full web server isn't available. It understands only what
/// a browser needs for this one page: GET, HEAD, small POSTs and live connections. Anything unusual ends the connection.
/// </summary>
public sealed class SmallServer : ITabletListener
{
    private const int MaxConnections = 64, MaxLive = 8, MaxHead = 16 * 1024;
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(10), Idle = TimeSpan.FromSeconds(75), Send = TimeSpan.FromSeconds(60);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpListener> _listeners = [];
    private readonly ConcurrentDictionary<Socket, Task> _open = new();
    private SslServerAuthenticationOptions? _tls;
    private TabletApi? _api; private LanInfo? _lan; private int _live;

    public Task Start(LanInfo? lan, int port, X509Certificate2 cert, TabletApi api)
    {
        (_api, _lan) = (api, lan);
        _tls = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = SslStreamCertificateContext.Create(cert, null, offline: true),
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ApplicationProtocols = [SslApplicationProtocol.Http11],
        };
        try
        {
            foreach (var a in lan is null ? [IPAddress.Loopback] : new[] { IPAddress.Loopback, lan.Address })
            {
                var l = new TcpListener(a, port);
                l.Start(32);
                _listeners.Add(l);
            }
        }
        catch (SocketException) { foreach (var l in _listeners) l.Dispose(); _listeners.Clear(); throw; }
        foreach (var l in _listeners) _ = Task.Run(() => Accept(l));
        return Task.CompletedTask;
    }

    private async Task Accept(TcpListener l)
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket s;
            try { s = await l.AcceptSocketAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
            catch (SocketException) { if (_stop.IsCancellationRequested) return; await Task.Delay(100); continue; }
            var from = (s.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
            if (_open.Count >= MaxConnections || !IPAddress.IsLoopback(from) && (_lan is null || !LanAddress.SameSubnet(from, _lan.Address, _lan.Prefix))) { s.Dispose(); continue; }
            var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _open[s] = Task.Run(async () => { await begin.Task; try { await Serve(s); } finally { _open.TryRemove(s, out _); s.Dispose(); } });
            begin.SetResult();
        }
    }

    private async Task Serve(Socket s)
    {
        try
        {
            s.NoDelay = true;
            using (var t = Limit(Slow))
            {
                var first = new byte[1];
                if (await s.ReceiveAsync(first, SocketFlags.Peek, t.Token) == 0) return;
                if (!SetupPage.IsEncrypted(first[0])) { await using var plain = new NetworkStream(s, false); await _api!.Setup.Serve(plain, plain, _stop.Token); s.Shutdown(SocketShutdown.Send); return; }
            }
            await using var tls = new SslStream(new NetworkStream(s, false));
            using (var t = Limit(Slow)) await tls.AuthenticateAsServerAsync(_tls!, t.Token);
            var buf = new byte[MaxHead]; var used = 0;
            while (true)
            {
                // ---- the request line and headers
                int end;
                var t = Limit(used == 0 ? Idle : Slow);
                try
                {
                    while ((end = buf.AsSpan(0, used).IndexOf("\r\n\r\n"u8)) < 0)
                    {
                        if (used == buf.Length) { await Refuse(tls, 431); return; }
                        var fresh = used == 0;
                        var n = await tls.ReadAsync(buf.AsMemory(used), t.Token);
                        if (n == 0) return;
                        used += n;
                        if (fresh) { t.Dispose(); t = Limit(Slow); }
                    }
                }
                finally { t.Dispose(); }
                if (Head.Parse(buf.AsSpan(0, end)) is not { } head) { await Refuse(tls, 400); return; }
                if (head.Method is not ("GET" or "HEAD" or "POST")) { await Refuse(tls, 405); return; }
                Shift(end + 4);

                // ---- the body, which only pairing uses
                if (head.Length > TabletApi.MaxBody) { await Refuse(tls, 413); return; }
                var body = new byte[head.Length];
                if (body.Length > 0)
                {
                    var have = Math.Min(used, body.Length);
                    buf.AsSpan(0, have).CopyTo(body); Shift(have);
                    using var limit = Limit(Slow);
                    await tls.ReadExactlyAsync(body.AsMemory(have), limit.Token);
                }

                var r = new TabletRequest(head.Method, head.Path, head.Query, head["host"] ?? "", head["origin"], head["cookie"], head["if-none-match"], body);
                if (head["upgrade"] is not null) { if (used == 0) await Live(tls, head, r); else await Refuse(tls, 400); return; }

                await Write(tls, r, await _api!.Handle(r), head.Close);
                if (head.Close) return;
            }

            void Shift(int n) { buf.AsSpan(n, used - n).CopyTo(buf); used -= n; }
        }
        catch (Exception e) when (e is IOException or AuthenticationException or OperationCanceledException or SocketException or ObjectDisposedException or WebSocketException or TimeoutException) { /* the other side left, or we are stopping */ }
        catch (Exception e) { Log.Error("A tablet request failed", e); }
    }

    private async Task Live(Stream tls, Head head, TabletRequest r)
    {
        var key = head["sec-websocket-key"];
        if (r.Method != "GET" || !"websocket".Equals(head["upgrade"], StringComparison.OrdinalIgnoreCase) || !head.Has("connection", "upgrade") || head["sec-websocket-version"] != "13"
            || key is not { Length: 24 } || !Convert.TryFromBase64String(key, new byte[18], out var size) || size != 16) { await Refuse(tls, 400); return; }
        var (status, device) = await _api!.Live(r);
        if (device is null) { await Refuse(tls, status); return; }
        if (Interlocked.Increment(ref _live) > MaxLive) { Interlocked.Decrement(ref _live); await Refuse(tls, 503); return; }
        try
        {
            // The fixed text and SHA-1 are what the WebSocket standard asks for; nothing secret depends on them.
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), _stop.Token);
            using var ws = WebSocket.CreateFromStream(tls, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(15) });
            await _api.Hub.Run(ws, device, _stop.Token);
        }
        finally { Interlocked.Decrement(ref _live); }
    }

    private async Task Write(Stream s, TabletRequest r, TabletReply a, bool close)
    {
        var h = new StringBuilder($"HTTP/1.1 {a.Status} {(HttpStatusCode)a.Status}\r\n");
        foreach (var (name, value) in TabletApi.Headers(r, a)) h.Append(name).Append(": ").Append(value).Append("\r\n");
        if (a.Status != 304) h.Append("Content-Length: ").Append(a.Body?.Length ?? 0).Append("\r\n");
        h.Append(close ? "Connection: close\r\n\r\n" : "\r\n");
        using var t = Limit(Send);
        await s.WriteAsync(Encoding.Latin1.GetBytes(h.ToString()), t.Token);
        if (a.Body is { Length: > 0 } b && r.Method != "HEAD") await s.WriteAsync(b, t.Token);
        await s.FlushAsync(t.Token);
    }

    private async Task Refuse(Stream s, int status)
    {
        using var t = Limit(Slow);
        await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(HttpStatusCode)status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), t.Token);
        await s.FlushAsync(t.Token);
    }

    private CancellationTokenSource Limit(TimeSpan time) { var c = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); c.CancelAfter(time); return c; }

    /// <summary>Frees the port at once, then gives open connections a moment to say goodbye.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var l in _listeners) l.Dispose();
        await _stop.CancelAsync();
        var left = _open.ToArray();
        await Task.WhenAny(Task.WhenAll(left.Select(x => x.Value)), Task.Delay(700));
        foreach (var (s, _) in left) s.Dispose();
    }

    /// <summary>The start of a request. Strict on purpose: two readings of one request are how servers get tricked.</summary>
    internal sealed class Head
    {
        private readonly Dictionary<string, string> _h = new(StringComparer.OrdinalIgnoreCase);
        public required string Method { get; init; }
        public required string Path { get; init; }
        public required string Query { get; init; }
        public int Length { get; private set; }
        public bool Close { get; private set; }
        public string? this[string name] => _h.GetValueOrDefault(name);
        public bool Has(string name, string word) => (this[name] ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(word, StringComparer.OrdinalIgnoreCase);

        public static Head? Parse(ReadOnlySpan<byte> raw)
        {
            var lines = Encoding.Latin1.GetString(raw).Split("\r\n");
            if (lines.Length > 100 || lines.Any(l => l.Any(c => c is < ' ' and not '\t' or '\x7f'))) return null;
            var first = lines[0].Split(' ');
            if (first.Length != 3 || first[2] is not ("HTTP/1.1" or "HTTP/1.0") || !first[1].StartsWith('/') || first[0].Length == 0 || !first[0].All(char.IsAsciiLetterUpper)) return null;
            var q = first[1].IndexOf('?');
            var head = new Head { Method = first[0], Path = q < 0 ? first[1] : first[1][..q], Query = q < 0 ? "" : first[1][q..] };
            foreach (var l in lines.AsSpan(1))
            {
                var i = l.IndexOf(':');
                if (i < 1 || !l.AsSpan(0, i).ContainsOnlyNameChars()) return null;
                // No browser sends a header twice here, and two different values are never safe to guess between.
                if (!head._h.TryAdd(l[..i], l[(i + 1)..].Trim(' ', '\t'))) return null;
            }
            if (head["host"] is null || head["transfer-encoding"] is not null) return null;
            if (head["content-length"] is { } n)
            {
                if (n.Length is 0 or > 9 || !n.All(char.IsAsciiDigit)) return null;
                head.Length = int.Parse(n);
            }
            head.Close = first[2] == "HTTP/1.0" || head.Has("connection", "close");
            return head;
        }
    }
}

file static class NameChars
{
    public static bool ContainsOnlyNameChars(this ReadOnlySpan<char> s)
    {
        foreach (var c in s) if (!char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c)) return false;
        return true;
    }
}
