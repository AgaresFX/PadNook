using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PadNook.Actions;
using PadNook.Config;
using PadNook.Core;
using PadNook.Live;
using PadNook.Platform;

namespace PadNook.Plugins;

/// <summary>
/// Script plugins: every folder in %APPDATA%\PadNook\plugins with a plugin.json manifest.
/// A plugin declares actions (run a program/script with the values typed in the editor) and
/// live sources (a program whose output is shown on dynamic keys). A plugin with a "service" also has a
/// program that stays running and talks to PadNook over stdin/stdout (<see cref="PluginService"/>).
/// See PLUGIN.md for the format.
/// </summary>
public sealed partial class PluginHost : IDisposable
{
    public sealed record Plugin(string Id, string Dir, JsonObject Manifest);

    private readonly string _dir;
    private readonly LiveService _live;
    private readonly ConfigStore _config;
    private readonly SecretStore _secrets;
    private readonly KillOnCloseJob _job = new();
    private readonly SemaphoreSlim _servicesGate = new(1, 1);
    private Dictionary<string, PluginService> _services = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _lastRun = new();
    private readonly HashSet<string> _running = new();
    private readonly CancellationTokenSource _cts = new();
    private Dictionary<string, Plugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _errors = new();

    public event Action? Reloaded;

    public string Folder => _dir;

    public PluginHost(AppPaths paths, LiveService live, ConfigStore config, SecretStore secrets)
    {
        _dir = Path.Combine(paths.Root, "plugins");
        _live = live;
        _config = config;
        _secrets = secrets;
        var firstTime = !Directory.Exists(_dir);
        Directory.CreateDirectory(_dir);
        if (firstTime) PluginExamples.Write(_dir);
        else PluginExamples.UpdateGuide(_dir);
        // Leftovers of an install interrupted by a crash.
        foreach (var d in Directory.EnumerateDirectories(_dir, ".install-*"))
            try { Directory.Delete(d, true); } catch (Exception ex) { Log.Info($"Cannot remove {d}: {ex.Message}"); }
        live.ReferencedChanged += refs =>
        {
            foreach (var (id, svc) in ServicesSnapshot()) svc.SendVisible(VisibleSources(id, refs));
        };
        Reload();
        _ = Task.Run(() => SourceLoopAsync(_cts.Token));
    }

