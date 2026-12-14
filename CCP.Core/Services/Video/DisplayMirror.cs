using System;
using Serilog;
namespace ConditioningControlPanel.Services;
// WPF Services/Video/ScreenMirrorService.cs:37-137. The head supplies OS topology calls.
public interface IDisplayTopology {
    int ActiveScreenCount { get; }
    int Apply(bool clone);
}
public sealed class DisplayMirror(IDisplayTopology topology) : IDisposable {
    private bool _disposed;
    public bool IsMirroring { get; private set; }
    // Windows' clone topology is only asked for with exactly two active screens. On three or more it clones a subset
    // and drops or blanks the rest (preview bug 54: the middle of three monitors showed a DisplayPort error while the
    // other two were cloned), so there the video fills only the player's own screen and the topology is never touched.
    public const int MaxCloneScreens = 2;
    public bool EnableMirror() {
        if (IsMirroring) return true;
        try {
            var screens = topology.ActiveScreenCount;
            if (screens < 2) return false;
            if (screens > MaxCloneScreens) { Log.Information("Display clone skipped: {Screens} active screens, clone is only used with two", screens); return false; }
            var result = topology.Apply(true);
            if (result != 0) { Log.Warning("Display clone refused on {Screens} screens (code {Code})", screens, result); return false; }
            Log.Information("Display clone applied on {Screens} screens", screens);
            return IsMirroring = true;
        }
        catch (Exception ex) { Log.Warning(ex, "Display clone failed"); return false; }
    }
    public bool DisableMirror() {
        if (!IsMirroring) return true;
        try {
            var result = topology.Apply(false);
            if (result != 0) { Log.Warning("Display extend restore refused (code {Code})", result); return false; }
            Log.Information("Display extend restored");
            IsMirroring = false;
            return true;
        }
        catch (Exception ex) { Log.Warning(ex, "Display restore failed"); return false; }
    }
    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        DisableMirror();
    }
}
