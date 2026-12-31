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
using ConditioningControlPanel.Services.Possession.Scenes;
using Xunit;

namespace CCP.Avalonia.Tests;

public class PossessionWhereSceneTests
{
    private sealed class Host : IAvaloniaPossessionHost
    {
        public Window? PossessionWindow => null;
        public Canvas? GhostLayer => null;
        public FakeFrames Frames { get; } = new();
        public IFrameSource PossessionFrames => Frames;
        public PossessionRuntime PossessionEffectRuntime => new(Frames);
        public Point PointerPosition => default;
        public PossessionPointer PossessionPointer { get; } = new();
        public Rect? BoundsOnGhostLayer(Control element) => null;
        public IReadOnlyList<PossessionTarget> Targets => Array.Empty<PossessionTarget>();
        public bool IsUsable => true;
    }
    private sealed class Attribution : IPossessionAttribution
    {
        public bool AnyPossessed { get; private set; }
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) => Task.CompletedTask;
        public IDisposable Possess(object target) { AnyPossessed = true; return new Handle(() => AnyPossessed = false); }
        public void EdgePulse(double strength) { }
        public void ReleaseAll() => AnyPossessed = false;
        private sealed class Handle(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }
    [Fact]
    public void PhotosafeHalvesSagAndCancellationRestores() => AvaloniaTestDispatcher.Run(() =>
    {
        var host = new Host(); var attribution = new Attribution(); var card = new Button();
        var target = new PossessionTarget { Visual = card, Role = PossessionRole.Card, Key = "card" };
        var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
            Intensity = PossessionIntensity.Eerie, Photosafe = true, Rng = new Random(7), ElapsedFraction = 0,
            Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var scene = new WhereYouAreScene();
        using var cts = new CancellationTokenSource();
        _ = scene.RunAsync(ctx, host, _ => target, cts.Token);
        host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(2600));
        var group = Assert.IsType<TransformGroup>(card.RenderTransform);
        Assert.Equal(3.5, group.Children.OfType<TranslateTransform>().Single().Y, 3);
        cts.Cancel();
        Assert.Equal(0, host.Frames.Count);
        Assert.False(attribution.AnyPossessed);
        Assert.Equal(Matrix.Identity, card.RenderTransform?.Value ?? Matrix.Identity);
    });

    [Fact]
    public void SceneBreathesSagsAndPanicRestoresImmediately() => AvaloniaTestDispatcher.Run(() =>
    {
        var host = new Host(); var attribution = new Attribution(); var card = new Button();
        var original = new RotateTransform(12); card.RenderTransform = original;
        var target = new PossessionTarget { Visual = card, Role = PossessionRole.Card, Key = "card", DisplayName = "card" };
        string? named = null;
        var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7), ElapsedFraction = 0,
            Remaining = TimeSpan.Zero, Name = (id, _) => named = id };
        var scene = Assert.Single(PossessionAvaloniaHead.CreateDirectorHead().Scenes().OfType<WhereYouAreScene>());
        var run = scene.RunAsync(ctx, host, role => role == PossessionRole.Card ? target : null, CancellationToken.None);
        Assert.Equal("scene_where_you_are", named);
        Assert.True(attribution.AnyPossessed);
        host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(700));
        var group = Assert.IsType<TransformGroup>(card.RenderTransform);
        Assert.Equal(1.035, group.Children.OfType<ScaleTransform>().Single().ScaleX, 3);
        host.Frames.Frame(TimeSpan.FromMilliseconds(2600));
        Assert.Equal(7, group.Children.OfType<TranslateTransform>().Single().Y, 3);
        PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
        Assert.Same(original, card.RenderTransform);
        Assert.False(attribution.AnyPossessed);
        Assert.Equal(0, host.Frames.Count);
        host.Frames.Frame(TimeSpan.FromSeconds(5));
        Assert.Same(original, card.RenderTransform);
    });
    [Fact]
    public Task PanicDuringReturnStillEndsWithinTheReturnBound() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var host = new Host(); var attribution = new Attribution(); var card = new Button();
        var original = new RotateTransform(12); card.RenderTransform = original;
        var target = new PossessionTarget { Visual = card, Role = PossessionRole.Card, Key = "card" };
        var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7), ElapsedFraction = 0,
            Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var scene = new WhereYouAreScene();
        _ = scene.RunAsync(ctx, host, _ => target, CancellationToken.None);
        host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(2600));
        var returning = scene.UndoAsync(TimeSpan.FromMilliseconds(600));
        host.Frames.Frame(TimeSpan.FromMilliseconds(2600));
        host.Frames.Frame(TimeSpan.FromMilliseconds(2900));
        PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
        Assert.False(returning.IsCompleted);
        var group = Assert.IsType<TransformGroup>(card.RenderTransform);
        Assert.InRange(group.Children.OfType<TranslateTransform>().Single().Y, 0.01, 6.99);
        await returning.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(original, card.RenderTransform);
        Assert.False(attribution.AnyPossessed);
        Assert.Equal(0, host.Frames.Count);
        Assert.False(scene.IsRunning);
    });

    [Fact]
    public async Task DirectorCancelThenUndoStillEasesHome()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var host = new Host(); var attribution = new Attribution(); var card = new Button();
            var original = new RotateTransform(12); card.RenderTransform = original;
            var target = new PossessionTarget { Visual = card, Role = PossessionRole.Card, Key = "card" };
            var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
                Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7), ElapsedFraction = 0,
                Remaining = TimeSpan.Zero, Name = (_, _) => { } };
            // The director's adapter and order: ApplyAsync with the ghost token, then Release cancels it, then UndoAsync(600) (PossessionDirector.UndoGhostAsync).
            var ghost = new PossessionSceneEffect(new WhereYouAreScene(), _ => target);
            using var cts = new CancellationTokenSource();
            var run = ghost.ApplyAsync(ctx, null, cts.Token);
            host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(2900));
            await run;
            cts.Cancel();
            var returning = ghost.UndoAsync(TimeSpan.FromMilliseconds(600));
            Assert.False(returning.IsCompleted);
            host.Frames.Frame(TimeSpan.FromMilliseconds(3000));
            host.Frames.Frame(TimeSpan.FromMilliseconds(3300));
            var group = Assert.IsType<TransformGroup>(card.RenderTransform);
            Assert.InRange(group.Children.OfType<TranslateTransform>().Single().Y, 0.01, 6.99);
            host.Frames.Frame(TimeSpan.FromMilliseconds(3700));
            await returning;
            Assert.Same(original, card.RenderTransform);
            Assert.False(attribution.AnyPossessed);
        });
    }

    private sealed class CountingAttribution : IPossessionAttribution
    {
        public int Outlines;
        public bool AnyPossessed => Outlines > 0;
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) => Task.CompletedTask;
        public IDisposable Possess(object target) { Outlines++; return new Handle(() => Outlines--); }
        public void EdgePulse(double strength) { }
        public void ReleaseAll() => Outlines = 0;
        private sealed class Handle(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }

    [Fact]
    public async Task RestartDuringReturnIsSkippedAndTheOutlineIsDisposed()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var host = new Host(); var attribution = new CountingAttribution();
            var first = new Button(); var second = new Button();
            PossessionTarget Target(Control c) => new() { Visual = c, Role = PossessionRole.Card, Key = "card" };
            var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
                Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7), ElapsedFraction = 0,
                Remaining = TimeSpan.Zero, Name = (_, _) => { } };
            var scene = new WhereYouAreScene();
            var run = scene.RunAsync(ctx, host, _ => Target(first), CancellationToken.None);
            host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(2900));
            await run;
            var returning = scene.UndoAsync(TimeSpan.FromMilliseconds(600));
            Assert.True(scene.IsRunning);
            await scene.RunAsync(ctx, host, _ => Target(second), CancellationToken.None);
            Assert.False(PossessionLease.IsLeased(second));
            host.Frames.Frame(TimeSpan.FromMilliseconds(3000));
            host.Frames.Frame(TimeSpan.FromMilliseconds(3700));
            await returning;
            Assert.Equal(0, attribution.Outlines);
            Assert.False(scene.IsRunning);
        });
    }

    [Fact]
    public async Task ReturnEndsOnTheClockWhenFramesStop()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var frames = new FakeFrames(); var card = new Button();
            var original = new RotateTransform(12); card.RenderTransform = original;
            var lease = PossessionLease.Take(card)!;
            lease.Translate.Y = 7;
            var returning = lease.ReleaseAsync(TimeSpan.FromMilliseconds(150), frames);
            await Task.WhenAny(returning, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.True(returning.IsCompleted);
            Assert.Same(original, card.RenderTransform);
            Assert.Equal(0, frames.Count);
        });
    }

    [Fact]
    public void TheCountDriftsLabelsMisspellsTitleAndPanicRestores() => AvaloniaTestDispatcher.Run(() =>
    {
        var host = new Host(); var attribution = new Attribution();
        var label = new TextBlock { Text = "v5.2" };
        var original = new RotateTransform(5); label.RenderTransform = original;
        var heading = new TextBlock { Text = "Settings" };
        var labels = new Queue<PossessionTarget>(new[] { new PossessionTarget { Visual = label, Role = PossessionRole.Label, Key = "version", DisplayName = "the version" } });
        string? named = null;
        var ctx = new PossessionContext { Host = host, Attribution = attribution, Rung = PossessionRung.Melt,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7), ElapsedFraction = 0,
            Remaining = TimeSpan.Zero, Name = (id, _) => named = id };
        var scene = Assert.Single(PossessionAvaloniaHead.CreateDirectorHead().Scenes().OfType<TheCountScene>());
        _ = scene.RunAsync(ctx, host, role => role == PossessionRole.Label && labels.Count > 0 ? labels.Dequeue() : null, CancellationToken.None);
        Assert.Equal("scene_the_count", named);
        host.Frames.Frame(TimeSpan.Zero); host.Frames.Frame(TimeSpan.FromMilliseconds(900));
        var translate = Assert.IsType<TransformGroup>(label.RenderTransform).Children.OfType<TranslateTransform>().Single();
        Assert.Equal(7, Math.Abs(translate.X), 3);
        Assert.Equal(3, Math.Abs(translate.Y), 3);
        PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
        Assert.Same(original, label.RenderTransform);
        Assert.False(attribution.AnyPossessed);
        Assert.Equal(0, host.Frames.Count);

        // Title-only run: the heading mis-spells itself at once and panic hands the exact text back.
        var title = new PossessionTarget { Visual = heading, Role = PossessionRole.Title, Key = "title", DisplayName = "Settings" };
        _ = new TheCountScene().RunAsync(ctx, host, role => role == PossessionRole.Title ? title : null, CancellationToken.None);
        Assert.NotEqual("Settings", heading.Text);
        PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
        Assert.Equal("Settings", heading.Text);
        Assert.False(attribution.AnyPossessed);
    });
}
