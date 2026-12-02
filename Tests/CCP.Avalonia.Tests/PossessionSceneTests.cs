using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Possession;
using Xunit;

namespace CCP.Avalonia.Tests;

public class PossessionSceneTests
{
    private sealed class Host(Dictionary<Control, double> xs) : IAvaloniaPossessionHost
    {
        public Window? PossessionWindow => null;
        public Canvas? GhostLayer => null;
        public FakeFrames Frames { get; } = new();
        public IFrameSource PossessionFrames => Frames;
        public PossessionRuntime PossessionEffectRuntime => new(Frames);
        public Point PointerPosition => default;
        public PossessionPointer PossessionPointer { get; } = new();
        public Rect? BoundsOnGhostLayer(Control element) => new Rect(xs[element], 0, 80, 30);
        public IReadOnlyList<PossessionTarget> Targets => Array.Empty<PossessionTarget>();
        public bool IsUsable => true;
    }
    private sealed class Attribution : IPossessionAttribution
    {
        public int Live { get; private set; }
        public List<object> Charged { get; } = new();
        public bool AnyPossessed => Live > 0;
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) { Charged.Add(target); return Task.CompletedTask; }
        public IDisposable Possess(object target) { Live++; return new Handle(() => Live--); }
        public void EdgePulse(double strength) { }
        public void ReleaseAll() => Live = 0;
        private sealed class Handle(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }

    [Fact]
    public void RailSweepIsInTheCatalogAndPanicEndsRailSweep() => AvaloniaTestDispatcher.Run(() =>
    {
        var right = new Border { Child = new TextBlock { Text = "Settings" } };
        var left = new Border { Child = new TextBlock { Text = "Session" } };
        var original = new RotateTransform(5); left.RenderTransform = original;
        var host = new Host(new() { [right] = 300, [left] = 20 });
        var attribution = new Attribution();
        var queue = new Queue<Control>(new[] { right, left });
        string? named = null;
        var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(3), ElapsedFraction = 0,
            Remaining = TimeSpan.Zero, Name = (id, _) => named = id };
        var scene = Assert.Single(PossessionAvaloniaHead.CreateDirectorHead().Scenes().OfType<RailSweepScene>());
        _ = scene.RunAsync(ctx, host, role => role == PossessionRole.TabHeader && queue.Count > 0
            ? new PossessionTarget { Visual = queue.Dequeue(), Role = role, Key = "door" } : null, CancellationToken.None);

        // The sweep starts at the leftmost door, names the rail, sags it and drops a letter.
        Assert.Equal("scene_rail_sweep", named);
        Assert.Same(left, Assert.Single(attribution.Charged));
        var text = (TextBlock)left.Child!;
        Assert.NotEqual("Session", text.Text);
        host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(400));
        var group = Assert.IsType<TransformGroup>(left.RenderTransform);
        Assert.Equal(4.5, group.Children.OfType<TranslateTransform>().Single().Y, 3);

        PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
        Assert.Same(original, left.RenderTransform);
        Assert.Equal("Session", text.Text);
        Assert.False(attribution.AnyPossessed);
        Assert.Equal(0, host.Frames.Count);
    });
}
