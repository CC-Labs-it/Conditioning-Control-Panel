// WPF Services/Possession/Scenes/TheCountScene.cs:21-76 (PossessionSceneBase helpers as in RailSweepScene).
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.Possession;
using ConditioningControlPanel.Services.Possession.Scenes;

namespace ConditioningControlPanel.Avalonia.Possession;

internal sealed class TheCountScene : IPossessionScene
{
    private static readonly List<TheCountScene> Live = new();
    private readonly List<(PossessionLease Lease, double Dx, double Dy, TimeSpan? Start)> _moves = new();
    private readonly List<IDisposable> _outlines = new();
    private (TextBlock Text, string Original, string Written)? _typo;
    private IFrameSource? _frames;
    private int _generation;
    public string Id => "scene_the_count";
    public PossessionRung MinRung => PossessionRung.Melt;
    public int Beats => 3;
    public bool IsRunning { get; private set; }

    public async Task RunAsync(PossessionContext ctx, IPossessionHost host, Func<PossessionRole, PossessionTarget?> pick, CancellationToken ct)
    {
        if (IsRunning || host is not IAvaloniaPossessionHost av) return;
        IsRunning = true;
        int generation = ++_generation;
        using var cancel = ct.Register(() =>
        {
            void Stop() { if (generation == _generation) _ = UndoAsync(TimeSpan.Zero); }
            if (Dispatcher.UIThread.CheckAccess()) Stop(); else Dispatcher.UIThread.Post(Stop);
        });
        try
        {
            var labels = new List<PossessionTarget>();
            for (int i = 0; i < 2; i++)
                if (pick(PossessionRole.Label) is { Visual: Control } t) labels.Add(t);
            var title = pick(PossessionRole.Title);
            var titleEl = title?.Visual as Control;
            if (labels.Count == 0 && titleEl == null) return;
            ctx.Name(Id, title?.DisplayName ?? (labels.Count > 0 ? labels[0].DisplayName : "the numbers"));
            double amp = ctx.Photosafe ? 0.5 : 1;
            _frames = av.PossessionFrames;
            Live.Add(this);
            _frames.Subscribe(OnFrame);

            // WPF :45-61: the readouts drift apart in opposite directions.
            int direction = ctx.Rng.Next(2) == 0 ? 1 : -1;
            foreach (var label in labels)
            {
                if (ct.IsCancellationRequested || generation != _generation) return;
                var el = (Control)label.Visual!;
                if (!el.IsEffectivelyVisible || PossessionTree.IsOffLimits(el)) continue;
                await ctx.Attribution.ChargeAsync(el, ct, 220).ConfigureAwait(true);
                if (ct.IsCancellationRequested || generation != _generation) return;
                _outlines.Add(ctx.Attribution.Possess(el));
                if (PossessionLease.Take(el) is { } lease)
                    _moves.Add((lease, 7 * amp * direction, 3 * amp * direction, null));
                direction = -direction;
                await Task.Delay(320, ct).ConfigureAwait(true);
            }

            // WPF :65-70: the heading above them mis-spells itself.
            if (titleEl != null && !PossessionTree.IsOffLimits(titleEl))
            {
                await ctx.Attribution.ChargeAsync(titleEl, ct, 260).ConfigureAwait(true);
                if (ct.IsCancellationRequested || generation != _generation) return;
                _outlines.Add(ctx.Attribution.Possess(titleEl));
                TypoInto(titleEl, ctx.Rng);
            }
            ctx.Attribution.EdgePulse(ctx.Photosafe ? 0.3 : 0.5);
            await Task.Delay(1600, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Serilog.Log.Warning("Possession scene {Id} failed: {Error}", Id, ex.Message); _ = UndoAsync(TimeSpan.Zero); }
        finally { IsRunning = false; }
    }

    // WPF :56-57: X and Y ease to their offsets over 900 ms with CubicEase EaseInOut.
    private void OnFrame(TimeSpan now)
    {
        for (int i = 0; i < _moves.Count; i++)
        {
            var m = _moves[i];
            if (m.Start == null) _moves[i] = m = (m.Lease, m.Dx, m.Dy, now);
            double t = Math.Clamp((now - m.Start!.Value).TotalMilliseconds / 900, 0, 1);
            double e = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            m.Lease.Translate.X = m.Dx * e;
            m.Lease.Translate.Y = m.Dy * e;
        }
    }

    // WPF PossessionSceneBase.TypoInto: one letter after the first becomes a look-alike or x.
    private void TypoInto(Control el, Random rng)
    {
        var tb = TypoHeadEffect.FindText(el);
        if (!TypoHeadEffect.IsRewritable(tb, 3)) return;
        var original = tb!.Text!;
        var chars = original.ToCharArray();
        var options = new List<int>();
        for (int i = 1; i < chars.Length; i++) if (char.IsLetter(chars[i])) options.Add(i);
        if (options.Count == 0) return;
        int idx = options[rng.Next(options.Count)];
        chars[idx] = chars[idx] switch
        {
            'o' or 'O' => '0', 'l' or 'I' => '1', 'e' or 'E' => '3', 'a' or 'A' => '4', 's' or 'S' => '5', 't' => '7',
            _ => char.IsUpper(chars[idx]) ? 'X' : 'x',
        };
        tb.Text = new string(chars);
        _typo = (tb, original, tb.Text);
    }

    public Task UndoAsync(TimeSpan duration)
    {
        ++_generation;
        _frames?.Unsubscribe(OnFrame); _frames = null;
        // Restore only our exact write, never a newer label (TypoHeadEffect.Release convention).
        if (_typo is { } typo && typo.Text.Text == typo.Written) typo.Text.Text = typo.Original;
        _typo = null;
        for (int i = _moves.Count - 1; i >= 0; i--) _moves[i].Lease.ReleaseImmediate();
        _moves.Clear();
        foreach (var o in _outlines) o.Dispose();
        _outlines.Clear();
        Live.Remove(this);
        return Task.CompletedTask;
    }

    internal static void UndoAllLive()
    {
        foreach (var scene in Live.ToArray()) _ = scene.UndoAsync(TimeSpan.Zero);
    }
}
