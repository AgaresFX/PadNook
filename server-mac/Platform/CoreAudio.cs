using System.Runtime.InteropServices;
using PadNook.Actions;
using static PadNook.Platform.Mac;

namespace PadNook.Platform;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Volume and mute of the output and input devices through macOS Core Audio (AudioObject API).
/// Device ids are the Core Audio UIDs, which stay the same across restarts. Per-app volume needs a
/// virtual audio driver on macOS and is not available yet: those calls report "not available".
/// </summary>
internal static class CoreAudio
{
    private const string Lib = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";

    [StructLayout(LayoutKind.Sequential)]
    private struct Address
    {
        public uint Selector, Scope, Element;
        public Address(uint selector, uint scope, uint element = 0) { Selector = selector; Scope = scope; Element = element; }
    }

    [DllImport(Lib)] private static extern int AudioObjectGetPropertyDataSize(uint id, ref Address a, uint qs, IntPtr q, out uint size);
    [DllImport(Lib)] private static extern int AudioObjectGetPropertyData(uint id, ref Address a, uint qs, IntPtr q, ref uint size, IntPtr data);
    [DllImport(Lib)] private static extern int AudioObjectSetPropertyData(uint id, ref Address a, uint qs, IntPtr q, uint size, IntPtr data);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AudioObjectHasProperty(uint id, ref Address a);
    [DllImport(Lib)] private static extern int AudioObjectIsPropertySettable(uint id, ref Address a, out bool settable);

    private static uint Fcc(string s) => ((uint)s[0] << 24) | ((uint)s[1] << 16) | ((uint)s[2] << 8) | s[3];

    private const uint SystemObject = 1;
    private static readonly uint Global = Fcc("glob"), Output = Fcc("outp"), Input = Fcc("inpt");
    private static readonly uint Devices = Fcc("dev#"), DefaultOut = Fcc("dOut"), DefaultIn = Fcc("dIn "), DefaultSystemOut = Fcc("sOut");
    private static readonly uint Name = Fcc("lnam"), Uid = Fcc("uid "), Streams = Fcc("stm#");
    private static readonly uint Volume = Fcc("volm"), Mute = Fcc("mute");

    private static readonly object Gate = new();

    // ---- Low level ----------------------------------------------------------------------------

