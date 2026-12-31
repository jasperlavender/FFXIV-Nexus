using System.Text.Json;

namespace Nexus.Shared.Web;

public sealed record ActResult(bool Ok, string? Message = null);

/// <summary>
/// The PC side: deck, sound, apps and monitoring. Only the PC app has it. The game plugin runs without it, and
/// the tablet then shows those screens as unavailable.
/// </summary>
public interface IPcControls
{
    public static readonly string[] Topics = ["deck", "tiles", "audio", "apps", "monitor"];
    Task<object?> Build(string topic);
    /// <summary>Runs one request from the tablet. Null when it isn't a PC request or needs no answer.</summary>
    Task<(bool Known, ActResult? Result)> Handle(string kind, JsonElement message);
    byte[]? Icon(string id);
}
