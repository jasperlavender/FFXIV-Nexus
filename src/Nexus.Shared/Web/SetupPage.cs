using System.Collections.Frozen;
using System.Net;
using System.Text;

namespace Nexus.Shared.Web;

/// <summary>
/// What someone gets who opens the tablet address without encryption: how to set up the device, and the public half of
/// the certificate. Nothing else is ever answered here, so nothing private can travel unencrypted.
/// </summary>
public sealed class SetupPage(string webRoot, Certificates certs)
{
    private const int MaxHead = 8 * 1024;
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(10);
    private readonly string _html = File.ReadAllText(Path.Combine(webRoot, "setup", "index.html"));
    private readonly byte[] _css = File.ReadAllBytes(Path.Combine(webRoot, "setup", "setup.css")), _icon = File.ReadAllBytes(Path.Combine(webRoot, "shared", "icon.png"));
    internal volatile FrozenSet<string> Hosts = FrozenSet<string>.Empty;

    /// <summary>Encrypted connections begin with this byte, and no web request does.</summary>
    public static bool IsEncrypted(byte first) => first == 0x16;

    /// <summary>Answers one request and is done. The caller closes the connection.</summary>
    public async Task Serve(Stream from, Stream to, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Slow);
        var buf = new byte[MaxHead]; var used = 0; int end;
        while ((end = buf.AsSpan(0, used).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (used == buf.Length) return;
            var n = await from.ReadAsync(buf.AsMemory(used), limit.Token);
            if (n == 0) return;
            used += n;
        }
        var head = SmallServer.Head.Parse(buf.AsSpan(0, end));
        var (status, type, body, extra) = head is null ? (400, "", [], "") : Answer(head.Method, head.Path, head.Query, head["host"] ?? "");
        var h = new StringBuilder($"HTTP/1.1 {status} {(HttpStatusCode)status}\r\n");
        if (type.Length > 0) h.Append($"Content-Type: {type}\r\n");
        h.Append($"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n");
        h.Append("Content-Security-Policy: default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n");
        h.Append(extra).Append("Connection: close\r\n\r\n");
        await to.WriteAsync(Encoding.ASCII.GetBytes(h.ToString()), limit.Token);
        if (body.Length > 0 && head?.Method != "HEAD") await to.WriteAsync(body, limit.Token);
        await to.FlushAsync(limit.Token);
    }

    internal (int Status, string Type, byte[] Body, string Extra) Answer(string method, string path, string query, string host)
    {
        if (!Hosts.Contains(host)) return (421, "", [], "");
        if (method is not ("GET" or "HEAD")) return (405, "", [], "");
        return path switch
        {
            "/" or "/setup" => (200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(_html.Replace("{{open}}", $"https://{host}/").Replace("{{print}}", certs.Fingerprint() ?? "not made yet")), ""),
            "/setup.css" => (200, "text/css; charset=utf-8", _css, ""),
            "/icon.png" => (200, "image/png", _icon, ""),
            // Safari offers to install it when it is shown, Android needs it as a saved file.
            "/nexus-certificate.crt" when File.Exists(certs.PublicCaFile) => (200, "application/x-x509-ca-cert", File.ReadAllBytes(certs.PublicCaFile), query == "?save" ? "Content-Disposition: attachment; filename=\"nexus-certificate.crt\"\r\n" : ""),
            _ => (404, "", [], ""),
        };
    }
}
