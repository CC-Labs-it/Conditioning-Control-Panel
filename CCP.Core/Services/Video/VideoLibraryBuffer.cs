using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Services;

/// <summary>One local library snapshot ahead of a deal. Accessed by the UI thread.
/// Only the worker scans the filesystem. Cold requests are resumed through the head's
/// dispatcher, while a rapid second deal can reuse a previous nonempty snapshot.</summary>
internal sealed class VideoLibraryBuffer
{
    internal sealed record Snapshot(int Enabled, IReadOnlyList<string> Clips);
    private Task<Snapshot>? _scan;
    private Snapshot? _last;
    private Action? _waiting;

    public void Warm(Func<Snapshot> scan)
    {
        _scan ??= Task.Run(() =>
        {
            try { return scan(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "Video library scan failed");
                return new Snapshot(0, Array.Empty<string>());
            }
        });
    }

    public void Clear()
    {
        _last = null;
        _scan = null;
        // Pending requests remain valid across an asset refresh. The next warm
        // must observe the new library before allowing them to pick.
        var resume = _waiting;
        _waiting = null;
        if (resume != null) CoreDispatch.Post(resume);
    }

    public bool HasPending => _waiting != null;

    public void CancelPending() => _waiting = null;

    public bool WaitIfCold(Action resume)
    {
        if (_last != null || _scan == null || _scan.IsCompletedSuccessfully) return false;
        if (_waiting == null)
        {
            _waiting = resume;
            _ = ResumeAsync(_scan);
        }
        return true;
    }

    private async Task ResumeAsync(Task<Snapshot> scan)
    {
        await scan.ConfigureAwait(false);
        CoreDispatch.Post(() =>
        {
            if (!ReferenceEquals(scan, _scan)) return;
            var resume = _waiting;
            _waiting = null;
            resume?.Invoke();
        });
    }

    public Snapshot? Take()
    {
        if (_scan is not { IsCompletedSuccessfully: true }) return _last;
        var ready = _scan.Result;
        _scan = null;
        _last = ready.Clips.Count == 0 ? null : ready;
        return ready;
    }
}
