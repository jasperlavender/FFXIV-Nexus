using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Shared.Web;

/// <summary>
/// Live connections to tablets. Each screen subscribes to the topics it shows, and nothing is sampled
/// unless someone is looking. A slow tablet only ever gets the newest value of each topic.
/// </summary>
public sealed class Hub : IAsyncDisposable
{
    public static readonly string[] Topics = ["game", "pos", "fates", "teleports", "party", "activities", "marks", "social", .. IPcControls.Topics];
    /// <summary>These look things up in the game's files, which takes seconds the first time after a game update. They have their own queue, so the live map never waits for them.</summary>
    private static readonly string[] Lookups = ["teleports", "activities", "marks"];
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly ConcurrentDictionary<Guid, Client> _clients = new();
    private readonly ConcurrentDictionary<string, bool> _dirty = new();
    private readonly SemaphoreSlim _wake = new(0, 1), _wakeLookups = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConfigStore _config; private readonly GameState _game; private readonly GameData _data;
    private readonly Pairing _pairing; private readonly Activities _activities; private readonly IPcControls? _pc;
    private readonly Task _events, _lookups, _samples, _pings;

    public Hub(ConfigStore config, GameState game, GameData data, Pairing pairing, Activities activities, IPcControls? pc)
    {
        (_config, _game, _data, _pairing, _activities, _pc) = (config, game, data, pairing, activities, pc);
        game.Changed += OnGame;
        activities.Ready += OnReady;
        config.Changed += OnConfig;
        pairing.Revoked += OnRevoked;
        _events = Task.Run(() => EventLoop([.. Topics.Except(Lookups)], _wake));
        _lookups = Task.Run(() => EventLoop(Lookups, _wakeLookups));
        _samples = Task.Run(SampleLoop);
        _pings = Task.Run(PingLoop);
    }

    public int Count => _clients.Count;
    public bool IsOnline(string deviceId) => _clients.Values.Any(c => c.DeviceId == deviceId);
    // The map only needs to hear that its activity places changed; it fetches them itself.
    private void OnGame(string topic) { MarkDirty(topic); if (topic == "activities") MarkDirty("marks"); }
    private void OnReady() => OnGame("activities");
    private void OnConfig() { MarkDirty("deck"); MarkDirty("tiles"); }
    private void OnRevoked(string id) { foreach (var c in _clients.Values.Where(c => c.DeviceId == id)) c.Close(4001); }

    private void MarkDirty(string topic)
    {
        _dirty[topic] = true;
        try { (Lookups.Contains(topic) ? _wakeLookups : _wake).Release(); } catch (SemaphoreFullException) { }
    }

    private bool Wanted(string topic) => _clients.Values.Any(c => c.Topics.ContainsKey(topic));

    // ---- sending ----------------------------------------------------------------------------------

