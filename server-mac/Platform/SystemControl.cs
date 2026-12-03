using System.Runtime.InteropServices;
using PadNook.Actions;
using PadNook.Core;
using static PadNook.Platform.Mac;

namespace PadNook.Platform;

/// <summary>Lock, sleep, shut down, screenshots and display brightness on macOS.</summary>
internal static class SystemControl
{
    public static void Lock()
    {
        // The same call as  → Lock Screen (private login framework); ⌃⌘Q as a fallback.
        try
        {
            if (NativeLibrary.TryLoad("/System/Library/PrivateFrameworks/login.framework/Versions/Current/login", out var lib)
                && NativeLibrary.TryGetExport(lib, "SACLockScreenImmediate", out var fn))
            {
                unsafe { ((delegate* unmanaged<int>)fn)(); }
                return;
            }
        }
        catch (Exception ex) { Log.Error("SACLockScreenImmediate failed", ex); }
        Win32Input.SendChordAsync(["Ctrl", "Meta", "KeyQ"]).GetAwaiter().GetResult();
    }

    public static void Sleep(bool hibernate)
    {
        // Give the WebSocket a moment to deliver the (empty) result before the Mac goes to sleep.
        Task.Delay(300).ContinueWith(_ => Mac.Start("/usr/bin/pmset", "sleepnow"));
    }

    public static void LogOff()
    {
        Task.Delay(300).ContinueWith(_ =>
        {
            try { AppleScript("tell application \"System Events\" to log out"); }
            catch (Exception ex) { Log.Error("Log out failed", ex); }
        });
    }

    private static CancellationTokenSource? _pendingShutdown;

