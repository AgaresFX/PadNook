using System.Diagnostics;
using System.Runtime.InteropServices;
using PadNook.Actions;
using static PadNook.Platform.Mac;

namespace PadNook.Platform;

public sealed record ForegroundApp(string Exe, string Title);

/// <summary>
/// Apps and windows on macOS. Apps are named after their bundle ("google chrome", "finder"); windows are
/// moved and resized with the Accessibility API (needs the Accessibility permission). The "handle" of the
/// Windows version is the pid of the frontmost app here.
/// </summary>
internal static class WindowControl
{
    [DllImport(CG)] private static extern IntPtr CGWindowListCopyWindowInfo(uint option, uint relativeTo);
    [DllImport(AppServices)] private static extern IntPtr AXUIElementCreateApplication(int pid);
    [DllImport(AppServices)] private static extern int AXUIElementCopyAttributeValue(IntPtr el, IntPtr attr, out IntPtr value);
    [DllImport(AppServices)] private static extern int AXUIElementSetAttributeValue(IntPtr el, IntPtr attr, IntPtr value);
    [DllImport(AppServices)] private static extern int AXUIElementPerformAction(IntPtr el, IntPtr action);
    [DllImport(AppServices)] private static extern IntPtr AXValueCreate(int type, ref CGPoint value);
    [DllImport(AppServices, EntryPoint = "AXValueCreate")] private static extern IntPtr AXValueCreateSize(int type, ref CGSize value);
    [DllImport(AppServices)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXValueGetValue(IntPtr value, int type, out CGPoint point);
    [DllImport(AppServices, EntryPoint = "AXValueGetValue")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXValueGetSize(IntPtr value, int type, out CGSize size);

    private static readonly IntPtr CFTrue = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFBooleanTrue"));
    private static readonly IntPtr CFFalse = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFBooleanFalse"));

    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "dock", "windowserver", "systemuiserver", "controlcenter", "notificationcenter", "loginwindow", "spotlight",
        "textinputmenuagent", "padnook", "padnookserver", "window manager", "universalaccessauthwarn", "wallpaper",
    };

    // ---- Apps ---------------------------------------------------------------------------------

    private readonly record struct WinInfo(int Pid, string Owner, int Layer, CGRect Bounds, bool OnScreen);

    private static List<WinInfo> Windows(bool onScreenOnly)
    {
        var list = new List<WinInfo>();
        var arr = CGWindowListCopyWindowInfo(onScreenOnly ? 1u | 16u : 16u, 0);
        if (arr == IntPtr.Zero) return list;
        try
        {
            var n = CFArrayGetCount(arr);
            for (long i = 0; i < n; i++)
            {
                var d = CFArrayGetValueAtIndex(arr, i);
                var pid = (int)(CFNum(DictGet(d, "kCGWindowOwnerPID")) ?? 0);
                var layer = (int)(CFNum(DictGet(d, "kCGWindowLayer")) ?? 0);
                var owner = FromCFStr(DictGet(d, "kCGWindowOwnerName")) ?? "";
                var b = DictGet(d, "kCGWindowBounds");
                var rect = new CGRect(CFDouble(DictGet(b, "X")), CFDouble(DictGet(b, "Y")), CFDouble(DictGet(b, "Width")), CFDouble(DictGet(b, "Height")));
                var onScreen = DictGet(d, "kCGWindowIsOnscreen") is var os && os != IntPtr.Zero && CFBooleanGetValue(os);
                list.Add(new WinInfo(pid, owner, layer, rect, onScreen));
            }
        }
        finally { CFRelease(arr); }
        return list;
    }

    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFNumberGetValue(IntPtr number, long type, out double value);
    private static double CFDouble(IntPtr n) => n != IntPtr.Zero && CFNumberGetValue(n, 13 /* kCFNumberDoubleType */, out double v) ? v : 0;

    /// <summary>PadNook name of the app a process belongs to.</summary>
    internal static string NameOfPid(int pid) => AppNameOf(PathOfPid(pid));

    /// <summary>Running apps that have normal windows: name → pid (frontmost first).</summary>
    internal static List<(string Name, int Pid)> AppsWithWindows()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(string, int)>();
        foreach (var w in Windows(false))
        {
            if (w.Layer != 0 || w.Bounds.W < 50 || w.Bounds.H < 50 || w.Pid == Environment.ProcessId) continue;
            var name = NameOfPid(w.Pid);
            if (name.Length == 0 || Hidden.Contains(name) || !seen.Add(name)) continue;
            list.Add((name, w.Pid));
        }
        return list;
    }

