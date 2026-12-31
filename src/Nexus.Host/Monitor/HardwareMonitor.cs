using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Nexus.Host.Config;

namespace Nexus.Host.Monitor;

public sealed record HardwareState(CpuState Cpu, MemState Memory, GpuState? Gpu, List<DriveState> Drives, DiskState? Disk, NetState? Network);
public sealed record CpuState(string Name, double Load);
public sealed record MemState(double UsedGb, double TotalGb);
public sealed record GpuState(string Name, int Load, double VramUsedGb, double VramTotalGb, int? TempC, double? Watts, int? FanPercent);
public sealed record DriveState(string Name, double FreeGb, double TotalGb);
public sealed record DiskState(double ReadMBs, double WriteMBs);
public sealed record NetState(string Adapter, double DownMbps, double UpMbps);

/// <summary>
/// Readings Windows and the installed NVIDIA driver already offer to normal apps. No kernel driver and no
/// administrator rights, which is why there is no CPU temperature.
/// </summary>
public sealed partial class HardwareMonitor(ConfigStore config) : IDisposable
{
    private readonly string _cpuName = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim() ?? "CPU";
    private readonly Lock _gate = new();
    private long _idle, _total, _read, _write, _down, _up, _tick;
    private string? _adapter;
    private nint _gpu;
    private string _gpuName = "GPU";
    private bool _nvmlTried, _nvmlOn;

    /// <summary>Rates need two samples, so the first call after a pause returns zeros for them.</summary>
    public HardwareState Sample()
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;
            var secs = _tick == 0 || now - _tick > 10_000 ? 0 : Math.Max(0.2, (now - _tick) / 1000.0);
            _tick = now;
            return new HardwareState(Cpu(secs), Memory(), Gpu(), Drives(), Disk(secs), Network(secs));
        }
    }

    private CpuState Cpu(double secs)
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return new CpuState(_cpuName, 0);
        var total = kernel + user;
        long di = idle - _idle, dt = total - _total;
        _idle = idle; _total = total;
        return new CpuState(_cpuName, secs == 0 || dt <= 0 ? 0 : Math.Round(Math.Clamp(100.0 * (dt - di) / dt, 0, 100), 1));
    }

    private static MemState Memory()
    {
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref m) ? new MemState(Gb(m.Total - m.Available), Gb(m.Total)) : new MemState(0, 0);
    }

    private static List<DriveState> Drives()
    {
        var list = new List<DriveState>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 1L << 28) list.Add(new DriveState(d.Name[..2], Gb((ulong)d.AvailableFreeSpace), Gb((ulong)d.TotalSize))); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private DiskState? Disk(double secs)
    {
        long r = 0, w = 0; var any = false;
        for (var i = 0; i < 16; i++)
        {
            var h = CreateFile($@"\\.\PhysicalDrive{i}", 0, 3, 0, 3, 0, 0); // no access rights requested, so no admin needed
            if (h == -1) continue;
            try { if (DeviceIoControl(h, 0x70020, 0, 0, out var p, (uint)Marshal.SizeOf<DiskPerformance>(), out _, 0)) { r += p.BytesRead; w += p.BytesWritten; any = true; } }
            finally { CloseHandle(h); }
        }
        if (!any) return null;
        var s = secs == 0 ? new DiskState(0, 0) : new DiskState(Rate(r - _read, secs) / 1e6, Rate(w - _write, secs) / 1e6);
        _read = r; _write = w;
        return new DiskState(Math.Round(s.ReadMBs, 1), Math.Round(s.WriteMBs, 1));
    }

    private NetState? Network(double secs)
    {
        var name = LanAddress.Pick(config.Read(c => c.Server.Adapter))?.Adapter;
        var nic = name is null ? null : NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == name);
        if (nic is null) return null;
        var st = nic.GetIPStatistics();
        var fresh = secs == 0 || _adapter != name;
        var s = fresh ? new NetState(name!, 0, 0) : new NetState(name!, Math.Round(Rate(st.BytesReceived - _down, secs) * 8 / 1e6, 1), Math.Round(Rate(st.BytesSent - _up, secs) * 8 / 1e6, 1));
        _down = st.BytesReceived; _up = st.BytesSent; _adapter = name;
        return s;
    }

    private GpuState? Gpu()
    {
        if (!_nvmlTried)
        {
            _nvmlTried = true;
            try
            {
                if (nvmlInit() == 0 && nvmlDeviceGetHandleByIndex(0, out _gpu) == 0)
                {
                    _nvmlOn = true;
                    var buf = new byte[96];
                    if (nvmlDeviceGetName(_gpu, buf, 96) == 0) _gpuName = System.Text.Encoding.ASCII.GetString(buf).TrimEnd('\0');
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { Log.Info("No NVIDIA library found, so GPU readings are off."); }
        }
        if (!_nvmlOn || nvmlDeviceGetUtilizationRates(_gpu, out var u) != 0 || nvmlDeviceGetMemoryInfo(_gpu, out var m) != 0) return null;
        return new GpuState(_gpuName, (int)u.Gpu, Gb(m.Used), Gb(m.Total),
            nvmlDeviceGetTemperature(_gpu, 0, out var t) == 0 ? (int)t : null,
            nvmlDeviceGetPowerUsage(_gpu, out var p) == 0 ? Math.Round(p / 1000.0) : null,
            nvmlDeviceGetFanSpeed(_gpu, out var f) == 0 ? (int)f : null);
    }

    private static double Rate(long delta, double secs) => Math.Max(0, delta) / secs;
    private static double Gb(ulong b) => Math.Round(b / 1073741824.0, 1);

    public void Dispose() { if (_nvmlOn) _ = nvmlShutdown(); }

    [StructLayout(LayoutKind.Sequential)] private struct MemoryStatus { public uint Length, Load; public ulong Total, Available, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
    [StructLayout(LayoutKind.Sequential)] private struct NvUtil { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct NvMemory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DiskPerformance
    {
        public long BytesRead, BytesWritten, ReadTime, WriteTime, IdleTime;
        public uint ReadCount, WriteCount, QueueDepth, SplitCount;
        public long QueryTime; public uint StorageDeviceNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 8)] public string StorageManagerName;
    }

    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalMemoryStatusEx(ref MemoryStatus m);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateFile(string f, uint access, uint share, nint sec, uint disp, uint flags, nint t);
    [DllImport("kernel32.dll")] private static extern bool DeviceIoControl(nint h, uint code, nint i, uint ni, out DiskPerformance o, uint no, out uint ret, nint ov);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("nvml.dll", EntryPoint = "nvmlInit_v2")] private static partial int nvmlInit();
    [LibraryImport("nvml.dll")] private static partial int nvmlShutdown();
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] private static partial int nvmlDeviceGetHandleByIndex(uint i, out nint d);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetName(nint d, [Out] byte[] name, uint len);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetUtilizationRates(nint d, out NvUtil u);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetMemoryInfo(nint d, out NvMemory m);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetTemperature(nint d, int sensor, out uint t);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetPowerUsage(nint d, out uint mw);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetFanSpeed(nint d, out uint pct);
}
