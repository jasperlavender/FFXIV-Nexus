namespace Nexus.Shared.Game;

/// <summary>Where the installed game's files come from. Reading only.</summary>
public interface IGameFiles : IDisposable
{
    /// <summary>The "game" folder, or null when it can't be found.</summary>
    string? Folder();
    /// <summary>What to tell someone when there is no folder.</summary>
    string Missing { get; }
    Lumina.GameData Open(string folder);
}
