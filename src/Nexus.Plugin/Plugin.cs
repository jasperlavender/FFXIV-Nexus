using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Nexus.Protocol;
using Nexus.Shared.Config;

namespace Nexus.Plugin;

/// <summary>
/// Reads what the game client already knows and shows it on a tablet. No hooks, no input, no packets, and nothing
/// that acts in the game. All game reads happen on the game's own update thread, at a low fixed rate.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private readonly IClientState _client;
    private readonly IObjectTable _objects;
    private readonly IFateTable _fates;
    private readonly IPartyList _party;
    private readonly IAetheryteList _aetherytes;
    private readonly IDataManager _data;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly LinkSender _link;
    private readonly TabletHost _host;
    private readonly IDalamudPluginInterface _pi; private readonly ICommandManager _commands;
    private readonly WindowSystem _windows = new("Nexus");
    private readonly NexusWindow _window;

    private const string Command = "/nexus";
    private int _generation = -1;
    private long _nextPos, _nextFates, _nextTeleports, _nextZone, _nextParty, _nextProgress, _nextLogs, _nextSocial, _nextMarks;
    private bool _loggedIn;
    private (uint Territory, uint Map, uint Instance) _zone;
    private PosMsg? _pos;
    private bool _hadParty;
    private long _errors, _slowErrors;
    private readonly ProgressReader _progress;
    private readonly SocialReader _social;
    private string? _lastProgress;
    private LogsMsg? _lastLogs;
    private QuestMarksMsg? _lastMarks;
    private string? _who;

    public Plugin(IDalamudPluginInterface pi, IClientState client, IObjectTable objects, IFateTable fates, IPartyList party,
        IAetheryteList aetherytes, IDataManager data, IFramework framework, ISeStringEvaluator text, ICommandManager commands, IPluginLog log)
    {
        (_client, _objects, _fates, _party, _aetherytes, _data, _framework, _log) = (client, objects, fates, party, aetherytes, data, framework, log);
        _progress = new ProgressReader(data, text);
        _social = new SocialReader(data);
        var version = pi.Manifest.AssemblyVersion.ToString(3);
        var gamePath = data.GameData.DataPath.FullName;
        var language = client.ClientLanguage.ToString();
        Log.Sink = (level, line) => { if (level == "ERROR") log.Error(line); else if (level == "WARN ") log.Warning(line); else log.Information(line); };
        Firewall.RuleName = Firewall.PluginRule;
        _host = new TabletHost(Path.Combine(pi.AssemblyLocation.DirectoryName!, "wwwroot"), () => new ClientFiles(data));
        _link = new LinkSender(() => new HelloMsg(GameLink.Version, version, LinkSource.Game, gamePath, language), _host, e => log.Error(e, "Nexus could not serve the tablet"));
        _framework.Update += OnUpdate;

        (_pi, _commands) = (pi, commands);
        _windows.AddWindow(_window = new NexusWindow(_link, _host));
        pi.UiBuilder.Draw += _windows.Draw;
        pi.UiBuilder.OpenMainUi += _window.Toggle;
        pi.UiBuilder.OpenConfigUi += _window.Toggle;
        commands.AddHandler(Command, new CommandInfo((_, _) => _window.Toggle()) { HelpMessage = "Pair a tablet with Nexus and see its address." });
    }

    private void OnUpdate(IFramework framework)
    {
        if (!_link.Active) return; // costs nothing while no tablet is looking
        var now = Environment.TickCount64;
        if (now < _nextPos) return;
        _nextPos = now + 100;
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        try { Read(now); }
        catch (Exception e)
        {
            _nextPos = now + 5000;
            if (_errors++ % 100 == 0) _log.Error(e, "Nexus could not read game data");
        }
        Cost.Add(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
    }

    private void Read(long now)
    {
        if (_generation != _link.Generation)
        {
            _generation = _link.Generation;
            _zone = default; _pos = null; _nextFates = _nextTeleports = _nextZone = _nextParty = 0; _hadParty = true;
            Forget(now);
            _loggedIn = false;
            _link.Send(new LinkFrame("session", Session: new SessionMsg(false)));
        }

        var player = _client.IsLoggedIn ? _objects.LocalPlayer : null;
        if (player is null)
        {
            if (_loggedIn && !_client.IsLoggedIn) { _loggedIn = false; _zone = default; _pos = null; _link.Send(new LinkFrame("session", Session: new SessionMsg(false))); }
            return; // also true for a moment on loading screens; the last zone stays on the tablet
        }
        if (!_loggedIn) { _loggedIn = true; _link.Send(new LinkFrame("session", Session: new SessionMsg(true))); }

        var zone = (_client.TerritoryType, _client.MapId, _client.Instance);
        if (zone != _zone && now >= _nextZone)
        {
            if (Zone(zone.TerritoryType, zone.MapId, zone.Instance) is { } z)
            {
                if (_zone.Territory != zone.TerritoryType) { _nextFates = 0; _nextTeleports = now + 1500; }
                _zone = zone; _pos = null;
                _link.Send(new LinkFrame("zone", Zone: z));
            }
            else _nextZone = now + 1000;
        }

        var p = player.Position;
        var pos = new PosMsg(MathF.Round(p.X, 1), MathF.Round(p.Y, 1), MathF.Round(p.Z, 1), MathF.Round(player.Rotation, 2));
        if (pos != _pos) { _pos = pos; _link.Send(new LinkFrame("pos", Pos: pos)); }

        if (now >= _nextParty)
        {
            _nextParty = now + 500;
            var party = PartyReader.Read(_party, _objects, player, _client.TerritoryType, _client.Instance, _data);
            if (party.List.Length > 0 || _hadParty) _link.Send(new LinkFrame("party", Party: party));
            _hadParty = party.List.Length > 0;
        }
        if (now >= _nextFates) { _nextFates = now + 1000; _link.Send(new LinkFrame("fates", Fates: Fates())); }
        // The slow parts may fail after a game update without taking the live map with them.
        try { Slow(player, now); }
        catch (Exception e)
        {
            _nextProgress = _nextLogs = _nextSocial = _nextMarks = now + 60_000;
            if (_slowErrors++ % 30 == 0) _log.Error(e, "Nexus could not read progress or people lists");
        }
        // Gil costs depend on where you are, so the list is refreshed after zone changes and once a minute.
        if (now >= _nextTeleports) { _nextTeleports = now + 60_000; _link.Send(new LinkFrame("teleports", Teleports: Teleports())); }
    }

    private void Forget(long now) { _lastProgress = null; _lastLogs = null; _lastMarks = null; _nextMarks = now + 800; _who = null; _social.Reset(); _nextProgress = now + 500; _nextLogs = now + 1200; _nextSocial = now + 1900; }

    /// <summary>Progress, large logs and people lists: rarely change, so they are checked seldom, on separate frames, and sent only when different.</summary>
    private unsafe void Slow(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter player, long now)
    {
        // Before the client has loaded the character, these would all read as zero.
        var ps = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        if (ps == null || !ps->IsLoaded) return;
        var who = PartyReader.Key(player.Name.TextValue, player.HomeWorld.RowId);
        if (who != _who) { Forget(now); _who = who; return; }
        var unix = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
        if (now >= _nextProgress)
        {
            _nextProgress = now + 2000;
            var p = _progress.Small(who, unix);
            var json = System.Text.Json.JsonSerializer.Serialize(p, GameLink.Json);
            if (json != _lastProgress) { _lastProgress = json; _link.Send(new LinkFrame("progress", Progress: p)); }
        }
        else if (now >= _nextMarks)
        {
            _nextMarks = now + 1500;
            var m = _progress.QuestMarks(_client.TerritoryType);
            if (_lastMarks is null || _lastMarks.TerritoryId != m.TerritoryId || !_lastMarks.List.SequenceEqual(m.List) || !(_lastMarks.Notes ?? []).SequenceEqual(m.Notes ?? [])) { _lastMarks = m; _link.Send(new LinkFrame("questmarks", QuestMarks: m)); }
        }
        else if (now >= _nextLogs)
        {
            _nextLogs = now + 10_000;
            if (_progress.Ready && _progress.Logs(who) is var l && l != _lastLogs) { _lastLogs = l; _link.Send(new LinkFrame("logs", Logs: l)); }
        }
        else if (now >= _nextSocial)
        {
            _nextSocial = now + 3000;
            foreach (var f in _social.Read(unix)) _link.Send(f);
        }
    }

    private ZoneMsg? Zone(uint territory, uint mapId, uint instance)
    {
        if (mapId == 0 || !_data.GetExcelSheet<Map>().TryGetRow(mapId, out var m)) return null;
        return new ZoneMsg(territory, mapId, m.Id.ExtractText(), m.SizeFactor == 0 ? 100 : m.SizeFactor, m.OffsetX, m.OffsetY,
            m.PlaceName.ValueNullable?.Name.ExtractText() ?? "", Empty(m.PlaceNameSub.ValueNullable?.Name.ExtractText()),
            Empty(m.PlaceNameRegion.ValueNullable?.Name.ExtractText()), instance);
    }

    private unsafe FatesMsg Fates()
    {
        var list = new List<FateMsg>();
        foreach (var f in _fates)
        {
            // Entries appear a moment before they are filled in; the game's own map skips those too.
            if (f is null || f.FateId == 0 || f.Position == default) continue;
            var name = f.Name.TextValue;
            if (name.Length == 0) continue;
            list.Add(new FateMsg(f.FateId, name, f.State.ToString().ToLowerInvariant(), Math.Min((int)f.Progress, 100), f.StartTimeEpoch, Math.Max((int)f.Duration, 0),
                f.Level, f.MaxLevel, f.MapIconId != 0 ? f.MapIconId : f.IconId, f.HasBonus,
                f.Position.X, f.Position.Y, f.Position.Z, f.Radius, Empty(f.Objective.TextValue)));
        }
        return new FatesMsg(FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime(), _client.TerritoryType, [.. list]);
    }

    private TeleportsMsg Teleports()
    {
        var list = new List<TeleportMsg>();
        var territories = _data.GetExcelSheet<TerritoryType>();
        foreach (var a in _aetherytes)
        {
            if (a is null) continue;
            var t = territories.GetRowOrDefault(a.TerritoryId);
            var place = a.AetheryteData.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            var housing = a.IsApartment ? "Apartment" : a.IsSharedHouse ? $"Shared estate, ward {a.Ward}, plot {a.Plot}" : a.Plot > 0 ? $"Ward {a.Ward}, plot {a.Plot}" : null;
            var zone = t?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            list.Add(new TeleportMsg($"{a.AetheryteId}:{a.SubIndex}:{a.Ward}:{a.Plot}", a.AetheryteId, place.Length > 0 ? place : zone, zone,
                t?.PlaceNameRegion.ValueNullable?.Name.ExtractText() ?? "", a.TerritoryId, t?.Map.RowId ?? 0, a.GilCost, a.IsFavourite, housing));
        }
        return new TeleportsMsg([.. list]);
    }

    /// <summary>How long the game waited for Nexus, over the last hundred readings (about ten seconds).</summary>
    public static class Cost
    {
        private static readonly double[] Last = new double[100]; private static int _at;
        internal static void Add(double ms) { Last[_at] = ms; _at = (_at + 1) % Last.Length; }
        public static (double Average, double Worst) Now => (Last.Average(), Last.Max());
    }

    private static string? Empty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    public void Dispose()
    {
        _framework.Update -= OnUpdate;
        _commands.RemoveHandler(Command);
        _pi.UiBuilder.Draw -= _windows.Draw;
        _pi.UiBuilder.OpenMainUi -= _window.Toggle;
        _pi.UiBuilder.OpenConfigUi -= _window.Toggle;
        _windows.RemoveAllWindows();
        _link.Dispose();
        Task.Run(async () => await _host.DisposeAsync()).Wait(2500);
        Log.Sink = null;
        _progress.Finish();
    }
}
