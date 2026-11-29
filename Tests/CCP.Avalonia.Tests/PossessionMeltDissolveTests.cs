using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Possession;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class PossessionMeltDissolveTests
{
    private sealed class Host(Window window, Canvas? layer, FakeFrames frames) : IAvaloniaPossessionHost
    {
        public Window? PossessionWindow => window;
        public Canvas? GhostLayer => layer;
        public IFrameSource PossessionFrames => frames;
        public PossessionRuntime PossessionEffectRuntime { get; } = new(frames);
        public Point PointerPosition => default;
        public PossessionPointer PossessionPointer { get; } = new();
        public Rect? BoundsOnGhostLayer(Control el) =>
            layer != null && el.IsEffectivelyVisible && el.TransformToVisual(layer) is { } t ? new Rect(el.Bounds.Size).TransformToAABB(t) : null;
        public IReadOnlyList<PossessionTarget> Targets => Array.Empty<PossessionTarget>();
        public bool IsUsable => true;
    }

    private sealed class Attribution : IPossessionAttribution
    {
        private sealed class Handle : IDisposable { public void Dispose() { } }
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) => Task.CompletedTask;
        public IDisposable Possess(object target) => new Handle();
        public void EdgePulse(double strength) { }
        public bool AnyPossessed => false;
        public void ReleaseAll() { }
    }

    private sealed class DelayedAttribution : IPossessionAttribution
    {
        private sealed class Handle : IDisposable { public void Dispose() { } }
        public readonly TaskCompletionSource Charged = new();
        public int Charges;
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) { Charges++; return Charged.Task; }
        public IDisposable Possess(object target) => new Handle();
        public void EdgePulse(double strength) { }
        public bool AnyPossessed => false;
        public void ReleaseAll() { }
    }

    private static PossessionContext ContextFor(Host host, IPossessionAttribution attribution, bool photosafe = false) => new()
    {
        Host = host, Attribution = attribution, Rung = PossessionRung.Melt, Intensity = PossessionIntensity.Gentle,
        Photosafe = photosafe, Rng = new Random(1), ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { }
    };

    private static Border MakeTwoToneCard(double opacity = 1, IEffect? effect = null) => new()
    {
        Width = 100, Height = 50, Opacity = opacity, Effect = effect, Background = Brushes.Black,
        Child = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("50,50"),
            Children = { new Border { Background = Brushes.White, [Grid.ColumnProperty] = 0 },
                         new Border { Background = Brushes.Black, [Grid.ColumnProperty] = 1 } }
        }
    };

    private static Task Run(Func<Control> makeControl, PossessionRole role, IPossessionAttribution attribution, bool photosafe,
        Func<MeltEffect, Control, Window, Canvas, FakeFrames, PossessionTarget, PossessionContext, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var control = makeControl();
            var layer = new Canvas { IsHitTestVisible = false };
            var window = new Window { Width = 300, Height = 200, Content = new Grid { Children = { control, layer } } };
            var frames = new FakeFrames();
            window.Show(); Dispatcher.UIThread.RunJobs();
            var target = new PossessionTarget { Visual = control, Role = role, Key = "t", DisplayName = "t" };
            var ctx = ContextFor(new Host(window, layer, frames), attribution, photosafe);
            var effect = new MeltEffect();
            try { await body(effect, control, window, layer, frames, target, ctx); }
            finally { await effect.UndoAsync(TimeSpan.Zero); PossessionRuntime.UndoAllLive(); window.Close(); }
        });

    private static (Image Sharp, Image Blurred) GetOverlayImages(Canvas layer)
    {
        Assert.Equal(2, layer.Children.Count);
        var sharp = Assert.IsType<Image>(layer.Children[0]);
        var blurred = Assert.IsType<Image>(layer.Children[1]);
        Assert.False(sharp.IsHitTestVisible);
        Assert.False(blurred.IsHitTestVisible);
        return (sharp, blurred);
    }

    private static (ScaleTransform Scale, SkewTransform Skew, TranslateTransform Translate) GetTransforms(Control overlay)
    {
        Assert.Equal(new RelativePoint(0.5, 1, RelativeUnit.Relative), overlay.RenderTransformOrigin);
        var group = Assert.IsType<TransformGroup>(overlay.RenderTransform);
        return (Assert.IsType<ScaleTransform>(group.Children.OfType<ScaleTransform>().Single()),
                Assert.IsType<SkewTransform>(group.Children.OfType<SkewTransform>().Single()),
                Assert.IsType<TranslateTransform>(group.Children.OfType<TranslateTransform>().Single()));
    }

    private static void AssertNoBlurEffectInTree(Visual root)
    {
        Assert.False(root.Effect is BlurEffect);
        foreach (var v in root.GetVisualDescendants()) Assert.False(v.Effect is BlurEffect);
    }

    private static int ReadRedChannel(Bitmap bitmap, int x, int y)
    {
        var buf = Marshal.AllocHGlobal(4);
        try { bitmap.CopyPixels(new PixelRect(x, y, 1, 1), buf, 4, 4); return (Marshal.ReadInt32(buf) >> 16) & 0xFF; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task MeltTracksPointerViaOverlayAndRestoresState(bool photosafe, bool existingEffect)
    {
        IEffect? prior = null;
        return Run(() => MakeTwoToneCard(opacity: 0.75, effect: prior = existingEffect ? new BlurEffect { Radius = 7 } : null),
            PossessionRole.Card, new Attribution(), photosafe, async (effect, card, window, layer, frames, target, ctx) =>
        {
            Assert.Contains(PossessionAvaloniaHead.CreateEffects(), e => e.Id == "melt");
            Assert.False(effect.CanApply(ContextFor(new Host(window, null, frames), new Attribution(), photosafe), target));
            Assert.True(effect.CanApply(ctx, target));

            await effect.ApplyAsync(ctx, target, CancellationToken.None);
            Assert.Empty(layer.Children);

            window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
            frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));

            Assert.Equal(0, card.Opacity);
            Assert.True(card.IsHitTestVisible);
            Assert.Same(prior, card.Effect);
            Assert.True(PossessionLease.IsLeased(card));   // WPF MeltEffect.cs:69-90: the melt owns the control's lease
            AssertNoBlurEffectInTree(layer);

            var (sharp, blurred) = GetOverlayImages(layer);
            var (scale, skew, move) = GetTransforms(sharp);
            var (bScale, bSkew, bMove) = GetTransforms(blurred);
            double amp = photosafe ? 0.5 : 1.0;
            Assert.Equal(6 * amp, move.Y, 3); Assert.Equal(6 * amp, skew.AngleY, 3); Assert.Equal(1 - 0.08 * amp, scale.ScaleY, 3);
            Assert.Equal(move.Y, bMove.Y, 3); Assert.Equal(skew.AngleY, bSkew.AngleY, 3); Assert.Equal(scale.ScaleY, bScale.ScaleY, 3);
            Assert.Equal(1, blurred.Opacity, 3);

            window.MouseMove(new Point(5, 5)); Dispatcher.UIThread.RunJobs();
            frames.Frame(TimeSpan.FromMilliseconds(2000)); frames.Frame(TimeSpan.FromMilliseconds(2600));
            Assert.Equal(0, move.Y, 3); Assert.Equal(0, skew.AngleY, 3); Assert.Equal(1, scale.ScaleY, 3); Assert.Equal(0, blurred.Opacity, 3);
            Assert.False(PossessionLease.IsLeased(card)); Assert.Null(card.RenderTransform);
            // Firmed up: the snapshot goes and the live control is shown again until the next hover.
            Assert.Empty(layer.Children); Assert.Equal(0.75, card.Opacity, 3); Assert.Equal(0, frames.Count);

            window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
            frames.Frame(TimeSpan.FromMilliseconds(2700)); frames.Frame(TimeSpan.FromMilliseconds(3600));
            (sharp, blurred) = GetOverlayImages(layer);
            Assert.Equal(6 * amp, GetTransforms(sharp).Translate.Y, 3); Assert.Equal(1, blurred.Opacity, 3); Assert.Equal(0, card.Opacity);

            Assert.True(PossessionLease.IsLeased(card));
            await effect.UndoAsync(TimeSpan.Zero);
            Assert.False(PossessionLease.IsLeased(card)); Assert.Null(card.RenderTransform);
            Assert.Empty(layer.Children); Assert.Equal(0.75, card.Opacity, 3); Assert.Same(prior, card.Effect);
            Assert.Equal(0, frames.Count); Assert.False(target.IsLive); Assert.False(effect.IsLive);
        });
    }

    [Fact]
    public async Task PhotosafeHalvesBakedBlurRadius()
    {
        async Task<(int SharpBleed, int BlurredBleed)> CaptureEdgeBleedAsync(bool photosafe)
        {
            (int, int) result = default;
            await Run(() => MakeTwoToneCard(), PossessionRole.Card, new Attribution(), photosafe, async (effect, _, window, layer, _, target, ctx) =>
            {
                await effect.ApplyAsync(ctx, target, CancellationToken.None);
                window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
                var (sharp, blurred) = GetOverlayImages(layer);
                var sharpBmp = Assert.IsAssignableFrom<Bitmap>(sharp.Source);
                var blurBmp = Assert.IsAssignableFrom<Bitmap>(blurred.Source);
                int x = Math.Min(sharpBmp.PixelSize.Width - 1, sharpBmp.PixelSize.Width / 2 + 1), y = sharpBmp.PixelSize.Height / 2;
                result = (ReadRedChannel(sharpBmp, x, y), ReadRedChannel(blurBmp, x, y));
            });
            return result;
        }

        var normal = await CaptureEdgeBleedAsync(photosafe: false);
        var safe = await CaptureEdgeBleedAsync(photosafe: true);
        Assert.Equal(0, normal.SharpBleed);
        Assert.True(safe.BlurredBleed > 0);
        Assert.True(normal.BlurredBleed > safe.BlurredBleed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LeaveDuringChargeStillMelts(bool reenter)
    {
        var attribution = new DelayedAttribution();
        return Run(() => MakeTwoToneCard(opacity: 0.9), PossessionRole.Card, attribution, false, async (effect, card, window, layer, frames, target, ctx) =>
        {
            await effect.ApplyAsync(ctx, target, CancellationToken.None);
            window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, attribution.Charges);

            window.MouseMove(new Point(5, 5)); Dispatcher.UIThread.RunJobs();
            Assert.Empty(layer.Children); Assert.Equal(0.9, card.Opacity, 3);

            if (reenter)
            {
                window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, layer.Children.Count); Assert.Equal(0, card.Opacity);
                window.MouseMove(new Point(5, 5)); Dispatcher.UIThread.RunJobs();
            }

            attribution.Charged.SetResult(); await Task.Yield(); Dispatcher.UIThread.RunJobs();
            var (sharp, blurred) = GetOverlayImages(layer);
            frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));
            Assert.Equal(6, GetTransforms(sharp).Translate.Y, 3);
            Assert.Equal(1, blurred.Opacity, 3);
            Assert.Null(card.Effect); AssertNoBlurEffectInTree(layer); Assert.Equal(1, attribution.Charges);
        });
    }

    [Fact]
    public Task UndoDuringChargePreventsLateMelt()
    {
        var attribution = new DelayedAttribution();
        return Run(() => MakeTwoToneCard(opacity: 0.85), PossessionRole.Card, attribution, false, async (effect, card, window, layer, frames, target, ctx) =>
        {
            await effect.ApplyAsync(ctx, target, CancellationToken.None);
            window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, attribution.Charges);

            await effect.UndoAsync(TimeSpan.Zero);
            attribution.Charged.SetResult(); await Task.Yield(); Dispatcher.UIThread.RunJobs();

            Assert.Empty(layer.Children); Assert.Equal(0.85, card.Opacity, 3); Assert.Null(card.Effect);
            Assert.Equal(0, frames.Count); Assert.False(target.IsLive);
        });
    }

    [Theory]
    [InlineData(100, 300)]
    [InlineData(600, 600)]
    [InlineData(5000, 900)]
    public Task TimedUndoEasesHomeAndPanicCanInterrupt(int requestedMs, int actualMs)
    {
        TranslateTransform? original = null;
        return Run(() =>
        {
            var card = MakeTwoToneCard(opacity: 0.8);
            card.RenderTransform = original = new TranslateTransform(2, 3);
            return card;
        }, PossessionRole.Card, new Attribution(), false, async (effect, card, window, layer, frames, target, ctx) =>
        {
            await effect.ApplyAsync(ctx, target, CancellationToken.None);
            window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
            frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));

            var (sharp, blurred) = GetOverlayImages(layer);
            var (scale, skew, move) = GetTransforms(sharp);
            var returning = effect.UndoAsync(TimeSpan.FromMilliseconds(requestedMs));
            Assert.False(returning.IsCompleted); Assert.Equal(6, move.Y, 3); Assert.Equal(1, blurred.Opacity, 3);

            frames.Frame(TimeSpan.FromMilliseconds(2000)); frames.Frame(TimeSpan.FromMilliseconds(2000 + actualMs / 2d));
            Assert.InRange(move.Y, 2.9, 3.1); Assert.InRange(scale.ScaleY, 0.959, 0.961);
            Assert.InRange(skew.AngleY, 2.9, 3.1); Assert.InRange(blurred.Opacity, 0.49, 0.51);
            Assert.False(returning.IsCompleted);

            if (requestedMs == 600) { await effect.UndoAsync(TimeSpan.Zero); await returning; }
            else { frames.Frame(TimeSpan.FromMilliseconds(2000 + actualMs)); await returning; }

            Assert.Empty(layer.Children); Assert.Equal(0.8, card.Opacity, 3);
            Assert.Same(original, card.RenderTransform); Assert.Null(card.Effect);
            Assert.False(target.IsLive); Assert.Equal(0, frames.Count);
        });
    }

    [Fact]
    public Task ControlLeasedByAnotherEffectIsNotMelted() => Run(() => MakeTwoToneCard(opacity: 0.9), PossessionRole.Card, new Attribution(), false,
        async (effect, card, window, layer, frames, target, ctx) =>
    {
        await effect.ApplyAsync(ctx, target, CancellationToken.None);
        var other = PossessionLease.Take(card)!;   // another possession effect claims the control after apply
        window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
        frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));
        Assert.Empty(layer.Children); Assert.Equal(0.9, card.Opacity, 3);

        await effect.UndoAsync(TimeSpan.Zero);
        Assert.True(PossessionLease.IsLeased(card));   // the melt never took a share, so undo leaves the owner's lease alone
        other.ReleaseImmediate();
        Assert.False(PossessionLease.IsLeased(card)); Assert.Null(card.RenderTransform);
    });

    [Fact]
    public Task SoftButtonRemainsClickableWhileMelted()
    {
        int clicks = 0;
        return Run(() =>
        {
            var button = new Button { Width = 100, Height = 50, Content = "Press" };
            button.Click += (_, _) => clicks++;
            return button;
        }, PossessionRole.Button, new Attribution(), false, async (effect, button, window, layer, frames, target, ctx) =>
        {
            await effect.ApplyAsync(ctx, target, CancellationToken.None);
            window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
            frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));
            Assert.Equal(0, button.Opacity); Assert.Equal(2, layer.Children.Count);

            window.MouseDown(new Point(150, 100), MouseButton.Left);
            window.MouseUp(new Point(150, 100), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, clicks);
        });
    }

    [Fact]
    public Task MeltedButtonResnapsOnPressAndRelease() => Run(() =>
    {
        var button = new Button { Width = 100, Height = 50, Content = "Start" };
        button.Click += (_, _) => button.Content = "Stop";
        return button;
    }, PossessionRole.Button, new Attribution(), false, async (effect, button, window, layer, frames, target, ctx) =>
    {
        await effect.ApplyAsync(ctx, target, CancellationToken.None);
        window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
        frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));
        var sharp = (RenderTargetBitmap)((Image)layer.Children[0]).Source!;
        var blurred = ((Image)layer.Children[1]).Source;
        var before = PixelHash(sharp);

        window.MouseDown(new Point(150, 100), MouseButton.Left); Dispatcher.UIThread.RunJobs();
        var pressed = PixelHash(sharp);
        Assert.NotEqual(before, pressed);   // pressed state is visible on the snapshot
        window.MouseUp(new Point(150, 100), MouseButton.Left); Dispatcher.UIThread.RunJobs();
        Assert.Equal("Stop", ((Button)button).Content); Assert.Equal(0, button.Opacity);
        Assert.NotEqual(before, PixelHash(sharp)); Assert.NotEqual(pressed, PixelHash(sharp));   // released, new caption
        Assert.NotSame(blurred, ((Image)layer.Children[1]).Source);
    });

    private static int PixelHash(Bitmap bitmap)
    {
        int stride = bitmap.PixelSize.Width * 4, len = stride * bitmap.PixelSize.Height;
        var bytes = new byte[len]; IntPtr buf = Marshal.AllocHGlobal(len);
        try { bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), buf, len, stride); Marshal.Copy(buf, bytes, 0, len); }
        finally { Marshal.FreeHGlobal(buf); }
        var hash = new HashCode(); hash.AddBytes(bytes); return hash.ToHashCode();
    }

    [Fact]
    public Task DirectorPanicEndsTheMelt() => Run(() => MakeTwoToneCard(opacity: 0.7), PossessionRole.Card, new Attribution(), false,
        (effect, card, window, layer, frames, target, ctx) =>
    {
        using var lockdown = new LockdownService();
        using var director = new PossessionDirector(lockdown, new[] { effect }, new PossessionDirectorHead
        { Settings = () => new AppSettings { LockdownPossessionEnabled = true }, Attribution = _ => ctx.Attribution });
        director.AttachHost(ctx.Host); director.OnLockdownActivated(); director.ApplyRestartReset(PossessionRung.Melt);
        director.RequestReactive("melt", target);
        Assert.Equal(1, director.LiveEffectCount);
        window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
        frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));
        Assert.Equal(2, layer.Children.Count); Assert.Equal(0, card.Opacity);

        director.UndoAll();   // the "possession" panic surface (PanicSurfaces.cs)
        Assert.Equal(0, director.LiveEffectCount); Assert.False(effect.IsLive); Assert.False(target.IsLive);
        Assert.Empty(layer.Children); Assert.Equal(0.7, card.Opacity, 3); Assert.Equal(0, frames.Count);

        window.MouseMove(new Point(5, 5)); window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
        Assert.Empty(layer.Children); Assert.Equal(0.7, card.Opacity, 3);
        return Task.CompletedTask;
    });

    [Fact]
    public Task HidingTheControlWhileMeltedDropsTheOverlay() => Run(() => MakeTwoToneCard(opacity: 0.7), PossessionRole.Card, new Attribution(), false,
        async (effect, card, window, layer, frames, target, ctx) =>
    {
        await effect.ApplyAsync(ctx, target, CancellationToken.None);
        window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
        frames.Frame(TimeSpan.FromMilliseconds(1000)); frames.Frame(TimeSpan.FromMilliseconds(1900));
        Assert.Equal(2, layer.Children.Count);

        card.IsVisible = false;   // tab switch hides the page under the melt
        frames.Frame(TimeSpan.FromMilliseconds(2000));
        Assert.Empty(layer.Children); Assert.False(PossessionLease.IsLeased(card)); Assert.Equal(0, frames.Count);
        card.IsVisible = true;
        Assert.Equal(0.7, card.Opacity, 3);
    });

    [Fact]
    public Task MovingTheControlMovesTheOverlay() => Run(() => MakeTwoToneCard(), PossessionRole.Card, new Attribution(), false,
        async (effect, card, window, layer, frames, target, ctx) =>
    {
        await effect.ApplyAsync(ctx, target, CancellationToken.None);
        window.MouseMove(new Point(150, 100)); Dispatcher.UIThread.RunJobs();
        frames.Frame(TimeSpan.FromMilliseconds(1000));
        var (sharp, blurred) = GetOverlayImages(layer);
        double x = Canvas.GetLeft(sharp), y = Canvas.GetTop(sharp);

        card.Margin = new Thickness(0, 0, 0, 40);   // centred card shifts up 20 like a scroll
        Dispatcher.UIThread.RunJobs();
        frames.Frame(TimeSpan.FromMilliseconds(1100));
        Assert.Equal(x, Canvas.GetLeft(sharp), 3); Assert.Equal(y - 20, Canvas.GetTop(sharp), 3);
        Assert.Equal(Canvas.GetLeft(sharp), Canvas.GetLeft(blurred), 3); Assert.Equal(Canvas.GetTop(sharp), Canvas.GetTop(blurred), 3);
    });
}
