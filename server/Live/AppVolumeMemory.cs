using System.Text.Json.Nodes;
using PadNook.Actions;
using PadNook.Core;
using PadNook.Platform;

namespace PadNook.Live;

/// <summary>
/// Per-app volume for apps that have no audio session yet. Windows only exposes an app's volume once the
/// app opens an audio stream, so a slider moved while the app is closed (or silent) stores the level here
/// as "pending"; as soon as the app's session appears, the level is applied and the entry is cleared.
/// Pending entries survive restarts (appvolumes.json); the last observed level of each app is kept in
/// memory only, so a closed app's slider can still show where it was.
/// </summary>
public sealed class AppVolumeMemory
{
    private readonly object _gate = new();
    private readonly string _file;
    private readonly Dictionary<string, (float Volume, bool Muted)> _pending = new();
    private readonly Dictionary<string, (float Volume, bool Muted)> _last = new();

    public AppVolumeMemory(AppPaths paths)
    {
        _file = Path.Combine(paths.Root, "appvolumes.json");
        try
        {
            if (File.Exists(_file) && JsonNode.Parse(File.ReadAllText(_file)) is JsonObject root)
                foreach (var (app, v) in root)
                    if (v is JsonObject o && J.Num(o["volume"]) is { } vol)
                        _pending[app] = ((float)Math.Clamp(vol, 0, 1), J.Bool(o["muted"]) ?? false);
        }
        catch (Exception ex) { Log.Error("appvolumes.json unreadable", ex); }
    }

    public bool HasPending { get { lock (_gate) return _pending.Count > 0; } }

    public HashSet<string> PendingApps() { lock (_gate) return _pending.Keys.ToHashSet(); }

    /// <summary>Remembers a level to apply when the app opens its audio. Returns what the slider should show.</summary>
    public JsonObject SetPending(string app, float? volume = null, bool toggleMute = false)
    {
        var key = CoreAudio.NormalizeApp(app);
        if (key.Length == 0) throw new ActionException(L.T("Nessuna app configurata"));
        (float Volume, bool Muted) entry;
        lock (_gate)
        {
            if (!_pending.TryGetValue(key, out entry) && !_last.TryGetValue(key, out entry)) entry = (1f, false);
            if (volume is { } v) entry = (Math.Clamp(v, 0f, 1f), v > 0 ? false : entry.Muted);
            if (toggleMute) entry.Muted = !entry.Muted;
            _pending[key] = entry;
            SaveLocked();
        }
        return PendingValue(entry);
    }

    /// <summary>The app has a session with this state: applies a pending level, else just records it.</summary>
    public (float Volume, bool Muted)? Observe(string key, (float Volume, bool Muted) state)
    {
        lock (_gate)
        {
            if (_pending.Remove(key, out var want))
            {
                SaveLocked();
                _last[key] = want;
                return want;
            }
            _last[key] = state;
            return null;
        }
    }

    /// <summary>What a slider shows for an app without an audio session.</summary>
    public JsonObject IdleValue(string app)
    {
        var key = CoreAudio.NormalizeApp(app);
        lock (_gate)
        {
            if (_pending.TryGetValue(key, out var p)) return PendingValue(p);
            if (_last.TryGetValue(key, out var l))
            {
                var pct = Math.Round(l.Volume * 100);
                return LiveService.V(l.Muted ? L.T("Muto") : $"{pct:0}%", pct, l.Muted, sub: L.T("non in riproduzione"));
            }
        }
        return LiveService.AppIdleValue;
    }

    private static JsonObject PendingValue((float Volume, bool Muted) e)
    {
        var pct = Math.Round(e.Volume * 100);
        return LiveService.V(e.Muted ? L.T("Muto") : $"{pct:0}%", pct, e.Muted, sub: L.T("si applica all'avvio"));
    }

    private void SaveLocked()
    {
        var root = new JsonObject();
        foreach (var (app, e) in _pending) root[app] = new JsonObject { ["volume"] = e.Volume, ["muted"] = e.Muted };
        try { J.WriteAtomic(_file, root.ToJsonString()); }
        catch (Exception ex) { Log.Error("Saving appvolumes.json failed", ex); }
    }
}
