using PadNook.Core;
using PadNook.Platform;

namespace PadNook.Live;

/// <summary>
/// What is playing on the Mac, for the live source "media": macOS has no public "now playing" API for other
/// apps, so Spotify and Music are asked through AppleScript while they are running (macOS asks once for
/// the permission to control them).
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    private readonly LiveService _live;
    private readonly CancellationTokenSource _cts = new();
    private string _last = "";

    public MediaWatcher(LiveService live) => _live = live;

    public Task StartAsync()
    {
        _live.Publish("media", Nothing());
        _ = Task.Run(() => LoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <summary>Covers are web URLs on macOS (Spotify): nothing is served locally.</summary>
    public (byte[] Data, string Type)? Cover(string hash) => null;

    private static System.Text.Json.Nodes.JsonObject Nothing() => LiveService.V("—", sub: L.T("niente in riproduzione"), state: false);

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Refresh(); }
            catch (Exception ex) { Log.Error("Now playing failed", ex); }
            try { await Task.Delay(2000, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Refresh()
    {
        var running = WindowControl.RunningApps().Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        (string Title, string Artist, bool Playing, string App, string? Image)? found = null;
        foreach (var app in new[] { "spotify", "music" })
        {
            if (!running.Contains(app)) continue;
            var appName = app == "spotify" ? "Spotify" : "Music";
            var art = app == "spotify" ? " & \"\\n\" & (artwork url of current track)" : "";
            string output;
            try
            {
                output = Mac.AppleScript(
                    $"tell application \"{appName}\"\n" +
                    "if player state is stopped then return \"\"\n" +
                    $"return (player state as text) & \"\\n\" & (name of current track) & \"\\n\" & (artist of current track){art}\n" +
                    "end tell");
            }
            catch { continue; } // permission denied or nothing loaded
            var lines = output.Split('\n');
            if (lines.Length < 3) continue;
            var playing = lines[0].Trim() == "playing";
            var item = (lines[1].Trim(), lines[2].Trim(), playing, appName, lines.Length > 3 ? lines[3].Trim() : null);
            if (found is null || (playing && !found.Value.Playing)) found = item;
        }

        var key = found is { } f ? $"{f.Title}|{f.Artist}|{f.Playing}|{f.App}|{f.Image}" : "";
        if (key == _last) return;
        _last = key;
        if (found is not { } m || m.Title.Length == 0)
        {
            _live.Publish("media", Nothing());
            return;
        }
        var v = LiveService.V(m.Title, sub: m.Artist.Length > 0 ? m.Artist : m.App, state: m.Playing);
        v["app"] = m.App;
        if (!string.IsNullOrEmpty(m.Image) && m.Image.StartsWith("https://", StringComparison.Ordinal)) v["image"] = m.Image;
        _live.Publish("media", v);
    }

    public void Dispose() => _cts.Cancel();
}
