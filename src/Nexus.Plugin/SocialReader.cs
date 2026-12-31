using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using Nexus.Protocol;

namespace Nexus.Plugin;

/// <summary>
/// Copies the people lists the client holds. It never requests them: a list the player hasn't opened stays empty,
/// and each list carries the time it last changed or was open. Character and account IDs are not passed on.
/// </summary>
internal sealed unsafe class SocialReader(IDataManager data)
{
    private const ulong Online = 1UL << 47;
    private sealed class Seen { public int Hash; public long At; public bool Sent; }
    private readonly Dictionary<(string, int), Seen> _seen = [];
    private readonly Dictionary<string, (int Index, int Hash, int Owner, int Stable)> _shell = [];
    private readonly SortedDictionary<int, SocialMember[]> _fcPages = [];
    private GroupsMsg? _groups;

    public void Reset() { _seen.Clear(); _shell.Clear(); _fcPages.Clear(); _raw.Clear(); _groups = null; }

    public IEnumerable<LinkFrame> Read(long now)
    {
        var frames = new List<LinkFrame>();
        if (Groups() is { } g && !Same(g, _groups)) { _groups = g; frames.Add(new("groups", Groups: g)); }

        // Every pointer is checked: reading through an empty one would take the game down with it.
        var friends = InfoProxyFriendList.Instance(); var fl = AgentFriendlist.Instance();
        if (friends != null && fl != null && friends->CharData != null && friends->EntryCount > 0)
            Add(frames, "friends", 0, "Friends", Members(friends->CharDataSpan, friends->EntryCount), fl->IsAgentActive(), true, now);

        var fc = AgentFreeCompany.Instance();
        var members = InfoProxyFreeCompanyMember.Instance(); var company = InfoProxyFreeCompany.Instance();
        // The game loads company members in pages while the window is open.
        if (fc != null && members != null && company != null && fc->IsAgentActive() && members->CharData != null && members->EntryCount > 0 && company->Id != 0)
        {
            _fcPages[fc->CurrentMemberPageIndex] = Members(members->CharDataSpan, members->EntryCount);
            var all = _fcPages.Values.SelectMany(p => p).DistinctBy(m => m.Key).ToArray();
            Add(frames, "fc", 0, company->NameString, all, true, all.Length >= company->TotalMembers, now);
        }

        var ls = AgentLinkshell.Instance(); var lm = InfoProxyLinkshellMember.Instance();
        if (ls != null && lm != null && ls->IsAgentActive() && lm->CharData != null && lm->EntryCount > 0)
            Shell(frames, "ls", ls->SelectedLSIndex, _groups?.Linkshells, Members(lm->CharDataSpan, lm->EntryCount), now);
        var cw = AgentCrossWorldLinkshell.Instance(); var cm = InfoProxyCrossWorldLinkshellMember.Instance();
        if (cw != null && cm != null && cw->IsAgentActive() && cm->CharData != null && cm->EntryCount > 0)
            Shell(frames, "cwls", cw->SelectedCWLSIndex, _groups?.CrossLinkshells, Members(cm->CharDataSpan, cm->EntryCount), now);
        return frames;
    }

    /// <summary>
    /// All linkshells share one buffer in the client. After switching shells it still holds the previous one for a
    /// moment, so a list is only accepted once it differs from the previous shell's and stayed the same for two reads.
    /// </summary>
    private void Shell(List<LinkFrame> frames, string kind, int index, string[]? names, SocialMember[] list, long now)
    {
        if (names is null || index >= names.Length) return;
        var hash = Hash(list);
        var s = _shell.TryGetValue(kind, out var v) ? v : (Index: index, Hash: 0, Owner: 0, Stable: 0);
        if (s.Index != index) s = (index, s.Hash, s.Hash, 0); // Owner now holds the previous shell's content
        s = s.Hash == hash ? (s.Index, hash, s.Owner, s.Stable + 1) : (s.Index, hash, s.Owner, 0);
        _shell[kind] = s;
        if (s.Stable >= 1 && hash != s.Owner) Add(frames, kind, index, names[index], list, true, true, now);
    }

