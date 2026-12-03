using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using PadNook.Actions;
using PadNook.Config;
using PadNook.Core;
using PadNook.Live;
using PadNook.Platform;
using PadNook.Plugins;
using PadNook.Security;
using PadNook.Web;

namespace PadNook;

/// <summary>
/// macOS entry point: the same services as the Windows build, without the tray. PadNook.app (the menu bar
/// app in mac-shell) starts this process and talks to it through stdin/stdout (Platform/MacHost.cs).
/// </summary>
internal static class Program
{
    public static string Version =>
        typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static int Main(string[] args)
    {
        Mac.EnsureLoaded();
        MacHost.Start();
        // Apps started from the Finder get a minimal PATH: add the usual Homebrew folders for plugins (node, python…).
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin:/usr/sbin:/sbin";
        foreach (var dir in new[] { "/usr/local/bin", "/opt/homebrew/bin" })
            if (!pathVar.Split(':').Contains(dir)) pathVar = dir + ":" + pathVar;
        Environment.SetEnvironmentVariable("PATH", pathVar);

        var paths = new AppPaths();
        Log.Init(paths.LogsDir);
        Log.Info($"PadNook {Version} (macOS) starting, data in {paths.Root}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);

        // One server per user: a lock file held while running.
        FileStream lockFile;
        try { lockFile = new FileStream(Path.Combine(paths.Root, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        {
            Log.Info("Another PadNook server is already running");
            MacHost.Notify("alreadyRunning");
            return 2;
        }

        using var config = new ConfigStore(paths);
        config.Load();
        L.Init(config.SettingsSnapshot()["language"]?.ToString());
        using var security = new SecurityStore(paths);
        security.Load();
        var pairing = new PairingService();
        WsHub? hubRef = null;
        using var live = new LiveService(paths, config, () => hubRef?.OnlineCount > 0);
        var secrets = new SecretStore(config);
        using var obs = new ObsClient(config, live, secrets);
        var templating = new Templating(live.State, secrets, config);
        var http = new HttpEngine(templating);
        using var twitch = new TwitchService(config, secrets, live);
        using var slobs = new SlobsClient(config, secrets, live);
        using var streamlabs = new StreamlabsSocket(config, secrets, live);
        using var lightroom = new LightroomClient(live);
        using var discord = new DiscordClient(config, secrets, live);
        using var httpPoller = new HttpPoller(config, live, http);
        SoundBoard.Init(config);
        using var plugins = new PluginHost(paths, live, config, secrets);
        using var toggles = new ToggleStore(paths);
        var conditions = new Conditions(live, toggles);
        var executor = new ActionExecutor(ActionCatalog.CreateBuiltins(live.State, obs, plugins, http, httpPoller, twitch, templating, slobs, streamlabs, lightroom, discord, conditions));
        using var automations = new AutomationEngine(config, conditions, executor, live.State);
        var hub = hubRef = new WsHub(config, security, pairing, executor, toggles);
        hub.AttachAutomations(automations);
        hub.AttachServices(live, obs, plugins, secrets, httpPoller, twitch, slobs, streamlabs, lightroom, discord);
        var eventRules = new EventRules(executor, hub.FlashAsync);
        twitch.EventSub.Event += ev => eventRules.Handle(ev, twitch.Rules);
        streamlabs.Event += ev => eventRules.Handle(ev, streamlabs.Rules);
        using var media = new MediaWatcher(live);
        live.Start();
        _ = media.StartAsync();
        automations.Start();
        obs.Start();
        httpPoller.Start();
        twitch.Start();
        slobs.Start();
        streamlabs.Start();
        lightroom.Start();
        discord.Start();

        var port = config.Port;
        if (config.IsFirstRun && !IsPortFree(port))
        {
            var free = Enumerable.Range(port + 1, 50).FirstOrDefault(IsPortFree);
            if (free != 0)
            {
                Log.Info($"Port {port} is busy, using {free}");
                port = free;
                config.UpdateSettings(s => s["port"] = free);
                config.Flush();
            }
        }

        var server = new WebServer(hub, security, new ImageStore(paths), port, media);
        string? startError = null;
        try { server.StartAsync().GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            startError = ex.InnerException?.Message ?? ex.Message;
            Log.Error("Server start failed", ex);
        }

        live.State.TimerFinished += (name, pc, _phone) =>
        {
            if (!pc) return;
            MacHost.Notify("timer", new JsonObject { ["title"] = LiveStateStore.TimerTitle(config.Snapshot().Profiles, name) });
        };

        // "Connect a device" window of PadNook.app: it asks for the code, the server owns it.
        void SendPairing(bool forceNew, bool paired = false)
        {
            var (code, expires) = pairing.GetTrayCode(forceNew);
            var urls = new JsonArray();
            foreach (var a in NetInfo.GetLanAddresses())
                urls.Add(new JsonObject { ["url"] = $"http://{a.Address}:{port}", ["name"] = a.InterfaceName });
            MacHost.Notify("pair", new JsonObject
            {
                ["urls"] = urls,
                ["code"] = code,
                ["expiresInSec"] = Math.Max(0, (int)(expires - DateTimeOffset.Now).TotalSeconds),
                ["paired"] = paired,
            });
        }
        MacHost.Command += cmd =>
        {
            if (cmd == "pair") SendPairing(false);
            else if (cmd == "pairNew") SendPairing(true);
            else if (cmd == "askAccessibility") Win32Input.AskTrust();
        };
        pairing.TrayCodeConsumed += () => SendPairing(true, paired: true);

        var lan = NetInfo.GetLanAddresses().FirstOrDefault()?.Address.ToString();
        MacHost.Notify("ready", new JsonObject
        {
            ["port"] = port,
            ["key"] = DesktopEditorAuth.Key,
            ["version"] = Version,
            ["lan"] = lan is null ? null : $"http://{lan}:{port}",
            ["data"] = paths.Root,
            ["firstRun"] = config.IsFirstRun,
            ["error"] = startError,
            ["accessibility"] = Win32Input.IsTrusted,
            ["english"] = L.English,
        });

        // Runs until PadNook.app asks to quit (or closes the pipe), or on SIGTERM / Ctrl+C.
        using var quit = new ManualResetEventSlim();
        MacHost.QuitRequested += quit.Set;
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; quit.Set(); });
        using var intr = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx => { ctx.Cancel = true; quit.Set(); });
        quit.Wait();

        Log.Info("PadNook stopping");
        SoundBoard.Shutdown();
        try { server.StopAsync().GetAwaiter().GetResult(); } catch { }
        Log.Info("PadNook stopped");
        lockFile.Dispose();
        return 0;
    }

    public static bool IsPortFree(int port)
    {
        try
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.IPv6Any, port);
            l.Server.DualMode = true;
            l.Start();
            l.Stop();
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }
}
