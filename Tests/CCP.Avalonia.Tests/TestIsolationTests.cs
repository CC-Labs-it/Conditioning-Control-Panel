using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using System;
using System.IO;
using System.Linq;
using Avalonia.Headless;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel;
using Xunit;
using PanicAftermath = ConditioningControlPanel.Services.Safety.PanicAftermath;
using static ConditioningControlPanel.Services.Safety.PanicAftermath;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Proves the assembly-wide <see cref="IsolateProcessStateAttribute"/> hook covers the
/// seams that leaked before (PLAYBOOK P02) and really puts each one back.</summary>
public class TestIsolationTests
{
    [Fact]
    public void AssemblyBootstrapProvidesPortableFontsBeforeAnyFixtureSetup() =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            foreach (var family in new[] { "Segoe UI Black, Segoe UI", "Fredoka, Segoe UI" })
            {
                var text = new global::Avalonia.Controls.TextBlock
                {
                    Text = "Lobby 123",
                    FontFamily = new global::Avalonia.Media.FontFamily(family),
                    FontWeight = global::Avalonia.Media.FontWeight.Black,
                };
                text.Measure(global::Avalonia.Size.Infinity);
                Assert.True(text.DesiredSize.Width > 0, family);
                Assert.True(text.DesiredSize.Height > 0, family);
            }
            Assert.True(global::Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(
                new global::Avalonia.Media.Typeface("Fredoka"), out var display));
            Assert.Equal("Fredoka", display!.FamilyName);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeftoverShellIsClosedEvenWhenLockdownOrTrayVetoesUserClose(bool lockdown) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            var old = ConditioningControlPanel.Services.LockdownService.Current;
            var ld = new ConditioningControlPanel.Services.LockdownService();
            var active = typeof(ConditioningControlPanel.Services.LockdownService).GetField("_isActive",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var oldSandboxed = ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.TraySandboxed;
            var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            var closed = false;
            shell.Closed += (_, _) => closed = true;
            try
            {
                shell.Show();
                if (lockdown)
                {
                    active.SetValue(ld, true);
                    ConditioningControlPanel.Services.LockdownService.Current = ld;
                }
                else
                {
                    ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.TraySandboxed = () => true;
                    shell.CreateTray();
                    shell.TrayHostPresent = () => true;
                }
                var listeners = typeof(ConditioningControlPanel.Avalonia.Views.Controls.Leash.LeashAskWindow)
                    .GetField("CurrentClosed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                bool Listening() => ((System.Delegate?)listeners.GetValue(null))?.GetInvocationList()
                    .Any(handler => ReferenceEquals(handler.Target, shell)) == true;
                Assert.True(Listening());
                shell.Close();
                Assert.False(closed); // A real user close is refused or hides the window.
                OpenWindows.CloseLeftovers();
                Assert.True(closed);
                Assert.False(Listening()); // The old shell must not open offers in later tests.
            }
            finally
            {
                shell.MarkExitRequestedForTest();
                shell.Close();
                shell.Tray?.Dispose();
                active.SetValue(ld, false);
                ConditioningControlPanel.Services.LockdownService.Current = old;
                ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.TraySandboxed = oldSandboxed;
                ld.Dispose();
            }
        });

    [Fact]
    public void EmiOfferProbesAreInstalledBeforeTheSnapshot()
    {
        var ask = ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.AskSituationProbe;
        var effect = ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.EffectFeasibleProbe;
        Assert.NotNull(ask);
        Assert.NotNull(effect);
        var snapshot = ProcessStateSnapshot.Take();
        try
        {
            ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.AskSituationProbe = null;
            ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.EffectFeasibleProbe = null;
            snapshot.Restore();
            Assert.Same(ask, ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.AskSituationProbe);
            Assert.Same(effect, ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.EffectFeasibleProbe);
        }
        finally
        {
            ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.AskSituationProbe = ask;
            ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.EffectFeasibleProbe = effect;
        }
    }

