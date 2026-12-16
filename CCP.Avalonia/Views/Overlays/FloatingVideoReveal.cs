using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>A floating LibVLC window has no pixels, input region or sound until reveal,
/// permitted by a copied frame or the playing timeout.</summary>
internal sealed class FloatingVideoReveal
{
    private readonly Window _window;
    private readonly Action<bool>? _holdAudio;
    private bool _presented, _closed;
    private readonly bool _animate;
    private BeatLoop? _loop;
    private Action? _revealed, _vanishDone;
    internal bool IsAnimating => _loop != null;
    internal Func<Window, PixelRect[]?, bool, bool> InputRegionWriter { get; set; } =
        (window, rects, sync) => X11Overlay.SetWindowInputRegion(window, rects, sync);
    private bool _inputRegionChanged;
    private double _width, _height;
    private Control? _frame;
    private Geometry? _previousClip;
    private RectangleGeometry? _clip;

    public FloatingVideoReveal(Window window, Action<bool>? holdAudio = null, bool animate = false)
    {
        _window = window;
        _animate = animate;
        _holdAudio = holdAudio;
        _holdAudio?.Invoke(true);
    }

    public void Present(Action? revealed = null)
    {
        if (_closed || _presented) return;
        _presented = true;
        if (_animate) BeginClip();
        _window.Show();
        if (!_closed) _holdAudio?.Invoke(false);
        if (_closed) return;
        if (_loop == null) revealed?.Invoke();
        else _revealed = revealed;
    }

    /// <summary>Clips the content from the centre at full motion; false (nothing changed) otherwise.</summary>
    private bool BeginClip()
    {
        if (AmbientFxCanvas.Env.Level != MotionLevel.Full || _window.Content is not Control frame
            || !double.IsFinite(_window.Width) || _window.Width <= 0
            || !double.IsFinite(_window.Height) || _window.Height <= 0) return false;
        _width = _window.Width;
        _height = _window.Height;
        _frame = frame;
        _previousClip = frame.Clip;
        _clip = new RectangleGeometry();
        frame.Clip = _clip;
        RevealAt(0);
        if (_clip == null) return false;
        // Shared frame beat; parked until Show. Start re-steps t = 0, already written above.
        // Keeps ticking during an external 3D game shell so floating videos always reveal and vanish cleanly.
        _loop = new BeatLoop(frame, t => { if (t > 0) RevealAt(t * 1000); }, pauseWhenInactive: false, runDuringExternalGame: true);
        _loop.Start();
        return true;
    }

    /// <summary>WPF FloatingVideoFrame.Vanish (FloatingInstances.cs:814): a shown window shrinks into its centre
    /// (180 ms ease-in) at full motion, silenced; <paramref name="done"/> runs once at the end, or at once without
    /// the animation. Cancel or Close drops it, so the owner must finish its own teardown then.</summary>
    public void Vanish(Action done)
    {
        _revealed = null;
        StopAnimation();
        var shown = _presented && !_closed && _window.IsVisible;
        _closed = true;
        _holdAudio?.Invoke(true);
        _vanishDone = done;
        if (!shown || !BeginClip()) FinishVanish();
    }

    // WPF FloatingSpawnLook: reveal the centre without resizing the window or its picture (and the vanish back into it).
    internal void RevealAt(double elapsedMs)
    {
        if (_clip == null || (_closed && _vanishDone == null)) return;
        var vanish = _vanishDone != null;
        var t = Math.Clamp(elapsedMs / (vanish ? 180 : 260), 0, 1);
        var scale = vanish ? 1 - t * t * t : 0.7 + 0.3 * (1 - Math.Pow(1 - t, 3));
        var width = _width * scale;
        var height = _height * scale;
        _clip.Rect = new Rect((_width - width) / 2, (_height - height) / 2, width, height);
        if (t >= 1) { if (vanish) FinishVanish(); else FinishReveal(); return; }
        // X11 and Win32 input regions are physical pixels; the clip is in DIPs. Before Show,
        // use the chosen screen's scale and synchronize the region before the window is mapped.
        var scaling = _window.IsVisible ? _window.RenderScaling
            : _window.Screens.ScreenFromPoint(_window.Position)?.Scaling ?? _window.RenderScaling;
        var rect = InputRect(_clip.Rect, scaling);
        _inputRegionChanged = true;
        try
        {
            if (!InputRegionWriter(_window, new[] { rect }, !_window.IsVisible)) { if (vanish) FinishVanish(); else FinishReveal(); }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "VideoService: floating input region failed");
            if (vanish) FinishVanish(); else FinishReveal();
        }
    }

    internal static PixelRect InputRect(Rect clip, double scaling)
    {
        if (!double.IsFinite(scaling) || scaling <= 0) scaling = 1;
        var left = (int)Math.Ceiling(clip.X * scaling);
        var top = (int)Math.Ceiling(clip.Y * scaling);
        var right = (int)Math.Floor(clip.Right * scaling);
        var bottom = (int)Math.Floor(clip.Bottom * scaling);
        return new PixelRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private void FinishReveal()
    {
        StopAnimation();
        var callback = _revealed;
        _revealed = null;
        if (!_closed) callback?.Invoke();
    }

    private void FinishVanish()
    {
        var done = _vanishDone;
        _vanishDone = null;
        StopAnimation();
        done?.Invoke();
    }

    private void StopAnimation()
    {
        _loop?.Stop();
        _loop = null;
        if (_inputRegionChanged)
        {
            _inputRegionChanged = false;
            try { InputRegionWriter(_window, null, false); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "VideoService: floating input restore failed"); }
        }
        if (_frame != null) _frame.Clip = _previousClip;
        _frame = null;
        _clip = null;
        _previousClip = null;
    }

    /// <summary>The clip ended: never present, keep the audio held; the overlay closes the window its own way.</summary>
    public void Cancel()
    {
        _closed = true;
        _revealed = null;
        _vanishDone = null;
        StopAnimation();
        _holdAudio?.Invoke(true);
    }

    public void Close()
    {
        _closed = true;
        _revealed = null;
        _vanishDone = null;
        StopAnimation();
        _holdAudio?.Invoke(true);
        _window.Close();
    }
}