    private void Add(List<LinkFrame> frames, string kind, int index, string title, SocialMember[] list, bool open, bool complete, long now)
    {
        var hash = Hash(list);
        if (!_seen.TryGetValue((kind, index), out var s)) _seen[(kind, index)] = s = new();
        var changed = s.Hash != hash || !s.Sent;
        // While its window is open the list is current, so its time is refreshed about once a minute.
        if (!changed && !(open && now - s.At >= 60)) return;
        s.Hash = hash; s.At = now; s.Sent = true;
        frames.Add(new("social", Social: new(kind, index, title, complete, now, list)));
    }

    private static int Hash(SocialMember[] list) { var h = new HashCode(); foreach (var m in list) h.Add(m); return h.ToHashCode(); }
    private static bool Same(GroupsMsg a, GroupsMsg? b) => b is not null && a.FreeCompany == b.FreeCompany && a.Linkshells.SequenceEqual(b.Linkshells) && a.CrossLinkshells.SequenceEqual(b.CrossLinkshells);

    private static GroupsMsg? Groups()
    {
        var fc = InfoProxyFreeCompany.Instance(); var ls = InfoProxyLinkshell.Instance(); var cw = InfoProxyCrossWorldLinkshell.Instance();
        if (fc == null || ls == null || cw == null) return null;
        var shells = new List<string>();
        foreach (ref var e in ls->LinkShells) if (e.Id != 0) shells.Add(ls->GetLinkshellName(e.Id).ToString());
        var cross = new List<string>();
        for (uint i = 0; i < cw->CrossWorldLinkshells.Length; i++) if (cw->CrossWorldLinkshells[(int)i].Name.ToString() is { Length: > 0 } n) cross.Add(n);
        return new(fc->Id == 0 ? null : fc->NameString, [.. shells], [.. cross]);
    }

    private readonly Dictionary<nint, (int Hash, SocialMember[] List)> _raw = [];

    private SocialMember[] Members(ReadOnlySpan<InfoProxyCommonList.CharacterData> span, uint count)
    {
        // Usually nothing changed since the last look, and then the names needn't be looked up again.
        fixed (InfoProxyCommonList.CharacterData* p = span)
        {
            var h = new HashCode(); h.AddBytes(new ReadOnlySpan<byte>(p, (int)Math.Min(span.Length, count) * sizeof(InfoProxyCommonList.CharacterData)));
            var hash = h.ToHashCode();
            if (_raw.TryGetValue((nint)p, out var old) && old.Hash == hash) return old.List;
            if (_raw.Count > 16) _raw.Clear();
            var list = Convert(span, count);
            _raw[(nint)p] = (hash, list);
            return list;
        }
    }

    private SocialMember[] Convert(ReadOnlySpan<InfoProxyCommonList.CharacterData> span, uint count)
    {
        var worlds = data.GetExcelSheet<World>(); var jobs = data.GetExcelSheet<ClassJob>(); var zones = data.GetExcelSheet<TerritoryType>(); var states = data.GetExcelSheet<OnlineStatus>();
        var list = new List<SocialMember>();
        for (var i = 0; i < span.Length && i < count; i++)
        {
            ref readonly var c = ref span[i];
            var name = c.NameString;
            if (name.Length == 0) continue;
            var bits = (ulong)c.State;
            var on = (bits & Online) != 0;
            // The most important status the game would show beside the name.
            var status = on ? Enumerable.Range(0, 47).Where(b => (bits & (1UL << b)) != 0).Select(b => states.GetRowOrDefault((uint)b)).Where(r => r is { List: true }).OrderBy(r => r!.Value.Priority).FirstOrDefault() : null;
            list.Add(new(PartyReader.Key(name, c.HomeWorld), name, worlds.GetRowOrDefault(c.HomeWorld)?.Name.ExtractText() ?? "",
                on && c.CurrentWorld != 0 && c.CurrentWorld != c.HomeWorld ? worlds.GetRowOrDefault(c.CurrentWorld)?.Name.ExtractText() : null,
                on && c.Location != 0 ? Text(zones.GetRowOrDefault(c.Location)?.PlaceName.ValueNullable?.Name.ExtractText()) : null,
                on && c.Job != 0 ? jobs.GetRowOrDefault(c.Job)?.Abbreviation.ExtractText() : null, on,
                Text(status?.Name.ExtractText()), status?.Icon ?? 0, Text(c.FCTagString)));
        }
        return [.. list];
    }

    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
