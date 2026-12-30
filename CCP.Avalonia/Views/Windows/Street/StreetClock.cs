using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// One clock for one street surface: its idle motion at 30 frames a second, its tweens at 60. With motion off, or
/// with Gentle Visuals on, every tween lands on its last frame at once, so a scene still ends in the right state.
/// Leaving a scene cancels what it was waiting for.
/// </summary>
internal sealed class StreetClock : IDisposable
{
    internal static bool? CalmForTests;
    internal static bool ByHandForTests;
    internal static bool Calm => CalmForTests ?? !DiscoveryMotion.Allowed;

    private sealed class Run(double ms, Action<double>? step, TaskCompletionSource done)
    {
        internal double Elapsed;
        internal readonly double Ms = ms;
        internal readonly Action<double>? Step = step;
        internal readonly TaskCompletionSource Done = done;
    }

    private readonly FrameClock _idle, _hot;
    private readonly Stopwatch _time = Stopwatch.StartNew();
    private readonly List<Run> _runs = new();
    private double _last;
    private bool _open;

    /// <summary>Raised on every drawn frame with the time since the last one.</summary>
    internal event Action<double>? Frame;
    internal double Now { get; private set; }

    internal StreetClock(Visual owner)
    {
        _idle = new FrameClock(owner) { Interval = TimeSpan.FromSeconds(1d / 30), PauseWhenInactive = true, PauseForGame = true };
        _hot = new FrameClock(owner) { Interval = TimeSpan.FromSeconds(1d / 60) };
        _idle.Tick += (_, _) => { if (!_hot.IsEnabled) Step(); };
        _hot.Tick += (_, _) => Step();
    }

    internal void Open()
    {
        if (_open) return;
        _open = true;
        AmbientFxCanvas.Env.MotionGateChanged += Gate;
        Gate();
    }

    /// <summary>Stops the surface and everything it was waiting for.</summary>
    public void Dispose()
    {
        Cancel();
        if (!_open) return;
        _open = false;
        AmbientFxCanvas.Env.MotionGateChanged -= Gate;
        _idle.Stop();
        _hot.Stop();
    }

    private void Gate()
    {
        if (!Calm) { _last = _time.Elapsed.TotalSeconds; _idle.Start(); return; }
        _idle.Stop();
        foreach (var run in _runs.ToArray()) run.Elapsed = run.Ms;
        Step();
    }

    /// <summary>Keep drawing at full rate for a while (sparks, a swinging cable).</summary>
    internal void Warm(double ms) { if (!Calm) _ = Wait(ms); }

    internal void Cancel()
    {
        var runs = _runs.ToArray();
        _runs.Clear();
        _hot.Stop();
        foreach (var run in runs) run.Done.TrySetCanceled();
    }

    private void Step()
    {
        if (ByHandForTests) return;
        double at = _time.Elapsed.TotalSeconds, dt = Math.Clamp(at - _last, 0, .05);
        _last = at;
        Advance(dt);
    }

    /// <summary>One frame by hand (also how tests move time).</summary>
    internal void Advance(double dt)
    {
        Now += dt;
        foreach (var run in _runs.ToArray())
        {
            run.Elapsed += dt * 1000;
            double p = Math.Clamp(run.Elapsed / run.Ms, 0, 1);
            run.Step?.Invoke(p);
            if (p < 1 || !_runs.Remove(run)) continue;
            run.Done.TrySetResult();
        }
        if (_runs.Count == 0) _hot.Stop();
        Frame?.Invoke(dt);
    }

    internal Task Tween(double ms, Func<double, double> ease, Action<double> step)
    {
        if (Calm || !_open)
        {
            step(ease(1));
            Frame?.Invoke(0);
            return Task.CompletedTask;
        }
        step(ease(0));
        return Add(ms, p => step(ease(p)));
    }

    internal Task Wait(double ms) => Calm || !_open ? Task.CompletedTask : Add(ms, null);

    private Task Add(double ms, Action<double>? step)
    {
        var done = new TaskCompletionSource();
        _runs.Add(new Run(ms, step, done));
        if (!_hot.IsEnabled) { _last = _time.Elapsed.TotalSeconds; _hot.Start(); }
        return done.Task;
    }

    /// <summary>Plays a scene. Leaving it early is normal and quiet.</summary>
    internal static async void Play(Func<Task> scene)
    {
        try { await scene(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warning(ex, "A tutorial animation stopped early"); }
    }
}

/// <summary>The house curves of docs/JUICE-PLAYBOOK.md.</summary>
internal static class Ease
{
    internal static double Line(double t) => t;
    internal static double Out(double t) => 1 - Math.Pow(1 - t, 3);
    internal static double In(double t) => t * t;
    internal static double Both(double t) => t * t * (3 - 2 * t);
    internal static double Thud(double t) => 1 + 2.9 * Math.Pow(t - 1, 3) + 1.9 * Math.Pow(t - 1, 2);
    internal static double Mix(double a, double b, double t) => a + (b - a) * t;
    /// <summary>A squash that settles, for something that was just hit.</summary>
    internal static double Settle(double t) => t >= 1 ? 0 : Math.Exp(-4.6 * t) * Math.Cos(t * 15);
    /// <summary>Follows a target the same way at any frame rate.</summary>
    internal static double Chase(double from, double to, double speed, double dt) => Mix(from, to, 1 - Math.Exp(-speed * dt));
}
