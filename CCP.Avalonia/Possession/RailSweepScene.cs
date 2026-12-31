// WPF Services/Possession/Scenes/RailSweepScene.cs:20-78 and IPossessionScene.cs (PossessionSceneBase
// helpers ChargeAsync, Lease, TypoInto, NameOnce, EdgePulse, Amp).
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

internal sealed class RailSweepScene : IPossessionScene
{
    // WPF RailSweepScene.cs:31: never more doors than Beats (the director books a scene as its beat count).
    internal const int MaxDoors = 3;
    private static readonly List<RailSweepScene> Live = new();
    private readonly List<(PossessionLease Lease, double Dy, double Angle, TimeSpan? Start)> _moves = new();
    private readonly List<IDisposable> _outlines = new();
    private readonly List<(TextBlock Text, string Original, string Written)> _typos = new();
    private IFrameSource? _frames;
    private int _generation;
    public string Id => "scene_rail_sweep";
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
            var doors = new List<Control>();
            for (int i = 0; i < MaxDoors; i++)
            {
                if (pick(PossessionRole.TabHeader)?.Visual is not Control door) break;
                doors.Add(door);
            }
            if (doors.Count < 2) return;
            // WPF :51: order by screen position so the sweep reads left to right.
            doors.Sort((a, b) => CentreX(av, a).CompareTo(CentreX(av, b)));
            ctx.Name(Id, "the doors");
            double amp = ctx.Photosafe ? 0.5 : 1;
            _frames = av.PossessionFrames;
            Live.Add(this);
            _frames.Subscribe(OnFrame);

            foreach (var door in doors)
            {
                if (ct.IsCancellationRequested || generation != _generation) return;
                if (!door.IsEffectivelyVisible || PossessionTree.IsOffLimits(door)) continue;
                await ctx.Attribution.ChargeAsync(door, ct, 200).ConfigureAwait(true);
                if (ct.IsCancellationRequested || generation != _generation) return;
                _outlines.Add(ctx.Attribution.Possess(door));
                if (PossessionLease.Take(door) is { } lease)
                    _moves.Add((lease, 4.5 * amp, 1.2 * amp * (ctx.Rng.Next(2) == 0 ? -1 : 1), null));
                TypoInto(door, ctx.Rng);
                await Task.Delay(ctx.Rng.Next(180, 300), ct).ConfigureAwait(true);
            }
            if (generation != _generation) return;
            ctx.Attribution.EdgePulse(ctx.Photosafe ? 0.35 : 0.55);
            await Task.Delay(900, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Serilog.Log.Warning("Possession scene {Id} failed: {Error}", Id, ex.Message); _ = UndoAsync(TimeSpan.Zero); }
        finally { IsRunning = false; }
    }

    private static double CentreX(IAvaloniaPossessionHost host, Control el) =>
        host.BoundsOnGhostLayer(el) is { } r ? r.X + r.Width / 2 : 0;

    // WPF :66-67: PossAnim.Pulse Y to 1.4 dy in 120ms then settle at dy by 340ms; rotate eases out over 260ms.
    private void OnFrame(TimeSpan now)
    {
        for (int i = 0; i < _moves.Count; i++)
        {
            var m = _moves[i];
            if (m.Start == null) _moves[i] = m = (m.Lease, m.Dy, m.Angle, now);
            double ms = (now - m.Start!.Value).TotalMilliseconds;
            m.Lease.Translate.Y = ms < 120 ? m.Dy * 1.4 * ms / 120 : m.Dy * (1.4 - 0.4 * Math.Clamp((ms - 120) / 220, 0, 1));
            double t = Math.Clamp(ms / 260, 0, 1);
            m.Lease.Rotate.Angle = m.Angle * (1 - (1 - t) * (1 - t));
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
        _typos.Add((tb, original, tb.Text));
    }

    public Task UndoAsync(TimeSpan duration)
    {
        ++_generation;
        _frames?.Unsubscribe(OnFrame); _frames = null;
        // Restore only our exact write, never a newer label (TypoHeadEffect.Release convention).
        for (int i = _typos.Count - 1; i >= 0; i--)
            if (_typos[i].Text.Text == _typos[i].Written) _typos[i].Text.Text = _typos[i].Original;
        _typos.Clear();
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