    private List<(string Id, PluginService Service)> ServicesSnapshot()
    {
        lock (_gate) return _services.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private static List<string> VisibleSources(string pluginId, IReadOnlySet<string> refs)
    {
        var prefix = $"plugin:{pluginId}/";
        return refs.Where(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(r => r[prefix.Length..]).ToList();
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.IgnoreCase)]
    private static partial Regex IdPattern();

    /// <summary>Parses and checks a plugin.json. The id defaults to <paramref name="fallbackId"/> (the folder name).</summary>
    public static JsonObject ParseManifest(string text, string? fallbackId)
    {
        JsonObject m;
        try
        {
            m = JsonNode.Parse(text, documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new ActionException(L.T("il file non contiene un oggetto JSON"));
        }
        catch (System.Text.Json.JsonException ex) { throw new ActionException(L.F("plugin.json non valido: {0}", ex.Message)); }
        var id = J.Str(m["id"]) ?? fallbackId ?? throw new ActionException(L.T("«id» mancante in plugin.json"));
        if (!IdPattern().IsMatch(id)) throw new ActionException(L.F("id non valido «{0}» (solo lettere, numeri, . _ -)", id));
        if (m["service"] is { } svc && J.Str((svc as JsonObject)?["file"]) is null)
            throw new ActionException(L.T("«service.file» mancante"));
        if (J.Int(m["protocol"]) is { } proto && proto > PluginService.Protocol)
            throw new ActionException(L.F("richiede una versione più recente di PadNook (protocollo {0})", proto));
        m["id"] = id;
        return m;
    }

    private bool IsEnabled(string pluginId) =>
        J.Bool((_config.SettingsSnapshot()["plugins"] as JsonObject)?[pluginId]?["enabled"]) ?? true;

    public void Reload()
    {
        var plugins = new Dictionary<string, Plugin>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(_dir))
        {
            if (Path.GetFileName(dir).StartsWith('.')) continue; // .install-* in progress
            var file = Path.Combine(dir, "plugin.json");
            if (!File.Exists(file)) continue;
            try
            {
                var m = ParseManifest(File.ReadAllText(file), Path.GetFileName(dir));
                var id = J.Str(m["id"])!;
                if (plugins.ContainsKey(id)) throw new InvalidDataException(L.F("id «{0}» già usato da un altro plugin", id));
                plugins[id] = new Plugin(id, dir, m);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(dir)}: {ex.Message}");
                Log.Info($"Plugin {dir} not loaded: {ex.Message}");
            }
        }
        Dictionary<string, PluginService> oldServices, newServices = new(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plugins.Values.Where(p => p.Manifest["service"] is JsonObject && IsEnabled(p.Id)))
        {
            var plugin = p;
            var sourceIds = (p.Manifest["sources"] as JsonArray ?? []).OfType<JsonObject>().Select(s => J.Str(s["id"])).OfType<string>();
            var svc = new PluginService(plugin, sourceIds,
                () => BuildProcess(plugin, (JsonObject)plugin.Manifest["service"]!, new(), capture: true),
                () => SettingsValues(plugin), () => VisibleSources(plugin.Id, _live.Referenced), _live, _job);
            svc.StatusChanged += () => Reloaded?.Invoke();
            newServices[p.Id] = svc;
        }
        lock (_gate)
        {
            _plugins = plugins;
            _errors = errors;
            _lastRun.Clear();
            oldServices = _services;
            _services = newServices;
        }
        Log.Info($"Plugins loaded: {plugins.Count} ({newServices.Count} with a service)");
        // A plugin's old process must be gone before its new one starts (they may hold the same resources);
        // the other plugins don't wait for it.
        _ = Task.Run(async () =>
        {
            await _servicesGate.WaitAsync();
            try
            {
                var stopping = oldServices.ToDictionary(kv => kv.Key, kv => kv.Value.StopAsync(), StringComparer.OrdinalIgnoreCase);
                await Task.WhenAll(newServices.Select(async kv =>
                {
                    if (stopping.TryGetValue(kv.Key, out var stop)) await stop;
                    if (!_cts.IsCancellationRequested) kv.Value.Start();
                }).Concat(stopping.Values));
            }
            catch (Exception ex) { Log.Error("Plugin services restart failed", ex); }
            finally { _servicesGate.Release(); }
        });
        Reloaded?.Invoke();
    }

    // ---- Install / uninstall / enable -----------------------------------------------------------

    private Plugin? Find(string pluginId)
    {
        lock (_gate) return _plugins.GetValueOrDefault(pluginId);
    }

    /// <summary>Stops a plugin's service and forgets it (before its files change).</summary>
    private async Task StopServiceAsync(string pluginId)
    {
        PluginService? svc;
        lock (_gate)
        {
            _services.TryGetValue(pluginId, out svc);
            _services.Remove(pluginId);
        }
        if (svc is not null) await svc.StopAsync();
    }

    /// <summary>What a .pdk contains, for the confirmation shown before installing.</summary>
    public JsonObject InspectPackage(string path)
    {
        using var pkg = PluginPackage.Open(path);
        var m = pkg.Manifest;
        var installed = Find(pkg.Id);
        return new JsonObject
        {
            ["id"] = pkg.Id,
            ["name"] = J.Str(m["name"]) ?? pkg.Id,
            ["version"] = J.Str(m["version"]),
            ["author"] = J.Str(m["author"]),
            ["description"] = J.Str(m["description"]),
            ["service"] = m["service"] is JsonObject,
            ["programs"] = new JsonArray(pkg.Programs().Select(x => (JsonNode?)x).ToArray()),
            ["actions"] = (m["actions"] as JsonArray)?.Count ?? 0,
            ["sources"] = (m["sources"] as JsonArray)?.Count ?? 0,
            ["files"] = pkg.FileCount,
            ["bytes"] = pkg.UnpackedBytes,
            ["installedVersion"] = installed is null ? null : J.Str(installed.Manifest["version"]) ?? "?",
        };
    }

