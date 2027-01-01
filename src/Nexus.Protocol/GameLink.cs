using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Protocol;

/// <summary>
/// Messages the game plugin sends to the PC app, one JSON object per line.
/// The link is one-way by design: the plugin opens the pipe for writing only, so nothing can ever be
/// sent back into the game. An optional manual teleport would need its own, separate, opt-in channel.
/// </summary>
public static class GameLink
{
    /// <summary>Goes up only when an older side would misread something. New, optional messages don't need it.</summary>
    public const int Version = 1;
    /// <summary>The oldest plugin this version still understands.</summary>
    public const int Oldest = 1;
    public const string DefaultPipe = "nexus-game-v1";
    public const int MaxLineChars = 512 * 1024;
    /// <summary>Longest journal text passed on. The longest one in the game has fewer than 3800 characters.</summary>
    public const int MaxStory = 4000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static string PipeName => Environment.GetEnvironmentVariable("NEXUS_PIPE") is { Length: > 0 } p ? p : DefaultPipe;
}

public static class LinkSource
{
    public const string Game = "dalamud";
    public const string Simulator = "simulator";
}

/// <summary>One frame. Only the member that matches <see cref="T"/> is set.</summary>
public sealed record LinkFrame(
    string T,
    HelloMsg? Hello = null,
    SessionMsg? Session = null,
    ZoneMsg? Zone = null,
    PosMsg? Pos = null,
    FatesMsg? Fates = null,
    TeleportsMsg? Teleports = null,
    PartyMsg? Party = null,
    ProgressMsg? Progress = null,
    LogsMsg? Logs = null,
    SocialMsg? Social = null,
    GroupsMsg? Groups = null,
    QuestMarksMsg? QuestMarks = null);

public sealed record HelloMsg(int Protocol, string Plugin, string Source, string? GamePath, string? Language);

public sealed record SessionMsg(bool LoggedIn);

/// <summary>Enough map data to place the player even if the PC app can't read the game's tables.</summary>
public sealed record ZoneMsg(
    uint TerritoryId, uint MapId, string MapPath, int SizeFactor, int OffsetX, int OffsetY,
    string Name, string? Sub, string? Region, uint Instance);

/// <summary>World position. X/Z are the ground plane, Y is height. Rot is radians, 0 = south.</summary>
public sealed record PosMsg(float X, float Y, float Z, float Rot);

public sealed record FatesMsg(long ServerTime, uint TerritoryId, FateMsg[] List);

public sealed record FateMsg(
    uint Id, string Name, string State, int Progress, long Start, int Duration,
    int Level, int MaxLevel, uint Icon, bool Bonus, float X, float Y, float Z, float Radius, string? Objective);

public sealed record TeleportsMsg(TeleportMsg[] List);

/// <summary>
/// <see cref="Key"/> is stable ("aetheryteId:subIndex:ward:plot"), so a later manual teleport feature
/// can refer to a destination without changing this format.
/// </summary>
public sealed record TeleportMsg(
    string Key, uint AetheryteId, string Name, string Zone, string Region,
    uint TerritoryId, uint MapId, uint Gil, bool Favourite, string? Housing);

/// <summary>Your party. <see cref="CrossWorld"/> parties outside duties have no shared positions.</summary>
public sealed record PartyMsg(uint TerritoryId, bool CrossWorld, PartyMember[] List);

/// <summary>
/// <see cref="Place"/>: "near" = the game is drawing this character, position exact; "party" = position from the
/// party list, as on the game's own map; "away" = in another area; "unknown" = the game has no position.
/// X/Y/Z are only meaningful for "near" and "party". <see cref="Unsure"/>: the zone has several instances and the
/// game doesn't say which one this member is in. <see cref="Key"/> is made from the name and home world; the
/// game's internal character IDs are never sent.
/// </summary>
public sealed record PartyMember(
    string Key, string Name, string? World, uint JobId, string Job, string Role, int Level, int Hp,
    bool Leader, bool You, string Place, string? Area, float X, float Y, float Z, bool Unsure = false);

