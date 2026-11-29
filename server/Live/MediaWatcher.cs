using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PadNook.Core;
using Windows.Media.Control;

namespace PadNook.Live;

/// <summary>
/// What is playing on the PC (Spotify, a browser tab, Apple Music, VLC…), from Windows' media controls:
/// live source "media" = { text: title, sub: artist, state: playing, app, image: cover URL }.
/// Works with any player that shows up in Windows' volume flyout, without accounts or APIs.
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    private readonly LiveService _live;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private GlobalSystemMediaTransportControlsSession? _session;
    private readonly object _gate = new();
    private byte[]? _cover;
    private string _coverType = "image/jpeg";
    private string _coverHash = "";
    private int _pending;

    public MediaWatcher(LiveService live) => _live = live;

    public async Task StartAsync()
    {
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _mgr.CurrentSessionChanged += (_, _) => Attach();
            Attach();
        }
        catch (Exception ex)
        {
            Log.Error("Media controls unavailable", ex);
            _live.Publish("media", Nothing());
        }
    }

    /// <summary>Current cover by its hash (the URL changes with the cover, so it can be cached).</summary>
    public (byte[] Data, string Type)? Cover(string hash)
    {
        lock (_gate) return _cover is not null && hash == _coverHash ? (_cover, _coverType) : null;
    }

    private void Attach()
    {
        lock (_gate)
        {
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnChanged;
                _session.PlaybackInfoChanged -= OnChanged;
            }
            _session = _mgr?.GetCurrentSession();
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnChanged;
                _session.PlaybackInfoChanged += OnChanged;
            }
        }
        Schedule();
    }

    private void OnChanged(GlobalSystemMediaTransportControlsSession s, object args) => Schedule();

    /// <summary>Players fire bursts of events (title, artist, cover…): refresh once after they settle.</summary>
    private void Schedule()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(150);
            Interlocked.Exchange(ref _pending, 0);
            await RefreshAsync();
        });
    }

    private static JsonObject Nothing() => LiveService.V("—", sub: L.T("niente in riproduzione"), state: false);

    private async Task RefreshAsync()
    {
        await _refresh.WaitAsync();
        try
        {
            GlobalSystemMediaTransportControlsSession? s;
            lock (_gate) s = _session;
            if (s is null)
            {
                _live.Publish("media", Nothing());
                return;
            }
            var props = await s.TryGetMediaPropertiesAsync();
            var info = s.GetPlaybackInfo();
            var playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var title = props?.Title?.Trim() ?? "";
            var artist = (props?.Artist ?? props?.AlbumArtist ?? "").Trim();

            string? image = null;
            if (props?.Thumbnail is { } thumb)
            {
                try
                {
                    using var stream = await thumb.OpenReadAsync();
                    using var input = stream.AsStreamForRead();
                    using var ms = new MemoryStream();
                    await input.CopyToAsync(ms);
                    var bytes = ms.ToArray();
                    if (bytes.Length > 0 && bytes.Length < 4 * 1024 * 1024)
                    {
                        var hash = Convert.ToHexString(SHA1.HashData(bytes))[..16].ToLowerInvariant();
                        lock (_gate)
                        {
                            _cover = bytes;
                            _coverHash = hash;
                            _coverType = string.IsNullOrEmpty(stream.ContentType) ? "image/jpeg" : stream.ContentType;
                        }
                        image = $"/media/cover/{hash}";
                    }
                }
                catch (Exception ex) { Log.Info($"Media cover unreadable: {ex.Message}"); }
            }

            var app = AppName(s.SourceAppUserModelId);
            var v = title.Length == 0 ? Nothing() : LiveService.V(title, sub: artist.Length > 0 ? artist : app, state: playing);
            v["app"] = app;
            if (image is not null) v["image"] = image;
            _live.Publish("media", v);
        }
        catch (Exception ex)
        {
            Log.Info($"Media refresh failed: {ex.Message}");
        }
        finally { _refresh.Release(); }
    }

    /// <summary>"Spotify.exe" -> "Spotify"; Store apps "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic" -> "ZuneMusic".</summary>
    private static string AppName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "";
        var s = aumid.Split('!')[^1];
        s = Path.GetFileNameWithoutExtension(s);
        var dot = s.LastIndexOf('.');
        return dot >= 0 && dot < s.Length - 1 ? s[(dot + 1)..] : s;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_session is null) return;
            _session.MediaPropertiesChanged -= OnChanged;
            _session.PlaybackInfoChanged -= OnChanged;
            _session = null;
        }
    }
}
