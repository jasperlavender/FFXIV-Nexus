using System.Runtime.InteropServices;

namespace Nexus.Host.Desktop;

/// <summary>
/// Presses one key combination, once. There is deliberately no way to express a sequence, a repeat, a delay
/// or typed text, so a tile can't become a macro.
/// </summary>
public static class Hotkeys
{
    private static readonly Dictionary<string, ushort> Keys = Build();
    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase) { "Ctrl", "Shift", "Alt", "Win" };
    private static readonly HashSet<ushort> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3];

    public static IEnumerable<string> Names => Keys.Keys;

    /// <summary>Checks a combination: up to three modifiers plus exactly one other key.</summary>
    public static string? Validate(IReadOnlyList<string>? keys)
    {
        if (keys is null || keys.Count == 0) return "Choose a key combination.";
        if (keys.Count > 4) return "Use at most three modifier keys plus one key.";
        foreach (var k in keys) if (!Keys.ContainsKey(k)) return $"Unknown key: {k}";
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count) return "The same key is listed twice.";
        return keys.Count(k => !Modifiers.Contains(k)) == 1 ? null : "Use exactly one key besides Ctrl, Shift, Alt and Win.";
    }

    public static bool Press(IReadOnlyList<string> keys)
    {
        if (Validate(keys) is not null) return false;
        var codes = keys.OrderBy(k => Modifiers.Contains(k) ? 0 : 1).Select(k => Keys[k]).ToArray();
        return Send(codes);
    }

    public static bool PressMedia(string name) => name switch
    {
        "playpause" => Send([0xB3]), "next" => Send([0xB0]), "prev" => Send([0xB1]), "stop" => Send([0xB2]),
        _ => false,
    };

    private static bool Send(ushort[] codes)
    {
        var inputs = codes.Select(c => Key(c, false)).Concat(codes.Reverse().Select(c => Key(c, true))).ToArray();
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    private static Input Key(ushort vk, bool up) => new()
    {
        Type = 1, Vk = vk, Scan = (ushort)MapVirtualKey(vk, 0), Flags = (up ? 2u : 0) | (Extended.Contains(vk) ? 1u : 0),
    };

    private static Dictionary<string, ushort> Build()
    {
        var d = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["Ctrl"] = 0x11, ["Shift"] = 0x10, ["Alt"] = 0x12, ["Win"] = 0x5B, ["Space"] = 0x20, ["Enter"] = 0x0D,
            ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Insert"] = 0x2D, ["Home"] = 0x24,
            ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25,
            ["Right"] = 0x27, ["PrintScreen"] = 0x2C, ["Pause"] = 0x13, [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD,
            ["."] = 0xBE, ["/"] = 0xBF, ["`"] = 0xC0, ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
        };
        for (var c = 'A'; c <= 'Z'; c++) d[c.ToString()] = c;
        for (var c = '0'; c <= '9'; c++) d[c.ToString()] = c;
        for (var i = 1; i <= 24; i++) d[$"F{i}"] = (ushort)(0x6F + i);
        for (var i = 0; i <= 9; i++) d[$"Num{i}"] = (ushort)(0x60 + i);
        return d;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(16)] public uint Time;
        [FieldOffset(24)] public nint Extra;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, Input[] inputs, int size);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static extern uint MapVirtualKey(uint code, uint type);
}
