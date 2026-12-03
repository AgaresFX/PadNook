using System.Text.Json;
using System.Text.Json.Nodes;
using PadNook.Core;

namespace PadNook.Platform;

/// <summary>
/// Link with the menu bar app (PadNook.app) that starts this server: one JSON object per line on
/// stdout (events for the app) and on stdin (commands from the app). The app watches the frontmost
/// application with NSWorkspace, which a process without an AppKit run loop cannot do reliably.
/// </summary>
internal static class MacHost
{
    private static readonly object WriteGate = new();
    private static volatile FrontInfo? _front;

    public sealed record FrontInfo(int Pid, string Path, string Name);

    /// <summary>True when started by PadNook.app (stdin is the app's pipe).</summary>
    public static bool Attached { get; private set; }

    /// <summary>Frontmost app as reported by PadNook.app (null when running on its own).</summary>
    public static FrontInfo? Front => _front;

    public static event Action? FrontChanged;
    public static event Action? QuitRequested;
    public static event Action<string>? Command;

    public static void Start()
    {
        Attached = Environment.GetEnvironmentVariable("PADNOOK_SHELL") == "1";
        if (!Attached) return;
        new Thread(ReadLoop) { IsBackground = true, Name = "MacHostStdin" }.Start();
    }

    private static void ReadLoop()
    {
        try
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                JsonObject? msg;
                try { msg = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { continue; }
                if (msg is null) continue;
                switch (J.Str(msg["cmd"]))
                {
                    case "front":
                        var path = J.Str(msg["path"]) ?? "";
                        _front = new FrontInfo(J.Int(msg["pid"]) ?? 0, path,
                            path.Length > 0 ? Mac.AppNameOf(path.EndsWith(".app", StringComparison.Ordinal) ? path + "/" : path) : (J.Str(msg["name"]) ?? "").ToLowerInvariant());
                        FrontChanged?.Invoke();
                        break;
                    case "quit":
                        QuitRequested?.Invoke();
                        return;
                    case { } other:
                        Command?.Invoke(other);
                        break;
                }
            }
        }
        catch (Exception ex) { Log.Error("Shell link failed", ex); }
        // The app closed the pipe: it is gone, so this server stops too.
        QuitRequested?.Invoke();
    }

    /// <summary>Sends an event to PadNook.app.</summary>
    public static void Notify(string ev, JsonObject? data = null)
    {
        if (!Attached) return;
        var o = data ?? new JsonObject();
        o["ev"] = ev;
        lock (WriteGate)
        {
            try
            {
                Console.Out.WriteLine(o.ToJsonString());
                Console.Out.Flush();
            }
            catch { /* app gone */ }
        }
    }
}
