using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Nexus.Host.Config;

namespace Nexus.Host.Desktop;

public sealed record AudioState(AudioMaster? Master, List<AudioApp> Apps, List<AudioDevice> Outputs, bool? MicMuted);
public sealed record AudioMaster(int Volume, bool Muted, string Device);
public sealed record AudioApp(string Id, string Name, string Process, int Volume, bool Muted, bool Active, string? Icon);
public sealed record AudioDevice(string Id, string Name, bool Current);

/// <summary>All Core Audio work runs on one background thread, because the COM objects don't like being shared.</summary>
public sealed class AudioService : IDisposable
{
    private readonly BlockingCollection<Action> _work = new(64);
    private readonly Thread _thread;
    private readonly WindowList _windows;
    private readonly IconStore _icons;
    private MMDeviceEnumerator _enum = null!;

    public AudioService(WindowList windows, IconStore icons)
    {
        _windows = windows; _icons = icons;
        _thread = new Thread(Run) { IsBackground = true, Name = "Nexus audio" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Run()
    {
        _enum = new MMDeviceEnumerator();
        foreach (var w in _work.GetConsumingEnumerable()) w();
        _enum.Dispose();
    }

    private Task<T> Do<T>(Func<T> f, T fallback)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Work()
        {
            try { tcs.SetResult(f()); }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidOperationException or ArgumentException)
            {
                Log.Warn($"Audio call failed: {e.GetType().Name} 0x{e.HResult:X8}");
                tcs.SetResult(fallback);
            }
        }
        if (_work.IsAddingCompleted || !_work.TryAdd(Work)) tcs.SetResult(fallback);
        return tcs.Task;
    }

    public Task<AudioState> Snapshot() => Do(() =>
    {
        AudioMaster? master = null;
        string? current = null;
        if (_enum.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            using var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            current = d.ID;
            master = new AudioMaster(Pct(d.AudioEndpointVolume.MasterVolumeLevelScalar), d.AudioEndpointVolume.Mute, d.FriendlyName);
        }
        bool? mic = null;
        if (_enum.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
        {
            using var m = _enum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            mic = m.AudioEndpointVolume.Mute;
        }
        var outputs = new List<AudioDevice>();
        var apps = new Dictionary<string, AudioApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in _enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (d)
            {
                outputs.Add(new AudioDevice(d.ID, d.FriendlyName, d.ID == current));
                EachSession(d, (s, key, process, path) =>
                {
                    using var v = s.SimpleAudioVolume;
                    var active = s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive;
                    if (apps.TryGetValue(key, out var seen)) apps[key] = seen with { Active = seen.Active || active, Muted = seen.Muted && v.Mute, Volume = Math.Max(seen.Volume, Pct(v.Volume)) };
                    else apps[key] = new AudioApp(key, key == SystemKey ? "System sounds" : WindowList.FriendlyName(process, path), process, Pct(v.Volume), v.Mute, active, path is null ? null : _icons.Register(path));
                });
            }
        }
        return new AudioState(master, [.. apps.Values.OrderBy(a => a.Id == SystemKey).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)], outputs, mic);
    }, new AudioState(null, [], [], null));

    private const string SystemKey = "system";

    private void EachSession(MMDevice d, Action<AudioSessionControl, string, string, string?> visit)
    {
        using var mgr = d.AudioSessionManager;
        mgr.RefreshSessions();
        var sessions = mgr.Sessions;
        for (var i = 0; i < sessions.Count; i++)
        {
            using var s = sessions[i];
            if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
            if (s.IsSystemSoundsSession) { visit(s, SystemKey, "", null); continue; }
            var (name, path) = _windows.ProcessInfo(s.GetProcessID);
            if (name.Length > 0) visit(s, name.ToLowerInvariant(), name, path);
        }
    }

    private bool OnApp(string app, Action<SimpleAudioVolume> change)
    {
        var hit = false;
        foreach (var d in _enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (d) EachSession(d, (s, key, _, _) => { if (!key.Equals(app, StringComparison.OrdinalIgnoreCase)) return; using var v = s.SimpleAudioVolume; change(v); hit = true; });
        return hit;
    }

    public Task<bool> SetApp(string app, int? volume, bool? mute) => Do(() => OnApp(app, v =>
    {
        if (volume is { } p) v.Volume = Math.Clamp(p, 0, 100) / 100f;
        if (mute is { } m) v.Mute = m;
    }), false);

    public Task<bool> ToggleApp(string app) => Do(() =>
    {
        bool? target = null; // every session of the app ends up the same way
        return OnApp(app, v => { target ??= !v.Mute; v.Mute = target.Value; });
    }, false);

    public Task<bool> SetMaster(int? volume, bool? mute) => Do(() =>
    {
        using var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        if (volume is { } p) d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(p, 0, 100) / 100f;
        if (mute is { } m) d.AudioEndpointVolume.Mute = m;
        return true;
    }, false);

    public Task<bool> StepMaster(int delta) => Do(() =>
    {
        using var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(d.AudioEndpointVolume.MasterVolumeLevelScalar + delta / 100f, 0f, 1f);
        return true;
    }, false);

    public Task<bool> ToggleMaster() => Do(() =>
    {
        using var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute;
        return true;
    }, false);

    public Task<bool> ToggleMic() => Do(() =>
    {
        using var d = _enum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute;
        return true;
    }, false);

    /// <summary>
    /// Windows has no documented way to change the default output, so this uses the same private interface
    /// other audio switchers use. It checks the result instead of assuming it worked.
    /// </summary>
    public Task<bool> SetOutput(string deviceId) => Do(() =>
    {
        var valid = false;
        foreach (var d in _enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) using (d) valid |= d.ID == deviceId;
        if (!valid) return false;
        var policy = (IPolicyConfig)new PolicyConfigClient();
        try { for (var role = 0; role < 3; role++) Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(deviceId, role)); }
        finally { Marshal.FinalReleaseComObject(policy); }
        using var now = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return now.ID == deviceId;
    }, false);

    private static int Pct(float v) => (int)MathF.Round(v * 100);

    public void Dispose() { _work.CompleteAdding(); _thread.Join(1000); }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClient;

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(); [PreserveSig] int GetDeviceFormat(); [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat(); [PreserveSig] int GetProcessingPeriod(); [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode(); [PreserveSig] int SetShareMode(); [PreserveSig] int GetPropertyValue(); [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility();
    }
}
