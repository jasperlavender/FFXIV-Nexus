namespace Nexus.Shared.Config;

public sealed class AppPaths
{
    public string Data { get; }
    public string Cache => Dir("cache");
    public string Logs => Dir("logs");
    public string Certs => Dir("certs");
    public string ProgressFile => Path.Combine(Data, "progress.json");
    public string ConfigFile => Path.Combine(Data, "config.json");

    public AppPaths(string? overrideDir = null)
    {
        Data = overrideDir
            ?? Environment.GetEnvironmentVariable("NEXUS_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nexus");
        Directory.CreateDirectory(Data);
    }

    private string Dir(string name)
    {
        var p = Path.Combine(Data, name);
        Directory.CreateDirectory(p);
        return p;
    }
}
