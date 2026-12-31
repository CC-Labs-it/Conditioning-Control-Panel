using System;
using ConditioningControlPanel.Services.Deeper;

namespace ConditioningControlPanel.Avalonia.Platform.Deeper;

/// <summary>WPF Services/Deeper/WebcamEnhancementEvents.cs: one adapter per engine bind, made by
/// <see cref="EnhancementHostService.WebcamProvider"/> and disposed by the host on unbind, so the long-lived
/// tracker is unhooked once the player stops. A process-wide adapter stayed subscribed to the tracker's gaze
/// for the rest of the run (and every later gaze listener check saw it).</summary>
internal sealed class TrackerEnhancementWebcam : IEnhancementWebcam, IDisposable
{
    private readonly WebcamTracker _tracker;
    private bool _disposed;

    public TrackerEnhancementWebcam(WebcamTracker tracker)
    {
        _tracker = tracker;
        _tracker.OnBlink += Blink;
        _tracker.OnMouthOpen += Mouth;
        _tracker.OnFaceLost += Lost;
        _tracker.OnFaceFound += Found;
        _tracker.OnGazeMove += Gaze;
    }

    public event Action? OnBlink, OnMouthOpen, OnFaceLost, OnFaceFound;
    public event Action<double, double>? OnGazeMove;

    private void Blink() => OnBlink?.Invoke();
    private void Mouth() => OnMouthOpen?.Invoke();
    private void Lost() => OnFaceLost?.Invoke();
    private void Found() => OnFaceFound?.Invoke();
    private void Gaze(global::Avalonia.Point p) => OnGazeMove?.Invoke(p.X, p.Y);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tracker.OnBlink -= Blink;
        _tracker.OnMouthOpen -= Mouth;
        _tracker.OnFaceLost -= Lost;
        _tracker.OnFaceFound -= Found;
        _tracker.OnGazeMove -= Gaze;
    }
}
