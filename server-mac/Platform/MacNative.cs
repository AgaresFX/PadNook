using System.Runtime.InteropServices;
using System.Text;

namespace PadNook.Platform;

/// <summary>
/// Minimal bindings to the macOS C APIs (CoreFoundation, CoreGraphics, Accessibility) and to the
/// Objective-C runtime. Only arm64 is targeted, so objc_msgSend is called with its real signature.
/// </summary>
internal static class Mac
{
    public const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    public const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    public const string AppServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    public const string ObjC = "/usr/lib/libobjc.A.dylib";
    public const string LibC = "/usr/lib/libSystem.dylib";

    static Mac()
    {
        // Load AppKit so its classes (NSWorkspace, NSEvent, NSScreen…) are known to the runtime.
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);
    }

    public static void EnsureLoaded() { }

    // ---- CoreFoundation -----------------------------------------------------------------------

    [DllImport(CF)] public static extern void CFRelease(IntPtr cf);
    [DllImport(CF)] public static extern IntPtr CFRetain(IntPtr cf);
    [DllImport(CF)] private static extern IntPtr CFStringCreateWithCharacters(IntPtr alloc, [MarshalAs(UnmanagedType.LPWStr)] string chars, long len);
    [DllImport(CF)] private static extern long CFStringGetLength(IntPtr s);
    [DllImport(CF)] private static extern void CFStringGetCharacters(IntPtr s, CFRange range, [Out] char[] buffer);
    [DllImport(CF)] public static extern long CFGetTypeID(IntPtr cf);
    [DllImport(CF)] public static extern long CFStringGetTypeID();
    [DllImport(CF)] public static extern long CFArrayGetCount(IntPtr array);
    [DllImport(CF)] public static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, long index);
    [DllImport(CF)] public static extern IntPtr CFDictionaryGetValue(IntPtr dict, IntPtr key);
    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool CFNumberGetValue(IntPtr number, long type, out long value);
    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool CFBooleanGetValue(IntPtr b);
    [DllImport(CF)] public static extern IntPtr CFDictionaryCreate(IntPtr alloc, IntPtr[] keys, IntPtr[] values, long count, IntPtr keyCallbacks, IntPtr valueCallbacks);

    [StructLayout(LayoutKind.Sequential)]
    public struct CFRange { public long Location, Length; }

    /// <summary>Creates a CFString (caller releases it).</summary>
    public static IntPtr CFStr(string s) => CFStringCreateWithCharacters(IntPtr.Zero, s, s.Length);

    public static string? FromCFStr(IntPtr s)
    {
        if (s == IntPtr.Zero || CFGetTypeID(s) != CFStringGetTypeID()) return null;
        var len = CFStringGetLength(s);
        var buf = new char[len];
        CFStringGetCharacters(s, new CFRange { Location = 0, Length = len }, buf);
        return new string(buf);
    }

    public static long? CFNum(IntPtr n) => n != IntPtr.Zero && CFNumberGetValue(n, 4 /* kCFNumberSInt64Type */, out var v) ? v : null;

    /// <summary>Value of a CF dictionary for a string key.</summary>
    public static IntPtr DictGet(IntPtr dict, string key)
    {
        var k = CFStr(key);
        try { return CFDictionaryGetValue(dict, k); }
        finally { CFRelease(k); }
    }

    // ---- CoreGraphics -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct CGPoint { public double X, Y; public CGPoint(double x, double y) { X = x; Y = y; } }

    [StructLayout(LayoutKind.Sequential)]
    public struct CGSize { public double Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    public struct CGRect
    {
        public CGPoint Origin;
        public CGSize Size;
        public CGRect(double x, double y, double w, double h) { Origin = new CGPoint(x, y); Size = new CGSize { Width = w, Height = h }; }
        public double X => Origin.X;
        public double Y => Origin.Y;
        public double W => Size.Width;
        public double H => Size.Height;
    }

    // ---- Objective-C runtime ------------------------------------------------------------------

    [DllImport(ObjC)] public static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] public static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, ulong a, IntPtr b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, long a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, ulong a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, CGSize a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SendBool(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SendBool(IntPtr obj, IntPtr sel, ulong a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SendBool(IntPtr obj, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern long SendLong(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern CGRect SendRect(IntPtr obj, IntPtr sel);

    /// <summary>NSEvent otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    public static extern IntPtr SendOtherEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double time,
        long window, IntPtr context, short subtype, long data1, long data2);

    public static IntPtr Cls(string name) => objc_getClass(name);
    public static IntPtr Sel(string name) => sel_registerName(name);

    public static IntPtr NSString(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        var h = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { return Send(Cls("NSString"), Sel("stringWithUTF8String:"), h.AddrOfPinnedObject()); }
        finally { h.Free(); }
    }

    public static string? FromNSString(IntPtr s)
    {
        if (s == IntPtr.Zero) return null;
        var p = Send(s, Sel("UTF8String"));
        return p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);
    }

    /// <summary>Runs code inside an autorelease pool (needed on .NET threads that call Objective-C).</summary>
    public static T Pool<T>(Func<T> f)
    {
        var p = objc_autoreleasePoolPush();
        try { return f(); }
        finally { objc_autoreleasePoolPop(p); }
    }

    public static void Pool(Action f)
    {
        var p = objc_autoreleasePoolPush();
        try { f(); }
        finally { objc_autoreleasePoolPop(p); }
    }

    // ---- libc ---------------------------------------------------------------------------------

    [DllImport(LibC, SetLastError = true)]
    private static extern int proc_pidpath(int pid, byte[] buffer, uint size);

    public static string? PathOfPid(int pid)
    {
        var buf = new byte[4096];
        var n = proc_pidpath(pid, buf, (uint)buf.Length);
        return n > 0 ? Encoding.UTF8.GetString(buf, 0, n) : null;
    }

    /// <summary>"/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" → "/Applications/Google Chrome.app".</summary>
    public static string? BundleOf(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        var i = exePath.IndexOf(".app/", StringComparison.Ordinal);
        return i < 0 ? null : exePath[..(i + 4)];
    }

    /// <summary>Name PadNook uses for an app: the bundle name ("google chrome"), or the executable name.</summary>
    public static string AppNameOf(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return "";
        var bundle = BundleOf(exePath);
        var name = bundle is not null ? Path.GetFileNameWithoutExtension(bundle) : Path.GetFileName(exePath);
        return name.ToLowerInvariant();
    }

    /// <summary>Runs a program and returns its standard output (null on failure).</summary>
    public static string? Run(string file, params string[] args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15000);
            return p.ExitCode == 0 ? output : null;
        }
        catch { return null; }
    }

    /// <summary>Starts a program without waiting (stdout/stderr discarded).</summary>
    public static void Start(string file, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi)?.Dispose();
    }

    /// <summary>Runs an AppleScript (osascript). Returns its output or throws with the script error.</summary>
    public static string AppleScript(string script)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        using var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("osascript");
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0) throw new InvalidOperationException(error.Trim());
        return output.Trim();
    }

    /// <summary>Quotes a string for AppleScript.</summary>
    public static string AsQuote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
