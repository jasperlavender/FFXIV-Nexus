// Adapted from Macro Deck 3, host/src/MacroDeckHost.Platform/Native/Win32Foreground.cs
// Copyright Macro Deck contributors. Licensed under the Apache License 2.0 (see THIRD-PARTY-NOTICES.md).
// Changes: merged the window imports into one file, trimmed the API to what Nexus uses.
using System.Runtime.InteropServices;

namespace Nexus.Host.Desktop;

internal static partial class Foreground
{
    private const int SwRestore = 9;
    private const uint SpiGet = 0x2000, SpiSet = 0x2001;
    private static readonly Lock Gate = new();

    public static uint CurrentProcess()
    {
        var w = GetForegroundWindow();
        if (w == 0) return 0;
        _ = GetWindowThreadProcessId(w, out var pid);
        return pid;
    }

    /// <summary>
    /// Brings a window to the front. Windows normally only lets the active app do this, so the call briefly
    /// shares the active window's input queue. Fails, rather than half-working, for apps running as administrator.
    /// </summary>
    public static bool TryActivate(nint window, int verifyMs = 500)
    {
        if (window == 0) return false;
        var targetThread = GetWindowThreadProcessId(window, out var targetPid);
        if (targetThread == 0) return false;
        var me = GetCurrentThreadId();
        var fg = GetForegroundWindow();
        var fgThread = fg == 0 ? 0 : GetWindowThreadProcessId(fg, out _);
        var a = TryAttach(me, fgThread);
        var b = TryAttach(me, targetThread);
        try
        {
            lock (Gate)
            {
                uint previous = 0;
                var read = SystemParametersInfo(SpiGet, 0, ref previous, 0);
                if (read) _ = SystemParametersInfoSet(SpiSet, 0, 0, 0);
                try
                {
                    if (IsIconic(window)) _ = ShowWindow(window, SwRestore);
                    _ = BringWindowToTop(window);
                    _ = SetForegroundWindow(window);
                }
                finally { if (read) _ = SystemParametersInfoSet(SpiSet, 0, (nint)previous, 0); }
            }
        }
        finally
        {
            if (a) _ = AttachThreadInput(me, fgThread, false);
            if (b) _ = AttachThreadInput(me, targetThread, false);
        }
        for (var t = 0; ; t += 10)
        {
            if (GetForegroundWindow() == window || CurrentProcess() == targetPid) return true;
            if (t >= verifyMs) return false;
            Thread.Sleep(10);
        }
    }

    private static bool TryAttach(uint me, uint other) => other != 0 && other != me && AttachThreadInput(me, other, true);

    [LibraryImport("user32.dll")] internal static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] internal static partial uint GetWindowThreadProcessId(nint h, out uint pid);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint h);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool BringWindowToTop(nint h);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint h, int cmd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachThreadInput(uint a, uint b, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfo(uint action, uint p, ref uint value, uint ini);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfoSet(uint action, uint p, nint value, uint ini);
    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
}
