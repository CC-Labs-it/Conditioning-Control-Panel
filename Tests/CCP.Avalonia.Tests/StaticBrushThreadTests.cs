using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Billboard;
using ConditioningControlPanel.Avalonia.Controls.HelpLoops;
using ConditioningControlPanel.Avalonia.Controls.HelpLoops.Scenes;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Controls.Invites;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Avalonia.Views.Windows.WelcomeShow;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Verifies static brushes, pens, drawings and geometries survive off-dispatcher init and render on the UI thread.</summary>
public sealed class StaticBrushThreadTests
{
    internal sealed record CollectedResources(List<IBrush> Brushes, List<IPen> Pens, List<Drawing> Drawings, List<Geometry> Geometries);

    internal static CollectedResources CollectStaticResourcesOffDispatcher(params Type[] types) =>
        CollectStaticResourcesOffDispatcher(types, null);

    internal static CollectedResources CollectStaticResourcesOffDispatcher(Type[] types, Action<List<IBrush>, List<IPen>>? extra)
    {
        var brushes = new List<IBrush>();
        var pens = new List<IPen>();
        var drawings = new List<Drawing>();
        var geometries = new List<Geometry>();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                foreach (var type in types)
                    foreach (var field in type.GetFields(flags))
                        Harvest(field.GetValue(null), brushes, pens, drawings, geometries);
                extra?.Invoke(brushes, pens);
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true, Name = "StaticBrushOffDispatcherProbe" };
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        return new CollectedResources(brushes, pens, drawings, geometries);
    }

    private static void Harvest(object? value, List<IBrush> brushes, List<IPen> pens, List<Drawing> drawings, List<Geometry> geometries)
    {
        switch (value)
        {
            case null: return;
            case IBrush b: brushes.Add(b); return;
            case IPen p: pens.Add(p); return;
            case Drawing d: drawings.Add(d); return;
            case Geometry g: geometries.Add(g); return;
            case IDictionary dict:
                foreach (var v in dict.Values) Harvest(v, brushes, pens, drawings, geometries);
                return;
            case IEnumerable seq when value is not string:
                foreach (var item in seq) Harvest(item, brushes, pens, drawings, geometries);
                return;
        }
    }

    internal static void RenderCollectedOnDispatcher(CollectedResources resources, Func<Control[]>? createControls = null) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            var host = new StackPanel();
            host.Children.Add(new ResourceProbeControl(resources) { Width = 32, Height = 32 });
            if (createControls != null)
                foreach (var control in createControls()) host.Children.Add(control);
            var window = new Window { Width = 360, Height = 760, Content = host };
            window.Show();
            try { HeadlessRendering.RenderLiveTree(window); }
            finally { window.Close(); }
        });

    private sealed class ResourceProbeControl(CollectedResources resources) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var rect = new Rect(0, 0, 16, 16);
            var (a, b) = (new Point(0, 0), new Point(16, 16));
            foreach (var brush in resources.Brushes) context.DrawRectangle(brush, null, rect);
            foreach (var pen in resources.Pens) context.DrawLine(pen, a, b);
            foreach (var drawing in resources.Drawings) drawing.Draw(context);
            foreach (var geometry in resources.Geometries) context.DrawGeometry(Brushes.White, null, geometry);
        }
    }

    [Fact]
    public void PartA_ControlsAndSuper_StaticBrushesReadOffDispatcherThenRenderedOnDispatcher()
    {
        AvaloniaTestDispatcher.Run(ShellTestPlatform.Ensure);
        var collected = CollectStaticResourcesOffDispatcher(
            typeof(SuperBox), typeof(SuperCorner), typeof(ChasterRailChip), typeof(ChasterReceiptView),
            typeof(LanguageFlag), typeof(DiscordHouseArt),
            typeof(WebAppHouseArt), typeof(RemixHouseArt), typeof(WheelArtView), typeof(EmberAttribution));
        Assert.NotEmpty(collected.Brushes);
        Assert.NotEmpty(collected.Pens);
        // Lazy Drawing/Geometry caches may already be filled by an earlier UI-thread render; the probe draws them either way.
        RenderCollectedOnDispatcher(collected, () => new Control[]
        {
            new SuperBox { Kind = SuperEffect.Scrawl },
            new SuperCorner(SuperEffect.Scrawl, bottomRight: false),
            new WheelArtView { Width = 160, Height = 100 },
            new ChasterRailChip { Width = 72 },
            new DiscordHouseArt { Width = 160, Height = 100 },
            new WebAppHouseArt { Width = 160, Height = 100 },
            new RemixHouseArt { Width = 160, Height = 100 },
        });
    }

    [Fact]
    public void PartB_HelpLoopsAndChaos_StaticBrushesReadOffDispatcherThenRenderedOnDispatcher()
    {
        AvaloniaTestDispatcher.Run(ShellTestPlatform.Ensure);
        var collected = CollectStaticResourcesOffDispatcher(
            typeof(BubbleCountLoop), typeof(GazeMinigameLoop), typeof(IntensityRampLoop),
            typeof(LockCardLoop), typeof(PresetsLoop), typeof(SubliminalsLoop),
            typeof(WebcamCalibrationLoop), typeof(ChaosHubWindow), typeof(ChaosPopText),
            typeof(ChaosSlotPickerWindow), typeof(ChaosToyButtonWindow), typeof(ChaosWaveTimerWindow));
        Assert.NotEmpty(collected.Brushes);
        Assert.NotEmpty(collected.Pens);
        Assert.Empty(collected.Drawings);

        var oldSettings = CoreSettings.ServiceProvider;
        var oldRaf = HelpLoopView.RequestAnimationFrame;
        var settingsDir = Path.Combine(Path.GetTempPath(), "ccp-static-brush-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        var settings = new SettingsService(Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        HelpLoopView.RequestAnimationFrame = (_, _) => { };
        try
        {
            HelpLoopView? bubbleView = null;
            HelpLoopView? rampView = null;
            RenderCollectedOnDispatcher(collected, () =>
            {
                bubbleView = new HelpLoopView(new BubbleCountLoop()) { Width = 160, Height = 90 };
                rampView = new HelpLoopView(new IntensityRampLoop()) { Width = 160, Height = 90 };
                return new Control[] { bubbleView, rampView };
            });
            Assert.False(bubbleView!.Failed);
            Assert.False(rampView!.Failed);

            AvaloniaTestDispatcher.Run(() =>
            {
                var pop = new ChaosPopText();
                pop.Show();
                try { HeadlessRendering.RenderLiveTree(pop); }
                finally { pop.Close(); }
            });
        }
        finally
        {
            CoreSettings.ServiceProvider = oldSettings;
            HelpLoopView.RequestAnimationFrame = oldRaf;
            try { Directory.Delete(settingsDir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void PartC_ViewsControls_StaticBrushesReadOffDispatcherThenRenderedOnDispatcher()
    {
        AvaloniaTestDispatcher.Run(ShellTestPlatform.Ensure);
        var collected = CollectStaticResourcesOffDispatcher(
            typeof(AccountSettingsSection), typeof(WorkshopLibraryCell), typeof(DailyQuestCard),
            typeof(FriendsDrawer), typeof(InvitePanel), typeof(LeashAskCard),
            typeof(LeashExplainWindow), typeof(LeashGateCard), typeof(LeashHolderCard),
            typeof(LeashSelfCard), typeof(SectionTabStrip));
        Assert.Equal(63, collected.Brushes.Count);   // + FriendsDrawer.Ground (dare picker ground, immutable), + LeashHolderCard.SheetBack (sheet card, immutable), + LeashGateCard Rim, PipIdle, ExitGround, BarTrack (WPF leash look, immutable)
        // lane y46, all immutable: + FriendsDrawer.PanelRing, - ButtonBg / PokeInk (DareLook stamps now), + LeashHolderCard
        // HelpFill / HelpRim / Shade, - LeashSelfCard.Ink (LeashLook chunkies).
        Assert.Empty(collected.Pens);
        Assert.Empty(collected.Drawings);
        RenderCollectedOnDispatcher(collected, () =>
        {
            var strip = new SectionTabStrip { MotionOverride = MotionLevel.Off };
            strip.Show(NavSections.Play, "dashboard");
            return new Control[]
            {
                new DailyQuestCard { Width = 280, Height = 160 },
                strip,
            };
        });
    }

    [Fact]
    public void PartD_FeaturesAndOverlays_StaticBrushesReadOffDispatcherThenRenderedOnDispatcher()
    {
        AvaloniaTestDispatcher.Run(ShellTestPlatform.Ensure);
        var bubbleLayer = typeof(BubbleOverlayWindow).GetNestedType("Layer", BindingFlags.NonPublic);
        var cursorDrawing = typeof(GazeDebugCursor).GetNestedType("CursorDrawing", BindingFlags.NonPublic);
        Assert.NotNull(bubbleLayer);
        Assert.NotNull(cursorDrawing);

        var collected = CollectStaticResourcesOffDispatcher(
            new[]
            {
                typeof(FlashFeatureControl),
                typeof(BubbleOverlayWindow),
                bubbleLayer!,
                typeof(ChasterBookedPop.PopStage),
                cursorDrawing!,
                typeof(KnockCard),
                typeof(SpeakCueOverlay),
            },
            (brushes, pens) =>
            {
                var tintGradient = typeof(BubbleOverlayWindow).GetMethod("TintGradient", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(tintGradient);
                brushes.Add((IBrush)tintGradient!.Invoke(null, new object[] { 0xFFAA55CCu, 1.0 })!);
                // The Froth gold rim's cached pens (WPF 7 and 3 DIP), built off the dispatcher like the rest.
                var rimPens = typeof(BubbleOverlayWindow).GetNestedType("Layer", BindingFlags.NonPublic)!
                    .GetMethod("FrothRimPens", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(rimPens);
                var (halo, line) = ((IPen, IPen))rimPens!.Invoke(null, new object[] { 1.25 })!;
                pens.Add(halo);
                pens.Add(line);
            });

        Assert.Equal(23, collected.Brushes.Count);   // - the gaze cursor's four Avalonia brushes: it draws WPF's Skia sprite now (audit c31 item 16)   // + BubbleOverlay Brittle CrackBrush and BrittleGlow (Brittle glass port); + the Froth rim gold and glow
        // The tint lost its 3 px ring (WPF has none); + the two Froth rim pens. The fuse ring cache fills as other
        // tests draw live bubbles, so its entries are counted as they stand (the count was order-dependent before).
        var fuseCache = (System.Collections.IDictionary)typeof(BubbleOverlayWindow)
            .GetField("FuseCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        // The echo ring's pen cache fills the same way when an earlier test drew an echo bubble (seen red in a batch, green alone).
        var echoPens = (System.Collections.IDictionary)typeof(BubbleOverlayWindow).GetNestedType("Layer", BindingFlags.NonPublic)!
            .GetField("EchoPens", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.Equal(4 + fuseCache.Count + echoPens.Count, collected.Pens.Count);   // - the gaze cursor rim pen (Skia now)
        Assert.Empty(collected.Drawings);

        RenderCollectedOnDispatcher(collected, () =>
        {
            var stage = new ChasterBookedPop.PopStage(BookedPopLayout.For(MotionLevel.Off), 0);
            stage.Paint("+3:00", BookedFlashPlan.AddColour, "attention");
            return new Control[]
            {
                FlashFeatureControl.NewV2Badge(default),
                stage,
            };
        });

        AvaloniaTestDispatcher.Run(() =>
        {
            var cue = new SpeakCueOverlay();
            cue.Show();
            try { HeadlessRendering.RenderLiveTree(cue); }
            finally { cue.Close(); }

            var cursor = new GazeDebugCursor(null, _ => { });
            cursor.Show();
            try
            {
                Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), cursor.BloomColor);
                cursor.SetLocked(true);
                Assert.Equal(Color.FromRgb(0xFF, 0xD0, 0x80), cursor.BloomColor);
                HeadlessRendering.RenderLiveTree(cursor);
            }
            finally { cursor.Close(); }
        });
    }

    [Fact]
    public void PartE_DialogsTabsAndWindows_StaticBrushesReadOffDispatcherThenRenderedOnDispatcher()
    {
        AvaloniaTestDispatcher.Run(ShellTestPlatform.Ensure);
        var collected = CollectStaticResourcesOffDispatcher(
            typeof(VaultGateDialog), typeof(LobbyCardView), typeof(AwarenessTabView),
            typeof(BlinkTrainerTabView), typeof(ChasterTabView), typeof(QuestsTabView),
            typeof(RemoteControlTabView), typeof(StudioTabView), typeof(EmiCodexWindow),
            typeof(BrowsingPainter), typeof(LauncherMediaDialog), typeof(MainShellWindow),
            typeof(FirstShowEffects));
        Assert.Equal(81, collected.Brushes.Count);   // the Studio rack's two picture masks left with its pictures (2026-12-24)
        Assert.Empty(collected.Pens);
        Assert.Empty(collected.Drawings);
        RenderCollectedOnDispatcher(collected, () =>
        {
            var browsingHost = new Canvas { Width = 152, Height = 100 };
            var painter = new BrowsingPainter(152, 100);
            painter.Attach(browsingHost);
            painter.Tick(0);
            return new Control[]
            {
                browsingHost,
                new FirstShowEffects { Width = 160, Height = 120 },
            };
        });
    }
}
