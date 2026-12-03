using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using static PadNook.Platform.Mac;

namespace PadNook.Platform;

/// <summary>Icons of apps and files (NSWorkspace), as PNG.</summary>
internal static class AppIcons
{
    private static readonly ConcurrentDictionary<string, string?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>app name ("google chrome") -> data:image/png;base64,… or null.</summary>
    public static string? DataUrl(string appName) => Cache.GetOrAdd(appName, Load);

    private static string? Load(string name)
    {
        var target = CoreAudio.NormalizeApp(name);
        foreach (var (n, _, bundle) in WindowControl.RunningApps())
            if (n == target) return DataUrlOfPath(bundle, 32);
        return null;
    }

    public static string? DataUrlOfPath(string path, int size) =>
        Png(path, size) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null;

    /// <summary>The Finder icon of a file, folder or app, as a PNG of size×size pixels.</summary>
    public static byte[]? Png(string path, int size)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return null;
        try
        {
            return Pool(() =>
            {
                var ws = Send(Cls("NSWorkspace"), Sel("sharedWorkspace"));
                var img = Send(ws, Sel("iconForFile:"), NSString(path));
                if (img == IntPtr.Zero) return null;
                Send(img, Sel("setSize:"), new CGSize { Width = size, Height = size });
                var cg = Send(img, Sel("CGImageForProposedRect:context:hints:"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (cg == IntPtr.Zero) return null;
                var rep = Send(Send(Cls("NSBitmapImageRep"), Sel("alloc")), Sel("initWithCGImage:"), cg);
                if (rep == IntPtr.Zero) return null;
                try
                {
                    var data = Send(rep, Sel("representationUsingType:properties:"), 4UL /* PNG */, Send(Cls("NSDictionary"), Sel("dictionary")));
                    if (data == IntPtr.Zero) return null;
                    var len = SendLong(data, Sel("length"));
                    var bytes = new byte[len];
                    Marshal.Copy(Send(data, Sel("bytes")), bytes, 0, (int)len);
                    return bytes;
                }
                finally { Send(rep, Sel("release")); }
            });
        }
        catch (Exception ex)
        {
            Core.Log.Error($"Icon of {path} failed", ex);
            return null;
        }
    }
}

/// <summary>Icon of a program or file for a launch key.</summary>
internal static class ProgramIcon
{
    public static Task<byte[]?> GetPngAsync(string path) => Task.Run(() =>
    {
        path = MacLaunch.Expand(path);
        // An app name ("Safari") instead of a path.
        if (!path.Contains('/') && !File.Exists(path))
            path = new[] { "/Applications", "/System/Applications", "/System/Applications/Utilities", "/Applications/Utilities" }
                .Select(d => Path.Combine(d, path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? path : path + ".app"))
                .FirstOrDefault(Directory.Exists) ?? path;
        return AppIcons.Png(path.TrimEnd('/'), 128);
    });
}
