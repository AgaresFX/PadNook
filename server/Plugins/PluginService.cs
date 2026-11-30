using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using PadNook.Actions;
using PadNook.Core;
using PadNook.Live;
using PadNook.Platform;

namespace PadNook.Plugins;

/// <summary>
/// A plugin process that stays running ("service" in plugin.json). PadNook and the plugin exchange
/// one JSON object per line over stdin/stdout (protocol 1, see PLUGIN.md); stderr goes to the log.
/// Restarts after a crash (1 s, 5 s, 30 s) and gives up after <see cref="MaxCrashes"/> crashes in 10 minutes.
/// </summary>
public sealed class PluginService
{
    public const int Protocol = 1;
    private const int MaxCrashes = 5;
    private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(10);
    private static readonly int[] RestartDelaysSec = [1, 5, 30];
    private const int MaxLine = 64 * 1024;
    private const int MaxQueued = 1000;
    private const int SetFlushMs = 50;

    public enum State { Starting, Running, Restarting, Stopped, Failed }

    private sealed class Run(Process process)
    {
        public Process Process { get; } = process;
        public Channel<string> Outbox { get; } = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxQueued) { FullMode = BoundedChannelFullMode.DropWrite });
        public string? LastStderr;
        public int StderrLogged;
        public DateTime StderrWindow = DateTime.UtcNow;
        public int InvalidLogged;
    }

    private readonly PluginHost.Plugin _plugin;
    private readonly Func<ProcessStartInfo> _buildProcess;
    private readonly Func<JsonObject> _settings;
    private readonly Func<IReadOnlyCollection<string>> _visible;
    private readonly HashSet<string> _sourceIds;
    private readonly LiveService _live;
    private readonly KillOnCloseJob _job;
    private readonly object _gate = new();
    private readonly Dictionary<string, TaskCompletionSource<string?>> _pending = new();
    private readonly Dictionary<string, JsonObject> _pendingSets = new();
    private readonly List<DateTime> _crashes = new();
    private readonly HashSet<string> _unknownSourcesLogged = new();
    private readonly CancellationTokenSource _stop = new();
    private Run? _run;
    private bool _flushScheduled;
    private long _nextId;

    public State Status { get; private set; } = State.Stopped;

    /// <summary>Why the service is not running (user-facing), or null.</summary>
    public string? LastError { get; private set; }

    public event Action? StatusChanged;

    public PluginService(PluginHost.Plugin plugin, IEnumerable<string> sourceIds, Func<ProcessStartInfo> buildProcess,
        Func<JsonObject> settings, Func<IReadOnlyCollection<string>> visible, LiveService live, KillOnCloseJob job)
    {
        _plugin = plugin;
        _sourceIds = new HashSet<string>(sourceIds, StringComparer.Ordinal);
        _buildProcess = buildProcess;
        _settings = settings;
        _visible = visible;
        _live = live;
        _job = job;
    }

    private string Name => J.Str(_plugin.Manifest["name"]) ?? _plugin.Id;

    private void SetStatus(State s, string? error)
    {
        lock (_gate)
        {
            if (Status == s && LastError == error) return;
            Status = s;
            LastError = error;
        }
        StatusChanged?.Invoke();
    }

    // ---- Lifecycle ----------------------------------------------------------------------------

    public void Start()
    {
        if (_stop.IsCancellationRequested) return;
        SetStatus(State.Starting, null);
        ProcessStartInfo psi;
        Process? p;
        try
        {
            psi = _buildProcess();
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardInputEncoding = new System.Text.UTF8Encoding(false);
            psi.StandardOutputEncoding = System.Text.Encoding.UTF8;
            psi.StandardErrorEncoding = System.Text.Encoding.UTF8;
            psi.Environment["PADNOOK_PROTOCOL"] = Protocol.ToString();
            // Python on Windows reads/writes the console code page and buffers stdout unless told otherwise.
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUNBUFFERED"] = "1";
            p = Process.Start(psi);
        }
        catch (Exception ex) when (ex is Win32Exception or ActionException or InvalidOperationException)
        {
            var program = J.Str((_plugin.Manifest["service"] as JsonObject)?["file"]) ?? "?";
            var msg = ex switch
            {
                // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND: not installed or not in the PATH.
                Win32Exception { NativeErrorCode: 2 or 3 } => L.F("programma «{0}» non trovato: è installato?", program),
                Win32Exception w => L.F("impossibile avviare «{0}»: {1}", program, w.Message),
                _ => ex.Message,
            };
            Log.Info($"Plugin {_plugin.Id}: service not started: {ex.Message}");
            SetStatus(State.Failed, msg);
            return;
        }
        if (p is null)
        {
            SetStatus(State.Failed, L.T("processo non avviato"));
            return;
        }
        _job.Add(p);
        var run = new Run(p);
        lock (_gate) _run = run;
        Log.Info($"Plugin {_plugin.Id}: service started (pid {p.Id})");
        _ = Task.Run(() => WriteLoopAsync(run));
        _ = Task.Run(() => StderrLoopAsync(run));
        _ = Task.Run(() => ReadLoopAsync(run));

        var hello = new JsonObject
        {
            ["t"] = "hello",
            ["protocol"] = Protocol,
            ["padnook"] = Program.Version,
            ["lang"] = L.English ? "en" : "it",
            ["pluginDir"] = _plugin.Dir,
            ["settings"] = _settings(),
        };
        Send(run, hello);
        Send(run, new JsonObject { ["t"] = "visible", ["sources"] = new JsonArray(_visible().Select(s => (JsonNode?)s).ToArray()) });
        SetStatus(State.Running, null);
    }

    /// <summary>Asks the plugin to quit ("bye"), waits up to 3 s, then kills it.</summary>
    public async Task StopAsync()
    {
        _stop.Cancel();
        Run? run;
        lock (_gate) run = _run;
        if (run is not null && !HasExited(run.Process))
        {
            Send(run, new JsonObject { ["t"] = "bye" });
            run.Outbox.Writer.TryComplete();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await run.Process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { run.Process.Kill(entireProcessTree: true); } catch { }
            }
        }
        FailPending(L.T("il plugin è stato fermato"));
        SetStatus(State.Stopped, null);
    }

    private static bool HasExited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    private void OnExited(Run run)
    {
        int? code = null;
        try { code = run.Process.ExitCode; } catch { }
        lock (_gate)
        {
            if (!ReferenceEquals(_run, run)) return;
            _run = null;
        }
        run.Outbox.Writer.TryComplete();
        try { run.Process.Dispose(); } catch { }
        if (_stop.IsCancellationRequested) return;

        var why = run.LastStderr is { Length: > 0 } last
            ? L.F("si è chiuso (codice {0}): {1}", code?.ToString() ?? "?", last)
            : L.F("si è chiuso (codice {0})", code?.ToString() ?? "?");
        Log.Info($"Plugin {_plugin.Id}: service exited ({code})");
        FailPending(why);

        int crashes;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            _crashes.Add(now);
            _crashes.RemoveAll(t => now - t > CrashWindow);
            crashes = _crashes.Count;
        }
        if (crashes >= MaxCrashes)
        {
            SetStatus(State.Failed, L.F("fermato dopo {0} chiusure in 10 minuti. Ultima: {1}", crashes, why));
            foreach (var id in _sourceIds) _live.Publish(SourceKey(id), LiveService.V("—", sub: L.T("Plugin fermo")));
            return;
        }
        SetStatus(State.Restarting, why);
        var delay = RestartDelaysSec[Math.Min(crashes - 1, RestartDelaysSec.Length - 1)];
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(delay), _stop.Token); }
            catch (OperationCanceledException) { return; }
            Start();
        });
    }

    /// <summary>Starts again after "Failed" (editor button). Clears the crash history.</summary>
    public void Restart()
    {
        lock (_gate) _crashes.Clear();
        Run? run;
        lock (_gate) run = _run;
        if (run is not null)
        {
            // Killing it makes OnExited schedule a restart after 1 s.
            try { run.Process.Kill(entireProcessTree: true); } catch { }
            return;
        }
        Start();
    }

    // ---- Messages to the plugin ---------------------------------------------------------------

    private void Send(Run run, JsonObject msg)
    {
        if (!run.Outbox.Writer.TryWrite(msg.ToJsonString()))
            Log.Info($"Plugin {_plugin.Id}: message dropped (the plugin is not reading its input)");
    }

    private bool TrySend(JsonObject msg)
    {
        Run? run;
        lock (_gate) run = _run;
        if (run is null) return false;
        Send(run, msg);
        return true;
    }

    private async Task WriteLoopAsync(Run run)
    {
        try
        {
            var stdin = run.Process.StandardInput;
            await foreach (var line in run.Outbox.Reader.ReadAllAsync())
            {
                await stdin.WriteAsync(line + "\n");
                await stdin.FlushAsync();
            }
            stdin.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* process gone */ }
    }

    public void SendSettings(JsonObject settings) => TrySend(new JsonObject { ["t"] = "settings", ["settings"] = settings });

    public void SendVisible(IReadOnlyCollection<string> sources) =>
        TrySend(new JsonObject { ["t"] = "visible", ["sources"] = new JsonArray(sources.Select(s => (JsonNode?)s).ToArray()) });

    /// <summary>
    /// Sends a key press. With <paramref name="wait"/> it waits for the plugin's "result" (up to the timeout)
    /// and throws its error; otherwise it returns at once.
    /// </summary>
    public async Task RunActionAsync(string actionId, JsonObject fields, bool wait, int timeoutSec)
    {
        Run? run;
        lock (_gate) run = Status == State.Running ? _run : null;
        if (run is null)
        {
            var why = LastError is { Length: > 0 } e ? $": {e}" : "";
            throw new ActionException(L.F("Il plugin «{0}» non è in esecuzione", Name) + why);
        }
        var id = "a" + Interlocked.Increment(ref _nextId);
        var msg = new JsonObject { ["t"] = "action", ["id"] = id, ["action"] = actionId, ["fields"] = fields };
        if (!wait)
        {
            Send(run, msg);
            return;
        }
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _pending[id] = tcs;
        Send(run, msg);
        try
        {
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec)));
            if (done != tcs.Task) throw new ActionException(L.F("Plugin: «{0}» non ha risposto entro {1} s", actionId, timeoutSec));
            if (await tcs.Task is { } error) throw new ActionException($"{Name}: {error}");
        }
        finally
        {
            lock (_gate) _pending.Remove(id);
        }
    }

    private void FailPending(string error)
    {
        List<TaskCompletionSource<string?>> list;
        lock (_gate)
        {
            list = _pending.Values.ToList();
            _pending.Clear();
        }
        foreach (var t in list) t.TrySetResult(error);
    }

    // ---- Messages from the plugin -------------------------------------------------------------

    private async Task ReadLoopAsync(Run run)
    {
        try
        {
            var stdout = run.Process.StandardOutput;
            while (await stdout.ReadLineAsync() is { } line)
            {
                if (line.Length == 0) continue;
                if (line.Length > MaxLine)
                {
                    LogInvalid(run, $"line too long ({line.Length} chars), ignored");
                    continue;
                }
                JsonObject? msg = null;
                try { msg = JsonNode.Parse(line) as JsonObject; }
                catch (System.Text.Json.JsonException) { }
                if (msg is null)
                {
                    LogInvalid(run, $"not a JSON object: {Trim(line, 200)}");
                    continue;
                }
                try { Handle(msg); }
                catch (Exception ex) { Log.Error($"Plugin {_plugin.Id}: message failed", ex); }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        // stdout closed: the process is exiting (or closed its output, which is the same for us).
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await run.Process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { run.Process.Kill(entireProcessTree: true); } catch { }
        }
        catch (InvalidOperationException) { }
        OnExited(run);
    }

    private void LogInvalid(Run run, string what)
    {
        if (run.InvalidLogged++ < 20) Log.Info($"Plugin {_plugin.Id}: {what}");
    }

    private async Task StderrLoopAsync(Run run)
    {
        try
        {
            var stderr = run.Process.StandardError;
            while (await stderr.ReadLineAsync() is { } line)
            {
                line = Trim(line.Trim(), 300);
                if (line.Length == 0) continue;
                run.LastStderr = line;
                var now = DateTime.UtcNow;
                if (now - run.StderrWindow > TimeSpan.FromMinutes(1))
                {
                    run.StderrWindow = now;
                    run.StderrLogged = 0;
                }
                if (run.StderrLogged++ < 50) Log.Info($"Plugin {_plugin.Id} stderr: {line}");
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void Handle(JsonObject msg)
    {
        switch (J.Str(msg["t"]))
        {
            case "ready":
                Log.Info($"Plugin {_plugin.Id}: ready");
                return;
            case "log":
                Log.Info($"Plugin {_plugin.Id} [{J.Str(msg["level"]) ?? "info"}]: {Trim(J.Str(msg["msg"]) ?? "", 500)}");
                return;
            case "result":
            {
                var id = J.Str(msg["id"]) ?? "";
                var ok = J.Bool(msg["ok"]) ?? true;
                var error = ok ? null : Trim(J.Str(msg["error"]) ?? L.T("errore"), 300);
                TaskCompletionSource<string?>? tcs;
                lock (_gate) _pending.TryGetValue(id, out tcs);
                if (tcs is not null) tcs.TrySetResult(error);
                else if (error is not null) Log.Info($"Plugin {_plugin.Id}: action {id} failed: {error}");
                return;
            }
            case "set":
            {
                var source = J.Str(msg["source"]) ?? "";
                if (!_sourceIds.Contains(source))
                {
                    lock (_gate)
                        if (_unknownSourcesLogged.Add(source))
                            Log.Info($"Plugin {_plugin.Id}: 'set' for undeclared source '{source}' ignored");
                    return;
                }
                QueueSet(SourceKey(source), PluginHost.Normalize(msg));
                return;
            }
            default:
                Log.Info($"Plugin {_plugin.Id}: unknown message '{J.Str(msg["t"])}'");
                return;
        }
    }

    /// <summary>Coalesces fast updates: at most one publish per source every <see cref="SetFlushMs"/> ms.</summary>
    private void QueueSet(string key, JsonObject value)
    {
        lock (_gate)
        {
            _pendingSets[key] = value;
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(SetFlushMs);
            List<(string, JsonObject)> items;
            lock (_gate)
            {
                items = _pendingSets.Select(kv => (kv.Key, kv.Value)).ToList();
                _pendingSets.Clear();
                _flushScheduled = false;
            }
            _live.PublishMany(items);
        });
    }

    private string SourceKey(string sourceId) => $"plugin:{_plugin.Id}/{sourceId}";

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
