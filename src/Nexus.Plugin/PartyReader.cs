using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using Nexus.Protocol;

namespace Nexus.Plugin;

/// <summary>
/// Reads the party the client already knows. Positions come from the character itself when it is being drawn,
/// otherwise from the party list, which is what the game's own map uses. Nothing is guessed.
/// </summary>
internal static class PartyReader
{
    public static unsafe PartyMsg Read(IPartyList party, IObjectTable objects, IPlayerCharacter you, uint territory, uint instance, IDataManager data)
    {
        var list = new List<PartyMember>();
        if (party.Length > 0)
        {
            var leader = party.PartyLeaderIndex;
            for (var i = 0; i < party.Length; i++)
            {
                if (party[i] is not { } m || m.EntityId is 0 or 0xE0000000) continue;
                var here = m.Territory.RowId == territory;
                var drawn = here ? m.GameObject : null;
                var known = here && m.Position != default;
                var place = !here ? "away" : drawn is not null ? "near" : known ? "party" : "unknown";
                var at = drawn?.Position ?? (known ? m.Position : default);
                var job = m.ClassJob.ValueNullable;
                list.Add(new PartyMember(Key(m.Name.TextValue, m.World.RowId), m.Name.TextValue, m.World.ValueNullable?.Name.ExtractText(), m.ClassJob.RowId, job?.Abbreviation.ExtractText() ?? "", Role(job), m.Level,
                    m.MaxHP == 0 ? 0 : (int)Math.Clamp(Math.Ceiling(m.CurrentHP * 100.0 / m.MaxHP), 0, 100), i == leader, m.EntityId == you.EntityId, place,
                    here ? null : m.Territory.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText(), R(at.X), R(at.Y), R(at.Z), instance != 0 && place == "party"));
            }
            return new PartyMsg(territory, false, [.. list]);
        }

        // Cross-world parties outside duties: the game keeps names and jobs but shares no positions, so only
        // members standing close enough to be drawn can be placed.
        var cross = InfoProxyCrossRealm.Instance();
        if (cross == null || !cross->IsInCrossRealmParty) return new PartyMsg(territory, false, []);
        var group = cross->LocalPlayerGroupIndex;
        var count = InfoProxyCrossRealm.GetGroupMemberCount(group);
        var jobs = data.GetExcelSheet<ClassJob>();
        var worlds = data.GetExcelSheet<World>();
        for (uint i = 0; i < count && i < 8; i++)
        {
            var m = InfoProxyCrossRealm.GetGroupMember(i, group);
            if (m == null || m->ContentId == 0) continue;
            var name = m->NameString;
            var home = (uint)Math.Max((int)m->HomeWorld, 0);
            var isYou = m->EntityId == you.EntityId;
            var drawn = isYou ? you : objects.OfType<IPlayerCharacter>().FirstOrDefault(o => o.HomeWorld.RowId == home && o.Name.TextValue == name);
            var job = jobs.GetRowOrDefault(m->ClassJobId);
            var at = drawn?.Position ?? default;
            list.Add(new PartyMember(Key(name, home), name, worlds.GetRowOrDefault(home)?.Name.ExtractText(), m->ClassJobId, job?.Abbreviation.ExtractText() ?? "", Role(job), m->Level,
                drawn is { MaxHp: > 0 } ? (int)Math.Clamp(Math.Ceiling(drawn.CurrentHp * 100.0 / drawn.MaxHp), 0, 100) : 100, m->IsPartyLeader, isYou, drawn is null ? "unknown" : "near", null, R(at.X), R(at.Y), R(at.Z)));
        }
        return new PartyMsg(territory, true, [.. list]);
    }

    internal static string Key(string name, uint world) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{name}@{world}"))))[..16];

    internal static string Role(ClassJob? j) => j?.Role switch { 1 => "tank", 4 => "healer", 2 or 3 => "dps", _ => "other" };

    private static float R(float v) => MathF.Round(v, 1);
}
