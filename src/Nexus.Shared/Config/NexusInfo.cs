namespace Nexus.Shared.Config;

public static class NexusInfo
{
    public static string Version { get; } = typeof(NexusInfo).Assembly.GetName().Version!.ToString(3);
}
