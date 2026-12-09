using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class EmiRainReviewTests
{
    private const string Gif = "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";
    private const string Lines = "{\"version\":1,\"moments\":{\"m\":{\"priority\":3,\"scripted\":true,\"askOdds\":1.0}},\"pools\":{},\"asks\":[{\"id\":\"rain.ask\",\"moment\":\"m\",\"q\":\"rain?\",\"chips\":[\"yes\",\"no\"],\"effect\":\"rain\"}]}";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task IdleFlipGlitchesAndPointerActivityClosesIt()
    {
        var root = Directory.CreateTempSubdirectory("emi-review-").FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                Setup(); var oldPath = CorePaths.EffectiveAssetsProvider; bool oldGlass = CoreSettings.Current.EmiDeskGlass; bool oldOffers = CoreSettings.Current.EmiDeskOffers;
                EmiDeskWindow? w = null;
                try
                {
                    CorePaths.EffectiveAssetsProvider = () => root; CoreSettings.Current.EmiDeskGlass = true; CoreSettings.Current.EmiDeskOffers = false;
                    var dir = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(dir.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    var type = typeof(EmiDeskWindow);
                    // One glass director (b209): the idle flip is PollGlass's, and rain is one of its channels.
                    var oldPick = EmiDeskWindow.GlassPick;
                    EmiDeskWindow.GlassPick = _ => "rain";
                    try { w.PollGlass(DateTime.UtcNow.AddMinutes(2)); }
                    finally { EmiDeskWindow.GlassPick = oldPick; }
                    var glitch = Assert.IsType<Canvas>(type.GetField("_rainGlitch", Private)!.GetValue(w));
                    Assert.InRange(glitch.Children.Count, 3, 5);
                    Assert.NotEmpty(w.GlassHost.Children);
                    type.GetField("_rainOpened", Private)!.SetValue(w, DateTime.UtcNow.AddSeconds(-1));
                    type.GetMethod("RainTick", Private)!.Invoke(w, new object?[] { null, EventArgs.Empty });
                    Assert.Null(type.GetField("_rainGlitch", Private)!.GetValue(w));
                    var body = w.FindControl<Control>("BodyRoot")!;
                    var point = body.TranslatePoint(w.GlassRect.Center, w)!.Value;
                    w.MouseMove(point);
                    Assert.Empty(w.GlassHost.Children);
                    Assert.True(w.TryShowRainChannel());
                    var gear = w.FindControl<Button>("BtnGear")!;
                    gear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Empty(w.GlassHost.Children);
                    gear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(w.TryShowRainChannel());
                    var grip = w.FindControl<Control>("ResizeGrip")!;
                    var gripPoint = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), w)!.Value;
                    w.MouseDown(gripPoint, MouseButton.Left); w.MouseUp(gripPoint, MouseButton.Left);
                    Assert.Empty(w.GlassHost.Children);
                }
                finally { w?.ShutDown(); CorePaths.EffectiveAssetsProvider = oldPath; CoreSettings.Current.EmiDeskGlass = oldGlass; CoreSettings.Current.EmiDeskOffers = oldOffers; }
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(root, true); }
    }

    // WPF has no separate rain offer: the rain channel lands, fires glassOffer with channel=rain like every channel
    // (EmiDeskWindow.Glass.cs:386-419), and the question goes up through ShowAsk (Bubble.cs:596-650): ".", "..",
    // "...", then the question with its chip row 12 DIP under the bubble. GlassOfferForTest stands in for
    // EmiDeskService.Fire("glassOffer", {channel}) with this file's own lines.
    [Fact]
    public async Task FeasibleOfferAcceptsRainAndDismissalCancelsAnUnansweredOffer()
    {
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", "emi", "desk-lines.json")));
        var root = Directory.CreateTempSubdirectory("emi-ask-").FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                Setup(); var oldPath = CorePaths.EffectiveAssetsProvider; bool oldOffers = CoreSettings.Current.EmiDeskOffers; bool oldGlass = CoreSettings.Current.EmiDeskGlass;
                var oldBedtime = EmiState.Current.BedtimeUntil; EmiDeskWindow? w = null;
                var oldSituation = EmiLineEngine.AskSituationProbe; var oldFeasible = EmiLineEngine.EffectFeasibleProbe;
                ChaosGifCascadeOverlay? rain = null;
                var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var oldDecode = ChaosGifCascadeOverlay.BeforeDecodeForTests;
                // The accepted rain spawns its first clip at once and decodes a.gif on a worker (File.OpenRead
                // via SKCodec). EmiGifRain.Stop closes the window immediately but not that read, and Windows
                // refuses the folder delete below while it is open: every started decode is awaited first.
                Task? decodes = null;
                try
                {
                    CorePaths.EffectiveAssetsProvider = () => root; CoreSettings.Current.EmiDeskOffers = true; CoreSettings.Current.EmiDeskGlass = true;
                    EmiState.Current.BedtimeUntil = DateTime.MinValue;
                    Probes();
                    ChaosGifCascadeOverlay.CloseActive(); ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.BeforeDecodeForTests = path => { if (!string.Equals(path, Path.Combine(root, "images", "a.gif"), StringComparison.OrdinalIgnoreCase)) { oldDecode?.Invoke(path); return; } using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); entered.TrySetResult(true); release.Task.GetAwaiter().GetResult(); System.Threading.Thread.Sleep(1000); };
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    WireOffer(w);
                    // No pictures, no rain channel, so no offer.
                    Assert.False(w.TryShowRainChannel());
                    Assert.False(w.RainAskLive);
                    var dir = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(dir.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    LandRain(w);
                    Assert.True(w.RainAskLive);
                    AskCadence(w);
                    // One bubble on the layer: the chips are their own row beside it, never inside it.
                    var bubble = Assert.Single(w.BubbleHost.Children.OfType<Border>());
                    Assert.DoesNotContain(w.AskChipRow!, bubble.GetVisualDescendants());
                    Assert.InRange(Canvas.GetTop(w.AskChipRow!) - (Canvas.GetTop(bubble) + bubble.Bounds.Height), 11, 13);
                    Assert.False(w.TryShowRainChannel());
                    Chip(w, 0);
                    Assert.False(w.RainAskLive);
                    Assert.NotNull(EmiGifRain.LastPick);
                    await EmiGifRain.LastPick!; Dispatcher.UIThread.RunJobs();
                    Assert.True(ChaosGifCascadeOverlay.IsRaining);
                    rain = ChaosGifCascadeOverlay.Active;
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.False(rain!.PendingDecodes.IsCompleted); // The worker still owns the file.
                    decodes = ChaosGifCascadeOverlay.Active!.PendingDecodes;
                    EmiGifRain.Stop();
                    CloseRain(w); LandRain(w);
                    Assert.True(w.RainAskLive);
                    AskCadence(w);
                    var lastPick = EmiGifRain.LastPick;
                    ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
                    Chip(w, 0);
                    Assert.False(w.RainAskLive); Assert.Null(ChaosGifCascadeOverlay.Active);
                    Assert.Same(lastPick, EmiGifRain.LastPick);
                    CloseRain(w); LandRain(w); Assert.False(w.RainAskLive);
                    ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
                    CloseRain(w); LandRain(w); Assert.True(w.RainAskLive);
                    ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
                    typeof(EmiDeskWindow).GetMethod("RainTick", Private)!.Invoke(w, new object?[] { null, EventArgs.Empty });
                    Assert.False(w.RainAskLive);
                    Assert.False(w.AskLive);
                    ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
                    CloseRain(w); LandRain(w);
                    Assert.True(w.RainAskLive);
                    w.RunDismiss();
                    Assert.False(w.RainAskLive);
                    Assert.Null(ChaosGifCascadeOverlay.Active);
                }
                finally
                {
                    ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
                    EmiLineEngine.AskSituationProbe = oldSituation; EmiLineEngine.EffectFeasibleProbe = oldFeasible;
                    rain ??= ChaosGifCascadeOverlay.Active;
                    w?.ShutDown(); EmiGifRain.Stop();
                    var stillOpen = ChaosGifCascadeOverlay.Active?.PendingDecodes;
                    ChaosGifCascadeOverlay.CloseActive();
                    release.TrySetResult(true);
                    try
                    {
                        foreach (var t in new[] { decodes, stillOpen, rain?.PendingDecodes, ChaosGifCascadeOverlay.LastDecode })
                            if (t != null) await t.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                    finally { ChaosGifCascadeOverlay.BeforeDecodeForTests = oldDecode; }
                    Dispatcher.UIThread.RunJobs();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false; ChaosGifCascadeOverlay.ManualFramesForTests = false;
                    CorePaths.EffectiveAssetsProvider = oldPath; CoreSettings.Current.EmiDeskOffers = oldOffers; CoreSettings.Current.EmiDeskGlass = oldGlass; EmiState.Current.BedtimeUntil = oldBedtime;
                    Assert.True(rain == null || rain.PendingDecodes.IsCompleted);
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("lockdownTick")]
    [InlineData("lockdownYes")]
    [InlineData("intakeTick")]
    public async Task SafetyStateCancelsRainOffer(string scenario)
    {
        var root = Directory.CreateTempSubdirectory("emi-safety-").FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                Setup();
                var oldPath = CorePaths.EffectiveAssetsProvider;
                var oldOffers = CoreSettings.Current.EmiDeskOffers;
                bool oldGlass = CoreSettings.Current.EmiDeskGlass;
                var oldBedtime = EmiState.Current.BedtimeUntil;
                var oldLockdown = LockdownService.Current;
                var oldSituation = EmiLineEngine.AskSituationProbe; var oldFeasible = EmiLineEngine.EffectFeasibleProbe;
                using var lockdown = new LockdownService();
                EmiDeskWindow? w = null;
                IntakeHostWindow? intake = null;
                try
                {
                    LockdownService.Current = lockdown;
                    CorePaths.EffectiveAssetsProvider = () => root;
                    CoreSettings.Current.EmiDeskOffers = true; CoreSettings.Current.EmiDeskGlass = true;
                    EmiState.Current.BedtimeUntil = DateTime.MinValue;
                    Probes();
                    var dir = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(dir.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    WireOffer(w);
                    LandRain(w);
                    Assert.True(w.RainAskLive);
                    AskCadence(w);
                    if (scenario == "intakeTick") { intake = new IntakeHostWindow(); intake.Show(); }
                    else lockdown.Activate(TimeSpan.FromMinutes(30));
                    var lastPick = EmiGifRain.LastPick;
                    if (scenario == "lockdownYes") Chip(w, 0);
                    else typeof(EmiDeskWindow).GetMethod("RainTick", Private)!.Invoke(w, new object?[] { null, EventArgs.Empty });
                    Assert.False(w.RainAskLive);
                    Assert.False(w.AskLive);
                    Assert.Same(lastPick, EmiGifRain.LastPick);
                    CloseRain(w); LandRain(w);
                    Assert.False(w.RainAskLive);
                }
                finally
                {
                    intake?.Close(); w?.ShutDown(); EmiGifRain.Stop(); lockdown.Deactivate();
                    LockdownService.Current = oldLockdown;
                    EmiLineEngine.AskSituationProbe = oldSituation; EmiLineEngine.EffectFeasibleProbe = oldFeasible;
                    CorePaths.EffectiveAssetsProvider = oldPath; CoreSettings.Current.EmiDeskOffers = oldOffers; CoreSettings.Current.EmiDeskGlass = oldGlass;
                    EmiState.Current.BedtimeUntil = oldBedtime;
                }
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(root, true); }
    }

    // WPF has one CloseChannel for every channel (Glass.cs:440-491): a line she says over the live rain glass
    // closes it as a decline (Bubble.cs:526), exactly as it closes any other channel.
    [Fact]
    public async Task RainOfferStillsForTheProofFolder()
    {
        if (!Directory.Exists("C:/Projects")) return;
        const string dir = "C:/Projects/ccp-p9-proof/y25";
        Directory.CreateDirectory(dir);
        var root = Directory.CreateTempSubdirectory("emi-rain-still-").FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                Setup(); var oldPath = CorePaths.EffectiveAssetsProvider; bool oldGlass = CoreSettings.Current.EmiDeskGlass;
                var oldBedtime = EmiState.Current.BedtimeUntil;
                var oldSituation = EmiLineEngine.AskSituationProbe; var oldFeasible = EmiLineEngine.EffectFeasibleProbe;
                EmiDeskWindow? w = null;
                try
                {
                    CorePaths.EffectiveAssetsProvider = () => root; CoreSettings.Current.EmiDeskGlass = true;
                    EmiState.Current.BedtimeUntil = DateTime.MinValue;
                    Probes();
                    var images = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(images.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    WireOffer(w);
                    // The bubble layer only: the glass would show test pictures, and stills never show stand-ins.
                    void Shot(string name)
                    {
                        Dispatcher.UIThread.RunJobs(); w.UpdateLayout();
                        var host = w.BubbleHost;
                        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(host.Bounds.Width * 2)), Math.Max(1, (int)Math.Ceiling(host.Bounds.Height * 2)));
                        using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(192, 192));
                        bmp.Render(host);
                        bmp.Save(Path.Combine(dir, name + ".png"));
                    }
                    LandRain(w);
                    Shot("emi-01-rain-offer-dot");
                    w.AdvanceAskTimer(); w.AdvanceAskTimer();
                    Shot("emi-02-rain-offer-three-dots");
                    w.AdvanceAskTimer();
                    Shot("emi-03-rain-offer-question-chips-under");
                }
                finally
                {
                    EmiLineEngine.AskSituationProbe = oldSituation; EmiLineEngine.EffectFeasibleProbe = oldFeasible;
                    w?.ShutDown(); CorePaths.EffectiveAssetsProvider = oldPath; CoreSettings.Current.EmiDeskGlass = oldGlass; EmiState.Current.BedtimeUntil = oldBedtime;
                }
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ALineOverTheRainGlassClosesItAsADecline()
    {
        var root = Directory.CreateTempSubdirectory("emi-rain-line-").FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                Setup(); var oldPath = CorePaths.EffectiveAssetsProvider; bool oldGlass = CoreSettings.Current.EmiDeskGlass;
                var oldBedtime = EmiState.Current.BedtimeUntil; var oldFired = EmiDeskService.Instance.MomentFired;
                var fired = new System.Collections.Generic.List<string>();
                EmiDeskWindow? w = null;
                try
                {
                    CorePaths.EffectiveAssetsProvider = () => root; CoreSettings.Current.EmiDeskGlass = true;
                    EmiState.Current.BedtimeUntil = DateTime.MinValue;
                    var dir = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(dir.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    EmiLineEngine.Instance.ResetForTests();
                    w.GlassOfferForTest = _ => { };
                    LandRain(w);
                    Assert.NotEmpty(w.GlassHost.Children);
                    EmiDeskService.Instance.MomentFired = (m, _) => fired.Add(m);
                    w.SpeakLine(new LineDraw("say", "test", "hi", "^_^", null, 3, false, 0), EmiLineEngine.FromJson(Lines));
                    Assert.Empty(w.GlassHost.Children);
                    Assert.Contains("effectDeclined", fired);
                }
                finally
                {
                    EmiDeskService.Instance.MomentFired = oldFired; EmiLineEngine.Instance.ResetForTests();
                    w?.ShutDown(); CorePaths.EffectiveAssetsProvider = oldPath; CoreSettings.Current.EmiDeskGlass = oldGlass; EmiState.Current.BedtimeUntil = oldBedtime;
                }
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(root, true); }
    }

    // The service's probes look at the shared desk, which these tests do not register: stand in for them.
    private static void Probes()
    {
        EmiLineEngine.Instance.ResetForTests();
        EmiLineEngine.AskSituationProbe = () => true;
        EmiLineEngine.EffectFeasibleProbe = effect => string.Equals(effect?.Trim(), "rain", StringComparison.OrdinalIgnoreCase) && EmiGifRain.Images().Count > 0;
    }

    private static void WireOffer(EmiDeskWindow w) => w.GlassOfferForTest = channel =>
    {
        var engine = EmiLineEngine.FromJson(Lines);
        var ctx = EmiLineEngine.ToCtx(new { channel });
        engine.Draw("m", ctx);
        var ask = engine.DrawAsk("m", ctx);
        if (ask != null) w.ShowAsk(ask, engine);
    };

    private static void LandRain(EmiDeskWindow w)
    {
        Assert.True(w.TryShowRainChannel());
        typeof(EmiDeskWindow).GetField("_rainOpened", Private)!.SetValue(w, DateTime.UtcNow.AddSeconds(-1));
        typeof(EmiDeskWindow).GetMethod("RainTick", Private)!.Invoke(w, new object?[] { null, EventArgs.Empty });
    }

    // Between offers: the glass off and any reply chain finished, as the desk would be before its next idle flip.
    private static void CloseRain(EmiDeskWindow w)
    {
        typeof(EmiDeskWindow).GetMethod("CloseRainGlass", Private)!.Invoke(w, new object[] { false, true });
        w.CancelChain();
        // The decline's wordless effectDeclined hold (1.4 s on the shared engine) has long ended by then.
        EmiLineEngine.Instance.ResetForTests();
    }

    private static void AskCadence(EmiDeskWindow w)
    {
        Assert.Equal(".", w.BubbleText);
        w.AdvanceAskTimer(); Assert.Equal("..", w.BubbleText);
        w.AdvanceAskTimer(); Assert.Equal("...", w.BubbleText);
        Assert.False(w.AskChipRow!.IsVisible);
        w.AdvanceAskTimer(); Assert.Equal("rain?", w.BubbleText);
        Assert.True(w.AskChipRow.IsVisible);
        Assert.Equal(2, w.AskChipRow.Children.Count);
        w.UpdateLayout();
    }

    private static void Chip(EmiDeskWindow w, int index) =>
        Assert.IsType<Button>(w.AskChipRow!.Children[index]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
}
