using System.Runtime.InteropServices;
using PadNook.Actions;
using PadNook.Core;
using static PadNook.Platform.Mac;

namespace PadNook.Platform;

/// <summary>
/// macOS keyboard and mouse input through Quartz events (CGEventPost). Keeps the name and API of the Windows
/// class so the shared actions work unchanged. Needs the Accessibility permission (System Settings →
/// Privacy &amp; Security → Accessibility); without it macOS silently drops the events.
/// </summary>
internal static class Win32Input
{
    // Windows virtual keys used by the shared media action, translated to macOS media keys below.
    public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    public const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    public const ushort VK_MEDIA_STOP = 0xB2;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

    [DllImport(CG)] private static extern IntPtr CGEventCreateKeyboardEvent(IntPtr source, ushort keycode, bool down);
    [DllImport(CG)] private static extern IntPtr CGEventCreateMouseEvent(IntPtr source, uint type, CGPoint pos, uint button);
    [DllImport(CG)] private static extern IntPtr CGEventCreateScrollWheelEvent2(IntPtr source, uint units, uint count, int w1, int w2, int w3);
    [DllImport(CG)] private static extern IntPtr CGEventCreate(IntPtr source);
    [DllImport(CG)] private static extern CGPoint CGEventGetLocation(IntPtr ev);
    [DllImport(CG)] private static extern void CGEventSetFlags(IntPtr ev, ulong flags);
    [DllImport(CG)] private static extern void CGEventSetIntegerValueField(IntPtr ev, uint field, long value);
    [DllImport(CG)] private static extern void CGEventKeyboardSetUnicodeString(IntPtr ev, ulong len, char[] chars);
    [DllImport(CG)] private static extern void CGEventPost(uint tap, IntPtr ev);
    [DllImport(CG)] private static extern int CGWarpMouseCursorPosition(CGPoint pos);
    [DllImport(CG)] private static extern int CGAssociateMouseAndMouseCursorPosition(bool connected);
    [DllImport(AppServices)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXIsProcessTrusted();

    private const uint HidTap = 0;
    private const ulong FlagShift = 0x20000, FlagControl = 0x40000, FlagOption = 0x80000, FlagCommand = 0x100000, FlagFn = 0x800000;

    private readonly record struct Stroke(ushort Code, ulong Flag);

    private static Stroke K(ushort code) => new(code, 0);
    private static Stroke M(ushort code, ulong flag) => new(code, flag);

    // Names follow KeyboardEvent.code (what the webapp records), plus modifier aliases. Codes are the
    // positional macOS virtual keys (kVK_ANSI_*), so shortcuts follow the physical key like on Windows.
    private static readonly Dictionary<string, Stroke> Keys = BuildKeyMap();

    private static Dictionary<string, Stroke> BuildKeyMap()
    {
        var m = new Dictionary<string, Stroke>(StringComparer.OrdinalIgnoreCase)
        {
            // Modifiers. Win/Meta = ⌘ Command, Alt = ⌥ Option.
            ["Ctrl"] = M(0x3B, FlagControl), ["Control"] = M(0x3B, FlagControl), ["ControlLeft"] = M(0x3B, FlagControl),
            ["ControlRight"] = M(0x3E, FlagControl),
            ["Alt"] = M(0x3A, FlagOption), ["Option"] = M(0x3A, FlagOption), ["AltLeft"] = M(0x3A, FlagOption), ["AltRight"] = M(0x3D, FlagOption),
            ["Shift"] = M(0x38, FlagShift), ["ShiftLeft"] = M(0x38, FlagShift), ["ShiftRight"] = M(0x3C, FlagShift),
            ["Win"] = M(0x37, FlagCommand), ["Meta"] = M(0x37, FlagCommand), ["MetaLeft"] = M(0x37, FlagCommand),
            ["MetaRight"] = M(0x36, FlagCommand), ["Cmd"] = M(0x37, FlagCommand), ["Command"] = M(0x37, FlagCommand),
            ["Fn"] = M(0x3F, FlagFn),

            // Main block
            ["Escape"] = K(0x35), ["Minus"] = K(0x1B), ["Equal"] = K(0x18), ["Backspace"] = K(0x33),
            ["Tab"] = K(0x30), ["BracketLeft"] = K(0x21), ["BracketRight"] = K(0x1E), ["Enter"] = K(0x24),
            ["Semicolon"] = K(0x29), ["Quote"] = K(0x27), ["Backquote"] = K(0x32), ["Backslash"] = K(0x2A),
            ["Comma"] = K(0x2B), ["Period"] = K(0x2F), ["Slash"] = K(0x2C), ["Space"] = K(0x31),
            ["CapsLock"] = K(0x39), ["IntlBackslash"] = K(0x0A),

            // Navigation
            ["Insert"] = K(0x72), ["Help"] = K(0x72), ["Delete"] = K(0x75), ["Home"] = K(0x73), ["End"] = K(0x77),
            ["PageUp"] = K(0x74), ["PageDown"] = K(0x79),
            ["ArrowUp"] = K(0x7E), ["ArrowDown"] = K(0x7D), ["ArrowLeft"] = K(0x7B), ["ArrowRight"] = K(0x7C),
            ["ContextMenu"] = K(0x6E),

            // Numpad
            ["NumpadMultiply"] = K(0x43), ["NumpadSubtract"] = K(0x4E), ["NumpadAdd"] = K(0x45),
            ["NumpadDecimal"] = K(0x41), ["NumpadDivide"] = K(0x4B), ["NumpadEnter"] = K(0x4C), ["NumpadEqual"] = K(0x51),
            ["NumLock"] = K(0x47), ["NumpadClear"] = K(0x47),
            ["Numpad0"] = K(0x52), ["Numpad1"] = K(0x53), ["Numpad2"] = K(0x54), ["Numpad3"] = K(0x55), ["Numpad4"] = K(0x56),
            ["Numpad5"] = K(0x57), ["Numpad6"] = K(0x58), ["Numpad7"] = K(0x59), ["Numpad8"] = K(0x5B), ["Numpad9"] = K(0x5C),

            // Digits
            ["Digit1"] = K(0x12), ["Digit2"] = K(0x13), ["Digit3"] = K(0x14), ["Digit4"] = K(0x15), ["Digit5"] = K(0x17),
            ["Digit6"] = K(0x16), ["Digit7"] = K(0x1A), ["Digit8"] = K(0x1C), ["Digit9"] = K(0x19), ["Digit0"] = K(0x1D),

            // Letters by physical position
            ["KeyA"] = K(0x00), ["KeyS"] = K(0x01), ["KeyD"] = K(0x02), ["KeyF"] = K(0x03), ["KeyH"] = K(0x04), ["KeyG"] = K(0x05),
            ["KeyZ"] = K(0x06), ["KeyX"] = K(0x07), ["KeyC"] = K(0x08), ["KeyV"] = K(0x09), ["KeyB"] = K(0x0B), ["KeyQ"] = K(0x0C),
            ["KeyW"] = K(0x0D), ["KeyE"] = K(0x0E), ["KeyR"] = K(0x0F), ["KeyY"] = K(0x10), ["KeyT"] = K(0x11), ["KeyO"] = K(0x1F),
            ["KeyU"] = K(0x20), ["KeyI"] = K(0x22), ["KeyP"] = K(0x23), ["KeyL"] = K(0x25), ["KeyJ"] = K(0x26), ["KeyK"] = K(0x28),
            ["KeyN"] = K(0x2D), ["KeyM"] = K(0x2E),

            // Function keys
            ["F1"] = K(0x7A), ["F2"] = K(0x78), ["F3"] = K(0x63), ["F4"] = K(0x76), ["F5"] = K(0x60), ["F6"] = K(0x61),
            ["F7"] = K(0x62), ["F8"] = K(0x64), ["F9"] = K(0x65), ["F10"] = K(0x6D), ["F11"] = K(0x67), ["F12"] = K(0x6F),
            ["F13"] = K(0x69), ["F14"] = K(0x6B), ["F15"] = K(0x71), ["F16"] = K(0x6A), ["F17"] = K(0x40), ["F18"] = K(0x4F),
            ["F19"] = K(0x50), ["F20"] = K(0x5A),

            // Sent as media keys (see TapMedia)
            ["AudioVolumeMute"] = K(0x4A), ["AudioVolumeDown"] = K(0x49), ["AudioVolumeUp"] = K(0x48),
        };
        return m;
    }

    // NX_KEYTYPE_* for the "system defined" media key events.
    private static readonly Dictionary<string, int> MediaKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MediaPlayPause"] = 16, ["MediaTrackNext"] = 17, ["MediaTrackPrevious"] = 18,
    };

