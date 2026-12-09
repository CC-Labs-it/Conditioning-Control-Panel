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
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public class PossessionRoomWarpTests
{
    private sealed class Host : IAvaloniaPossessionHost
    {
        public Window? PossessionWindow { get; init; }
        public Canvas? GhostLayer { get; init; }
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
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) => Task.CompletedTask;
        public IDisposable Possess(object target) => new CancellationTokenSource();
        public void EdgePulse(double strength) { }
        public bool AnyPossessed => false;
        public void ReleaseAll() { }
    }
    private static (double angle, double sag, double wash) Run(bool photosafe, PossessionRung rung, bool early = false)
    {
        var canvas = new Grid { Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { Width = 800, Height = 600, Content = new Viewbox { Child = canvas } };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = rung,
            Intensity = PossessionIntensity.Eerie, Photosafe = photosafe, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var effect = new RoomWarpEffect();
        try
        {
            Assert.True(effect.CanApply(context, null));
            effect.ApplyAsync(context, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(1, host.Frames.Count);
            host.Frames.Frame(TimeSpan.Zero);
            host.Frames.Frame(TimeSpan.FromMilliseconds(early ? 225 : 900));
            var group = Assert.IsType<TransformGroup>(canvas.RenderTransform);
            var angle = group.Children.OfType<RotateTransform>().Single().Angle;
            var sag = group.Children.OfType<TranslateTransform>().Single().Y;
            var wash = Assert.IsType<Border>(Assert.Single(layer.Children)).Opacity;
            effect.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            Assert.Equal(Matrix.Identity, canvas.RenderTransform?.Value ?? Matrix.Identity);
            Assert.Empty(layer.Children);
            Assert.Equal(0, host.Frames.Count);
            Assert.False(effect.IsLive);
            return (angle, sag, wash);
        }
        finally
        {
            effect.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            window.Close();
        }
    }

    [Fact]
    public void RoomLeanAndWashRestoreAndPhotosafeHalvesAmplitude() => AvaloniaTestDispatcher.Run(() =>
    {
        var normal = Run(false, PossessionRung.Collapse);
        var safe = Run(true, PossessionRung.Collapse);
        Assert.InRange(Math.Abs(normal.angle), 0.5, 1.0);
        Assert.Equal(4, normal.sag);
        Assert.Equal(0.04, normal.wash, 6);
        Assert.Equal(normal.angle / 2, safe.angle, 6);
        Assert.Equal(normal.sag / 2, safe.sag, 6);
        Assert.Equal(normal.wash / 2, safe.wash, 6);
        Assert.Equal(0.08, Run(false, PossessionRung.ItKnows).wash, 6);
    });

    [Fact]
    public void UndoDuringLeanUnsubscribesAndRestores() => AvaloniaTestDispatcher.Run(() =>
    {
        var midway = Run(false, PossessionRung.Collapse, early: true);
        Assert.Equal(0.25, midway.sag, 6);
        Assert.Equal(0.0025, midway.wash, 6);
    });

    [Theory]
    [InlineData("en", "the room")]
    [InlineData("de", "der Raum")]
    [InlineData("es", "la habitación")]
    [InlineData("fr", "la pièce")]
    [InlineData("it", "la stanza")]
    [InlineData("ja", "その部屋")]
    [InlineData("ko", "그 방")]
    [InlineData("pt-BR", "o quarto")]
    [InlineData("ru", "комната")]
    [InlineData("zh-CN", "这个房间")]
    public void OnlyOneRoomCanBeWarpedAndItIsNamed(string language, string expected) => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = ConditioningControlPanel.Localization.LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var canvas = new Grid { Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { Width = 800, Height = 600, Content = new Viewbox { Child = canvas } };
        var otherCanvas = new Grid { Width = 800, Height = 600 };
        var otherWindow = new Window { Width = 800, Height = 600, Content = new Viewbox { Child = otherCanvas } };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var otherHost = new Host { PossessionWindow = otherWindow, GhostLayer = new Canvas() };
        string? name = null;
        PossessionContext Context(Host h) => new() { Host = h, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7), ElapsedFraction = 0, Remaining = TimeSpan.Zero,
            Name = (_, n) => name = n };
        var firstContext = Context(host);
        var secondContext = Context(otherHost);
        var first = new RoomWarpEffect();
        var second = new RoomWarpEffect();
        window.Show(); otherWindow.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout(); otherWindow.UpdateLayout();
        try
        {
            loc.SetLanguage(language);
            Assert.True(first.CanApply(firstContext, null));
            Assert.True(second.CanApply(secondContext, null));
            first.ApplyAsync(firstContext, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(expected, name);
            Assert.False(second.CanApply(secondContext, null));
            second.ApplyAsync(secondContext, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(second.IsLive);
            first.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            Assert.True(second.CanApply(secondContext, null));
        }
        finally
        {
            first.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            second.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            window.Close(); otherWindow.Close();
            loc.SetLanguage(previous);
        }
    });

    [Theory]
    [InlineData("finish")]
    [InlineData("panic")]
    [InlineData("director")]
    [InlineData("detach")]
    public Task ReassemblyEasesHomeAndStopsStillEndWithinTheReturnBound(string stop) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { Width = 800, Height = 600, Content = new Viewbox { Child = canvas } };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), PossessionAvaloniaHead.CreateDirectorHead());
        director.AttachHost(host);
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            Assert.True(effect.CanApply(context, null));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            host.Frames.Frame(TimeSpan.Zero);
            host.Frames.Frame(TimeSpan.FromMilliseconds(900));
            var group = Assert.IsType<TransformGroup>(canvas.RenderTransform);
            var sag = group.Children.OfType<TranslateTransform>().Single();
            var rotate = group.Children.OfType<RotateTransform>().Single();
            var angle = rotate.Angle;
            var wash = Assert.IsType<Border>(Assert.Single(layer.Children));
            Assert.Equal(4, sag.Y, 6);
            var returning = effect.UndoAsync(TimeSpan.FromMilliseconds(600));
            Assert.False(returning.IsCompleted);
            host.Frames.Frame(TimeSpan.FromMilliseconds(1000));
            host.Frames.Frame(TimeSpan.FromMilliseconds(1300));
            Assert.Equal(2, sag.Y, 6);
            Assert.Equal(angle / 2, rotate.Angle, 6);
            Assert.Equal(0.02, wash.Opacity, 6);
            if (stop != "finish")
            {
                // WPF PossessionEffectBase.cs:195 and RoomWarpEffect.cs:107-140: a released return is not cut short.
                if (stop == "panic") PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
                else if (stop == "director") director.UndoAll();
                else director.DetachHost(host);
                Assert.False(returning.IsCompleted);
                Assert.Same(wash, Assert.Single(layer.Children));
                Assert.Equal(2, sag.Y, 6);
                Assert.Equal(1, host.Frames.Count);
                // With no more frames, the wall-clock bound (600 + 100 ms) still ends the return.
                await returning.WaitAsync(TimeSpan.FromSeconds(3));
            }
            else
                host.Frames.Frame(TimeSpan.FromMilliseconds(1600));
            await returning;
            Assert.Empty(layer.Children);
            Assert.Equal(Matrix.Identity, canvas.RenderTransform?.Value ?? Matrix.Identity);
            Assert.Equal(0, host.Frames.Count);
            Assert.False(effect.IsLive);
            host.Frames.Frame(TimeSpan.FromMilliseconds(2000));
            Assert.Empty(layer.Children);
        }
        finally { await effect.UndoAsync(TimeSpan.Zero); window.Close(); }
    });

    // WPF RoomWarpEffect.cs:244-251 (RungChanged -> ApplyWashOpacity over 1200 ms) and :114/:257 (unhooked on undo).
    [Fact]
    public void WashDeepensWhenTheRungReachesItKnowsAndUndoUnhooks() => AvaloniaTestDispatcher.Run(() =>
    {
        var canvas = new Grid { Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { Width = 800, Height = 600, Content = new Viewbox { Child = canvas } };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.FullDoki, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0.7, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var settings = new ConditioningControlPanel.Models.AppSettings { LockdownPossessionEnabled = true, LockdownPossessionIntensity = 2, LockdownPhotosafe = false };
        var clock = DateTime.UtcNow;
        using var lockdown = new LockdownService { UtcNow = () => clock };
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), new PossessionDirectorHead { Settings = () => settings });
        var previous = ConditioningControlPanel.Avalonia.App.Possession;
        ConditioningControlPanel.Avalonia.App.Possession = director;
        var tick = typeof(LockdownService).GetMethod("OnCountdownTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var effect = new RoomWarpEffect();
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(10));
            clock += TimeSpan.FromMinutes(7);
            tick.Invoke(lockdown, new object?[] { null, EventArgs.Empty });
            Assert.Equal(PossessionRung.Collapse, director.CurrentRung);
            effect.ApplyAsync(context, null, CancellationToken.None).GetAwaiter().GetResult();
            host.Frames.Frame(TimeSpan.Zero);
            host.Frames.Frame(TimeSpan.FromMilliseconds(900));
            var wash = Assert.IsType<Border>(Assert.Single(layer.Children));
            Assert.Equal(0.04, wash.Opacity, 6);
            Assert.Equal(0, host.Frames.Count);

            clock += TimeSpan.FromMinutes(2);
            tick.Invoke(lockdown, new object?[] { null, EventArgs.Empty });
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(PossessionRung.ItKnows, director.CurrentRung);
            Assert.Equal(1, host.Frames.Count);
            host.Frames.Frame(TimeSpan.FromMilliseconds(1000));
            host.Frames.Frame(TimeSpan.FromMilliseconds(1600));
            Assert.Equal(0.06, wash.Opacity, 6);
            host.Frames.Frame(TimeSpan.FromMilliseconds(2200));
            Assert.Equal(0.08, wash.Opacity, 6);
            Assert.Equal(0, host.Frames.Count);

            effect.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            var handlers = typeof(PossessionDirector).GetField("RungChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(director) as Delegate;
            Assert.Null(handlers);
            Assert.Empty(layer.Children);
        }
        finally
        {
            effect.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            lockdown.Deactivate();
            ConditioningControlPanel.Avalonia.App.Possession = previous;
            window.Close();
        }
    });

    [Fact]
    public Task EscapeTollIsRefundedOnPanicAndStopsListening() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { Width = 800, Height = 600, Content = new Viewbox { Child = canvas } };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.Equal(800, window.Width);
            Assert.Equal(600, window.Height);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(800, window.Width);
            Assert.Empty(layer.Children);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Theory]
    [InlineData(SizeToContent.WidthAndHeight)]
    [InlineData(SizeToContent.Height)]
    [InlineData(SizeToContent.Width)]
    [InlineData(SizeToContent.Manual)]
    public Task SqueezeThenUndoRestoresSizeToContentAxes(SizeToContent mode) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = mode, Content = canvas };
        if (mode is SizeToContent.Manual or SizeToContent.Height) window.Width = 800;
        if (mode is SizeToContent.Manual or SizeToContent.Width) window.Height = 600;
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var initialPos = window.Position;
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);

            var undo = effect.UndoAsync(TimeSpan.FromMilliseconds(600));
            host.Frames.Frame(TimeSpan.FromMilliseconds(1000));
            host.Frames.Frame(TimeSpan.FromMilliseconds(1600));

            bool contentW = mode is SizeToContent.Width or SizeToContent.WidthAndHeight;
            bool contentH = mode is SizeToContent.Height or SizeToContent.WidthAndHeight;
            Assert.Equal(initialPos, window.Position);
            Assert.Equal(mode, window.SizeToContent);
            // Right after Finish (before the next Avalonia layout pass repopulates Width/Height from ClientSize),
            // content-sized axes are cleared to NaN while manual axes refund pixels.
            if (contentW) Assert.True(double.IsNaN(window.Width)); else Assert.Equal(800, window.Width);
            if (contentH) Assert.True(double.IsNaN(window.Height)); else Assert.Equal(600, window.Height);

            await undo;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(800, window.Bounds.Width);
            Assert.Equal(600, window.Bounds.Height);

            // Content resize after undo confirms SizeToContent axes still track content size.
            canvas.Width = 840;
            canvas.Height = 630;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(contentW ? 840 : 800, window.Bounds.Width);
            Assert.Equal(contentH ? 630 : 600, window.Bounds.Height);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Fact]
    public Task PanicRestoresSizeToContentCleanlyAndResetsForReuse() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = canvas };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var initialPos = window.Position;
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);

            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);

            Assert.False(effect.IsLive);
            Assert.Empty(layer.Children);
            Assert.Equal(initialPos, window.Position);
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
            Assert.True(double.IsNaN(window.Width));
            Assert.True(double.IsNaN(window.Height));

            // Subsequent escapes after panic must not re-squeeze the window once dispatched.
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
            Assert.Equal(initialPos, window.Position);
            Assert.Equal(800, window.Bounds.Width);
            Assert.Equal(600, window.Bounds.Height);

            canvas.Width = 640;
            canvas.Height = 480;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(640, window.Bounds.Width);
            Assert.Equal(480, window.Bounds.Height);

            // Reusing the same catalog effect on a Manual window restores pixels, not NaN.
            canvas.Width = 800;
            canvas.Height = 600;
            window.SizeToContent = SizeToContent.Manual;
            window.Width = 800;
            window.Height = 600;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.Equal(800, window.Width);
            Assert.Equal(600, window.Height);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Theory]
    [InlineData(WindowState.Maximized)]
    [InlineData(WindowState.Minimized)]
    [InlineData(WindowState.FullScreen)]
    public Task SqueezeThenNonNormalStateStillRestoresSizeToContent(WindowState state) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = canvas };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);
            Assert.Equal(SizeToContent.Manual, window.SizeToContent);

            window.WindowState = state;
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);

            Assert.Equal(state, window.WindowState);
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
            Assert.True(double.IsNaN(window.Width));
            Assert.True(double.IsNaN(window.Height));

            window.WindowState = WindowState.Normal;
            canvas.Width = 840;
            canvas.Height = 630;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(840, window.Bounds.Width);
            Assert.Equal(630, window.Bounds.Height);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Theory]
    [InlineData(WindowState.Maximized)]
    [InlineData(WindowState.Minimized)]
    [InlineData(WindowState.FullScreen)]
    public Task NonNormalWindowStateSkipsSqueezeAndLeavesMetricsUntouched(WindowState state) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = canvas };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            window.WindowState = state;
            var posBefore = window.Position;
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(state, window.WindowState);
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
            Assert.Equal(posBefore, window.Position);

            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.False(effect.IsLive);
            Assert.Equal(state, window.WindowState);
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);

            window.WindowState = WindowState.Normal;
            canvas.Width = 840;
            canvas.Height = 630;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(840, window.Bounds.Width);
            Assert.Equal(630, window.Bounds.Height);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Theory]
    [InlineData(WindowState.Maximized)]
    [InlineData(WindowState.Minimized)]
    [InlineData(WindowState.FullScreen)]
    public Task ManualWindowNonNormalStateDoesNotOverwriteBoundsOnRestore(WindowState state) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.Manual, Width = 800, Height = 600, Content = canvas };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);
            var squeezedPos = window.Position;

            window.WindowState = state;
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);

            Assert.False(effect.IsLive);
            Assert.Empty(layer.Children);
            Assert.Equal(state, window.WindowState);
            Assert.Equal(SizeToContent.Manual, window.SizeToContent);
            Assert.Equal(squeezedPos, window.Position);
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Fact]
    public Task ManualWindowWithUnsetNaNDimensionsRestoresExactPreSqueezeBounds() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.Manual, Content = canvas };
        Assert.True(double.IsNaN(window.Width));
        Assert.True(double.IsNaN(window.Height));
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        double initialW = double.IsNaN(window.Width) ? window.Bounds.Width : window.Width;
        double initialH = double.IsNaN(window.Height) ? window.Bounds.Height : window.Height;
        var initialPos = window.Position;
        try
        {
            Assert.True(initialW >= 500 && initialH >= 400);
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(initialW - 2, window.Width);
            Assert.Equal(initialH - 2, window.Height);

            await effect.UndoAsync(TimeSpan.Zero);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(SizeToContent.Manual, window.SizeToContent);
            Assert.Equal(initialW, window.Width);
            Assert.Equal(initialH, window.Height);
            Assert.Equal(initialW, window.Bounds.Width);
            Assert.Equal(initialH, window.Bounds.Height);
            Assert.Equal(initialPos, window.Position);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Theory]
    [InlineData(SizeToContent.WidthAndHeight)]
    [InlineData(SizeToContent.Height)]
    [InlineData(SizeToContent.Width)]
    [InlineData(SizeToContent.Manual)]
    public Task WindowCloseWhileSqueezedRestoresAndUnhooksAndFreesRoom(SizeToContent mode) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = mode, Content = canvas };
        if (mode is SizeToContent.Manual or SizeToContent.Height) window.Width = 800;
        if (mode is SizeToContent.Manual or SizeToContent.Width) window.Height = 600;
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var otherCanvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var otherLayer = new Canvas { Width = 800, Height = 600 };
        var otherWindow = new Window { Width = 800, Height = 600, Content = otherCanvas };
        var otherHost = new Host { PossessionWindow = otherWindow, GhostLayer = otherLayer };
        var otherContext = new PossessionContext { Host = otherHost, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        var second = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        otherWindow.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        otherWindow.UpdateLayout();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(799, window.Width);
            Assert.Equal(599, window.Height);

            window.Close();

            bool contentW = mode is SizeToContent.Width or SizeToContent.WidthAndHeight;
            bool contentH = mode is SizeToContent.Height or SizeToContent.WidthAndHeight;
            Assert.False(effect.IsLive);
            Assert.Empty(layer.Children);
            Assert.Equal(0, host.Frames.Count);
            Assert.Equal(Matrix.Identity, canvas.RenderTransform?.Value ?? Matrix.Identity);
            Assert.Equal(mode, window.SizeToContent);
            if (contentW) Assert.True(double.IsNaN(window.Width)); else Assert.Equal(800, window.Width);
            if (contentH) Assert.True(double.IsNaN(window.Height)); else Assert.Equal(600, window.Height);

            // Escape after close must not throw or re-squeeze.
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            // Calling ApplyAsync directly on the closed window must fail cleanly without leaking live state.
            Assert.False(effect.CanApply(context, null));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            Assert.False(effect.IsLive);
            Assert.Equal(0, host.Frames.Count);

            // Closing freed the single-room lock so another window can warp immediately.
            Assert.True(second.CanApply(otherContext, null));
            await second.ApplyAsync(otherContext, null, CancellationToken.None);
            Assert.True(second.IsLive);
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            await second.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
            otherWindow.Close();
        }
    });

    [Fact]
    public Task WindowCloseDuringEaseHomeCompletesReturnImmediately() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = canvas };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var context = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.Eerie, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var effect = new RoomWarpEffect();
        using var lockdown = new LockdownService();
        var old = LockdownService.Current;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            await effect.ApplyAsync(context, null, CancellationToken.None);
            host.Frames.Frame(TimeSpan.Zero);
            host.Frames.Frame(TimeSpan.FromMilliseconds(900));
            lockdown.NotifyEscapeAttempt("test");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(SizeToContent.Manual, window.SizeToContent);

            var returning = effect.UndoAsync(TimeSpan.FromMilliseconds(900));
            Assert.False(returning.IsCompleted);

            window.Close();
            await returning.WaitAsync(TimeSpan.FromMilliseconds(300));

            Assert.False(effect.IsLive);
            Assert.Empty(layer.Children);
            Assert.Equal(0, host.Frames.Count);
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
            Assert.True(double.IsNaN(window.Width));
            Assert.True(double.IsNaN(window.Height));
        }
        finally
        {
            await effect.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = old;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    private sealed class GatedAttribution : IPossessionAttribution
    {
        public TaskCompletionSource ChargeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseCharge { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400)
        {
            ChargeStarted.TrySetResult();
            await ReleaseCharge.Task.WaitAsync(ct);
        }
        public IDisposable Possess(object target) => new CancellationTokenSource();
        public void EdgePulse(double strength) { }
        public bool AnyPossessed => false;
        public void ReleaseAll() { }
    }

    [Fact]
    public Task PanicWinsOverInFlightChargeAndQueuedWorkAndAllowsRapidRetrigger() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canvas = new Grid { Name = "DesignCanvas", Width = 800, Height = 600 };
        var layer = new Canvas { Width = 800, Height = 600 };
        var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = canvas };
        var host = new Host { PossessionWindow = window, GhostLayer = layer };
        var gated = new GatedAttribution();
        var gatedContext = new PossessionContext { Host = host, Attribution = gated, Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.FullDoki, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0.7, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var fastContext = new PossessionContext { Host = host, Attribution = new Attribution(), Rung = PossessionRung.Collapse,
            Intensity = PossessionIntensity.FullDoki, Photosafe = false, Rng = new Random(7),
            ElapsedFraction = 0.7, Remaining = TimeSpan.Zero, Name = (_, _) => { } };
        var settings = new ConditioningControlPanel.Models.AppSettings { LockdownPossessionEnabled = true, LockdownPossessionIntensity = 2, LockdownPhotosafe = false };
        var clock = DateTime.UtcNow;
        using var lockdown = new LockdownService { UtcNow = () => clock };
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), new PossessionDirectorHead { Settings = () => settings });
        var oldLockdown = LockdownService.Current;
        var oldPossession = ConditioningControlPanel.Avalonia.App.Possession;
        var tripwires = ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled;
        LockdownService.Current = lockdown;
        ConditioningControlPanel.Avalonia.App.Possession = director;
        ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = true;
        var tick = typeof(LockdownService).GetMethod("OnCountdownTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var effect = new RoomWarpEffect();
        var rival = new RoomWarpEffect();
        window.Show();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var initialPos = window.Position;
        try
        {
            // 1. Panic during in-flight charge cancels apply before any lease or wash is created.
            var charging = effect.ApplyAsync(gatedContext, null, CancellationToken.None);
            await gated.ChargeStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.False(rival.CanApply(fastContext, null));

            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            await charging.WaitAsync(TimeSpan.FromSeconds(1));

            Assert.False(effect.IsLive);
            Assert.Empty(layer.Children);
            Assert.Equal(0, host.Frames.Count);
            Assert.Equal(Matrix.Identity, canvas.RenderTransform?.Value ?? Matrix.Identity);
            Assert.True(effect.CanApply(fastContext, null));

            // 2. Queued escape + rung update posted before panic must not affect post-panic state or a rapid re-trigger.
            lockdown.Activate(TimeSpan.FromMinutes(10));
            clock += TimeSpan.FromMinutes(7);
            tick.Invoke(lockdown, new object?[] { null, EventArgs.Empty });
            Assert.Equal(PossessionRung.Collapse, director.CurrentRung);

            await effect.ApplyAsync(fastContext, null, CancellationToken.None);
            // Overlapping ApplyAsync on same instance is a safe no-op; rival instance is blocked.
            await effect.ApplyAsync(fastContext, null, CancellationToken.None);
            Assert.False(rival.CanApply(fastContext, null));

            // Queue both an escape and a RungChanged(ItKnows) callback before draining the dispatcher.
            lockdown.NotifyEscapeAttempt("test");
            clock += TimeSpan.FromMinutes(2);
            tick.Invoke(lockdown, new object?[] { null, EventArgs.Empty });
            Assert.Equal(PossessionRung.ItKnows, director.CurrentRung);

            // Panic before queued work runs, then verify draining the dispatcher leaves the window untouched.
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(effect.IsLive);
            Assert.Empty(layer.Children);
            Assert.Equal(0, host.Frames.Count);
            Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
            Assert.Equal(initialPos, window.Position);
            Assert.Equal(800, window.Bounds.Width);
            Assert.Equal(600, window.Bounds.Height);

            // 3. Stale queued RungChanged(ItKnows) from a panicked run must not deepen a rapidly re-triggered Collapse warp.
            lockdown.Deactivate();
            lockdown.Activate(TimeSpan.FromMinutes(10));
            clock += TimeSpan.FromMinutes(7);
            tick.Invoke(lockdown, new object?[] { null, EventArgs.Empty });
            Assert.Equal(PossessionRung.Collapse, director.CurrentRung);

            await effect.ApplyAsync(fastContext, null, CancellationToken.None);
            clock += TimeSpan.FromMinutes(2);
            tick.Invoke(lockdown, new object?[] { null, EventArgs.Empty });
            Assert.Equal(PossessionRung.ItKnows, director.CurrentRung);

            // Panic and immediately re-trigger before Dispatcher.UIThread.RunJobs drains the queued RetargetWash(ItKnows).
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            await effect.ApplyAsync(fastContext, null, CancellationToken.None);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            host.Frames.Frame(TimeSpan.Zero);
            host.Frames.Frame(TimeSpan.FromMilliseconds(900));

            var wash = Assert.IsType<Border>(Assert.Single(layer.Children));
            Assert.Equal(0.04, wash.Opacity, 6);
            Assert.Equal(0, host.Frames.Count);
        }
        finally
        {
            gated.ReleaseCharge.TrySetCanceled();
            await effect.UndoAsync(TimeSpan.Zero);
            await rival.UndoAsync(TimeSpan.Zero);
            lockdown.Deactivate();
            LockdownService.Current = oldLockdown;
            ConditioningControlPanel.Avalonia.App.Possession = oldPossession;
            ConditioningControlPanel.CoreSettings.Current.LockdownTripwiresEnabled = tripwires;
            window.Close();
        }
    });

    [Fact]
    public void CatalogOffersRoomWarp() => Assert.Contains(PossessionAvaloniaHead.CreateEffects(), e => e.Id == "roomwarp");
}
