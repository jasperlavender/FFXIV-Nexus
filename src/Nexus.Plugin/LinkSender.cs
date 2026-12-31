using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nexus.Protocol;

namespace Nexus.Plugin;

/// <summary>Shows the data itself while the Nexus app isn't running.</summary>
public interface IStandIn
{
    Task Take(HelloMsg hello);
    Task Release();
    /// <summary>False while no tablet is looking, so the game isn't read for nothing.</summary>
    bool Wanted { get; }
    void Apply(LinkFrame f);
}

/// <summary>
/// Passes game data on from a background thread, so the game never waits for it. While the Nexus app runs, data
/// goes to its local pipe, which is opened for writing only: nothing can come back into the game. Otherwise the
/// stand-in serves the tablet from here.
/// </summary>
public sealed partial class LinkSender : IDisposable
{
    private readonly ConcurrentDictionary<string, LinkFrame> _pending = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<HelloMsg> _hello;
    private readonly IStandIn? _standIn;
    private readonly Action<Exception>? _failed;
    private readonly Task _loop;
    private volatile bool _connected, _local, _wanted;

    /// <summary>The Nexus app is running and receives the data.</summary>
    public bool Connected => _connected;
    /// <summary>Someone uses the data, so reading the game is worth it.</summary>
    public bool Active => _connected || _local && _wanted;
    /// <summary>Goes up with each new receiver, so the reader knows to send everything again.</summary>
    public int Generation { get; private set; }

    public LinkSender(Func<HelloMsg> hello, IStandIn? standIn = null, Action<Exception>? failed = null)
    {
        (_hello, _standIn, _failed) = (hello, standIn, failed);
        _loop = Task.Run(Run);
    }

    /// <summary>Queues a frame. An unsent older frame of the same kind is replaced.</summary>
    public void Send(LinkFrame f)
    {
        if (!Active) return;
        _pending[f.Social is { } s ? $"social:{s.Kind}:{s.Index}" : f.T] = f;
        try { _signal.Release(); } catch (SemaphoreFullException) { }
    }

    private static readonly string[] Order = ["session", "zone", "pos", "party", "fates", "teleports", "questmarks", "progress", "logs", "groups"];

    private async Task Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (_standIn is not null && !AppRunning())
                {
                    if (!_local) { _wanted = false; await _standIn.Take(_hello()); _local = true; }
                    await StandIn(_standIn);
                    continue;
                }
                await LetGo();
                await ToApp();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException) { }
            catch (Exception e) { _failed?.Invoke(e); try { await Task.Delay(10_000, _stop.Token); } catch (OperationCanceledException) { break; } }
            finally { _connected = false; }
            try { await Task.Delay(1000, _stop.Token); } catch (OperationCanceledException) { break; }
        }
        try { await LetGo(); } catch (Exception e) { _failed?.Invoke(e); }
    }

    private async Task LetGo()
    {
        if (!_local) return;
        _local = false;
        await _standIn!.Release();
    }

    private void NewReceiver() { _pending.Clear(); Generation++; }

    private async Task StandIn(IStandIn to)
    {
        var until = Environment.TickCount64 + 250;
        if (to.Wanted != _wanted) { if (!_wanted) NewReceiver(); _wanted = !_wanted; }
        for (long left; (left = until - Environment.TickCount64) > 0;)
            if (await _signal.WaitAsync((int)left, _stop.Token)) await Drain(f => { to.Apply(f); return Task.CompletedTask; });
    }

    private async Task ToApp()
    {
        await using var pipe = new NamedPipeClientStream(".", GameLink.PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(200, _stop.Token);
        await Write(pipe, new LinkFrame("hello", Hello: _hello()));
        NewReceiver();
        _connected = true;
        while (true)
        {
            // A regular ping notices a closed app even while the player stands still.
            if (!await _signal.WaitAsync(5000, _stop.Token)) await Write(pipe, new LinkFrame("ping"));
            await Drain(f => Write(pipe, f));
        }
    }

    private async Task Drain(Func<LinkFrame, Task> to)
    {
        foreach (var kind in Order)
            if (_pending.TryRemove(kind, out var f)) await to(f);
        foreach (var list in _pending.Keys)
            if (list.StartsWith("social:", StringComparison.Ordinal) && _pending.TryRemove(list, out var f)) await to(f);
    }

    private async Task Write(Stream s, LinkFrame f)
    {
        await s.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(f, GameLink.Json) + "\n"), _stop.Token);
        await s.FlushAsync(_stop.Token);
    }

    /// <summary>Looks whether the app's pipe exists, without connecting to it. A busy pipe counts too.</summary>
    private static bool AppRunning() => WaitNamedPipe(@"\\.\pipe\" + GameLink.PipeName, 1) || Marshal.GetLastPInvokeError() != 2;

    [LibraryImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WaitNamedPipe(string name, uint timeout);

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop.Wait(2500); } catch (AggregateException) { }
        _stop.Dispose(); _signal.Dispose();
    }
}
