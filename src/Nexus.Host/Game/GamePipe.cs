using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Nexus.Protocol;

namespace Nexus.Host.Game;

/// <summary>
/// Receives game data over a named pipe that only this Windows account can open. The pipe is opened
/// receive-only, so the PC app has no way to send anything to the game.
/// </summary>
public sealed class GamePipe(GameState state, ConfigStore config) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    public string? LastProblem { get; private set; }

    public void Start() => _loop = Task.Run(Loop);

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = Create();
                await pipe.WaitForConnectionAsync(_stop.Token);
                await Serve(pipe, _stop.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LastProblem = "The game link is in use by another program.";
                Log.Warn($"Game link problem: {e.Message}");
                try { await Task.Delay(3000, _stop.Token); } catch (OperationCanceledException) { break; }
            }
            finally { if (state.Connected) { state.Disconnect(); Log.Info("Game plugin disconnected."); } }
        }
    }

    private static NamedPipeServerStream Create()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(GameLink.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 0, sec);
    }

    private async Task Serve(Stream pipe, CancellationToken ct)
    {
        var bad = 0;
        await foreach (var line in Lines(pipe, ct))
        {
            LinkFrame? f = null;
            try { f = JsonSerializer.Deserialize<LinkFrame>(line, GameLink.Json); }
            catch (JsonException) { }
            if (f is null) { if (++bad > 20) { LastProblem = "The game plugin sent data this version doesn't understand."; return; } continue; }

            if (!state.Connected)
            {
                if (f is not { T: "hello", Hello: { } h }) return;
                if (h.Protocol is < GameLink.Oldest or > GameLink.Version)
                {
                    // Only one side is behind, so say which.
                    LastProblem = h.Protocol > GameLink.Version ? "Nexus Suite on your PC is too old for your Nexus plugin. Update Nexus Suite." : "Your Nexus plugin is too old for this version of Nexus Suite. Update the plugin in the game.";
                    state.Trouble(LastProblem); Log.Warn(LastProblem);
                    await Task.Delay(5000, ct); return;
                }
                if (h.Source != LinkSource.Game && !config.Read(c => c.AllowSimulator)) { LastProblem = "A data simulator tried to connect and was refused."; Log.Warn(LastProblem); await Task.Delay(2000, ct); return; }
                LastProblem = null; state.Trouble(null);
                Log.Info($"Game plugin connected ({h.Source}, {h.Plugin}).");
                state.Connect(h);
                continue;
            }
            if (!state.Apply(f) && ++bad > 200) { LastProblem = "The game plugin sent too much invalid data."; return; }
        }
    }

    internal static async IAsyncEnumerable<string> Lines(Stream s, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var r = new StreamReader(s, new UTF8Encoding(false), false, 16384, true);
        var buf = new char[16384];
        var line = new StringBuilder();
        while (true)
        {
            var n = await r.ReadAsync(buf.AsMemory(), ct);
            if (n == 0) yield break;
            var start = 0;
            for (var i = 0; i < n; i++)
            {
                if (buf[i] != '\n') continue;
                line.Append(buf, start, i - start);
                start = i + 1;
                if (line.Length > 0) yield return line.ToString();
                line.Clear();
            }
            line.Append(buf, start, n - start);
            if (line.Length > GameLink.MaxLineChars) throw new IOException("Line too long");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_loop is not null) await _loop;
        _stop.Dispose();
    }
}
