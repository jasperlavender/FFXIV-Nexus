using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Host.Desktop;

/// <summary>App icons by opaque ID. The tablet can only fetch icons for files the PC app registered.</summary>
public sealed partial class IconStore
{
    private readonly ConcurrentDictionary<string, string> _paths = new();
    private readonly ConcurrentDictionary<string, byte[]> _png = new();

    public string Register(string file)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.ToLowerInvariant())))[..16];
        _paths.TryAdd(id, file);
        return id;
    }

    public byte[]? Png(string id)
    {
        if (!_paths.TryGetValue(id, out var file)) return null;
        var data = _png.GetOrAdd(id, _ => Extract(file) ?? []);
        return data.Length == 0 ? null : data;
    }

    /// <summary>Discord and similar apps start through Update.exe, whose own icon is generic.</summary>
    internal static string RealProgram(string file)
    {
        if (!Path.GetFileName(file).Equals("Update.exe", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(file) is not { } dir) return file;
        try
        {
            return new DirectoryInfo(dir).GetDirectories("app-*").OrderByDescending(d => d.LastWriteTimeUtc)
                .Select(d => d.FullName).Append(dir)
                .Select(d => Path.Combine(d, Path.GetFileName(dir) + ".exe")).FirstOrDefault(File.Exists) ?? file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return file; }
    }

    private static byte[]? Extract(string file)
    {
        if (!File.Exists(file)) return null;
        file = RealProgram(file);
        try
        {
            var handles = new nint[1];
            if (PrivateExtractIcons(file, 0, 96, 96, handles, new uint[1], 1, 0) > 0 && handles[0] != 0)
            {
                try { using var i = Icon.FromHandle(handles[0]); using var b = i.ToBitmap(); return ToPng(b); }
                finally { DestroyIcon(handles[0]); }
            }
            using var assoc = Icon.ExtractAssociatedIcon(file);
            if (assoc is null) return null;
            using var bmp = assoc.ToBitmap();
            return ToPng(bmp);
        }
        catch (Exception e) when (e is ArgumentException or ExternalException or IOException) { return null; }
    }

    private static byte[] ToPng(Bitmap b)
    {
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [LibraryImport("user32.dll", EntryPoint = "PrivateExtractIconsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PrivateExtractIcons(string file, int index, int cx, int cy, [Out] nint[] icons, [Out] uint[] ids, uint count, uint flags);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint h);
}