    private static uint? GetUInt(uint id, Address a)
    {
        if (!AudioObjectHasProperty(id, ref a)) return null;
        var size = (uint)4;
        var buf = Marshal.AllocHGlobal(4);
        try { return AudioObjectGetPropertyData(id, ref a, 0, IntPtr.Zero, ref size, buf) == 0 ? (uint)Marshal.ReadInt32(buf) : null; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool SetUInt(uint id, Address a, uint value)
    {
        if (!AudioObjectHasProperty(id, ref a) || AudioObjectIsPropertySettable(id, ref a, out var ok) != 0 || !ok) return false;
        var buf = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(buf, (int)value);
            return AudioObjectSetPropertyData(id, ref a, 0, IntPtr.Zero, 4, buf) == 0;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static float? GetFloat(uint id, Address a)
    {
        if (!AudioObjectHasProperty(id, ref a)) return null;
        var size = (uint)4;
        var buf = Marshal.AllocHGlobal(4);
        try
        {
            if (AudioObjectGetPropertyData(id, ref a, 0, IntPtr.Zero, ref size, buf) != 0) return null;
            return BitConverter.Int32BitsToSingle(Marshal.ReadInt32(buf));
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool SetFloat(uint id, Address a, float value)
    {
        if (!AudioObjectHasProperty(id, ref a) || AudioObjectIsPropertySettable(id, ref a, out var ok) != 0 || !ok) return false;
        var buf = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(buf, BitConverter.SingleToInt32Bits(value));
            return AudioObjectSetPropertyData(id, ref a, 0, IntPtr.Zero, 4, buf) == 0;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static string? GetString(uint id, Address a)
    {
        if (!AudioObjectHasProperty(id, ref a)) return null;
        var size = (uint)IntPtr.Size;
        var buf = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            if (AudioObjectGetPropertyData(id, ref a, 0, IntPtr.Zero, ref size, buf) != 0) return null;
            var cf = Marshal.ReadIntPtr(buf);
            if (cf == IntPtr.Zero) return null;
            try { return FromCFStr(cf); }
            finally { CFRelease(cf); }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static uint[] DeviceIds()
    {
        var a = new Address(Devices, Global);
        if (AudioObjectGetPropertyDataSize(SystemObject, ref a, 0, IntPtr.Zero, out var size) != 0 || size == 0) return [];
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (AudioObjectGetPropertyData(SystemObject, ref a, 0, IntPtr.Zero, ref size, buf) != 0) return [];
            var ids = new uint[size / 4];
            for (var i = 0; i < ids.Length; i++) ids[i] = (uint)Marshal.ReadInt32(buf, i * 4);
            return ids;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool HasStreams(uint id, uint scope)
    {
        var a = new Address(Streams, scope);
        return AudioObjectGetPropertyDataSize(id, ref a, 0, IntPtr.Zero, out var size) == 0 && size > 0;
    }

    private static uint? Default(uint scope) => GetUInt(SystemObject, new Address(scope == Output ? DefaultOut : DefaultIn, Global)) is { } d and not 0 ? d : null;

    private static uint? ById(string uid, uint scope) =>
        DeviceIds().Where(d => HasStreams(d, scope)).Cast<uint?>().FirstOrDefault(d => GetString(d!.Value, new Address(Uid, Global)) == uid);

    // Volume: the main element when the device has one, otherwise the first two channels.
    private static float? ReadVolume(uint id, uint scope)
    {
        if (GetFloat(id, new Address(Volume, scope, 0)) is { } main) return main;
        var ch = new[] { 1u, 2u }.Select(c => GetFloat(id, new Address(Volume, scope, c))).Where(v => v is not null).Select(v => v!.Value).ToList();
        return ch.Count > 0 ? ch.Average() : null;
    }

    private static bool WriteVolume(uint id, uint scope, float level)
    {
        level = Math.Clamp(level, 0f, 1f);
        if (SetFloat(id, new Address(Volume, scope, 0), level)) return true;
        var any = false;
        foreach (var c in new[] { 1u, 2u }) any |= SetFloat(id, new Address(Volume, scope, c), level);
        return any;
    }

    private static bool? ReadMute(uint id, uint scope) => GetUInt(id, new Address(Mute, scope, 0)) is { } m ? m != 0 : null;

    private static bool WriteMute(uint id, uint scope, bool mute) => SetUInt(id, new Address(Mute, scope, 0), mute ? 1u : 0u);

    private static (float Volume, bool Muted)? State(uint id, uint scope)
    {
        var v = ReadVolume(id, scope);
        var m = ReadMute(id, scope);
        if (v is null && m is null) return null;
        return (v ?? 1f, m ?? false);
    }

    private static T WithDefault<T>(uint scope, Func<uint, T> f)
    {
        lock (Gate)
        {
            var id = Default(scope) ?? throw new ActionException(scope == Output ? L.T("Nessuna uscita audio") : L.T("Nessun microfono trovato"));
            return f(id);
        }
    }

    // ---- Master output ------------------------------------------------------------------------

    public static float StepVolume(float delta) => WithDefault(Output, id =>
    {
        var now = Math.Clamp((ReadVolume(id, Output) ?? 0.5f) + delta, 0f, 1f);
        if (!WriteVolume(id, Output, now)) throw new ActionException(L.T("Questo dispositivo audio non permette di cambiare il volume"));
        if (delta > 0 && ReadMute(id, Output) == true) WriteMute(id, Output, false);
        return now;
    });

    public static void SetVolume(float level) => WithDefault(Output, id =>
    {
        if (!WriteVolume(id, Output, level)) throw new ActionException(L.T("Questo dispositivo audio non permette di cambiare il volume"));
        if (level > 0 && ReadMute(id, Output) == true) WriteMute(id, Output, false);
        return 0;
    });

    public static bool ToggleMute() => SetMuteOf(Output, null);

    public static (float Volume, bool Muted)? GetMasterState()
    {
        lock (Gate) return Default(Output) is { } id ? State(id, Output) : null;
    }

    // ---- Microphone ---------------------------------------------------------------------------

    public static bool SetMicMute(bool? mute) => SetMuteOf(Input, mute);

    public static bool? GetMicMuted() => GetMicState()?.Muted;

    public static (float Volume, bool Muted)? GetMicState()
    {
        lock (Gate)
        {
            if (Default(Input) is not { } id) return null;
            var st = State(id, Input);
            // Many Mac microphones have no mute control: PadNook mutes them by setting the input level to 0.
            if (st is { } s && ReadMute(id, Input) is null) return (s.Volume, s.Volume <= 0.001f);
            return st;
        }
    }

    public static void SetMicVolume(float level) => WithDefault(Input, id =>
    {
        if (!WriteVolume(id, Input, level)) throw new ActionException(L.T("Questo microfono non permette di cambiare il volume"));
        if (level > 0) MicRestore.Remove(id);
        return 0;
    });

    // Input level saved when a microphone without a mute control is "muted" at 0.
    private static readonly Dictionary<uint, float> MicRestore = [];

    private static bool SetMuteOf(uint scope, bool? mute) => WithDefault(scope, id =>
    {
        var current = ReadMute(id, scope);
        if (current is { } cur)
        {
            var target = mute ?? !cur;
            if (!WriteMute(id, scope, target)) throw new ActionException(L.T("Impossibile cambiare il muto di questo dispositivo"));
            return target;
        }
        if (scope == Output) throw new ActionException(L.T("Questo dispositivo audio non ha il muto"));
        var level = ReadVolume(id, scope) ?? 1f;
        var muted = level <= 0.001f;
        var want = mute ?? !muted;
        if (want == muted) return want;
        if (want)
        {
            MicRestore[id] = level;
            WriteVolume(id, scope, 0);
        }
        else WriteVolume(id, scope, MicRestore.Remove(id, out var back) && back > 0.001f ? back : 0.75f);
        return want;
    });

    // ---- Devices ------------------------------------------------------------------------------

    private static List<AudioDevice> ListDevices(uint scope)
    {
        lock (Gate)
        {
            var def = Default(scope);
            var list = new List<AudioDevice>();
            foreach (var d in DeviceIds())
            {
                if (!HasStreams(d, scope)) continue;
                var uid = GetString(d, new Address(Uid, Global));
                if (string.IsNullOrEmpty(uid)) continue;
                list.Add(new AudioDevice(uid, GetString(d, new Address(Name, Global)) ?? uid, d == def));
            }
            return list;
        }
    }

    public static List<AudioDevice> ListOutputs() => ListDevices(Output);

    public static List<AudioDevice> ListInputs() => ListDevices(Input);

    public static AudioDevice? DefaultOutput() => ListOutputs().FirstOrDefault(d => d.IsDefault);

    public static void SetDefaultOutput(string id)
    {
        lock (Gate)
        {
            var dev = ById(id, Output) ?? throw new ActionException(L.T("Dispositivo non collegato"));
            if (!SetUInt(SystemObject, new Address(DefaultOut, Global), dev))
                throw new ActionException(L.T("Impossibile cambiare l'uscita audio"));
            // System sounds follow the chosen output, like on Windows.
            SetUInt(SystemObject, new Address(DefaultSystemOut, Global), dev);
        }
    }

    public static (float Volume, bool Muted)? GetDeviceState(string id)
    {
        lock (Gate) return ById(id, Output) is { } d ? State(d, Output) : null;
    }

    public static void SetDeviceVolume(string id, float level)
    {
        lock (Gate)
        {
            var d = ById(id, Output) ?? throw new ActionException(L.T("Dispositivo non collegato"));
            if (!WriteVolume(d, Output, level)) throw new ActionException(L.T("Questo dispositivo audio non permette di cambiare il volume"));
        }
    }

    public static bool ToggleDeviceMute(string id)
    {
        lock (Gate)
        {
            var d = ById(id, Output) ?? throw new ActionException(L.T("Dispositivo non collegato"));
            var target = !(ReadMute(d, Output) ?? false);
            if (!WriteMute(d, Output, target)) throw new ActionException(L.T("Questo dispositivo audio non ha il muto"));
            return target;
        }
    }

    // ---- Apps (not available on macOS yet) ----------------------------------------------------

    /// <summary>"/Applications/Spotify.app", "Spotify" -> "spotify".</summary>
    public static string NormalizeApp(string app)
    {
        var s = app.Trim().Trim('"').TrimEnd('/');
        s = Path.GetFileName(s);
        if (s.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.ToLowerInvariant();
    }

    public static List<string> ListSessionApps() => [];

    public static (float Volume, bool Muted) ChangeApp(string app, float? delta = null, float? set = null, bool toggleMute = false) =>
        throw new ActionException(L.T("Il volume delle singole app non è ancora disponibile su Mac"));

    public static (float Volume, bool Muted)? TryChangeApp(string app, float? delta = null, float? set = null, bool toggleMute = false,
        bool? setMute = null) => null;

    public static Dictionary<string, (float Volume, bool Muted)> GetAppStates(IReadOnlySet<string> apps) => [];
}
