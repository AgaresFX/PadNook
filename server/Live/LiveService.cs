using System.Text.Json.Nodes;
using PadNook.Config;
using PadNook.Core;
using PadNook.Platform;

namespace PadNook.Live;

/// <summary>
/// Real-time values shown by dynamic keys ("live sources"). Each value is a small JSON object:
/// { text, value?, state?, sub?, icon? }. Source ids: cpu, ram, vol, mic, audio.out, app.fg,
/// appvol:NAME, weather:LAT,LON, counter:NAME, timer:NAME, obs.*, plugin:PLUGIN/SOURCE.
/// </summary>
public sealed class LiveService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (JsonObject Value, string Json)> _values = new();
    private readonly Func<bool> _hasClients;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<ForegroundApp> _recentApps = new();
    private HashSet<string> _referenced = new();
    private ForegroundApp? _fg;

    public LiveStateStore State { get; }
    public WeatherService Weather { get; }

    /// <summary>App volumes set while the app had no audio session (applied when it opens one).</summary>
    public AppVolumeMemory AppVolumes { get; }

    /// <summary>Changed values (key -> value), batched.</summary>
    public event Action<JsonObject>? Changed;

    /// <summary>The foreground app on the PC changed.</summary>
    public event Action<ForegroundApp>? ForegroundChanged;

    /// <summary>The set of sources used by the configuration changed.</summary>
    public event Action<IReadOnlySet<string>>? ReferencedChanged;

    public LiveService(AppPaths paths, ConfigStore config, Func<bool> hasClients)
    {
        _hasClients = hasClients;
        State = new LiveStateStore(paths, this);
        AppVolumes = new AppVolumeMemory(paths);
        Weather = new WeatherService(this);
        config.ProfilesChanged += () => Rescan(config);
        Rescan(config);
    }

    public void Start()
    {
        _ = Task.Run(() => SlowLoopAsync(_cts.Token));
        _ = Task.Run(() => ForegroundLoopAsync(_cts.Token));
        _ = Task.Run(() => PendingAppVolumeLoopAsync(_cts.Token));
        State.PublishAll();
    }

    public ForegroundApp? Foreground { get { lock (_gate) return _fg; } }

    /// <summary>True while at least one device is connected.</summary>
    public bool HasClients => _hasClients();

    public IReadOnlySet<string> Referenced { get { lock (_gate) return _referenced; } }

    public List<ForegroundApp> RecentApps()
    {
        lock (_gate) return _recentApps.ToList();
    }

    // ---- Values -------------------------------------------------------------------------------

    public JsonObject Snapshot()
    {
        lock (_gate)
        {
            var o = new JsonObject();
            foreach (var (k, v) in _values) o[k] = v.Value.DeepClone();
            return o;
        }
    }

    /// <summary>Current value of a source (a copy), or null.</summary>
    public JsonObject? Get(string key)
    {
        lock (_gate) return _values.TryGetValue(key, out var v) ? (JsonObject)v.Value.DeepClone() : null;
    }

    public void Publish(string key, JsonObject value) => PublishMany([(key, value)]);

    public void PublishMany(IEnumerable<(string Key, JsonObject Value)> items)
    {
        var changed = new JsonObject();
        lock (_gate)
        {
            foreach (var (key, value) in items)
            {
                var json = value.ToJsonString();
                if (_values.TryGetValue(key, out var old) && old.Json == json) continue;
                _values[key] = (value, json);
                changed[key] = value.DeepClone();
            }
        }
        if (changed.Count > 0) Changed?.Invoke(changed);
    }

    public void Remove(string key)
    {
        bool removed;
        lock (_gate) removed = _values.Remove(key);
        if (removed) Changed?.Invoke(new JsonObject { [key] = null });
    }

    public static JsonObject V(string text, double? value = null, bool? state = null, string? sub = null, string? icon = null)
    {
        var o = new JsonObject { ["text"] = text };
        if (value is not null) o["value"] = Math.Round(value.Value, 2);
        if (state is not null) o["state"] = state;
        if (sub is not null) o["sub"] = sub;
        if (icon is not null) o["icon"] = icon;
        return o;
    }

    // ---- Configuration scan -------------------------------------------------------------------

    private void Rescan(ConfigStore config)
    {
        var (_, profiles) = config.Snapshot();
        var set = new HashSet<string>(StringComparer.Ordinal);
        Walk(profiles, set);
        bool changed;
        lock (_gate)
        {
            changed = !set.SetEquals(_referenced);
            _referenced = set;
        }
        if (!changed) return;
        foreach (var src in set)
        {
            bool known;
            lock (_gate) known = _values.ContainsKey(src);
            if (!known && State?.DefaultFor(src) is { } def) Publish(src, def);
        }
        ReferencedChanged?.Invoke(set);
        Weather?.SetReferenced(set.Where(s => s.StartsWith("weather:", StringComparison.Ordinal)));
    }

    private static void Walk(JsonNode? node, HashSet<string> set)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["live"] is JsonObject live && J.Str(live["source"]) is { Length: > 0 } src) set.Add(src);
                if (o["slider"] is JsonObject slider && SliderControl.SourceOf(slider) is { } ss) set.Add(ss);
                if (o["mixer"]?["channels"] is JsonArray channels)
                    foreach (var ch in channels.OfType<JsonObject>())
                        if (SliderControl.SourceOf(ch) is { } cs) set.Add(cs);
                foreach (var (_, child) in o) Walk(child, set);
                break;
            case JsonArray a:
                foreach (var child in a) Walk(child, set);
                break;
        }
    }

    // ---- Polling ------------------------------------------------------------------------------

    private async Task SlowLoopAsync(CancellationToken ct)
    {
        SystemStats.Cpu(); // prime the CPU counters
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { return; }
            // Timers end (and alert on the PC) even when no device is connected, e.g. with the phone locked.
            try { State.Tick(); }
            catch (Exception ex) { Log.Error("Timer tick failed", ex); }
            if (!_hasClients()) continue;
            try { PollSystem(); }
            catch (Exception ex) { Log.Error("Live poll failed", ex); }
        }
    }

    private void PollSystem()
    {
        // CPU/RAM never block: published right away, whatever the audio stack is doing.
        var cpu = SystemStats.Cpu();
        var (ramPct, used, total) = SystemStats.Ram();
        PublishMany([("cpu", V($"{cpu:0}%", cpu)), ("ram", V($"{ramPct:0}%", ramPct, sub: $"{used:0.0}/{total:0} GB"))]);

        // Each audio reading runs on its own: Windows audio calls can fail or hang for a long time
        // (device being switched, driver busy...). Before, one stuck/failed call left ALL the volume
        // keys empty until it recovered; now only that reading waits, the others keep updating.
        var refs = Referenced;
        Guarded("vol", () => [("vol", CoreAudio.GetMasterState() is { } master ? VolumeValue(master) : V("—", sub: L.T("nessuna uscita audio")))]);
        Guarded("mic", () =>
        {
            var micState = CoreAudio.GetMicState();
            var mic = micState?.Muted;
            var list = new List<(string, JsonObject)>
            {
                ("mic", mic is null ? V(L.T("Nessun mic"), state: false) : V(mic.Value ? L.T("Muto") : L.T("Attivo"), state: mic.Value)),
            };
            if (refs.Contains("micvol")) list.Add(("micvol", micState is { } ms ? VolumeValue(ms) : V(L.T("Nessun mic"), sub: L.T("nessun microfono"))));
            return list;
        });
        if (refs.Contains("brightness") && ++_brightnessTick % 5 == 1)
            Guarded("brightness", () => { var l = new List<(string, JsonObject)>(); PollBrightness(l); return l; });
        foreach (var r in refs.Where(r => r.StartsWith("devvol:", StringComparison.Ordinal)))
            Guarded(r, () => [(r, SliderControl.DeviceValue(r[7..]))]);
        if (refs.Contains("audio.out"))
            Guarded("audio.out", () => [("audio.out", V(CoreAudio.DefaultOutput()?.Name ?? "—"))]);

        var apps = refs.Where(r => r.StartsWith("appvol:", StringComparison.Ordinal))
            .Select(r => r[7..]).ToHashSet(StringComparer.Ordinal);
        if (apps.Count > 0)
            Guarded("appvol", () =>
            {
                var list = new List<(string, JsonObject)>();
                var states = CoreAudio.GetAppStates(apps.Select(CoreAudio.NormalizeApp).ToHashSet());
                foreach (var app in apps)
                {
                    var key = CoreAudio.NormalizeApp(app);
                    if (!states.TryGetValue(key, out var st)) { list.Add(($"appvol:{app}", AppVolumes.IdleValue(app))); continue; }
                    if (AppVolumes.Observe(key, st) is { } want) st = ApplyPending(key, want) ?? st;
                    list.Add(($"appvol:{app}", VolumeValue(st)));
                }
                return list;
            });
    }

    private readonly HashSet<string> _inFlight = new();
    private readonly Dictionary<string, DateTime> _lastProblemLog = new();

    /// <summary>
    /// Runs one live reading on a pool thread and publishes its values when done. A reading still
    /// running from a previous tick is not started again (a hung Windows call doesn't pile up
    /// threads); slow or failing readings are logged (at most once a minute each) to find the culprit.
    /// </summary>
    private void Guarded(string name, Func<List<(string, JsonObject)>> read)
    {
        lock (_inFlight)
            if (!_inFlight.Add(name)) return;
        _ = Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var items = read();
                if (sw.ElapsedMilliseconds > 1500) LogProblem(name, $"Live reading '{name}' took {sw.ElapsedMilliseconds} ms");
                PublishMany(items);
            }
            catch (Exception ex) { LogProblem(name, $"Live reading '{name}' failed: {ex.Message}"); }
            finally { lock (_inFlight) _inFlight.Remove(name); }
        });
    }

    private void LogProblem(string name, string message)
    {
        lock (_lastProblemLog)
        {
            if (_lastProblemLog.TryGetValue(name, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(1)) return;
            _lastProblemLog[name] = DateTime.UtcNow;
        }
        Log.Info(message);
    }

    /// <summary>
    /// Watches for apps with a pending volume (set while closed) and applies it as soon as their audio
    /// session appears. Runs even with no device connected; polls fast only while something is pending,
    /// so the app plays at most a fraction of a second at its old volume.
    /// </summary>
    private async Task PendingAppVolumeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(AppVolumes.HasPending ? 150 : 1000, ct); }
            catch (OperationCanceledException) { return; }
            try
            {
                if (!AppVolumes.HasPending) continue;
                var states = CoreAudio.GetAppStates(AppVolumes.PendingApps());
                foreach (var (key, st) in states)
                    if (AppVolumes.Observe(key, st) is { } want && ApplyPending(key, want) is { } now)
                        foreach (var r in Referenced.Where(r => r.StartsWith("appvol:", StringComparison.Ordinal)
                                     && CoreAudio.NormalizeApp(r[7..]) == key))
                            Publish(r, VolumeValue(now));
            }
            catch (Exception ex) { Log.Error("Pending app volume failed", ex); }
        }
    }

    private static (float Volume, bool Muted)? ApplyPending(string key, (float Volume, bool Muted) want)
    {
        var now = CoreAudio.TryChangeApp(key, set: want.Volume, setMute: want.Muted);
        if (now is not null) Log.Info($"Applied saved volume {Math.Round(want.Volume * 100)}% to {key}");
        return now;
    }

    public static JsonObject VolumeValue((float Volume, bool Muted) s)
    {
        var pct = Math.Round(s.Volume * 100);
        return V(s.Muted ? L.T("Muto") : $"{pct:0}%", pct, s.Muted);
    }

    public static JsonObject AppIdleValue => V("—", sub: L.T("non in riproduzione"));

    public static JsonObject BrightnessValue(int pct) => V($"{pct}%", pct);

    private int _brightnessTick;
    private DateTimeOffset _nextWmiBrightness;

    /// <summary>DDC/CI every few seconds; laptop panels (WMI, slow) at most once a minute.</summary>
    private void PollBrightness(List<(string, JsonObject)> items)
    {
        if (SystemControl.GetBrightness() is { } pct)
        {
            items.Add(("brightness", BrightnessValue(pct)));
            return;
        }
        if (DateTimeOffset.Now < _nextWmiBrightness) return;
        _nextWmiBrightness = DateTimeOffset.Now.AddMinutes(1);
        _ = Task.Run(() =>
        {
            var v = SystemControl.GetBrightnessWmi();
            Publish("brightness", v is { } n ? BrightnessValue(n) : V("—", sub: L.T("non regolabile")));
        });
    }

    private async Task ForegroundLoopAsync(CancellationToken ct)
    {
        // Windows signals each foreground change (WinEvent hook), so detection is immediate; a slow
        // poll stays as a fallback in case the hook isn't available or misses something. Only the
        // window handle is checked on each wake (cheap); the process name, the expensive part, is
        // resolved once per window change. A window must stay in front for SettleMs before it
        // counts, so windows passed through quickly don't switch profile.
        using var watcher = new ForegroundWatcher();
        int fallbackMs = watcher.Active ? 500 : 40;
        const int SettleMs = 60, TitleRefreshMs = 1000;
        var self = System.Diagnostics.Process.GetCurrentProcess().ProcessName.ToLowerInvariant();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        IntPtr lastHwnd = IntPtr.Zero;
        long changedAt = 0, titleAt = 0;
        bool pending = false;
        while (!ct.IsCancellationRequested)
        {
            // While a change is settling, wake exactly when it's due (or earlier on a new event).
            var wait = pending ? (int)Math.Max(1, changedAt + SettleMs - clock.ElapsedMilliseconds) : fallbackMs;
            try { await watcher.WaitAsync(wait, ct); }
            catch (OperationCanceledException) { return; }
            var now = clock.ElapsedMilliseconds;
            var hwnd = WindowControl.ForegroundHandle();
            if (hwnd != lastHwnd) { lastHwnd = hwnd; changedAt = now; pending = true; continue; }
            if (!pending)
            {
                // Same window: keep the title fresh now and then.
                if (now - titleAt >= TitleRefreshMs && hwnd != IntPtr.Zero)
                {
                    titleAt = now;
                    try
                    {
                        var t = WindowControl.WindowTitle(hwnd);
                        lock (_gate) if (_fg is { } cur && cur.Title != t) _fg = cur with { Title = t };
                    }
                    catch { }
                }
                continue;
            }
            if (now - changedAt < SettleMs) continue;
            pending = false;
            titleAt = now;

            ForegroundApp? fg;
            try { fg = WindowControl.GetForeground(hwnd); }
            catch { continue; }
            if (fg is null || fg.Exe == self) continue;

            ForegroundApp? fire = null;
            lock (_gate)
            {
                if (_fg?.Exe == fg.Exe) { _fg = fg; continue; }
                _fg = fg;
                fire = fg;
                if (fg.Exe is not ("explorer" or "searchhost" or "startmenuexperiencehost" or "shellexperiencehost" or "lockapp"))
                {
                    _recentApps.RemoveAll(a => a.Exe == fg.Exe);
                    _recentApps.Insert(0, fg);
                    if (_recentApps.Count > 15) _recentApps.RemoveAt(_recentApps.Count - 1);
                }
            }
            Publish("app.fg", V(fire.Exe, sub: fire.Title));
            ForegroundChanged?.Invoke(fire);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        State.Dispose();
    }
}