    /// <param name="args">shutdown.exe style arguments: "/s /t N" (shut down), "/r /t N" (restart), "/a" (cancel).</param>
    public static void Shutdown(string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pending = Interlocked.Exchange(ref _pendingShutdown, null);
        pending?.Cancel();
        if (parts.Contains("/a"))
        {
            if (pending is null) throw new ActionException(L.T("Nessuno spegnimento programmato"));
            return;
        }
        var restart = parts.Contains("/r");
        var t = Array.IndexOf(parts, "/t") is var i and >= 0 && i + 1 < parts.Length && int.TryParse(parts[i + 1], out var s) ? s : 0;
        var cts = new CancellationTokenSource();
        _pendingShutdown = cts;
        Task.Delay(TimeSpan.FromSeconds(Math.Max(t, 0)) + TimeSpan.FromMilliseconds(300), cts.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) return;
            try { AppleScript($"tell application \"System Events\" to {(restart ? "restart" : "shut down")}"); }
            catch (Exception ex) { Log.Error("Shutdown failed", ex); }
        }, TaskScheduler.Default);
    }

    // ---- Screenshot ---------------------------------------------------------------------------

    public static string DefaultScreenshotFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "PadNook");

    [DllImport(CG)] private static extern IntPtr CGWindowListCopyWindowInfo(uint option, uint relativeTo);

    /// <param name="area">all = every display, primary, window = active window.</param>
    /// <param name="target">file, clipboard or both.</param>
    public static string Screenshot(string area, string target, string? folder)
    {
        var dir = string.IsNullOrWhiteSpace(folder) ? DefaultScreenshotFolder : MacLaunch.Expand(folder);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
        var args = new List<string> { "-x" }; // no sound
        switch (area)
        {
            case "window":
                var id = FrontWindowId() ?? throw new ActionException(L.T("Nessuna finestra attiva"));
                args.AddRange(["-o", "-l", id.ToString()]);
                break;
            case "primary":
                args.AddRange(["-m"]);
                break;
        }

        if (target == "clipboard")
        {
            args.Add("-c");
            if (Run("/usr/sbin/screencapture", [.. args]) is null) throw new ActionException(L.T("Screenshot non riuscito (permesso Registrazione schermo?)"));
            return "";
        }

        Directory.CreateDirectory(dir);
        var files = new List<string>();
        // One file per display for "all" (screencapture writes the displays in order).
        var displays = area == "all" ? Math.Max(1, WindowControl.Monitors().Count) : 1;
        for (var n = 1; n <= displays; n++)
            files.Add(Path.Combine(dir, displays > 1 ? $"PadNook {stamp} ({n}).png" : $"PadNook {stamp}.png"));
        if (Run("/usr/sbin/screencapture", [.. args, .. files]) is null || !File.Exists(files[0]))
            throw new ActionException(L.T("Screenshot non riuscito (permesso Registrazione schermo?)"));
        if (target == "both")
        {
            try { AppleScript($"set the clipboard to (read (POSIX file {AsQuote(files[0])}) as «class PNGf»)"); }
            catch (Exception ex) { Log.Error("Clipboard copy failed", ex); }
        }
        return files[0];
    }

    private static long? FrontWindowId()
    {
        var pid = (int)WindowControl.ForegroundHandle();
        var arr = CGWindowListCopyWindowInfo(1 | 16, 0);
        if (arr == IntPtr.Zero) return null;
        try
        {
            for (long i = 0; i < CFArrayGetCount(arr); i++)
            {
                var d = CFArrayGetValueAtIndex(arr, i);
                if (CFNum(DictGet(d, "kCGWindowOwnerPID")) == pid && CFNum(DictGet(d, "kCGWindowLayer")) == 0)
                    return CFNum(DictGet(d, "kCGWindowNumber"));
            }
            return null;
        }
        finally { CFRelease(arr); }
    }

    // ---- Brightness (built-in display) --------------------------------------------------------

    [DllImport(CG)] private static extern uint CGMainDisplayID();
    [DllImport(CG)] private static extern int CGGetOnlineDisplayList(uint max, uint[] displays, out uint count);
    [DllImport(CG)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGDisplayIsBuiltin(uint display);

    private const string DisplayServices = "/System/Library/PrivateFrameworks/DisplayServices.framework/DisplayServices";
    [DllImport(DisplayServices)] private static extern int DisplayServicesGetBrightness(uint display, out float brightness);
    [DllImport(DisplayServices)] private static extern int DisplayServicesSetBrightness(uint display, float brightness);

    private static readonly object BrightnessGate = new();

    private static uint[] Displays()
    {
        var ids = new uint[16];
        if (CGGetOnlineDisplayList(16, ids, out var n) != 0) return [CGMainDisplayID()];
        // The built-in display first: external monitors usually don't take brightness this way.
        return ids.Take((int)n).OrderByDescending(CGDisplayIsBuiltin).ToArray();
    }

    /// <summary>delta or absolute value in percent. Works on displays macOS controls (built-in, Apple displays).</summary>
    public static int ChangeBrightness(int? delta, int? set)
    {
        lock (BrightnessGate)
        {
            var result = -1;
            foreach (var d in Displays())
            {
                try
                {
                    if (DisplayServicesGetBrightness(d, out var cur) != 0) continue;
                    var next = Math.Clamp(set ?? (int)Math.Round(cur * 100 + delta!.Value), 0, 100);
                    if (DisplayServicesSetBrightness(d, next / 100f) == 0 && result < 0) result = next;
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { break; }
            }
            if (result < 0) throw new ActionException(L.T("Luminosità non regolabile su questo schermo"));
            return result;
        }
    }

    public static int? GetBrightness()
    {
        lock (BrightnessGate)
        {
            try
            {
                foreach (var d in Displays())
                    if (DisplayServicesGetBrightness(d, out var cur) == 0) return (int)Math.Round(cur * 100);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
            return null;
        }
    }

    /// <summary>Windows-only fallback (laptop panels via WMI).</summary>
    public static int? GetBrightnessWmi() => null;
}

/// <summary>CPU and RAM usage (Mach host statistics).</summary>
internal static class SystemStats
{
    [DllImport(LibC)] private static extern uint mach_host_self();
    [DllImport(LibC)] private static extern int host_statistics(uint host, int flavor, uint[] info, ref uint count);
    [DllImport(LibC)] private static extern int host_statistics64(uint host, int flavor, byte[] info, ref uint count);
    [DllImport(LibC)] private static extern int sysctlbyname(string name, out long value, ref nint size, IntPtr newp, nint newlen);

    private static ulong _lastIdle, _lastTotal;
    private static readonly uint Host = mach_host_self();

    /// <summary>CPU usage (%) since the previous call.</summary>
    public static double Cpu()
    {
        var info = new uint[4]; // user, system, idle, nice ticks
        uint count = 4;
        if (host_statistics(Host, 3 /* HOST_CPU_LOAD_INFO */, info, ref count) != 0) return 0;
        ulong idle = info[2], total = (ulong)info[0] + info[1] + info[2] + info[3];
        var dIdle = idle - _lastIdle;
        var dTotal = total - _lastTotal;
        _lastIdle = idle;
        _lastTotal = total;
        return dTotal == 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    private static long Sysctl(string name)
    {
        nint size = 8;
        return sysctlbyname(name, out var v, ref size, IntPtr.Zero, 0) == 0 ? v : 0;
    }

    public static (double Percent, double UsedGb, double TotalGb) Ram()
    {
        var totalBytes = Sysctl("hw.memsize");
        var page = Sysctl("hw.pagesize");
        var buf = new byte[38 * 4];
        uint count = 38;
        if (totalBytes <= 0 || page <= 0 || host_statistics64(Host, 4 /* HOST_VM_INFO64 */, buf, ref count) != 0) return (0, 0, 0);
        uint U32(int off) => BitConverter.ToUInt32(buf, off);
        // As Activity Monitor: app memory (internal - purgeable) + wired + compressed.
        var pages = (long)U32(140) - U32(88) + U32(12) + U32(128);
        var used = Math.Clamp(pages * page, 0, totalBytes);
        return (100.0 * used / totalBytes, used / 1073741824.0, totalBytes / 1073741824.0);
    }
}
