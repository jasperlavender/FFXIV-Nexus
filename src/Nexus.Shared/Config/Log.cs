namespace Nexus.Shared.Config;

/// <summary>Small rolling file log. Never logs tokens, pairing codes or window titles.</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();
    private static readonly Queue<string> Recent = new();
    private static string? _file;
    /// <summary>Also receives every line. The game plugin uses it to write to Dalamud's log.</summary>
    public static Action<string, string>? Sink { get; set; }

    public static void Open(AppPaths paths) => _file = Path.Combine(paths.Logs, "nexus.log");

    public static void Info(string m) => Write("INFO ", m);
    public static void Warn(string m) => Write("WARN ", m);
    public static void Error(string m, Exception? e = null) => Write("ERROR", e is null ? m : $"{m}: {e.GetType().Name}: {e.Message}");

    public static string[] Tail() { lock (Gate) return [.. Recent]; }

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}";
        Sink?.Invoke(level, message);
        lock (Gate)
        {
            Recent.Enqueue(line);
            while (Recent.Count > 200) Recent.Dequeue();
            if (_file is null) return;
            try
            {
                if (File.Exists(_file) && new FileInfo(_file).Length > MaxBytes)
                    File.Move(_file, _file + ".old", true);
                File.AppendAllText(_file, line + Environment.NewLine);
            }
            catch (IOException) { /* logging must never take the app down */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
