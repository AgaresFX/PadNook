using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PadNook.Actions;
using PadNook.Config;
using PadNook.Core;
using PadNook.Web;
using static PadNook.Platform.Mac;

namespace PadNook.Platform;

/// <summary>
/// Soundboard on macOS: sounds play on the current output with afplay. Sending them into the microphone
/// needs a virtual audio driver (BlackHole) and is not available yet.
/// </summary>
internal static class SoundBoard
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, List<Process>> Playing = new(StringComparer.Ordinal);

    public static void Init(ConfigStore config) { }

    public static void Shutdown() => StopAllAsync().GetAwaiter().GetResult();

    public static void UpdateSettings(JsonObject o) { }

    public static void Refresh() { }

    public static JsonObject Status() => new()
    {
        ["settings"] = new JsonObject
        {
            ["cable"] = "", ["mic"] = "", ["toMic"] = false, ["passthrough"] = false,
            ["monitor"] = true, ["monitorVolume"] = 100, ["micVolume"] = 100,
        },
        ["cableName"] = null,
        ["cableActive"] = false,
        ["micName"] = null,
        ["micActive"] = false,
        ["micError"] = null,
        ["installing"] = false,
        ["outputs"] = new JsonArray(),
        ["inputs"] = new JsonArray(),
        ["unsupported"] = true,
    };

    /// <param name="mode">restart = play again from the start; toggle = stop if playing; overlap = always a new copy.</param>
    public static Task PlayAsync(string file, int volume, string mode) => Task.Run(() =>
    {
        var path = MacLaunch.Expand(file);
        if (path.Length == 0) throw new ActionException(L.T("Nessun file audio scelto"));
        if (!File.Exists(path)) throw new ActionException(L.F("File non trovato: {0}", path));
        lock (Gate)
        {
            Playing.TryGetValue(path, out var list);
            list?.RemoveAll(p => { if (!p.HasExited) return false; p.Dispose(); return true; });
            if (list is { Count: > 0 } && mode is "restart" or "toggle")
            {
                foreach (var p in list) Kill(p);
                list.Clear();
                if (mode == "toggle") return;
            }
            var psi = new ProcessStartInfo("/usr/bin/afplay") { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add((Math.Clamp(volume, 0, 200) / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(path);
            var proc = Process.Start(psi) ?? throw new ActionException(L.T("Impossibile riprodurre il suono"));
            if (list is null) Playing[path] = list = [];
            list.Add(proc);
        }
    });

    public static Task StopAllAsync() => Task.Run(() =>
    {
        lock (Gate)
        {
            foreach (var p in Playing.Values.SelectMany(l => l)) Kill(p);
            Playing.Clear();
        }
    });

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(); } catch { }
        p.Dispose();
    }

    public static bool IsCableName(string name) => false;
}

internal static class CableInstaller
{
    public const string HomePage = "https://existential.audio/blackhole/";

    public static bool Busy => false;

    public static Task<string?> InstallAsync() =>
        Task.FromResult<string?>(L.T("Il microfono virtuale non è ancora disponibile su Mac"));

    public static void OpenHomePage() => Mac.Start("/usr/bin/open", HomePage);
}

/// <summary>Moves files to the Trash (they can be put back from the Finder).</summary>
public static class RecycleBin
{
    public static void Send(string path)
    {
        var full = Path.GetFullPath(path);
        var ok = Pool(() =>
        {
            var url = Mac.Send(Cls("NSURL"), Sel("fileURLWithPath:"), NSString(full));
            var fm = Mac.Send(Cls("NSFileManager"), Sel("defaultManager"));
            return SendBool(fm, Sel("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, IntPtr.Zero);
        });
        if (!ok || Directory.Exists(full) || File.Exists(full)) throw new IOException("trashItemAtURL failed");
    }
}

/// <summary>
/// Plugin processes started by PadNook: killed (with their children) when PadNook closes. macOS has no job
/// objects, so this only covers a normal exit; plugins also stop when their stdin closes.
/// </summary>
public sealed class KillOnCloseJob : IDisposable
{
    private readonly List<Process> _procs = [];

    public KillOnCloseJob() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Dispose();

    public void Add(Process process)
    {
        lock (_procs)
        {
            _procs.RemoveAll(p => { try { return p.HasExited; } catch { return true; } });
            _procs.Add(process);
        }
    }

    public void Dispose()
    {
        lock (_procs)
        {
            foreach (var p in _procs)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
                catch { /* gone */ }
            }
            _procs.Clear();
        }
    }
}

/// <summary>The macOS application firewall asks the user by itself: nothing to set up here.</summary>
internal static class Firewall
{
    public static void RequestElevatedRemoval() { }
}

/// <summary>Start at login is handled by PadNook.app (Login Items).</summary>
internal static class AutoStart
{
    public static void SetEnabledFor(string exe, bool enabled) { }
}

public sealed record LanAddress(IPAddress Address, string InterfaceName, bool Preferred);

internal static partial class NetInfo
{
    [GeneratedRegex("^(utun|awdl|llw|bridge|vmnet|vnic|gif|stf|anpi|ap)\\d*|Parallels|VMware|VirtualBox|Tailscale|ZeroTier",
        RegexOptions.IgnoreCase)]
    private static partial Regex VirtualAdapter();

    /// <summary>LAN IPv4 addresses of this Mac; the most likely Wi-Fi/Ethernet address comes first.</summary>
    public static IReadOnlyList<LanAddress> GetLanAddresses()
    {
        var list = new List<LanAddress>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var isVirtual = VirtualAdapter().IsMatch(ni.Name) || VirtualAdapter().IsMatch(ni.Description);
            // On macOS the gateway list is often empty: en* interfaces are the real ones.
            var physical = ni.Name.StartsWith("en", StringComparison.Ordinal);
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                var ip = ua.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                if (!LanFilter.IsLocal(ip)) continue;
                var linkLocal = ip.GetAddressBytes()[0] == 169;
                list.Add(new LanAddress(ip, ni.Name, physical && !isVirtual && !linkLocal));
            }
        }
        return list
            .OrderByDescending(a => a.Preferred)
            .ThenBy(a => a.Address.GetAddressBytes()[0] == 169)
            .ThenBy(a => a.InterfaceName, StringComparer.Ordinal)
            .ToList();
    }
}
