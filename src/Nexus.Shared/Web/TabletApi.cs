using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nexus.Shared.Web;

/// <summary>One request, already read by whichever web server is in use.</summary>
public sealed record TabletRequest(string Method, string Path, string Query, string Host, string? Origin, string? Cookies, string? IfNoneMatch, byte[] Body);

public sealed record TabletReply(int Status, byte[]? Body = null, string? Type = null)
{
    public string? Cache { get; init; }
    public string? ETag { get; init; }
    public string? SetCookie { get; set; }
    /// <summary>False for requests that were refused before looking at them.</summary>
    public bool Ours { get; init; } = true;
}

/// <summary>
/// Everything the tablet can ask for, independent of the web server. The PC app and the game plugin both use it,
/// so they follow exactly the same rules.
/// </summary>
public sealed class TabletApi
{
    public const string Cookie = "__Host-nexus";
    public const int MaxBody = 16 * 1024;
    private const string CookieRules = "; path=/; secure; samesite=strict; httponly";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly Pairing _pairing; private readonly GameData _data; private readonly Activities _activities; private readonly IPcControls? _pc;
    private readonly FrozenDictionary<string, TabletReply> _files;
    private volatile FrozenSet<string> _hosts = FrozenSet<string>.Empty;
    private volatile TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Hub Hub { get; }
    public SetupPage Setup { get; }