/// <summary>
/// Progress the game client already holds, as raw row numbers and counts. The PC app adds names and places from the
/// game's own files. A null section means the game hasn't loaded it, which is not the same as "nothing done".
/// <see cref="Who"/> is made from the character's name and home world, only to keep characters apart.
/// </summary>
public sealed record ProgressMsg(
    string Who, JobLevel[] Jobs, int GrandCompany, ChallengeProgress? Challenge, HuntingLogProgress[]? HuntingLog, HuntBill[]? Bills,
    BingoProgress? Bingo, SharedFateProgress? SharedFates, QuestProgress[]? Quests, uint[]? Leves, TimerInfo Timers, string[] Problems);

public sealed record JobLevel(uint Job, int Level);
/// <summary>Counts exist only for the tab last opened in the game. Loaded says whether that tab's data arrived.</summary>
public sealed record ChallengeProgress(bool Loaded, uint[] Done, CountOf[] Counts);
public sealed record CountOf(uint Id, int Count);
/// <summary>Slot is the class (its ClassJob row), or 100, 200, 300 for the Grand Companies. Counts are for the current rank: 10 entries of 4.</summary>
public sealed record HuntingLogProgress(uint Key, int Rank, int[][] Counts);
public sealed record HuntBill(int Index, bool Unlocked, bool Held, uint HeldOrder, uint AvailableOrder, int[] Kills);
public sealed record BingoProgress(bool Held, bool Expired, long Expires, int Stickers, int SecondChance, BingoTask[] Tasks, bool[]? Grid);
/// <summary>State: 0 open, 1 can be claimed, 2 claimed.</summary>
public sealed record BingoTask(uint Order, int State);
/// <summary>The client only has this after the Shared FATE window was open. At is when it was read.</summary>
public sealed record SharedFateProgress(long At, SharedFateZone[] Zones);
public sealed record SharedFateZone(uint Territory, int Rank, int Progress);
/// <summary>
/// Sequence 255 means ready to hand in. Text is already in the game's language. About is the quest's description and
/// Story the journal entry of the current step. Texts of later steps never leave the game.
/// </summary>
public sealed record QuestProgress(uint Id, string Name, int Sequence, bool Priority, QuestObjective[] Objectives, uint Icon = 0, string? About = null, string? Story = null);
public sealed record QuestObjective(string Text, uint[] Levels);
/// <summary>Times are Unix seconds. Null means the game doesn't know yet.</summary>
public sealed record TimerInfo(int? Leves, long? NextLeves, int? Societies, long? NextMap, long? ChallengeReset);

/// <summary>Large logs. Each text is a base64 bit set where bit n is row n. Null means not loaded by the game.</summary>
public sealed record LogsMsg(string Who, string? Quests, string? Vistas, int VistaStage, string? Recipes, string? Gathering, string? Fish, string? Spearfish, string? Achievements);

/// <summary>One list of people, as the game last received it. <see cref="At"/> is when the client got it.</summary>
public sealed record SocialMsg(string Kind, int Index, string Title, bool Complete, long At, SocialMember[] List);
public sealed record SocialMember(string Key, string Name, string World, string? Now, string? Area, string? Job, bool Online, string? Status, uint StatusIcon, string? Tag);
/// <summary>The lists that exist, so ones never opened can be shown as not loaded.</summary>
public sealed record GroupsMsg(string? FreeCompany, string[] Linkshells, string[] CrossLinkshells);

/// <summary>The quest markers the game itself puts on its map: accepted quests, and quests that can be started now.</summary>
public sealed record QuestMarksMsg(uint TerritoryId, QuestMark[] List, QuestNote[]? Notes = null);
/// <summary>The description of a quest that can be started. Arrives a moment after its marker.</summary>
public sealed record QuestNote(uint Id, string About);
/// <summary>Id is the quest's row. Radius is in yalms, 0 for a single spot.</summary>
public sealed record QuestMark(uint Id, string Name, uint Icon, int Level, uint MapId, float X, float Z, float Radius, bool Available);