    private async Task EventLoop(string[] topics, SemaphoreSlim wake)
    {
        try
        {
            while (true)
            {
                await wake.WaitAsync(_stop.Token);
                foreach (var topic in topics)
                    if (_dirty.TryRemove(topic, out _) && Wanted(topic))
                        await Guard(topic, async () => { if (await Build(topic) is { } b) Broadcast(topic, b); });
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SampleLoop()
    {
        var last = new Dictionary<string, byte[]>();
        async Task Send(string topic)
        {
            if (!Wanted(topic)) { last.Remove(topic); return; }
            await Guard(topic, async () =>
            {
                var b = await Build(topic);
                if (b is null || (last.TryGetValue(topic, out var old) && old.AsSpan().SequenceEqual(b))) return;
                last[topic] = b;
                Broadcast(topic, b);
            });
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            for (var n = 0; await timer.WaitForNextTickAsync(_stop.Token); n++)
            {
                if (_clients.IsEmpty) continue;
                if (_pc is not null)
                {
                    await Send("audio");
                    if (n % 2 == 0) { await Send("monitor"); await Send("tiles"); }
                    if (n % 3 == 0) await Send("apps");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Separate from the samples: a sound or hardware reading that takes long must not make a tablet think the PC is gone.</summary>
    private async Task PingLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
        try { while (await timer.WaitForNextTickAsync(_stop.Token)) foreach (var c in _clients.Values) c.Post("ping", "{\"t\":\"ping\"}"u8.ToArray()); }
        catch (OperationCanceledException) { }
    }

    private static async Task Guard(string topic, Func<Task> work)
    {
        try { await work(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { Log.Error($"Could not update \"{topic}\"", e); }
    }

    private void Broadcast(string topic, byte[] data)
    {
        foreach (var c in _clients.Values) if (c.Topics.ContainsKey(topic)) c.Post(topic, data);
    }

    private async Task<byte[]?> Build(string topic)
    {
        object? o = topic switch
        {
            "game" => GameTopic(),
            "pos" => _game.Where is ({ } p, var at) ? new { t = "pos", territory = at, x = MathF.Round(p.X, 1), y = MathF.Round(p.Y, 1), z = MathF.Round(p.Z, 1), r = MathF.Round(p.Rot, 2) } : null,
            "fates" => new { t = "fates", now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 + _game.FatesClockOffset, territory = _game.Fates?.TerritoryId, list = _game.Fates?.List ?? [] },
            "teleports" => new { t = "teleports", list = (_game.Teleports?.List ?? []).Select(d => new { d.Key, d.Name, d.Zone, d.Region, d.MapId, d.Gil, d.Favourite, d.Housing, spot = _data.Aetheryte(d.AetheryteId) }) },
            "party" => new { t = "party", territory = _game.Party?.TerritoryId, crossWorld = _game.Party?.CrossWorld ?? false, list = _game.Party?.List ?? [] },
            "activities" => _activities.Overview(),
            "marks" => new { t = "marks" },
            "social" => new { t = "social", loggedIn = _game.LoggedIn, now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), groups = _game.Groups, lists = _game.Social, favorites = _config.Read(c => c.Favorites.ToArray()) },
            _ => _pc is null ? null : await _pc.Build(topic),
        };
        return o is null ? null : JsonSerializer.SerializeToUtf8Bytes(o, Json);
    }

    private object GameTopic()
    {
        var z = _game.Zone;
        return new { t = "game", connected = _game.Connected, simulated = _game.Hello is { Source: not Protocol.LinkSource.Game }, loggedIn = _game.LoggedIn, zone = z, linkProblem = _game.LinkProblem, problem = _game.LinkProblem ?? _data.Problem };
    }

    // ---- receiving --------------------------------------------------------------------------------

    public async Task Run(WebSocket ws, PairedDevice device, CancellationToken aborted)
    {
        var c = new Client(ws, device.Id);
        _clients[c.Id] = c;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, _stop.Token, c.Closed);
        var sender = c.SendLoop(linked.Token);
        var began = DateTime.UtcNow; var why = "it left";
        Log.Info($"\"{device.Name}\" connected.");
        try
        {
            c.Post("hello", JsonSerializer.SerializeToUtf8Bytes(new { t = "hello", device = device.Name, version = NexusInfo.Version, pc = _pc is not null, layout = _config.Read(c => c.Devices.Find(d => d.Id == device.Id)?.Layout) }, Json));
            await Receive(c, linked.Token);
        }
        catch (OperationCanceledException) { why = c.Stalled ? "it stopped taking data" : _stop.IsCancellationRequested ? "Nexus is stopping" : aborted.IsCancellationRequested ? "the connection was lost" : "Nexus closed it"; }
        catch (WebSocketException) { why = "the connection was lost"; }
        finally
        {
            _clients.TryRemove(c.Id, out _);
            Log.Info($"\"{device.Name}\" disconnected after {(DateTime.UtcNow - began).TotalMinutes:0.0} minutes: {why}.");
            await c.Finish();
            try { await sender; } catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
        }
    }

    private async Task Receive(Client c, CancellationToken ct)
    {
        var buf = new byte[8192];
        double budget = 60; var tick = Environment.TickCount64;
        while (c.Socket.State == WebSocketState.Open)
        {
            var used = 0; ValueWebSocketReceiveResult r;
            do
            {
                if (used == buf.Length) { c.Close(1009); return; }
                r = await c.Socket.ReceiveAsync(buf.AsMemory(used), ct);
                if (r.MessageType == WebSocketMessageType.Close) return;
                used += r.Count;
            } while (!r.EndOfMessage);

            var now = Environment.TickCount64;
            budget = Math.Min(60, budget + (now - tick) * 0.04); tick = now; // 40 messages a second, short bursts allowed
            if (--budget < 0) { Log.Warn("A device sent too many messages and was disconnected."); c.Close(1008); return; }
            try { using var doc = JsonDocument.Parse(buf.AsMemory(0, used)); await Handle(c, doc.RootElement); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { c.Close(1007); return; }
        }
    }

    private async Task Handle(Client c, JsonElement m)
    {
        var kind = m.GetProperty("t").GetString() ?? throw new FormatException();
        switch (kind)
        {
            case "sub":
                var want = m.GetProperty("topics").EnumerateArray().Select(x => x.GetString()).Where(x => Topics.Contains(x)).Select(x => x!).ToHashSet();
                foreach (var gone in c.Topics.Keys.Where(k => !want.Contains(k))) c.Topics.TryRemove(gone, out _);
                // Built by the same queue as later changes. Answering from here could overwrite something newer.
                foreach (var t in want) if (c.Topics.TryAdd(t, true)) MarkDirty(t);
                return;
            case "layout":
                if (LayoutRules.Clean(m.GetProperty("layout")) is { } clean)
                {
                    _config.Update(cfg => { if (cfg.Devices.Find(d => d.Id == c.DeviceId) is { } d) d.Layout = clean; }, notify: false);
                    Reply(c, m, new(true, ""));
                }
                else Reply(c, m, new(false, "That layout isn't valid."));
                return;
            case "fav":
                var who = Text(m, "key"); var on = m.GetProperty("on").GetBoolean();
                if (who.Length != 16 || !who.All(char.IsAsciiHexDigit)) throw new FormatException();
                _config.Update(cfg => { cfg.Favorites.Remove(who); if (on && cfg.Favorites.Count < 300) cfg.Favorites.Add(who); }, notify: false);
                MarkDirty("social");
                return;
            case "ping": Reply(c, m, new(true, "")); return;
            case "pong": return;
            default:
                if (_pc is null)
                {
                    if (kind is not ("act" or "focus" or "volume" or "output")) throw new FormatException();
                    Reply(c, m, new(false, "This isn't available in the plugin version. It needs Nexus Suite, the separate Windows program."));
                    return;
                }
                var (known, result) = await _pc.Handle(kind, m);
                if (!known) throw new FormatException();
                if (result is not null) Reply(c, m, result);
                MarkDirty("tiles");
                return;
        }
    }

    public static string Text(JsonElement m, string k) => m.GetProperty(k).GetString() is { Length: > 0 and <= 200 } s ? s : throw new FormatException();
    private static void Reply(Client c, JsonElement m, ActResult r) =>
        c.Post($"res{Guid.NewGuid():N}", JsonSerializer.SerializeToUtf8Bytes(new { t = "result", rid = m.TryGetProperty("rid", out var x) ? x.GetInt32() : 0, r.Ok, r.Message }, Json));

    public async ValueTask DisposeAsync()
    {
        _game.Changed -= OnGame; _activities.Ready -= OnReady; _config.Changed -= OnConfig; _pairing.Revoked -= OnRevoked;
        await _stop.CancelAsync();
        await Task.WhenAll(_events, _lookups, _samples, _pings);
    }

    private sealed class Client(WebSocket socket, string deviceId)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string DeviceId { get; } = deviceId;
        public WebSocket Socket { get; } = socket;
        public ConcurrentDictionary<string, bool> Topics { get; } = new();
        private readonly ConcurrentDictionary<string, byte[]> _pending = new();
        private readonly SemaphoreSlim _signal = new(0, 1);
        private readonly CancellationTokenSource _closed = new();
        private int _code = 1000;
        public CancellationToken Closed => _closed.Token;

        public void Post(string slot, byte[] data)
        {
            _pending[slot] = data; // replaces an unsent older value of the same topic
            try { _signal.Release(); } catch (SemaphoreFullException) { }
        }

        public bool Stalled { get; private set; }
        private static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(20);

        public void Close(int code) { _code = code; _closed.Cancel(); }

        public async Task SendLoop(CancellationToken ct)
        {
            while (true)
            {
                await _signal.WaitAsync(ct);
                foreach (var k in _pending.Keys)
                {
                    if (!_pending.TryRemove(k, out var b)) continue;
                    // A sleeping tablet can hold a connection open without reading from it. That would never end by itself.
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(SendLimit);
                    try { await Socket.SendAsync(b, WebSocketMessageType.Text, true, limit.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Stalled = true; Close(1001); return; }
                }
            }
        }

        public async Task Finish()
        {
            await _closed.CancelAsync();
            try
            {
                using var t = new CancellationTokenSource(2000);
                if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived) await Socket.CloseOutputAsync((WebSocketCloseStatus)_code, null, t.Token);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        }
    }
}
