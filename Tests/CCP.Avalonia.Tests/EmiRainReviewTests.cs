using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
                    ChaosGifCascadeOverlay.CloseActive(); ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.BeforeDecodeForTests = path => { if (!string.Equals(path, Path.Combine(root, "images", "a.gif"), StringComparison.OrdinalIgnoreCase)) { oldDecode?.Invoke(path); return; } using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); entered.TrySetResult(true); release.Task.GetAwaiter().GetResult(); System.Threading.Thread.Sleep(1000); };
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m");
                    Assert.False(w.RainAskLive);
                    var dir = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(dir.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m");
                    Assert.True(w.RainAskLive);
                    Assert.False(w.TryShowRainChannel());
                    var border = Assert.IsType<Border>(Assert.Single(w.BubbleHost.Children));
                    var panel = Assert.IsType<StackPanel>(border.Child);
                    var chips = Assert.IsType<StackPanel>(panel.Children[1]);
                    Assert.IsType<Button>(chips.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(w.RainAskLive);
                    Assert.NotNull(EmiGifRain.LastPick);
                    await EmiGifRain.LastPick!; Dispatcher.UIThread.RunJobs();
                    Assert.True(ChaosGifCascadeOverlay.IsRaining);
                    rain = ChaosGifCascadeOverlay.Active;
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.False(rain!.PendingDecodes.IsCompleted); // The worker still owns the file.
                    decodes = ChaosGifCascadeOverlay.Active!.PendingDecodes;
                    EmiGifRain.Stop();
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m");
                    Assert.True(w.RainAskLive);
                    var lastPick = EmiGifRain.LastPick;
                    ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
                    border = Assert.IsType<Border>(Assert.Single(w.BubbleHost.Children));
                    panel = Assert.IsType<StackPanel>(border.Child); chips = Assert.IsType<StackPanel>(panel.Children[1]);
                    Assert.IsType<Button>(chips.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(w.RainAskLive); Assert.Null(ChaosGifCascadeOverlay.Active);
                    Assert.Same(lastPick, EmiGifRain.LastPick);
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m"); Assert.False(w.RainAskLive);
                    ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m"); Assert.True(w.RainAskLive);
                    ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
                    typeof(EmiDeskWindow).GetMethod("RainTick", Private)!.Invoke(w, new object?[] { null, EventArgs.Empty });
                    Assert.False(w.RainAskLive);
                    ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m");
                    Assert.True(w.RainAskLive);
                    w.RunDismiss();
                    Assert.False(w.RainAskLive);
                    Assert.Null(ChaosGifCascadeOverlay.Active);
                }
                finally
                {
                    ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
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
                var oldBedtime = EmiState.Current.BedtimeUntil;
                var oldLockdown = LockdownService.Current;
                using var lockdown = new LockdownService();
                EmiDeskWindow? w = null;
                IntakeHostWindow? intake = null;
                try
                {
                    LockdownService.Current = lockdown;
                    CorePaths.EffectiveAssetsProvider = () => root;
                    CoreSettings.Current.EmiDeskOffers = true;
                    EmiState.Current.BedtimeUntil = DateTime.MinValue;
                    var dir = Directory.CreateDirectory(Path.Combine(root, "images"));
                    File.WriteAllBytes(Path.Combine(dir.FullName, "a.gif"), Convert.FromBase64String(Gif));
                    w = new EmiDeskWindow(); w.Show(); Dispatcher.UIThread.RunJobs();
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m");
                    Assert.True(w.RainAskLive);
                    if (scenario == "intakeTick") { intake = new IntakeHostWindow(); intake.Show(); }
                    else lockdown.Activate(TimeSpan.FromMinutes(30));
                    var lastPick = EmiGifRain.LastPick;
                    if (scenario == "lockdownYes")
                        typeof(EmiDeskWindow).GetMethod("AnswerRainOffer", Private)!.Invoke(w, new object[] { 0 });
                    else
                        typeof(EmiDeskWindow).GetMethod("RainTick", Private)!.Invoke(w, new object?[] { null, EventArgs.Empty });
                    Assert.False(w.RainAskLive);
                    Assert.Same(lastPick, EmiGifRain.LastPick);
                    w.FireRainOffer(EmiLineEngine.FromJson(Lines), "m");
                    Assert.False(w.RainAskLive);
                }
                finally
                {
                    intake?.Close(); w?.ShutDown(); EmiGifRain.Stop(); lockdown.Deactivate();
                    LockdownService.Current = oldLockdown;
                    CorePaths.EffectiveAssetsProvider = oldPath; CoreSettings.Current.EmiDeskOffers = oldOffers;
                    EmiState.Current.BedtimeUntil = oldBedtime;
                }
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
}