    /// <summary>Running app processes (top-level .app bundles), name → pid.</summary>
    internal static List<(string Name, int Pid, string Bundle)> RunningApps()
    {
        var list = new List<(string, int, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var path = PathOfPid(p.Id);
                var bundle = BundleOf(path);
                // Helpers live inside another app's bundle (…/Foo.app/Contents/Frameworks/Bar.app).
                if (bundle is null || bundle[..^4].Contains(".app/", StringComparison.Ordinal)) continue;
                var name = AppNameOf(path);
                if (Hidden.Contains(name) || !seen.Add(name)) continue;
                list.Add((name, p.Id, bundle));
            }
        }
        return list;
    }

    private static int? PidOf(string app)
    {
        var target = CoreAudio.NormalizeApp(app);
        if (target.Length == 0) return null;
        foreach (var (name, pid) in AppsWithWindows()) if (name == target) return pid;
        foreach (var (name, pid, _) in RunningApps()) if (name == target) return pid;
        return null;
    }

    private static int FrontPid()
    {
        if (MacHost.Front is { Pid: > 0 } f) return f.Pid;
        // Without the menu bar app: the owner of the topmost normal window.
        foreach (var w in Windows(true))
            if (w.Layer == 0 && w.Bounds.W >= 50 && w.Bounds.H >= 50) return w.Pid;
        return 0;
    }

    public static IntPtr ForegroundHandle() => FrontPid();

    public static string WindowTitle(IntPtr handle) => FocusedWindowTitle((int)handle) ?? "";

    public static ForegroundApp? GetForeground() => GetForeground(ForegroundHandle());

    public static ForegroundApp? GetForeground(IntPtr handle)
    {
        var pid = (int)handle;
        if (pid <= 0) return null;
        var name = MacHost.Front is { } f && f.Pid == pid && f.Name.Length > 0 ? f.Name : NameOfPid(pid);
        return name.Length == 0 ? null : new ForegroundApp(name, WindowTitle(handle));
    }

    public static List<string> WindowedApps() =>
        AppsWithWindows().Select(a => a.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();

    // ---- Accessibility helpers ----------------------------------------------------------------

    private static IntPtr Attr(IntPtr el, string name)
    {
        var a = CFStr(name);
        try { return AXUIElementCopyAttributeValue(el, a, out var v) == 0 ? v : IntPtr.Zero; }
        finally { CFRelease(a); }
    }

    private static bool SetAttr(IntPtr el, string name, IntPtr value)
    {
        var a = CFStr(name);
        try { return AXUIElementSetAttributeValue(el, a, value) == 0; }
        finally { CFRelease(a); }
    }

    private static bool Perform(IntPtr el, string action)
    {
        var a = CFStr(action);
        try { return AXUIElementPerformAction(el, a) == 0; }
        finally { CFRelease(a); }
    }

    private static string? FocusedWindowTitle(int pid)
    {
        if (pid <= 0 || !Win32Input.IsTrusted) return null;
        var app = AXUIElementCreateApplication(pid);
        if (app == IntPtr.Zero) return null;
        try
        {
            var win = Attr(app, "AXFocusedWindow");
            if (win == IntPtr.Zero) return null;
            try
            {
                var t = Attr(win, "AXTitle");
                try { return FromCFStr(t); }
                finally { if (t != IntPtr.Zero) CFRelease(t); }
            }
            finally { CFRelease(win); }
        }
        finally { CFRelease(app); }
    }

    /// <summary>The window to act on (retained: release it): the focused or first window of the app, or of the frontmost app.</summary>
    private static IntPtr FindWindow(string? app, out int pid)
    {
        pid = string.IsNullOrWhiteSpace(app) ? FrontPid() : PidOf(app) ?? 0;
        if (pid <= 0) return IntPtr.Zero;
        var el = AXUIElementCreateApplication(pid);
        if (el == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            foreach (var a in new[] { "AXFocusedWindow", "AXMainWindow" })
                if (Attr(el, a) is var w && w != IntPtr.Zero) return w;
            var wins = Attr(el, "AXWindows");
            if (wins == IntPtr.Zero) return IntPtr.Zero;
            try { return CFArrayGetCount(wins) > 0 ? CFRetain(CFArrayGetValueAtIndex(wins, 0)) : IntPtr.Zero; }
            finally { CFRelease(wins); }
        }
        finally { CFRelease(el); }
    }

    private static CGRect Frame(IntPtr win)
    {
        CGPoint p = default;
        CGSize s = default;
        var pv = Attr(win, "AXPosition");
        if (pv != IntPtr.Zero) { AXValueGetValue(pv, 1, out p); CFRelease(pv); }
        var sv = Attr(win, "AXSize");
        if (sv != IntPtr.Zero) { AXValueGetSize(sv, 2, out s); CFRelease(sv); }
        return new CGRect(p.X, p.Y, s.Width, s.Height);
    }

    private static void SetFrame(IntPtr win, CGRect r)
    {
        var p = r.Origin;
        var s = r.Size;
        var pv = AXValueCreate(1, ref p);
        var sv = AXValueCreateSize(2, ref s);
        try
        {
            // Size, position, size again: macOS may clamp the size to the screen the window is still on.
            SetAttr(win, "AXSize", sv);
            SetAttr(win, "AXPosition", pv);
            SetAttr(win, "AXSize", sv);
        }
        finally { CFRelease(pv); CFRelease(sv); }
    }

    private static bool BoolAttr(IntPtr win, string name)
    {
        var v = Attr(win, name);
        if (v == IntPtr.Zero) return false;
        try { return CFBooleanGetValue(v); }
        finally { CFRelease(v); }
    }

    // ---- Screens ------------------------------------------------------------------------------

    private readonly record struct ScreenInfo(string Name, CGRect Frame, CGRect Work, bool Primary);

    /// <summary>Screens left to right, in top-left coordinates (the same as the Accessibility API).</summary>
    private static List<ScreenInfo> Screens() => Pool(() =>
    {
        var arr = Send(Cls("NSScreen"), Sel("screens"));
        var n = SendLong(arr, Sel("count"));
        var raw = new List<(string, CGRect, CGRect)>();
        for (long i = 0; i < n; i++)
        {
            var s = Send(arr, Sel("objectAtIndex:"), (ulong)i);
            var name = FromNSString(Send(s, Sel("localizedName"))) ?? $"Display {i + 1}";
            raw.Add((name, SendRect(s, Sel("frame")), SendRect(s, Sel("visibleFrame"))));
        }
        if (raw.Count == 0) return [];
        var mainH = raw[0].Item2.H; // screens[0] holds the menu bar: its bottom-left is the origin
        CGRect Flip(CGRect r) => new(r.X, mainH - (r.Y + r.H), r.W, r.H);
        return raw.Select((r, i) => new ScreenInfo(r.Item1, Flip(r.Item2), Flip(r.Item3), i == 0))
            .OrderBy(s => s.Frame.X).ThenBy(s => s.Frame.Y).ToList();
    });

    private static ScreenInfo ScreenOf(CGRect r, List<ScreenInfo> screens)
    {
        double cx = r.X + r.W / 2, cy = r.Y + r.H / 2;
        foreach (var s in screens)
            if (cx >= s.Frame.X && cx < s.Frame.X + s.Frame.W && cy >= s.Frame.Y && cy < s.Frame.Y + s.Frame.H) return s;
        return screens.FirstOrDefault(s => s.Primary);
    }

    public sealed record Placement(int Monitor, int X, int Y, int? W, int? H);

    public static List<(int Index, string Name, int W, int H, bool Primary)> Monitors() =>
        Screens().Select((s, i) => (i + 1, s.Name, (int)s.Work.W, (int)s.Work.H, s.Primary)).ToList();

    public static Placement? CurrentPlacement(string app)
    {
        if (string.IsNullOrWhiteSpace(app) || !Win32Input.IsTrusted) return null;
        var win = FindWindow(app, out _);
        if (win == IntPtr.Zero) return null;
        try
        {
            var b = Frame(win);
            var screens = Screens();
            var cur = ScreenOf(b, screens);
            var idx = screens.IndexOf(cur);
            return new Placement(idx + 1, (int)(b.X - cur.Work.X), (int)(b.Y - cur.Work.Y), (int)b.W, (int)b.H);
        }
        finally { CFRelease(win); }
    }

    // ---- Commands -----------------------------------------------------------------------------

    // Frames before "maximize", to restore them (key: pid + title).
    private static readonly Dictionary<string, CGRect> Saved = [];

    private static string KeyOf(int pid, IntPtr win)
    {
        var t = Attr(win, "AXTitle");
        try { return pid + "|" + (FromCFStr(t) ?? ""); }
        finally { if (t != IntPtr.Zero) CFRelease(t); }
    }

    /// <summary>What a launch key does when its app is already open. Returns true if it handled it.</summary>
    public static bool HandleAlreadyOpen(string app, string mode)
    {
        if (PidOf(app) is not { } pid) return false;
        switch (mode)
        {
            case "focus":
                Activate(pid);
                return true;
            case "close":
                // Like ⌘Q: the app can still ask to save.
                Pool(() =>
                {
                    var ra = Send(Cls("NSRunningApplication"), Sel("runningApplicationWithProcessIdentifier:"), (long)pid);
                    if (ra != IntPtr.Zero) SendBool(ra, Sel("terminate"));
                });
                return true;
            default:
                return false;
        }
    }

    private static void Activate(int pid)
    {
        var path = PathOfPid(pid);
        var bundle = BundleOf(path);
        if (bundle is not null)
        {
            Mac.Start("/usr/bin/open", "-a", bundle);
            return;
        }
        Pool(() =>
        {
            var ra = Send(Cls("NSRunningApplication"), Sel("runningApplicationWithProcessIdentifier:"), (long)pid);
            if (ra != IntPtr.Zero) SendBool(ra, Sel("activateWithOptions:"), 2UL /* ignoring other apps */);
        });
    }

    public static void Execute(string command, string? app, string? launch, string? region, Placement? place = null)
    {
        Win32Input.EnsureTrusted();
        var win = FindWindow(app, out var pid);
        if (win == IntPtr.Zero)
        {
            if (command == "focus" && pid > 0)
            {
                Activate(pid);
                return;
            }
            if (command == "focus" && !string.IsNullOrWhiteSpace(launch))
            {
                MacLaunch.Open(launch, null);
                return;
            }
            throw new ActionException(string.IsNullOrWhiteSpace(app)
                ? L.T("Nessuna finestra attiva")
                : L.F("Nessuna finestra aperta di «{0}»", app));
        }

        try
        {
            switch (command)
            {
                case "maximize": Maximize(win, pid); break;
                case "minimize": SetAttr(win, "AXMinimized", CFTrue); break;
                case "restore": Restore(win, pid); break;
                case "toggleMax":
                {
                    var b = Frame(win);
                    var wa = ScreenOf(b, Screens()).Work;
                    if (Math.Abs(b.W - wa.W) < 20 && Math.Abs(b.H - wa.H) < 20) Restore(win, pid); else Maximize(win, pid);
                    break;
                }
                case "close":
                {
                    var btn = Attr(win, "AXCloseButton");
                    if (btn == IntPtr.Zero) throw new ActionException(L.T("Questa finestra non si può chiudere"));
                    try { Perform(btn, "AXPress"); }
                    finally { CFRelease(btn); }
                    break;
                }
                case "focus":
                    if (BoolAttr(win, "AXMinimized")) SetAttr(win, "AXMinimized", CFFalse);
                    Activate(pid);
                    Perform(win, "AXRaise");
                    break;
                case "topmost": throw new ActionException(L.T("«Sempre in primo piano» non è disponibile su Mac"));
                case "nextMonitor": NextMonitor(win); break;
                case "snap": Snap(win, region ?? "left"); break;
                case "move": MoveTo(win, place ?? new Placement(0, 0, 0, null, null)); break;
                default: throw new ActionException(L.T("Comando finestra non valido"));
            }
        }
        finally { CFRelease(win); }
    }

    private static void Unminimize(IntPtr win)
    {
        if (BoolAttr(win, "AXMinimized")) SetAttr(win, "AXMinimized", CFFalse);
        // Full screen windows live in their own Space and can't be moved.
        if (BoolAttr(win, "AXFullScreen")) SetAttr(win, "AXFullScreen", CFFalse);
    }

    private static void Maximize(IntPtr win, int pid)
    {
        Unminimize(win);
        var b = Frame(win);
        lock (Saved) Saved[KeyOf(pid, win)] = b;
        SetFrame(win, ScreenOf(b, Screens()).Work);
    }

    private static void Restore(IntPtr win, int pid)
    {
        if (BoolAttr(win, "AXMinimized"))
        {
            SetAttr(win, "AXMinimized", CFFalse);
            return;
        }
        CGRect r;
        lock (Saved) if (!Saved.Remove(KeyOf(pid, win), out r)) return;
        SetFrame(win, r);
    }

    private static void NextMonitor(IntPtr win)
    {
        Unminimize(win);
        var screens = Screens();
        if (screens.Count < 2) return;
        var b = Frame(win);
        var cur = ScreenOf(b, screens);
        var next = screens[(screens.IndexOf(cur) + 1) % screens.Count];
        double sx = next.Work.W / cur.Work.W, sy = next.Work.H / cur.Work.H;
        SetFrame(win, new CGRect(next.Work.X + (b.X - cur.Work.X) * sx, next.Work.Y + (b.Y - cur.Work.Y) * sy,
            Math.Min(b.W * sx, next.Work.W), Math.Min(b.H * sy, next.Work.H)));
    }

    private static void MoveTo(IntPtr win, Placement p)
    {
        Unminimize(win);
        var screens = Screens();
        if (p.Monitor > screens.Count) throw new ActionException(L.F("Lo schermo {0} non è collegato", p.Monitor));
        var cur = Frame(win);
        var wa = (p.Monitor >= 1 ? screens[p.Monitor - 1] : ScreenOf(cur, screens)).Work;
        double w = p.W is > 0 ? p.W.Value : cur.W, h = p.H is > 0 ? p.H.Value : cur.H;
        SetFrame(win, new CGRect(wa.X + p.X, wa.Y + p.Y, w, h));
    }

    private static void Snap(IntPtr win, string region)
    {
        Unminimize(win);
        var b = Frame(win);
        var wa = ScreenOf(b, Screens()).Work;
        double hw = Math.Floor(wa.W / 2), hh = Math.Floor(wa.H / 2), t = Math.Floor(wa.W / 3);
        var r = region switch
        {
            "left" => new CGRect(wa.X, wa.Y, hw, wa.H),
            "right" => new CGRect(wa.X + hw, wa.Y, wa.W - hw, wa.H),
            "top" => new CGRect(wa.X, wa.Y, wa.W, hh),
            "bottom" => new CGRect(wa.X, wa.Y + hh, wa.W, wa.H - hh),
            "topLeft" => new CGRect(wa.X, wa.Y, hw, hh),
            "topRight" => new CGRect(wa.X + hw, wa.Y, wa.W - hw, hh),
            "bottomLeft" => new CGRect(wa.X, wa.Y + hh, hw, wa.H - hh),
            "bottomRight" => new CGRect(wa.X + hw, wa.Y + hh, wa.W - hw, wa.H - hh),
            "leftThird" => new CGRect(wa.X, wa.Y, t, wa.H),
            "centerThird" => new CGRect(wa.X + t, wa.Y, t, wa.H),
            "rightThird" => new CGRect(wa.X + 2 * t, wa.Y, wa.W - 2 * t, wa.H),
            "center" => new CGRect(wa.X + (wa.W - Math.Min(b.W, wa.W)) / 2, wa.Y + (wa.H - Math.Min(b.H, wa.H)) / 2, Math.Min(b.W, wa.W), Math.Min(b.H, wa.H)),
            _ => throw new ActionException(L.T("Posizione non valida")),
        };
        SetFrame(win, r);
    }
}
