using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using PadNook.Actions;
using PadNook.Config;
using PadNook.Core;

namespace PadNook.Live;

/// <summary>
/// Automations (settings.automations): actions the PC runs by itself, without pressing a key.
/// { id, name, enabled, trigger: { kind: condition|time|startup, condition?, time? "HH:MM", days? [1..7] },
///   conditions?: [...], match?: all|any, action }.
/// A "condition" trigger fires when its condition becomes true (not while it stays true). Each automation
/// runs at most once every <see cref="MinGapMs"/>, so two automations feeding each other can't loop fast.
/// </summary>
public sealed class AutomationEngine : IDisposable
{
    private const int TickMs = 300;
    private const int MinGapMs = 1500;
    private const int StartupDelayMs = 4000;

    private readonly ConfigStore _config;
    private readonly Conditions _conditions;
    private readonly ActionExecutor _executor;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, bool> _lastState = new();
    private readonly Dictionary<string, string> _lastMinute = new();
    private readonly HashSet<string> _startedOnce = new();
    private readonly Dictionary<string, long> _lastRunTick = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Last run of each automation (for the editor): when and the error, if any.</summary>
    public ConcurrentDictionary<string, (DateTimeOffset At, string? Error)> LastRun { get; } = new();

    public AutomationEngine(ConfigStore config, Conditions conditions, ActionExecutor executor, LiveStateStore state)
    {
        _config = config;
        _conditions = conditions;
        _executor = executor;
        state.VariableChanged += _ => Kick();
    }

    public void Start() => _ = Task.Run(() => LoopAsync(_cts.Token));

    /// <summary>Re-check now (e.g. a variable just changed) instead of waiting for the next tick.</summary>
    public void Kick()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    private List<JsonObject> Automations() =>
        (_config.SettingsSnapshot()["automations"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _wake.WaitAsync(TickMs, ct); }
            catch (OperationCanceledException) { return; }
            try { Tick(); }
            catch (Exception ex) { Log.Error("Automations tick failed", ex); }
        }
    }

    private void Tick()
    {
        var list = Automations();
        if (list.Count == 0) return;
        var now = DateTime.Now;
        var minute = now.ToString("yyyy-MM-dd HH:mm");
        var today = ((int)now.DayOfWeek + 6) % 7 + 1;
        foreach (var a in list)
        {
            var id = J.Str(a["id"]) ?? "";
            if (id.Length == 0 || J.Bool(a["enabled"]) == false) continue;
            var trigger = a["trigger"];
            var fire = false;
            switch (J.Str(trigger?["kind"]))
            {
                case "condition":
                {
                    var cur = _conditions.Test(trigger?["condition"]);
                    // First look after start / after editing: remember the state without firing.
                    fire = _lastState.TryGetValue(id, out var prev) && !prev && cur;
                    _lastState[id] = cur;
                    break;
                }
                case "time":
                {
                    var at = J.Str(trigger?["time"])?.Trim();
                    var days = (trigger?["days"] as JsonArray)?.Select(d => J.Int(d)).OfType<int>().ToList();
                    if (at is null || !TimeSpan.TryParse(at, out var t) || now.Hour != t.Hours || now.Minute != t.Minutes) break;
                    if (days is { Count: > 0 } && !days.Contains(today)) break;
                    fire = !_lastMinute.TryGetValue(id, out var last) || last != minute;
                    _lastMinute[id] = minute;
                    break;
                }
                case "startup":
                    fire = _clock.ElapsedMilliseconds > StartupDelayMs && _startedOnce.Add(id);
                    break;
            }
            if (!fire) continue;
            if (_lastRunTick.TryGetValue(id, out var lastRun) && _clock.ElapsedMilliseconds - lastRun < MinGapMs) continue;
            if (!_conditions.TestAll(a["conditions"], J.Str(a["match"]))) continue;
            _lastRunTick[id] = _clock.ElapsedMilliseconds;
            Run(id, J.Str(a["name"]) ?? id, a["action"] as JsonObject);
        }
    }

    /// <summary>Runs an automation's action now (also the editor's "Prova").</summary>
    public void Run(string id, string name, JsonObject? action)
    {
        if (action is null) return;
        var copy = (JsonObject)action.DeepClone();
        _ = Task.Run(async () =>
        {
            var error = await _executor.ExecuteAsync(copy, new ActionContext("automation", _executor));
            LastRun[id] = (DateTimeOffset.Now, error);
            if (error is null) Log.Info($"Automation '{name}' ran");
            else Log.Info($"Automation '{name}' failed: {error}");
        });
    }

    public JsonObject Status()
    {
        var o = new JsonObject();
        foreach (var (id, r) in LastRun) o[id] = new JsonObject { ["at"] = r.At.ToString("o"), ["error"] = r.Error };
        return o;
    }

    public void Dispose() => _cts.Cancel();
}
