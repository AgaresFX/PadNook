using System.Text.Json.Nodes;

namespace PadNook.Platform;

/// <summary>
/// Running apps for the editor's picker: first the ones with a window, then, on request, every other app.
/// Each entry has the name the actions use ("google chrome"), the display name, the bundle path and its icon.
/// </summary>
internal static class ProcessList
{
    public static JsonArray List(bool all)
    {
        var running = WindowControl.RunningApps().ToDictionary(a => a.Name, a => a.Bundle, StringComparer.OrdinalIgnoreCase);
        var arr = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        JsonObject Entry(string name, string? bundle, bool window) => new()
        {
            ["name"] = name,
            ["desc"] = bundle is null ? null : Path.GetFileNameWithoutExtension(bundle),
            ["path"] = bundle,
            ["icon"] = bundle is null ? null : AppIcons.DataUrlOfPath(bundle, 32),
            ["titles"] = new JsonArray(),
            ["window"] = window,
            ["audio"] = false,
        };

        foreach (var (name, pid) in WindowControl.AppsWithWindows())
        {
            if (!seen.Add(name)) continue;
            var bundle = running.GetValueOrDefault(name) ?? Mac.BundleOf(Mac.PathOfPid(pid));
            arr.Add(Entry(name, bundle, true));
        }
        if (all)
            foreach (var (name, bundle) in running.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                if (seen.Add(name)) arr.Add(Entry(name, bundle, false));
        return arr;
    }
}
