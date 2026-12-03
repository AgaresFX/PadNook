namespace PadNook.Platform;

/// <summary>
/// Signals when the frontmost app changes. PadNook.app reports each activation (NSWorkspace), so the
/// change is seen at once; on its own the server falls back to polling (Active = false).
/// </summary>
internal sealed class ForegroundWatcher : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public bool Active { get; }

    public ForegroundWatcher()
    {
        Active = MacHost.Attached;
        MacHost.FrontChanged += Signal;
    }

    private void Signal()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    public Task<bool> WaitAsync(int timeoutMs, CancellationToken ct) => _signal.WaitAsync(Active ? timeoutMs : Math.Max(timeoutMs, 250), ct);

    public void Dispose()
    {
        MacHost.FrontChanged -= Signal;
        _signal.Dispose();
    }
}
