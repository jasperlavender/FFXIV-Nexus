using System.Net.Http;
using System.Text.Json;

namespace Nexus.Host.Desktop;

/// <summary>
/// Looks once a day whether a newer version is on GitHub and says so. It sends nothing about this PC and can be turned
/// off in settings. Installing is up to the user, see <see cref="Updater"/>.
/// </summary>
public sealed class UpdateCheck : IDisposable
{
    public const string Page = "https://github.com/jasperlavender/FFXIV-Nexus/releases/latest";
    private const string Api = "https://api.github.com/repos/jasperlavender/FFXIV-Nexus/releases/latest";
    private readonly ConfigStore _config; private readonly System.Threading.Timer _timer;
    private volatile string? _newer;
    /// <summary>The newer version's number, or null.</summary>
    public string? Newer => _asked || _config.Read(c => c.CheckForUpdates) ? _newer : null;
    private volatile bool _asked;

    public UpdateCheck(ConfigStore config)
    {
        _config = config;
        _timer = new(_ => _ = Look(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
    }

    /// <param name="asked">The user pressed "Check now", which also works with the daily look turned off.</param>
    /// <returns>False when GitHub couldn't be reached.</returns>
    public async Task<bool> Look(bool asked = false)
    {
        if (asked) _asked = true; else if (!_config.Read(c => c.CheckForUpdates)) return true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1_000_000 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Nexus"); // GitHub refuses requests without a name
            using var doc = JsonDocument.Parse(await http.GetStringAsync(Api));
            _newer = Compare(doc.RootElement.GetProperty("tag_name").GetString(), NexusInfo.Version);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { /* offline, or no release yet: ask again tomorrow */ return false; }
    }

    internal static string? Compare(string? tag, string current) =>
        Version.TryParse(tag?.TrimStart('v'), out var there) && there.Build >= 0 && Version.TryParse(current, out var here) && there > here ? there.ToString(3) : null;

    public void Dispose() => _timer.Dispose();
}