    /// <summary>
    /// Installs or updates a plugin from a .pdk. An update replaces the old folder (moved to the Recycle Bin)
    /// and keeps the user's settings. Returns the plugin id.
    /// </summary>
    public async Task<string> InstallPackageAsync(string path)
    {
        using var pkg = PluginPackage.Open(path);
        var tmp = Path.Combine(_dir, ".install-" + Guid.NewGuid().ToString("N")[..8]);
        await _servicesGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(tmp);
            pkg.ExtractTo(tmp);
            var old = Find(pkg.Id);
            await StopServiceAsync(pkg.Id);
            var target = old?.Dir ?? Path.Combine(_dir, pkg.Id);
            if (Directory.Exists(target))
            {
                if (old is null)
                {
                    // A folder with that name that is not this plugin (e.g. broken manifest): don't touch it.
                    var n = 2;
                    while (Directory.Exists($"{target}-{n}")) n++;
                    target = $"{target}-{n}";
                }
                else
                {
                    try { Platform.RecycleBin.Send(target); }
                    catch (IOException) { throw new ActionException(L.T("Impossibile sostituire il plugin: qualche suo file è in uso. Chiudi i programmi che lo usano e riprova.")); }
                }
            }
            Directory.Move(tmp, target);
            Log.Info($"Plugin {pkg.Id} {(old is null ? "installed" : "updated")} from {path} into {target}");
        }
        finally
        {
            if (Directory.Exists(tmp)) try { Directory.Delete(tmp, true); } catch { }
            _servicesGate.Release();
        }
        Reload();
        return pkg.Id;
    }

    /// <summary>Moves the plugin folder to the Recycle Bin and deletes its settings and secrets.</summary>
    public async Task UninstallAsync(string pluginId)
    {
        var p = Find(pluginId) ?? throw new ActionException(L.F("Plugin «{0}» non installato", pluginId));
        await _servicesGate.WaitAsync();
        try
        {
            await StopServiceAsync(p.Id);
            try { Platform.RecycleBin.Send(p.Dir); }
            catch (IOException) { throw new ActionException(L.T("Impossibile disinstallare il plugin: qualche suo file è in uso. Chiudi i programmi che lo usano e riprova.")); }
        }
        finally { _servicesGate.Release(); }
        foreach (var f in SettingDefs(p).Where(f => J.Bool(f["secret"]) == true))
            _secrets.Delete(SecretName(p.Id, J.Str(f["id"])!));
        _config.UpdateSettings(s => (s["plugins"] as JsonObject)?.Remove(p.Id));
        _config.Flush();
        Log.Info($"Plugin {p.Id} uninstalled (folder moved to the Recycle Bin)");
        Reload();
    }

    /// <summary>A disabled plugin stays installed but its actions, sources and service don't run.</summary>
    public void SetEnabled(string pluginId, bool enabled)
    {
        var p = Find(pluginId) ?? throw new ActionException(L.F("Plugin «{0}» non installato", pluginId));
        _config.UpdateSettings(s =>
        {
            var all = s["plugins"] as JsonObject ?? new JsonObject();
            var mine = all[p.Id] as JsonObject ?? new JsonObject();
            if (enabled) mine.Remove("enabled");
            else mine["enabled"] = false;
            all[p.Id] = mine;
            s["plugins"] = all;
        });
        _config.Flush();
        Log.Info($"Plugin {p.Id} {(enabled ? "enabled" : "disabled")}");
        Reload();
    }

    /// <summary>Starts a stopped or failed plugin service again (editor button).</summary>
    public void RestartService(string pluginId)
    {
        PluginService? svc;
        lock (_gate) _services.TryGetValue(pluginId, out svc);
        if (svc is null) throw new ActionException(L.F("Plugin «{0}» non installato", pluginId));
        svc.Restart();
    }

    // ---- Settings -----------------------------------------------------------------------------

    private static IEnumerable<JsonObject> SettingDefs(Plugin p) =>
        (p.Manifest["settings"] as JsonArray ?? []).OfType<JsonObject>().Where(f => !string.IsNullOrEmpty(J.Str(f["id"])));

    private static string SecretName(string pluginId, string field) => $"__plugin.{pluginId}.{field}";

    /// <summary>Current settings of a plugin (saved values, otherwise the defaults; secrets decrypted).</summary>
    private JsonObject SettingsValues(Plugin p)
    {
        var saved = (_config.SettingsSnapshot()["plugins"] as JsonObject)?[p.Id]?["settings"] as JsonObject;
        var o = new JsonObject();
        foreach (var f in SettingDefs(p))
        {
            var id = J.Str(f["id"])!;
            if (J.Bool(f["secret"]) == true)
                o[id] = _secrets.Get(SecretName(p.Id, id)) is { } secret ? secret : f["default"]?.DeepClone();
            else
                o[id] = (saved?[id] ?? f["default"])?.DeepClone();
        }
        return o;
    }

    /// <summary>
    /// Saves settings typed in the editor. Only declared fields are kept. For secret fields an empty
    /// value or a missing key keeps the saved secret and null deletes it.
    /// </summary>
    public void SaveSettings(string pluginId, JsonObject values)
    {
        Plugin? p;
        PluginService? svc;
        lock (_gate)
        {
            _plugins.TryGetValue(pluginId, out p);
            _services.TryGetValue(pluginId, out svc);
        }
        if (p is null) throw new ActionException(L.F("Plugin «{0}» non installato", pluginId));
        var plain = new JsonObject();
        foreach (var f in SettingDefs(p))
        {
            var id = J.Str(f["id"])!;
            if (J.Bool(f["secret"]) == true)
            {
                if (!values.ContainsKey(id)) continue;
                if (values[id] is null) _secrets.Delete(SecretName(p.Id, id));
                else if (J.Str(values[id]) is { Length: > 0 } secret) _secrets.Set(SecretName(p.Id, id), secret);
            }
            else if (values.TryGetPropertyValue(id, out var v) && v is not null) plain[id] = v.DeepClone();
        }
        _config.UpdateSettings(s =>
        {
            var all = s["plugins"] as JsonObject ?? new JsonObject();
            var mine = all[p.Id] as JsonObject ?? new JsonObject();
            mine["settings"] = plain;
            all[p.Id] = mine;
            s["plugins"] = all;
        });
        _config.Flush();
        svc?.SendSettings(SettingsValues(p));
        Reloaded?.Invoke();
    }

    /// <summary>What the webapp needs to build the editor UI.</summary>
    public JsonObject Describe()
    {
        lock (_gate)
        {
            var list = new JsonArray();
            foreach (var p in _plugins.Values.OrderBy(p => J.Str(p.Manifest["name"]) ?? p.Id))
            {
                var m = p.Manifest;
                list.Add(new JsonObject
                {
                    ["id"] = p.Id,
                    ["name"] = J.Str(m["name"]) ?? p.Id,
                    ["version"] = J.Str(m["version"]),
                    ["author"] = J.Str(m["author"]),
                    ["description"] = J.Str(m["description"]),
                    ["enabled"] = IsEnabled(p.Id),
                    ["hasService"] = m["service"] is JsonObject,
                    ["service"] = _services.TryGetValue(p.Id, out var svc)
                        ? new JsonObject { ["status"] = svc.Status.ToString().ToLowerInvariant(), ["error"] = svc.LastError }
                        : null,
                    ["settings"] = DescribeSettings(p),
                    ["actions"] = new JsonArray((m["actions"] as JsonArray ?? []).OfType<JsonObject>().Select(a => (JsonNode)new JsonObject
                    {
                        ["id"] = J.Str(a["id"]),
                        ["name"] = J.Str(a["name"]) ?? J.Str(a["id"]),
                        ["description"] = J.Str(a["description"]),
                        ["fields"] = a["fields"]?.DeepClone() ?? new JsonArray(),
                    }).ToArray()),
                    ["sources"] = new JsonArray((m["sources"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = J.Str(s["id"]),
                        ["name"] = J.Str(s["name"]) ?? J.Str(s["id"]),
                        ["description"] = J.Str(s["description"]),
                    }).ToArray()),
                });
            }
            return new JsonObject
            {
                ["plugins"] = list,
                ["errors"] = new JsonArray(_errors.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()),
            };
        }
    }

    /// <summary>Setting fields for the editor: plain values included, secrets only as "isSet".</summary>
    private JsonArray DescribeSettings(Plugin p)
    {
        var saved = (_config.SettingsSnapshot()["plugins"] as JsonObject)?[p.Id]?["settings"] as JsonObject;
        var list = new JsonArray();
        foreach (var f in SettingDefs(p))
        {
            var d = (JsonObject)f.DeepClone();
            var id = J.Str(f["id"])!;
            if (J.Bool(f["secret"]) == true)
            {
                d.Remove("default");
                d["isSet"] = _secrets.Has(SecretName(p.Id, id));
            }
            else d["value"] = (saved?[id] ?? f["default"])?.DeepClone();
            list.Add(d);
        }
        return list;
    }

    private (Plugin, JsonObject) Lookup(string pluginId, string kind, string itemId)
    {
        lock (_gate)
        {
            if (!_plugins.TryGetValue(pluginId, out var p)) throw new ActionException(L.F("Plugin «{0}» non installato", pluginId));
            if (!IsEnabled(p.Id)) throw new ActionException(L.F("Il plugin «{0}» è disattivato", J.Str(p.Manifest["name"]) ?? p.Id));
            var item = (p.Manifest[kind] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(a => J.Str(a["id"]) == itemId)
                       ?? throw new ActionException(L.F("Il plugin «{0}» non ha «{1}»", pluginId, itemId));
            return (p, item);
        }
    }

    // ---- Actions ------------------------------------------------------------------------------

    public async Task RunActionAsync(string pluginId, string actionId, JsonObject? fields)
    {
        var (plugin, action) = Lookup(pluginId, "actions", actionId);
        if (action["run"] is not JsonObject && ServiceOf(plugin.Id) is { } service)
        {
            var waitResult = J.Bool(action["wait"]) ?? false;
            var limit = Math.Clamp(J.Int(action["timeoutSec"]) ?? 30, 1, 600);
            await service.RunActionAsync(actionId, FieldNodes(action, fields), waitResult, limit);
            return;
        }
        var values = FieldValues(action, fields);
        var run = action["run"] as JsonObject ?? throw new ActionException(L.T("Azione del plugin senza «run»"));
        var wait = J.Bool(run["wait"]) ?? false;
        var timeout = Math.Clamp(J.Int(run["timeoutSec"]) ?? 30, 1, 600);
        var psi = BuildProcess(plugin, run, values, capture: wait);

        Process? p;
        try { p = Process.Start(psi); }
        catch (Win32Exception ex) { throw new ActionException(L.F("Plugin: impossibile avviare «{0}»: {1}", psi.FileName, ex.Message)); }
        if (p is null) return;
        using (p)
        {
            if (!wait) return;
            var stderr = p.StandardError.ReadToEndAsync();
            var stdout = p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                throw new ActionException(L.F("Plugin: «{0}» non ha terminato entro {1} s", actionId, timeout));
            }
            if (p.ExitCode != 0)
            {
                var err = (await stderr).Trim();
                if (err.Length == 0) err = (await stdout).Trim();
                var line = err.Split('\n').FirstOrDefault()?.Trim();
                throw new ActionException(string.IsNullOrEmpty(line) ? L.F("Plugin: codice di uscita {0}", p.ExitCode) : $"Plugin: {line}");
            }
        }
    }

    private PluginService? ServiceOf(string pluginId)
    {
        lock (_gate) return _services.GetValueOrDefault(pluginId);
    }

    /// <summary>Field values as JSON (numbers and booleans keep their type), for plugin services.</summary>
    private static JsonObject FieldNodes(JsonObject item, JsonObject? given)
    {
        var o = new JsonObject();
        foreach (var f in (item["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = J.Str(f["id"]);
            if (string.IsNullOrEmpty(id)) continue;
            o[id] = (given?[id] ?? f["default"])?.DeepClone();
        }
        return o;
    }

    private static Dictionary<string, string> FieldValues(JsonObject item, JsonObject? given)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in (item["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = J.Str(f["id"]);
            if (string.IsNullOrEmpty(id)) continue;
            var node = given?[id] ?? f["default"];
            values[id] = node switch
            {
                null => "",
                JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
                JsonValue v when v.TryGetValue<double>(out var d) => d.ToString(CultureInfo.InvariantCulture),
                JsonValue v when v.TryGetValue<string>(out var s) => s,
                _ => node.ToJsonString(),
            };
        }
        return values;
    }

    [GeneratedRegex(@"\{([A-Za-z0-9_.-]+)\}")]
    private static partial Regex Placeholder();

    private ProcessStartInfo BuildProcess(Plugin plugin, JsonObject run, Dictionary<string, string> values, bool capture)
    {
        string Sub(string s) => Placeholder().Replace(s, m =>
            m.Groups[1].Value switch
            {
                "pluginDir" => plugin.Dir,
                var k when values.TryGetValue(k, out var v) => v,
                _ => m.Value,
            });

        var file = J.Str(run["file"]) ?? throw new ActionException(L.T("Plugin: «run.file» mancante"));
        file = Environment.ExpandEnvironmentVariables(Sub(file));
        var local = Path.Combine(plugin.Dir, file);
        if (!Path.IsPathRooted(file) && File.Exists(local)) file = local;

        var hidden = J.Bool(run["hidden"]) ?? true;
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = hidden,
            WorkingDirectory = plugin.Dir,
            RedirectStandardOutput = capture,
            RedirectStandardError = capture,
        };
        if (capture)
        {
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
        }
        foreach (var a in (run["args"] as JsonArray ?? []))
            if (J.Str(a) is { } arg) psi.ArgumentList.Add(Sub(arg));
        psi.Environment["PADNOOK_PLUGIN_DIR"] = plugin.Dir;
        psi.Environment["PADNOOK_VERSION"] = Program.Version;
        foreach (var (k, v) in values)
        {
            var id = k.ToUpperInvariant().Replace('-', '_').Replace('.', '_');
            psi.Environment[$"PADNOOK_{id}"] = v;
        }
        return psi;
    }

    // ---- Live sources -------------------------------------------------------------------------

    private async Task SourceLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { return; }
            foreach (var src in _live.Referenced.Where(s => s.StartsWith("plugin:", StringComparison.Ordinal)))
            {
                var parts = src[7..].Split('/', 2);
                if (parts.Length != 2) continue;
                Plugin plugin;
                JsonObject source;
                try { (plugin, source) = Lookup(parts[0], "sources", parts[1]); }
                catch (ActionException ex)
                {
                    _live.Publish(src, LiveService.V("—", sub: ex.Message));
                    continue;
                }
                if (source["run"] is not JsonObject && ServiceOf(plugin.Id) is not null) continue; // updated by the service
                var interval = Math.Clamp(J.Num(source["intervalSec"]) ?? 10, 1, 86400);
                lock (_gate)
                {
                    if (_running.Contains(src)) continue;
                    if (_lastRun.TryGetValue(src, out var last) && (DateTime.UtcNow - last).TotalSeconds < interval) continue;
                    _lastRun[src] = DateTime.UtcNow;
                    _running.Add(src);
                }
                _ = Task.Run(async () =>
                {
                    try { _live.Publish(src, await RunSourceAsync(plugin, source)); }
                    catch (Exception ex) { _live.Publish(src, LiveService.V(L.T("Errore"), sub: ex.Message)); }
                    finally { lock (_gate) _running.Remove(src); }
                });
            }
        }
    }

    private async Task<JsonObject> RunSourceAsync(Plugin plugin, JsonObject source)
    {
        var run = source["run"] as JsonObject ?? throw new InvalidDataException(L.T("sorgente senza «run»"));
        var psi = BuildProcess(plugin, run, new(), capture: true);
        psi.CreateNoWindow = true;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("processo non avviato"));
        var stdout = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(J.Int(run["timeoutSec"]) ?? 15, 1, 120)));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException(L.T("tempo scaduto"));
        }
        return ParseOutput((await stdout).Trim());
    }

    /// <summary>Output: a JSON object {text, value, state, sub, icon} or plain text (first line).</summary>
    public static JsonObject ParseOutput(string output)
    {
        if (output.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(output) is JsonObject o) return Normalize(o);
            }
            catch { /* fall back to plain text */ }
        }
        var line = output.Split('\n').FirstOrDefault()?.Trim() ?? "";
        if (line.Length > 200) line = line[..200];
        var res = new JsonObject { ["text"] = line };
        if (double.TryParse(line.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) res["value"] = num;
        return res;
    }

    /// <summary>Keeps the value fields of a source update: text, value, state, sub, icon.</summary>
    public static JsonObject Normalize(JsonObject o)
    {
        var v = new JsonObject { ["text"] = J.Str(o["text"]) ?? o["value"]?.ToJsonString() ?? "" };
        if (J.Num(o["value"]) is { } n) v["value"] = n;
        if (J.Bool(o["state"]) is { } b) v["state"] = b;
        if (J.Str(o["sub"]) is { } s) v["sub"] = s;
        if (J.Str(o["icon"]) is { } i) v["icon"] = i;
        return v;
    }

    public void Dispose()
    {
        _cts.Cancel();
        // Polite stop ("bye", up to 3 s); the job object kills whatever is left when it closes.
        try { Task.WhenAll(ServicesSnapshot().Select(s => s.Service.StopAsync())).Wait(TimeSpan.FromSeconds(4)); }
        catch (Exception ex) { Log.Error("Plugin services stop failed", ex); }
        _job.Dispose();
    }
}