    public TabletApi(string webRoot, Certificates certs, Pairing pairing, Hub hub, GameData data, Activities activities, IPcControls? pc)
    {
        Setup = new SetupPage(webRoot, certs);
        (_pairing, Hub, _data, _activities, _pc) = (pairing, hub, data, activities, pc);
        // The page is small, so it is kept in memory. Only these exact names exist; no path from the network ever reaches the disk.
        var files = new Dictionary<string, TabletReply>(StringComparer.Ordinal);
        foreach (var (folder, prefix) in new[] { ("tablet", "/"), ("shared", "/shared/") })
        {
            var root = Path.Combine(webRoot, folder);
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var bytes = File.ReadAllBytes(f);
                files[prefix + Path.GetRelativePath(root, f).Replace('\\', '/')] = new(200, bytes, TypeOf(f))
                    { Cache = "no-cache", ETag = $"\"{Convert.ToHexString(SHA256.HashData(bytes))[..20]}\"" };
            }
        }
        files["/"] = files["/index.html"];
        _files = files.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string TypeOf(string f) => Path.GetExtension(f).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".json" => "application/json",
        ".svg" => "image/svg+xml", ".png" => "image/png", ".webmanifest" => "application/manifest+json", _ => "application/octet-stream",
    };

    /// <summary>Requests wait until settings are read again, so a tablet paired a moment ago isn't turned away.</summary>
    internal void Hold(IEnumerable<string> hosts)
    {
        _hosts = Setup.Hosts = hosts.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        if (_open.Task.IsCompleted) _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal void Open() => _open.TrySetResult();

    /// <summary>The checks that come before anything else. Null means the request may go on.</summary>
    private TabletReply? Refuse(TabletRequest r, bool live)
    {
        if (!_hosts.Contains(r.Host)) return new(421) { Ours = false };
        // Writes and live connections must come from this app's own page.
        if ((r.Method == "POST" || live || r.Path == "/ws") && r.Origin != $"https://{r.Host}") return new(403) { Ours = false };
        return null;
    }

    /// <summary>Decides about a live connection: 0 and the device when it may start, otherwise the status to answer with.</summary>
    public async Task<(int Status, PairedDevice? Device)> Live(TabletRequest r)
    {
        await _open.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (Refuse(r, true) is { } no) return (no.Status, null);
        if (r.Path != "/ws") return (404, null);
        return Device(r) is { } d ? (0, d) : (401, null);
    }

    public async Task<TabletReply> Handle(TabletRequest r)
    {
        await _open.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (Refuse(r, false) is { } no) return no;
        if (r.Method == "POST") return r.Path switch { "/api/pair" => await Pair(r), "/api/unpair" => Unpair(r), _ => new(404) };
        if (r.Method is not ("GET" or "HEAD")) return new(405);
        if (_files.TryGetValue(r.Path, out var file)) return r.IfNoneMatch == file.ETag ? file with { Status = 304, Body = null } : file;
        if (r.Path == "/api/me") return Me(r);
        if (r.Path == "/ws") return new(400);
        if (!r.Path.StartsWith("/api/", StringComparison.Ordinal) && !r.Path.StartsWith("/img/", StringComparison.Ordinal)) return new(404);

        if (Device(r) is null) return new(401);
        if (r.Path == "/api/maps") return Json(_data.Search(), Web);
        var cut = r.Path.LastIndexOf('/'); var (area, last) = (r.Path[..cut], r.Path[(cut + 1)..]);
        if (area == "/img/app") return Image(_pc?.Icon(last), "image/png");
        if (area == "/api/log")
        {
            var q = Query(r.Query); var text = q.GetValueOrDefault("q");
            return _activities.LogPage(last, q.GetValueOrDefault("group"), q.GetValueOrDefault("missing") == "true", q.GetValueOrDefault("all") == "true", text?.Length > 60 ? null : text) is { } page ? Json(page, Hub.Json) : new(404);
        }
        if (last.Length > 9 || !last.All(char.IsAsciiDigit) || !uint.TryParse(last, out var id)) return new(404);
        return area switch
        {
            "/api/map" => _data.Map(id) is { } m ? Json(new { map = m, floors = _data.Floors(id) }, Web) : new(404),
            "/api/marks" => Json(_activities.Marks(id), Hub.Json),
            "/api/quest" => _activities.Quest(id, r.Query.Contains("all=true", StringComparison.Ordinal)) is { } quest ? Json(quest, Hub.Json) : new(404),
            "/img/quest" => Image(_activities.QuestBanner(id), "image/jpeg"),
            "/img/map" => Image(_data.MapImage(id), "image/jpeg"),
            "/img/icon" => Image(_data.IconImage(id), "image/png"),
            _ => new(404),
        };
    }

    private sealed record PairRequest(string? Code, string? Name);

    private async Task<TabletReply> Pair(TabletRequest r)
    {
        PairRequest? p;
        try { p = JsonSerializer.Deserialize<PairRequest>(r.Body, Web); }
        catch (JsonException) { return new(400); }
        var (outcome, token) = _pairing.TryPair(p?.Code, p?.Name);
        if (outcome == PairOutcome.Ok) return new(200) { SetCookie = Fresh(token!) };
        await Task.Delay(400);
        return Json(new { reason = outcome.ToString() }, Web) with { Status = 403 };
    }

    private TabletReply Unpair(TabletRequest r)
    {
        if (Device(r) is not { } d) return new(401);
        _pairing.Revoke(d.Id);
        return new(200) { SetCookie = $"{Cookie}=; max-age=0{CookieRules}" };
    }

    private TabletReply Me(TabletRequest r)
    {
        if (Device(r) is not { } d) return Json(new { paired = false, open = _pairing.Active is not null, pc = _pc is not null }, Web);
        var reply = Json(new { paired = true, name = d.Name, version = NexusInfo.Version, pc = _pc is not null }, Web);
        reply.SetCookie = Fresh(Token(r)!); // slides the expiry forward
        return reply;
    }

    private static string Fresh(string token) => $"{Cookie}={token}; max-age={400 * 86400}{CookieRules}";
    private PairedDevice? Device(TabletRequest r) => _pairing.Authenticate(Token(r));

    private static string? Token(TabletRequest r)
    {
        foreach (var part in (r.Cookies ?? "").Split(';', StringSplitOptions.TrimEntries))
            if (part.StartsWith(Cookie + "=", StringComparison.Ordinal)) return part[(Cookie.Length + 1)..];
        return null;
    }

    private static Dictionary<string, string> Query(string q)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in q.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Take(12))
        {
            var i = part.IndexOf('=');
            if (i > 0) d.TryAdd(part[..i], Uri.UnescapeDataString(part[(i + 1)..].Replace('+', ' ')));
        }
        return d;
    }

    private static TabletReply Json(object? o, JsonSerializerOptions how) => new(200, JsonSerializer.SerializeToUtf8Bytes(o, how), "application/json; charset=utf-8");
    private static TabletReply Image(byte[]? b, string type) => b is null ? new(404) : new(200, b, type) { Cache = "private, max-age=604800" };

    /// <summary>Sent with every page. <paramref name="connect"/> is the extra address live connections may use.</summary>
    public static IEnumerable<(string Name, string Value)> SecurityHeaders(string connect) =>
    [
        ("Content-Security-Policy", $"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; connect-src 'self' {connect}; font-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"),
        ("X-Content-Type-Options", "nosniff"),
        ("Referrer-Policy", "no-referrer"),
        ("Cross-Origin-Resource-Policy", "same-origin"),
        ("Permissions-Policy", "camera=(), microphone=(), geolocation=()"),
    ];

    /// <summary>All headers for a reply, apart from the length.</summary>
    public static IEnumerable<(string Name, string Value)> Headers(TabletRequest r, TabletReply a)
    {
        if (!a.Ours) yield break;
        foreach (var h in SecurityHeaders("wss://" + r.Host)) yield return h;
        if (a.Type is not null) yield return ("Content-Type", a.Type);
        yield return ("Cache-Control", a.Cache ?? "no-store");
        if (a.ETag is not null) yield return ("ETag", a.ETag);
        if (a.SetCookie is not null) yield return ("Set-Cookie", a.SetCookie);
    }
}
