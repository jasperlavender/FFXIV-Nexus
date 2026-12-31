using Dalamud.Plugin.Services;
using Nexus.Shared.Game;

namespace Nexus.Plugin;

/// <summary>The game files Dalamud already has open, so nothing is opened twice.</summary>
public sealed class ClientFiles(IDataManager data) : IGameFiles
{
    private readonly string? _folder = GameData.Resolve(data.GameData.DataPath.FullName);
    public string? Folder() => _folder;
    public string Missing => "The game's files could not be found.";
    public Lumina.GameData Open(string folder) => data.GameData;
    public void Dispose() { }
}