    private static Stroke Resolve(string name)
    {
        if (Keys.TryGetValue(name, out var s)) return s;
        if (name.Length == 1 && char.IsLetter(name[0]) && Keys.TryGetValue("Key" + char.ToUpperInvariant(name[0]), out s)) return s;
        if (name.Length == 1 && char.IsDigit(name[0]) && Keys.TryGetValue("Digit" + name, out s)) return s;
        throw new ActionException(L.F("Tasto sconosciuto: {0}", name));
    }

    [DllImport(AppServices)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXIsProcessTrustedWithOptions(IntPtr options);
    [DllImport(CG)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGRequestPostEventAccess();

    private static DateTime _lastAsk = DateTime.MinValue;
    private static int _watching;

    /// <summary>Throws a clear error when macOS would silently drop synthetic input.</summary>
    public static void EnsureTrusted()
    {
        if (AXIsProcessTrusted()) return;
        // At most once every 30 s: macOS shows its own dialog and lists this process in the settings.
        if (DateTime.UtcNow - _lastAsk > TimeSpan.FromSeconds(30)) AskTrust();
        throw new ActionException(L.T("Consenti a PadNook di controllare il Mac: icona di PadNook nella barra dei menu → Consenti il controllo del Mac"));
    }

    public static bool IsTrusted => AXIsProcessTrusted();

    /// <summary>
    /// Asks macOS for the permission from this process (the one that posts the events), so the entry that appears in
    /// the settings is the right one. Then tells PadNook.app when the permission changes.
    /// </summary>
    public static void AskTrust()
    {
        _lastAsk = DateTime.UtcNow;
        try
        {
            var lib = NativeLibrary.Load(Mac.CF);
            var yes = Marshal.ReadIntPtr(NativeLibrary.GetExport(lib, "kCFBooleanTrue"));
            var key = Mac.CFStr("AXTrustedCheckOptionPrompt");
            var dict = Mac.CFDictionaryCreate(IntPtr.Zero, [key], [yes], 1, IntPtr.Zero, IntPtr.Zero);
            AXIsProcessTrustedWithOptions(dict);
            Mac.CFRelease(dict);
            Mac.CFRelease(key);
        }
        catch (Exception ex) { Log.Error("AX prompt failed", ex); }
        try { CGRequestPostEventAccess(); } catch { }
        MacHost.Notify("accessibility", new System.Text.Json.Nodes.JsonObject { ["trusted"] = false });
        WatchTrust();
    }

    private static void WatchTrust()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 600 && !AXIsProcessTrusted(); i++) await Task.Delay(1000);
            if (AXIsProcessTrusted()) MacHost.Notify("accessibility", new System.Text.Json.Nodes.JsonObject { ["trusted"] = true });
            Interlocked.Exchange(ref _watching, 0);
        });
    }

    private static void Post(IntPtr ev)
    {
        if (ev == IntPtr.Zero) throw new ActionException(L.T("macOS ha rifiutato l'evento"));
        try { CGEventPost(HidTap, ev); }
        finally { CFRelease(ev); }
    }

    private static void Key(ushort code, bool down, ulong flags)
    {
        var ev = CGEventCreateKeyboardEvent(IntPtr.Zero, code, down);
        if (ev != IntPtr.Zero) CGEventSetFlags(ev, flags);
        Post(ev);
    }

    public static async Task SendChordAsync(IReadOnlyList<string> names)
    {
        EnsureTrusted();
        if (names.Count == 1 && MediaKeys.TryGetValue(names[0], out var media))
        {
            TapMedia(media);
            return;
        }
        var strokes = names.Select(Resolve).ToList();
        var mods = strokes.Where(s => s.Flag != 0).ToList();
        var keys = strokes.Where(s => s.Flag == 0).ToList();
        ulong flags = 0;
        foreach (var m in mods)
        {
            flags |= m.Flag;
            Key(m.Code, true, flags);
        }
        foreach (var k in keys) Key(k.Code, true, flags);
        await Task.Delay(15); // some apps ignore zero-length presses
        foreach (var k in Enumerable.Reverse(keys)) Key(k.Code, false, flags);
        foreach (var m in Enumerable.Reverse(mods))
        {
            flags &= ~m.Flag;
            Key(m.Code, false, flags);
        }
    }

    /// <summary>Types text as Unicode characters (independent of the keyboard layout). Newlines press Enter.</summary>
    public static async Task TypeTextAsync(string text)
    {
        EnsureTrusted();
        var n = 0;
        foreach (var ch in text.Replace("\r\n", "\n"))
        {
            if (ch == '\r') continue;
            if (ch == '\n' || ch == '\t')
            {
                var code = ch == '\n' ? (ushort)0x24 : (ushort)0x30;
                Key(code, true, 0);
                Key(code, false, 0);
            }
            else
            {
                foreach (var down in new[] { true, false })
                {
                    var ev = CGEventCreateKeyboardEvent(IntPtr.Zero, 0, down);
                    if (ev != IntPtr.Zero)
                    {
                        CGEventSetFlags(ev, 0);
                        CGEventKeyboardSetUnicodeString(ev, 1, [ch]);
                    }
                    Post(ev);
                }
            }
            if (++n % 32 == 0) await Task.Delay(5); // let the target app keep up
        }
    }

    // ---- Mouse -------------------------------------------------------------------------------

    private const uint LeftDown = 1, LeftUp = 2, RightDown = 3, RightUp = 4, Moved = 5, LeftDragged = 6, RightDragged = 7;
    private const uint OtherDown = 25, OtherUp = 26, OtherDragged = 27;
    private static readonly HashSet<string> Held = [];

    /// <summary>Cursor position in screen points (top-left origin, all displays).</summary>
    public static (int X, int Y) CursorPosition()
    {
        var ev = CGEventCreate(IntPtr.Zero);
        if (ev == IntPtr.Zero) throw new ActionException(L.T("Impossibile leggere la posizione del mouse"));
        try
        {
            var p = CGEventGetLocation(ev);
            return ((int)Math.Round(p.X), (int)Math.Round(p.Y));
        }
        finally { CFRelease(ev); }
    }

    public static void MoveCursor(int x, int y)
    {
        EnsureTrusted();
        var pos = new CGPoint(x, y);
        // A drag event when a button is held, so apps see a drag.
        var (type, button) = Held.Contains("left") ? (LeftDragged, 0u)
            : Held.Contains("right") ? (RightDragged, 1u)
            : Held.Contains("middle") ? (OtherDragged, 2u) : (Moved, 0u);
        Post(CGEventCreateMouseEvent(IntPtr.Zero, type, pos, button));
        CGWarpMouseCursorPosition(pos);
        CGAssociateMouseAndMouseCursorPosition(true);
    }

    private static (uint Down, uint Up, uint Button) ButtonInfo(string button) => button switch
    {
        "right" => (RightDown, RightUp, 1u),
        "middle" => (OtherDown, OtherUp, 2u),
        _ => (LeftDown, LeftUp, 0u),
    };

    private static void Button(string button, bool down, int clickState)
    {
        var (d, u, b) = ButtonInfo(button);
        var (x, y) = CursorPosition();
        var ev = CGEventCreateMouseEvent(IntPtr.Zero, down ? d : u, new CGPoint(x, y), b);
        if (ev != IntPtr.Zero) CGEventSetIntegerValueField(ev, 1 /* kCGMouseEventClickState */, clickState);
        Post(ev);
    }

    public static void MouseButton(string button, bool down)
    {
        EnsureTrusted();
        Button(button, down, 1);
        if (down) Held.Add(button); else Held.Remove(button);
    }

    public static async Task MouseClickAsync(string button, int count)
    {
        EnsureTrusted();
        for (var i = 1; i <= count; i++)
        {
            if (i > 1) await Task.Delay(40); // inside the double-click time
            Button(button, true, i);
            await Task.Delay(15);
            Button(button, false, i);
        }
    }

    /// <summary>Scrolls by notches: positive = up (or right when horizontal).</summary>
    public static void MouseWheel(int notches, bool horizontal)
    {
        EnsureTrusted();
        // Lines: 3 per notch, like a Windows wheel notch.
        var lines = notches * 3;
        Post(horizontal
            ? CGEventCreateScrollWheelEvent2(IntPtr.Zero, 1, 2, 0, -lines, 0)
            : CGEventCreateScrollWheelEvent2(IntPtr.Zero, 1, 1, lines, 0, 0));
    }

    public static void TapVirtualKey(ushort vk)
    {
        EnsureTrusted();
        switch (vk)
        {
            case VK_MEDIA_PLAY_PAUSE: TapMedia(16); break;
            case VK_MEDIA_NEXT_TRACK: TapMedia(17); break;
            case VK_MEDIA_PREV_TRACK: TapMedia(18); break;
            case VK_MEDIA_STOP: TapMedia(16); break; // macOS has no stop key: play/pause pauses
            default: throw new ActionException(L.T("Tasto non disponibile su Mac"));
        }
    }

    /// <summary>Media key (NX_KEYTYPE_*) as the keyboard sends it: a "system defined" NSEvent.</summary>
    private static void TapMedia(int key) => Mac.Pool(() =>
    {
        foreach (var down in new[] { true, false })
        {
            var flags = down ? 0xA00UL : 0xB00UL;
            var data1 = ((long)key << 16) | ((down ? 0xAL : 0xBL) << 8);
            var ns = SendOtherEvent(Cls("NSEvent"), Sel("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
                14 /* NSEventTypeSystemDefined */, new CGPoint(0, 0), flags, 0, 0, IntPtr.Zero, 8, data1, -1);
            if (ns == IntPtr.Zero) throw new ActionException(L.T("macOS ha rifiutato l'evento"));
            var cg = Send(ns, Sel("CGEvent"));
            if (cg != IntPtr.Zero) CGEventPost(HidTap, cg); // owned by the NSEvent
        }
    });

    /// <summary>Windows needs this to let launched apps take the foreground; macOS does not.</summary>
    public static void AllowForegroundForLaunchedApps() { }
}
