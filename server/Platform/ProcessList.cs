using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace PadNook.Platform;

/// <summary>
/// Running programs for the editor's picker: first the ones with an open window (with their titles),
/// then, on request, every other process of the user's session. Each entry has the process name (what
/// the actions use), the program's real name from its exe ("Google Chrome"), the exe path and its icon.
/// </summary>
internal static class ProcessList
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder path, ref int size);

    // Windows helpers and shell parts that are never what the user means.
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "applicationframehost", "textinputhost", "shellexperiencehost", "startmenuexperiencehost", "searchhost",
        "lockapp", "systemsettingsbroker", "dwm", "csrss", "winlogon", "fontdrvhost", "sihost", "ctfmon",
        "runtimebroker", "dllhost", "conhost", "svchost", "taskhostw", "smartscreen", "securityhealthsystray",
        "widgets", "widgetservice", "crossdeviceresume", "idle", "system", "registry", "memory compression",
    };

    private static readonly Dictionary<string, (string? Desc, string? Icon)> InfoCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Full exe path of a process, also for most elevated ones (limited query rights).</summary>
    public static string? PathOf(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Program name from the exe's version info and a 32 px icon (cached per path).</summary>
    private static (string? Desc, string? Icon) InfoOf(string path)
    {
        lock (InfoCache)
            if (InfoCache.TryGetValue(path, out var cached)) return cached;
        string? desc = null, icon = null;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            desc = string.IsNullOrWhiteSpace(vi.FileDescription) ? vi.ProductName : vi.FileDescription.Trim();
        }
        catch { /* no version info */ }
        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            if (ico is not null)
            {
                using var bmp = new Bitmap(ico.ToBitmap(), 32, 32);
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                icon = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }
        catch { /* no icon */ }
        lock (InfoCache) InfoCache[path] = (desc, icon);
        return (desc, icon);
    }

    public static JsonArray List(bool all)
    {
        var self = Environment.ProcessId;
        var session = Process.GetCurrentProcess().SessionId;
        var audio = new HashSet<string>(CoreAudio.ListSessionApps(), StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        JsonObject? Entry(uint pid, string? name = null)
        {
            if (pid == 0 || pid == self) return null;
            string procName;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (p.SessionId != session) return null;
                procName = name ?? p.ProcessName;
            }
            catch { return null; }
            var key = procName.ToLowerInvariant();
            if (Hidden.Contains(key)) return null;
            if (byName.TryGetValue(key, out var e)) return e;
            var path = PathOf(pid);
            var (desc, icon) = path is null ? (null, null) : InfoOf(path);
            e = new JsonObject
            {
                ["name"] = key,
                ["desc"] = desc,
                ["path"] = path,
                ["icon"] = icon,
                ["titles"] = new JsonArray(),
                ["window"] = false,
                ["audio"] = audio.Contains(key),
            };
            byName[key] = e;
            order.Add(key);
            return e;
        }

        // Windows first, in z-order (the one on top first), like the taskbar.
        foreach (var (_, pid, title) in WindowControl.AppWindows())
        {
            var e = Entry(pid);
            if (e is null) continue;
            e["window"] = true;
            var titles = (JsonArray)e["titles"]!;
            if (title.Length > 0 && titles.Count < 5 && !titles.Any(t => t?.GetValue<string>() == title)) titles.Add(title);
        }

        // Apps playing audio without a window (e.g. a game launcher in the tray) are useful for volume keys.
        if (all || audio.Count > 0)
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    var key = p.ProcessName.ToLowerInvariant();
                    if (byName.ContainsKey(key) || (!all && !audio.Contains(key))) continue;
                    Entry((uint)p.Id, p.ProcessName);
                }
            }
        }

        var arr = new JsonArray();
        foreach (var k in order) arr.Add(byName[k]);
        return arr;
    }
}