    [Fact]
    public void MotionPreferenceCacheIsRestoredWithItsTimestamp() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var oldProbe = UiMotionPreference.OsProbe;
        try
        {
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;
            Assert.True(UiMotionPreference.AnimationsEnabled);
            // Keep the cache fresh throughout the snapshot and assertion, even on a busy runner.
            UiMotionPreference.CacheStamp = System.Environment.TickCount64 + 60_000;
            var snapshot = ProcessStateSnapshot.Take();

            UiMotionPreference.OsProbe = () => false;
            UiMotionPreference.CacheStamp = long.MinValue;
            Assert.False(UiMotionPreference.AnimationsEnabled);
            snapshot.Restore();

            Assert.True(UiMotionPreference.AnimationsEnabled);
        }
        finally
        {
            UiMotionPreference.OsProbe = oldProbe;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
    });

    /// <summary>A real-clock grace pause left its dedup stamp on the overlay singleton, and a later test's
    /// stepped 2026-01-01 clock saw its first Esc as a duplicate press (MandatoryVideoOverlayTests).</summary>
    [Fact]
    public void RestorePutsTheVideoOverlaysGraceStampAndClockBack() => AvaloniaTestDispatcher.Run(() =>
    {
        var o = ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        var stamp = typeof(ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay)
            .GetField("_lastGraceUtc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var (oldStamp, oldTime) = ((System.DateTime)stamp.GetValue(o)!, o.Time);
        try
        {
            var snapshot = ProcessStateSnapshot.Take();
            stamp.SetValue(o, System.DateTime.UtcNow);   // what TryGracePause on the system clock leaves
            o.Time = new FixedClock();
            snapshot.Restore();
            Assert.Equal(oldStamp, (System.DateTime)stamp.GetValue(o)!);
            Assert.Same(oldTime, o.Time);
        }
        finally { stamp.SetValue(o, oldStamp); o.Time = oldTime; }
    });

    private sealed class FixedClock : System.TimeProvider
    {
        public override global::System.DateTimeOffset GetUtcNow() => new(2026, 1, 1, 0, 0, 0, global::System.TimeSpan.Zero);
    }

    [Fact]
    public void VideoQuarantineIsRestored() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var field = typeof(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost).GetField("_videoQuarantineUntilUtc",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var original = field.GetValue(null);
        try
        {
            var snapshot = ProcessStateSnapshot.Take();
            field.SetValue(null, System.DateTime.MaxValue);
            snapshot.Restore();
            Assert.Equal(original, field.GetValue(null));
        }
        finally { field.SetValue(null, original); }
    });

    [Fact]
    public void AModThemeRepaintIsPutBackForTheNextTest() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        // MainShellWindow.RefreshThemeAwareElements writes the active mod's tint over the authored Colors.xaml and
        // Brushes.xaml at the top level of the app resources; CCP Default's #E84393 must not reach the next test.
        var res = Application.Current!.Resources;
        Assert.False(res.ContainsKey("TransparentPink20Brush"));
        Assert.True(Application.Current.TryGetResource("TransparentPink20", null, out var authored));
        var snapshot = ProcessStateSnapshot.Take(repairLateWrites: false);
        res["TransparentPink20"] = Color.Parse("#20E84393");
        res["TransparentPink20Brush"] = new SolidColorBrush(Color.Parse("#20E84393"));
        snapshot.Restore();
        Assert.False(res.ContainsKey("TransparentPink20Brush"));
        Assert.False(res.ContainsKey("TransparentPink20"));
        Assert.True(Application.Current.TryGetResource("TransparentPink20", null, out var after));
        Assert.Equal(authored, after);
        Assert.Equal(Color.Parse("#20FF69B4"), after);
    });

    [Fact]
    public void SnapshotRestoresTheBrowserVideoClaim() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow.EndWebVideo();
        var snapshot = ProcessStateSnapshot.Take();
        try
        {
            ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow.BeginWebVideoTakeover();
            Assert.True(ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow.WebVideoClaimed);
            snapshot.Restore();
            Assert.False(ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow.WebVideoClaimed);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow.EndWebVideo(); }
    });

    [Fact]
    public void HeadlessBootstrapIncludesShippedFontFallbacks() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        foreach (var family in new[] { "Segoe UI Black, Segoe UI", "Comic Sans MS, Segoe UI", "Consolas, Courier New" })
            Assert.NotNull(new global::Avalonia.Media.Typeface(family,
                weight: global::Avalonia.Media.FontWeight.Black).GlyphTypeface);
    });

    [Fact]
    public void TheHookRegistersTheHeadsFonts() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        Assert.NotNull(global::Avalonia.Application.Current);
        var face = new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily(
            global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter));
        Assert.NotNull(face.GlyphTypeface);
    });

    /// <summary>The first test in a testhost decides the Avalonia platform for every later one. A setup
    /// with headless drawing (no Skia) made later text measure differently and bitmaps read garbage, so
    /// ChasterRaffleCardLayout, BlinkTrainerSession and EmiBookDemo failed only after it (flake-layout).</summary>
    [Fact]
    public void EveryPlatformSetupUsesSkiaDrawing()
    {
        var bad = Directory.EnumerateFiles(Path.GetDirectoryName(Here())!, "*.cs", SearchOption.AllDirectories) // every test project
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f =>
            {
                var code = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(f), @"@""(?:[^""]|"""")*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'|//[^\n]*|/\*.*?\*/", "",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                return System.Text.RegularExpressions.Regex.Matches(code, @"\.UseHeadless\(")
                    .Where(m => !code.Substring(m.Index, System.Math.Min(160, code.Length - m.Index)).Contains("UseHeadlessDrawing = false")
                             || !code.Substring(System.Math.Max(0, m.Index - 160), System.Math.Min(160, m.Index)).Contains("UseSkia()"))
                    .Select(_ => Path.GetFileName(f));
            }).ToList();
        Assert.Empty(bad);
    }

    [Theory]
    [InlineData("fonts:Inter#Inter")]
    [InlineData("Consolas, Courier New")]
    [InlineData("Segoe UI")]
    [InlineData("Segoe UI Black")]
    public void SharedSetupResolvesUiFontsBeforeAnyTest(string family) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            Assert.NotNull(global::Avalonia.Application.Current);
            foreach (var weight in new[] { global::Avalonia.Media.FontWeight.Normal, global::Avalonia.Media.FontWeight.Bold })
                Assert.True(global::Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(
                    new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily(family), weight: weight), out _), family);
        });

    [Fact]
    public void SharedPlatformLoadsBundledFontsBeforeAnyTestSetup()
    {
        Assert.NotNull(global::Avalonia.Application.Current);
        Assert.Equal(new global::Avalonia.Media.FontFamily(
                ConditioningControlPanel.Avalonia.Platform.AppFonts.Default).Name,
            global::Avalonia.Media.FontManager.Current.DefaultFontFamily.Name);
        foreach (var family in new[] { ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter,
                     ConditioningControlPanel.Avalonia.Platform.AppFonts.UiSans,
                     ConditioningControlPanel.Avalonia.Platform.AppFonts.Fredoka,
                     ConditioningControlPanel.Avalonia.Platform.AppFonts.Mono })
            Assert.NotNull(new global::Avalonia.Media.Typeface(family,
                weight: global::Avalonia.Media.FontWeight.Bold).GlyphTypeface);
    }

    [Fact]
    public void SharedSetupRegistersBundledFonts() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Equal(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Default), global::Avalonia.Media.FontManager.Current.DefaultFontFamily);
        Assert.Equal(new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Fredoka)).GlyphTypeface.FamilyName, new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily("Fredoka")).GlyphTypeface.FamilyName);
    });

    [Fact]
    public void SharedPlatformUsesTheProductionFontConfiguration() =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            Assert.IsType<AvApp>(global::Avalonia.Application.Current);
            Assert.Equal(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Default),
                global::Avalonia.Media.FontManager.Current.DefaultFontFamily);
            var face = new global::Avalonia.Media.Typeface(
                new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter),
                weight: global::Avalonia.Media.FontWeight.Bold);
            Assert.True(global::Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(face, out var glyph), "bundled bold Inter must resolve without system fonts");
            Assert.Equal("Inter", glyph!.FamilyName);
        });

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string p = "") => Path.GetDirectoryName(p)!;

    // Run this alone in a fresh testhost: no fixture may decide the process-wide font setup.
    [Fact]
    public System.Threading.Tasks.Task TheHookInitializesTheShippedFontsBeforeAnyFixture() =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(() =>
        {
            Assert.IsType<AvApp>(global::Avalonia.Application.Current);
            foreach (var name in new[] { "fonts:Inter#Inter", "Fredoka, Segoe UI" })
            {
                var face = new global::Avalonia.Media.Typeface(name);
                Assert.True(global::Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(face, out var glyphs), name);
                Assert.True(glyphs!.CharacterToGlyphMap.TryGetGlyph('A', out var glyph));
                Assert.NotEqual((ushort)0, glyph);
            }
            return System.Threading.Tasks.Task.CompletedTask;
        });

    [Fact]
    public void EveryTestStartsWithPortableFonts() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        Assert.IsType<AvApp>(global::Avalonia.Application.Current);
        foreach (var (family, expected) in new[]
        {
            (ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter, "Inter"),
            (ConditioningControlPanel.Avalonia.Platform.AppFonts.Fredoka, "Fredoka"),   // static instances; Bold is Fredoka Bold, not the variable font's Light default
            (ConditioningControlPanel.Avalonia.Platform.AppFonts.Mono, "Noto Sans Mono"),
        })
        {
            var face = new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily(family),
                global::Avalonia.Media.FontStyle.Normal, global::Avalonia.Media.FontWeight.Bold);
            Assert.True(global::Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(face, out var glyphs), family);
            Assert.Equal(expected, glyphs!.FamilyName);
        }
    });

    [Fact]
    public async System.Threading.Tasks.Task BundledFontsAreReadyBeforeAnyFixtureChoosesThePlatform()
    {
        await CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(() =>
        {
            // Model a fixture that only asks for Skia/headless. The shared hook must have
            // already installed the production font collections and family mappings.
            if (global::Avalonia.Application.Current is null)
                global::Avalonia.AppBuilder.Configure<AvApp>()
                    .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            foreach (var family in new[] { "fonts:Inter#Inter", "Fredoka" })
            {
                var typeface = new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily(family));
                Assert.Contains(family.Contains("Inter") ? "Inter" : family, typeface.GlyphTypeface.FamilyName);
            }
            return System.Threading.Tasks.Task.CompletedTask;
        });
    }

    [Fact]
    public void EveryTestStartsWithProductionFonts() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        Assert.IsType<AvApp>(global::Avalonia.Application.Current);
        Assert.Equal(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Default).Name, global::Avalonia.Media.FontManager.Current.DefaultFontFamily.Name);
        var text = new global::Avalonia.Controls.TextBlock
        {
            Text = "[ eyes closed ]",
            FontFamily = new global::Avalonia.Media.FontFamily("Consolas, Courier New"),
            FontWeight = global::Avalonia.Media.FontWeight.Bold
        };
        text.Measure(new global::Avalonia.Size(400, 100));
        Assert.True(text.DesiredSize.Width > 0);
        Assert.True(text.DesiredSize.Height > 0);
    });


    [Theory]
    [InlineData("fonts:Inter#Inter")]
    [InlineData("Fredoka")]
    public void SharedBootstrapRegistersFontsBeforeTheTestBody(string family) => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        Assert.NotNull(global::Avalonia.Application.Current);
        Assert.True(global::Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(new global::Avalonia.Media.Typeface(family), out var glyphs));
        Assert.NotNull(glyphs);
    });

    /// <summary>The isolation hook supplies desktop fonts before any fixture, independent of test order.</summary>
    [Fact]
    public void TheHookProvidesDesktopFontsBeforeAnyFixture() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.NotNull(Application.Current);
        foreach (var (family, weight) in new[]
        {
            ("fonts:Inter#Inter", FontWeight.Normal),
            ("Segoe UI Black, Segoe UI", FontWeight.Black),
            ("Fredoka, Segoe UI", FontWeight.DemiBold),
            ("Consolas, Courier New, monospace", FontWeight.Bold),
        })
        {
            var text = new TextBlock { Text = "Ready 123", FontFamily = new FontFamily(family), FontWeight = weight };
            text.Measure(Size.Infinity);
            Assert.True(text.DesiredSize.Width > 0, family);
            Assert.True(text.DesiredSize.Height > 0, family);
        }
    });

    [Fact]
    public void TheFirstTestGetsTheApplicationsFontConfiguration() =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            Assert.NotNull(global::Avalonia.Application.Current);
            Assert.Equal(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Default),
                global::Avalonia.Media.FontManager.Current.DefaultFontFamily);
            // Shell construction measures this label before any test can repair a missing font setup.
            Assert.NotNull(new ConditioningControlPanel.Avalonia.Controls.PremiumSpark());
        });

    [Fact]
    public System.Threading.Tasks.Task EveryTestHostUsesTheProductionFontConfiguration() =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(() =>
        {
            Assert.NotNull(global::Avalonia.Application.Current);
            var fonts = global::Avalonia.Media.FontManager.Current;
            Assert.Equal(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Default).Name, fonts.DefaultFontFamily.Name);
            Assert.True(fonts.TryGetGlyphTypeface(new global::Avalonia.Media.Typeface(
                new global::Avalonia.Media.FontFamily("Fredoka")), out var display));
            Assert.True(fonts.TryGetGlyphTypeface(new global::Avalonia.Media.Typeface(
                new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Fredoka)), out var bundled));
            Assert.Equal(bundled!.FamilyName, display!.FamilyName);
            if (!System.OperatingSystem.IsWindows())
            {
                Assert.True(fonts.TryGetGlyphTypeface(new global::Avalonia.Media.Typeface(
                    new global::Avalonia.Media.FontFamily("Consolas, Courier New")), out var mono));
                Assert.Equal("Noto Sans Mono", mono!.FamilyName);
            }
            return System.Threading.Tasks.Task.CompletedTask;
        });

    [Fact]
    public void EveryTestRunsInsideTheHook() => Assert.NotNull(IsolateProcessStateAttribute.Current);

    [Theory]
    [InlineData(typeof(ConditioningControlPanel.Services.V2AuthService), nameof(ConditioningControlPanel.Services.V2AuthService.MergedRecovery))]
    [InlineData(typeof(ConditioningControlPanel.Services.MergedAccountRecovery), nameof(ConditioningControlPanel.Services.MergedAccountRecovery.ReloadProfile))]
    [InlineData(typeof(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosSkiaFxOverlay), "_refused")]
    [InlineData(typeof(CoreSettings), nameof(CoreSettings.ServiceProvider))]
    [InlineData(typeof(CoreEntitlement), nameof(CoreEntitlement.HasPremiumProvider))]
    [InlineData(typeof(CoreSecrets), nameof(CoreSecrets.RetrieveProvider))]
    [InlineData(typeof(CoreAccount), nameof(CoreAccount.UnifiedUserId))]
    [InlineData(typeof(CoreAccount), nameof(CoreAccount.IsLoggedInProvider))]
    [InlineData(typeof(CoreAccount), nameof(CoreAccount.HasPremiumAccessProvider))]
    [InlineData(typeof(CoreTutorial), nameof(CoreTutorial.IsActiveProvider))]
    [InlineData(typeof(CoreSession), nameof(CoreSession.IsSessionRunningProvider))]
    [InlineData(typeof(ConditioningControlPanel.Services.TierGate), nameof(ConditioningControlPanel.Services.TierGate.ReconnectIsTheAnswerProvider))]
    [InlineData(typeof(ConditioningControlPanel.Avalonia.Platform.AccountSeed), nameof(ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon))]
    [InlineData(typeof(ConditioningControlPanel.Avalonia.Platform.AccountSeed), nameof(ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar))]
    [InlineData(typeof(ConditioningControlPanel.Avalonia.Platform.AccountSeed), nameof(ConditioningControlPanel.Avalonia.Platform.AccountSeed.Discord))]
    [InlineData(typeof(ConditioningControlPanel.Services.AuthRecovery), nameof(ConditioningControlPanel.Services.AuthRecovery.ProviderRevalidate))]
    [InlineData(typeof(CoreMods), nameof(CoreMods.MakeModAwareProvider))]
    [InlineData(typeof(AvApp), nameof(AvApp.Notifications))]
    [InlineData(typeof(AvApp), nameof(AvApp.Ai))]
    [InlineData(typeof(AvApp), nameof(AvApp.Brain))]
    [InlineData(typeof(ConditioningControlPanel.Services.LockdownService), nameof(ConditioningControlPanel.Services.LockdownService.Current))]
    [InlineData(typeof(ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay), "PanicListenerLive")]
    [InlineData(typeof(ConditioningControlPanel.Services.RemoteCommands), "OverlayRunning")]
    [InlineData(typeof(ConditioningControlPanel.Services.RemoteCommands), "OverlaysStopped")]
    public void TheHookCoversEverySeamThatLeakedBefore(System.Type type, string member) =>
        Assert.Contains(ProcessStateSnapshot.Members.Value, m => m.DeclaringType == type && m.Name == member);

    [Theory]
    [InlineData("takeover")]
    [InlineData("effects")]
    public System.Threading.Tasks.Task PatreonTestsRestoreBorrowedState(string which) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var restore = ProcessStateSnapshot.CaptureAccountSeed();
            var settings = CoreSettings.Current;
            var oldAutonomy = settings.AutonomyModeEnabled;
            try
            {
                System.Func<string, string?> get = _ => null;
                System.Action<string, string?> set = (_, _) => { };
                (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (get, set);
                Assert.True(ConditioningControlPanel.Avalonia.Platform.AccountSeed.Seed(
                    p => new ConditioningControlPanel.Services.ProviderSubscription(p, () => new ConditioningControlPanel.Models.AppSettings())));
                var p = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon;
                var ss = ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar;
                var discord = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Discord;
                System.Func<bool> premium = () => false;
                System.Func<string?, bool> free = _ => false;
                CoreEntitlement.HasPremiumProvider = premium;
                CoreEntitlement.IsFreeTodayProvider = free;
                var accountPremium = CoreAccount.HasPremiumAccessProvider;
                var accountLab = CoreAccount.HasLabAccessProvider;
                var programPremium = CoreProgram.HasPremiumProvider;
                var recovery = ConditioningControlPanel.Services.AuthRecovery.ProviderRevalidate;
                settings.AutonomyModeEnabled = true;

                if (which == "takeover") new PremiumGatesTests().TakeoverAutonomyFollowsPremiumAndFreeDay();
                else await new AiPermissionsLiveFeedTests().TierChangesRepaintEffectiveEffectsWithoutChangingSavedChoice();

                Assert.Same(get, CoreSecrets.RetrieveProvider);
                Assert.Same(set, CoreSecrets.StoreProvider);
                Assert.Same(p, ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon);
                Assert.Same(ss, ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar);
                Assert.Same(discord, ConditioningControlPanel.Avalonia.Platform.AccountSeed.Discord);
                Assert.Same(accountPremium, CoreAccount.HasPremiumAccessProvider);
                Assert.Same(accountLab, CoreAccount.HasLabAccessProvider);
                Assert.Same(premium, CoreEntitlement.HasPremiumProvider);
                Assert.Same(free, CoreEntitlement.IsFreeTodayProvider);
                Assert.Same(programPremium, CoreProgram.HasPremiumProvider);
                Assert.Same(recovery, ConditioningControlPanel.Services.AuthRecovery.ProviderRevalidate);
                if (which == "takeover") Assert.True(settings.AutonomyModeEnabled);
            }
            finally
            {
                settings.AutonomyModeEnabled = oldAutonomy;
                restore();
            }
        });

    [Fact]
    public void RestorePutsPanicQuietEngineHoldAndCountBack()
    {
        var original = ProcessStateSnapshot.Take();
        try
        {
            PanicAftermath.EndQuiet();
            var count = PanicAftermath.PanicCount;
            var clear = ProcessStateSnapshot.Take();
            PanicAftermath.ArmQuiet();
            Assert.True(PanicAftermath.TriggersSilenced());
            Assert.True(PanicAftermath.HoldsEngineRestart);
            Assert.Equal(count + 1, PanicAftermath.PanicCount);
            clear.Restore();
            Assert.False(PanicAftermath.TriggersSilenced());
            Assert.False(PanicAftermath.HoldsEngineRestart);
            Assert.Equal(count, PanicAftermath.PanicCount);

            PanicAftermath.ArmQuiet();
            var armed = ProcessStateSnapshot.Take();
            PanicAftermath.EndQuiet();
            armed.Restore();
            Assert.True(PanicAftermath.TriggersSilenced());
            Assert.True(PanicAftermath.HoldsEngineRestart);
        }
        finally { original.Restore(); }
    }

    [Fact]
    public void BrainDrainHooksAndProvidersAreCoveredByTheSharedSnapshot()
    {
        Assert.Contains(ProcessStateSnapshot.Members.Value, m => m.DeclaringType == typeof(CoreSession) && m.Name == nameof(CoreSession.IsEngineRunningProvider));
        Assert.Contains(ProcessStateSnapshot.Members.Value, m => m.DeclaringType == typeof(CoreSettings) && m.Name == nameof(CoreSettings.ServiceProvider));
        foreach (var name in new[] { "Prepare", "ReadBand", "Capture", "CreatePump", "InvalidateFrame", "Alpha", "Raise", "Below", "Screens", "OwnWindows", "Handle" })
            Assert.Contains(ProcessStateSnapshot.Members.Value, m => m.DeclaringType == typeof(ConditioningControlPanel.Avalonia.Views.Overlays.BrainDrainOverlay) && m.Name == name);
    }

    [Fact]
    public void RestorePutsStaticsSettingsAndProfileFilesBack()
    {
        var settingsFile = Path.Combine(TestUserDataProfile.Root, "settings.json");
        var stray = Path.Combine(TestUserDataProfile.Root, "isolation-probe.json");
        var hadFile = File.Exists(settingsFile);
        var before = hadFile ? File.ReadAllText(settingsFile) : null;
        var user = CoreAccount.UnifiedUserId;
        var panic = (PanicCount, HoldsEngineRestart, TriggersSilenced());
        var provider = CoreSettings.ServiceProvider;
        var notifications = AvApp.Notifications;
        var premium = CoreEntitlement.HasPremiumProvider;
        var chat = CoreSettings.Current.AiChatEnabled;

        var snapshot = ProcessStateSnapshot.Take();
        CoreAccount.UnifiedUserId = "leaked-user";
        AvApp.Notifications = new();
        ArmQuiet();
        CoreSettings.Current.AiChatEnabled = !chat;
        CoreSettings.ServiceProvider = () => null;
        CoreEntitlement.HasPremiumProvider = () => true;
        File.WriteAllText(settingsFile, "{\"leaked\":true}");
        File.WriteAllText(stray, "{}");
        var leaked = new ConditioningControlPanel.Services.SettingsService();
        leaked.Save();   // armed, as a test that ends inside the debounce leaves it
        snapshot.Restore();
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() => { using var state = new TestSettingsScope(); CoreEntitlement.HasPremiumProvider = () => true; });

        Assert.Equal(panic, (PanicCount, HoldsEngineRestart, TriggersSilenced()));
        Assert.Equal(user, CoreAccount.UnifiedUserId);
        Assert.Same(provider, CoreSettings.ServiceProvider);
        Assert.Same(notifications, AvApp.Notifications);
        Assert.Same(premium, CoreEntitlement.HasPremiumProvider);
        Assert.Equal(chat, CoreSettings.Current.AiChatEnabled);
        Assert.Equal(hadFile, File.Exists(settingsFile));
        if (hadFile) Assert.Equal(before, File.ReadAllText(settingsFile));
        Assert.False(File.Exists(stray));
        Assert.False(leaked.HasPendingSave);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SeenAppMethodsRestoreTheirInputsBeforeTheAssemblyHookRuns(int method) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            // Call the test bodies directly: the assembly hook cannot hide missing local cleanup.
            var snapshot = ProcessStateSnapshot.Take();
            try
            {
                var service = new ConditioningControlPanel.Services.SettingsService();
                CoreSettings.ServiceProvider = () => service;
                CoreEntitlement.HasPremiumProvider = () => false;
                var provider = CoreSettings.ServiceProvider;
                var premium = CoreEntitlement.HasPremiumProvider;
                var settings = service.Current;
                settings.KeywordTriggersEnabled = false;
                settings.KeywordTriggerAppScope = ConditioningControlPanel.Models.AwarenessAppScope.ExceptListed;
                settings.KeywordTriggerIgnoreOwnFocus = true;
                settings.KeywordTriggerApps = new() { "cleanup_sentinel" };
                var apps = settings.KeywordTriggerApps;
                service.SaveImmediate();
                var file = Path.Combine(TestUserDataProfile.Root, "settings.json");
                var before = File.ReadAllBytes(file);
                var tests = new AwarenessSeenAppsTests();
                switch (method)
                {
                    case 0: tests.EverywhereSamplesEveryTwoSecondsWhileScopedInputAlwaysResolves(); break;
                    case 1: tests.RunningSourceRemembersEightDistinctAppsBeforeScopeFilteringButNeverOwnOrUnknown(); break;
                    case 2: tests.ChipAddsAndSavesWithoutRearmingKeyboardAndUsesLocalizedTooltip("en", "Add 'bg3_dx11' to the list"); break;
                }
                Assert.Same(provider, CoreSettings.ServiceProvider);
                Assert.Same(premium, CoreEntitlement.HasPremiumProvider);
                Assert.False(settings.KeywordTriggersEnabled); // JsonIgnore: JSON snapshots cannot restore this
                Assert.Equal(ConditioningControlPanel.Models.AwarenessAppScope.ExceptListed, settings.KeywordTriggerAppScope);
                Assert.True(settings.KeywordTriggerIgnoreOwnFocus);
                Assert.Same(apps, settings.KeywordTriggerApps);
                Assert.Equal(new[] { "cleanup_sentinel" }, settings.KeywordTriggerApps);
                Assert.Equal(before, File.ReadAllBytes(file));
                Assert.False(service.HasPendingSave);
            }
            finally { snapshot.Restore(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeashGateHelperRestoresTheSettingsProvider(bool fail) => AvaloniaTestDispatcher.Run(() =>
    {
        var original = CoreSettings.ServiceProvider;
        var service = new ConditioningControlPanel.Services.SettingsService();
        Func<ConditioningControlPanel.Services.SettingsService?> provider = () => service;
        CoreSettings.ServiceProvider = provider;
        try
        {
            void Run() => LeashGateCardTests.Run(false, (_, _, _) =>
            {
                if (fail) throw new InvalidOperationException("test failure");
            });
            if (fail) Assert.Throws<InvalidOperationException>(Run); else Run();
            Assert.Same(provider, CoreSettings.ServiceProvider);
            Assert.Same(service.Current, CoreSettings.Current);
        }
        finally { CoreSettings.ServiceProvider = original; }
    });

    [Fact]
    public async System.Threading.Tasks.Task SpokenSafeWordTestRestoresPremiumAndPanicBeforeAssemblyCleanup()
    {
        var settings = CoreSettings.Current;
        var premium = CoreEntitlement.HasPremiumProvider;
        var panic = settings.PanicKeyEnabled;
        System.Func<bool> sentinel = () => false;
        try
        {
            CoreEntitlement.HasPremiumProvider = sentinel;
            settings.PanicKeyEnabled = false;
            await new VoiceCommandsTests().TheSpokenSafeWordReachesAsFarAsThePanicKeyUnderLockdown();
            Assert.Same(sentinel, CoreEntitlement.HasPremiumProvider);
            Assert.False(settings.PanicKeyEnabled);
        }
        finally
        {
            CoreEntitlement.HasPremiumProvider = premium;
            settings.PanicKeyEnabled = panic;
        }
    }

    [Fact]
    public void PrivacyRingTestRestoresProviderAndLeavesRunningEngineAlone() => AvaloniaTestDispatcher.Run(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var premium = ConditioningControlPanel.CoreEntitlement.HasPremiumProvider;
        var engine = KeywordTriggerHead.Engine;
        bool wasActive = engine.IsActive;
        try
        {
            var service = new ConditioningControlPanel.Services.SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var expectedProvider = CoreSettings.ServiceProvider;
            ConditioningControlPanel.CoreEntitlement.HasPremiumProvider = () => true;
            engine.Start();
            Assert.True(engine.IsActive);
            var before = engine.GetRecentForegroundApps();
            new AwarenessPrivacyCandidatesTests().KeywordRingFeedsSeenAndCandidates();
            Assert.Same(expectedProvider, CoreSettings.ServiceProvider);
            Assert.True(engine.IsActive);
            Assert.Equal(before, engine.GetRecentForegroundApps());
        }
        finally
        {
            if (!wasActive) engine.Stop();
            CoreSettings.ServiceProvider = provider;
            ConditioningControlPanel.CoreEntitlement.HasPremiumProvider = premium;
        }
    });

    [Fact]
    public System.Threading.Tasks.Task PrivacyFrameTestRestoresGlobalState() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var provider = CoreSettings.ServiceProvider;
        var entitlement = ConditioningControlPanel.Services.Awareness.AwarenessObserver.EntitlementProvider;
        var observer = ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled;
        var pause = ConditioningControlPanel.Services.Awareness.AwarenessPause.PausedUntil;
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(ConditioningControlPanel.Services.Awareness.AwarenessLive);
        var gate = type.GetField("Lock", flags)!.GetValue(null)!;
        var frame = type.GetField("_lastFrame", flags)!;
        var at = type.GetField("_lastFrameAt", flags)!;
        object? oldFrame, oldAt;
        lock (gate) { oldFrame = frame.GetValue(null); oldAt = at.GetValue(null); }
        try
        {
            var service = new ConditioningControlPanel.Services.SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var expectedProvider = CoreSettings.ServiceProvider;
            System.Func<bool> expectedEntitlement = () => false;
            ConditioningControlPanel.Services.Awareness.AwarenessObserver.EntitlementProvider = expectedEntitlement;
            ConditioningControlPanel.Services.Awareness.AwarenessPause.Resume();
            ConditioningControlPanel.Services.Awareness.AwarenessPause.Pause(System.TimeSpan.FromMinutes(10));
            var expectedPause = ConditioningControlPanel.Services.Awareness.AwarenessPause.PausedUntil;
            var expectedFrame = new ConditioningControlPanel.Services.Awareness.ContextFrame { AppId = "sentinel" };
            ConditioningControlPanel.Services.Awareness.AwarenessLive.Publish(expectedFrame);
            var expectedAt = ConditioningControlPanel.Services.Awareness.AwarenessLive.LastFrameAt;
            ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled = true;
            await new AwarenessPrivacyCardTests().PublishedAdultFrameUsesProjection();
            await new AwarenessPrivacyCardTests().LegacyPipelineFollowsAwarenessObserverIsEnabled();
            Assert.Same(expectedProvider, CoreSettings.ServiceProvider);
            Assert.Same(expectedEntitlement, ConditioningControlPanel.Services.Awareness.AwarenessObserver.EntitlementProvider);
            Assert.Same(expectedFrame, ConditioningControlPanel.Services.Awareness.AwarenessLive.LastFrame);
            Assert.Equal(expectedAt, ConditioningControlPanel.Services.Awareness.AwarenessLive.LastFrameAt);
            Assert.Equal(expectedPause, ConditioningControlPanel.Services.Awareness.AwarenessPause.PausedUntil);
            Assert.True(ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled);
        }
        finally
        {
            lock (gate) { frame.SetValue(null, oldFrame); at.SetValue(null, oldAt); }
            ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled = observer;
            ConditioningControlPanel.Services.Awareness.AwarenessObserver.EntitlementProvider = entitlement;
            ConditioningControlPanel.Services.Awareness.AwarenessPause.Resume();
            if (pause is { } until) ConditioningControlPanel.Services.Awareness.AwarenessPause.Pause(System.TimeSpan.FromTicks(1), until.AddTicks(-1));
            CoreSettings.ServiceProvider = provider;
        }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public System.Threading.Tasks.Task LockCardGentleTestsRestoreProviderBeforeAssemblyCleanup(int which) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var original = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        System.Func<ConditioningControlPanel.Services.SettingsService?>? expected = which == 7 ? null : () => settings;
        try
        {
            CoreSettings.ServiceProvider = expected;
            var test = new LockCardGentleTests();
            switch (which)
            {
                case 0: await test.SolvedCardUsesGentleTiming(false); break;
                case 1: await test.SolvedCardUsesGentleTiming(true); break;
                case 2: await test.PanicOrReplacementDuringFadeDoesNotCloseNewCard(false); break;
                case 3: await test.PanicOrReplacementDuringFadeDoesNotCloseNewCard(true); break;
                case 4: await test.AllMirrorsFadeAndClose(); break;
                case 5: await test.PendingFocusChangeIsSettledBeforeTyping(); break;
                default:
                    test.AfterSetupForTest = () => throw new System.InvalidOperationException("probe");
                    await Assert.ThrowsAsync<System.InvalidOperationException>(test.PendingFocusChangeIsSettledBeforeTyping);
                    break;
            }
            Assert.Same(expected, CoreSettings.ServiceProvider);
            Assert.Same(which == 7 ? null : settings, CoreSettings.Service);
        }
        finally { CoreSettings.ServiceProvider = original; }
    });

    [Fact]
    public async System.Threading.Tasks.Task ClearConversationTestRestoresSavedSettingsBeforeAssemblyCleanup()
    {
        var snapshot = ProcessStateSnapshot.Take();
        try
        {
            var service = new ConditioningControlPanel.Services.SettingsService();
            var settings = service.Current;
            settings.AvatarEnabled = false;
            settings.CompanionPrompt.AiProvider = ConditioningControlPanel.Models.AiProviderType.Cloud;
            settings.CompanionPrompt.DailyRequestLimit = 37;
            settings.CompanionPrompt.AiModel = "original-model";
            settings.CompanionPrompt.AiOllamaHost = "http://original.invalid/";
            service.SaveImmediate();

            // Invoke the body directly so the assembly hook cannot hide a leak.
            await new LocalProvidersTests().ClearConversationForgetsTheThreadAndKeepsMemoryOnlyWhenConfirmed();
            var saved = new ConditioningControlPanel.Services.SettingsService().Current;
            Assert.False(saved.AvatarEnabled);
            Assert.Equal(ConditioningControlPanel.Models.AiProviderType.Cloud, saved.CompanionPrompt.AiProvider);
            Assert.Equal(37, saved.CompanionPrompt.DailyRequestLimit);
            Assert.Equal("original-model", saved.CompanionPrompt.AiModel);
            Assert.Equal("http://original.invalid/", saved.CompanionPrompt.AiOllamaHost);
        }
        finally { snapshot.Restore(); }
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TriggerTitleTestRestoresModStartupStateBeforeTheAssemblyHook(bool servicePresent, bool assertionFails) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            var snapshot = ProcessStateSnapshot.Take();
            var resources = Application.Current!.Resources;
            var keys = new[] { "FxMistColor", "FxMistBrush", "FxParticleColor", "FxParticleBrush",
                "FxGlowColor", "FxGlowBrush", "FxFlashTintColor", "FxFlashTintBrush" };
            var originalResources = keys.ToDictionary(k => k, k => (resources.ContainsKey(k), resources.ContainsKey(k) ? resources[k] : null));
            var settingsService = new ConditioningControlPanel.Services.SettingsService();
            var coreService = typeof(CoreMods).GetProperty(nameof(CoreMods.Service))!;
            var appService = typeof(AvApp).GetProperty(nameof(AvApp.Mods), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            try
            {
                CoreSettings.ServiceProvider = () => settingsService;
                coreService.SetValue(null, null);
                appService.SetValue(null, null);
                if (servicePresent) AvApp.StartMods();
                var beforeCore = CoreMods.Service;
                var beforeApp = AvApp.Mods;
                var beforeProvider = CoreSettings.ServiceProvider;
                var settings = CoreSettings.Current;
                var beforeSettings = Newtonsoft.Json.JsonConvert.SerializeObject(settings);
                var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var changed = typeof(ConditioningControlPanel.Models.AppSettings).GetField("PropertyChanged", flags)!;
                var replaced = typeof(ConditioningControlPanel.Services.SettingsService).GetField("CurrentReplaced", flags)!;
                var beforeChanged = (System.Delegate?)changed.GetValue(settings);
                var beforeReplaced = (System.Delegate?)replaced.GetValue(settingsService);
                var providers = typeof(CoreMods).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                    .Where(f => f.Name.EndsWith("Provider", System.StringComparison.Ordinal))
                    .Select(f => (Field: f, Value: f.GetValue(null))).ToArray();
                var links = CoreModsHooks.KnownVideoLinksProvider;
                var switched = CoreModsHooks.ModSwitched;
                var invalidate = CoreModsHooks.InvalidateStablePrompt;
                var palette = keys.ToDictionary(k => k, k => (resources.ContainsKey(k), resources.ContainsKey(k) ? resources[k] : null));

                void RunTitleTest() => new TubeTriggerModeTests().TriggerBareUrlUsesCanonicalTitle(
                    "https://hypnotube.com/video/bambis-naughty-tiktok-collection-117314.html",
                    assertionFails ? "wrong title" : "Bambi's Naughty TikTok Collection");
                if (assertionFails)
                {
                    var error = Record.Exception(RunTitleTest);
                    Assert.NotNull(error);
                    Assert.Contains("Assert.Equal()", error.Message);
                }
                else RunTitleTest();

                Assert.Same(beforeCore, CoreMods.Service);
                Assert.Same(beforeApp, AvApp.Mods);
                Assert.Same(beforeProvider, CoreSettings.ServiceProvider);
                Assert.Equal(beforeSettings, Newtonsoft.Json.JsonConvert.SerializeObject(settings));
                Assert.Equal(beforeChanged, (System.Delegate?)changed.GetValue(settings));
                Assert.Equal(beforeReplaced, (System.Delegate?)replaced.GetValue(settingsService));
                foreach (var (field, value) in providers) Assert.Same(value, field.GetValue(null));
                Assert.Same(links, CoreModsHooks.KnownVideoLinksProvider);
                Assert.Same(switched, CoreModsHooks.ModSwitched);
                Assert.Same(invalidate, CoreModsHooks.InvalidateStablePrompt);
                foreach (var key in keys)
                {
                    Assert.Equal(palette[key].Item1, resources.ContainsKey(key));
                    if (palette[key].Item1) Assert.Same(palette[key].Item2, resources[key]);
                }
            }
            finally
            {
                settingsService.SealForReset();
                snapshot.Restore();
                foreach (var key in keys)
                {
                    if (originalResources[key].Item1) resources[key] = originalResources[key].Item2!;
                    else resources.Remove(key);
                }
            }
        });

    /// <summary>A debounce that already FIRED is no longer armed. Its write used to land after Restore
    /// and became every later test's baseline (Welcomed, no age acceptance: an extra Age Verification
    /// dialog in JumpRightInTests, flake-stackcapture). Restore must wait for that write.</summary>
    [Fact]
    public void ASaveAlreadyWritingWhenTheTestEndsLandsBeforeTheFilesGoBack()
    {
        var settingsFile = Path.Combine(TestUserDataProfile.Root, "settings.json");
        var before = File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : null;
        var snapshot = ProcessStateSnapshot.Take();
        var service = new ConditioningControlPanel.Services.SettingsService();
        service.Current.Welcomed = true;
        var flags = System.Reflection.BindingFlags.NonPublic;
        var writeLock = typeof(ConditioningControlPanel.Services.SettingsService)
            .GetField("_saveLock", flags | System.Reflection.BindingFlags.Instance)!.GetValue(service)!;
        var inFlight = typeof(ConditioningControlPanel.Services.SettingsService)
            .GetField("_debouncedSavesInFlight", flags | System.Reflection.BindingFlags.Static)!;
        System.Threading.Tasks.Task? restore = null;
        var held = new System.Threading.ManualResetEventSlim();
        var release = new System.Threading.ManualResetEventSlim();
        var holder = new System.Threading.Thread(() =>
        {
            lock (writeLock) { held.Set(); release.Wait(); }
        }) { IsBackground = true };
        holder.Start();
        held.Wait();
        try
        {
            service.Save();
            // The debounce fired and is blocked inside its write: a signal, not a guess.
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while ((int)inFlight.GetValue(null)! == 0)
            {
                Assert.True(deadline.Elapsed < System.TimeSpan.FromSeconds(10), "the debounce never fired");
                System.Threading.Thread.Yield();
            }
            restore = System.Threading.Tasks.Task.Run(snapshot.Restore);
            // Without the wait Restore is done well inside this; with it, it is still waiting (5 s bound).
            restore.Wait(System.TimeSpan.FromMilliseconds(500));
        }
        finally { release.Set(); }
        restore!.Wait();
        var drained = System.Diagnostics.Stopwatch.StartNew();   // the write is over before the files are judged
        while ((int)inFlight.GetValue(null)! != 0)
        {
            Assert.True(drained.Elapsed < System.TimeSpan.FromSeconds(10), "the write never finished");
            System.Threading.Thread.Yield();
        }
        Assert.Equal(before, File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : null);
    }

    /// <summary>BarkHead.Seed points static seams at the real EMI desk and tube. The hook must undo all of
    /// them after any seeding test, not only those some test file happens to assign by hand.</summary>
    [Fact]
    public void BarkHeadSeedIsUndoneByTheSnapshot() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        System.Func<object?>[] seams =
        {
            () => ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire,
            () => ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe,
            () => ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.IdleLineVoiced,
            () => ConditioningControlPanel.Services.Chaos.ChaosLessons.FirstTimeBark,
        };
        var before = seams.Select(s => s()).ToArray();
        var snapshot = ProcessStateSnapshot.Take(repairLateWrites: false);
        BarkHead.Seed(new ConditioningControlPanel.Services.Bark.BarkEngine());
        Assert.All(seams, s => Assert.NotNull(s()));
        snapshot.Restore();
        for (int i = 0; i < seams.Length; i++) Assert.Same(before[i], seams[i]());
    });

    [Fact]
    public void ToastLastLineIsRestoredByProcessSnapshot() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var field = typeof(ConditioningControlPanel.Avalonia.Possession.ToastEffect).GetField("_lastLine",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var original = field.GetValue(null);
        try
        {
            field.SetValue(null, "before");
            var snapshot = ProcessStateSnapshot.Take();
            field.SetValue(null, "after");
            snapshot.Restore();
            Assert.Equal("before", field.GetValue(null));
        }
        finally { field.SetValue(null, original); }
    });
}
