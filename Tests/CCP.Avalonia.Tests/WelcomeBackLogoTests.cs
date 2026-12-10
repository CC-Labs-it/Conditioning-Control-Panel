using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Controls;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// dialogs-welcome-back-sheet: WPF's trigger (App.xaml.cs:4626-4760, backup-less on this head) and the
/// sheet's states (WPF WelcomeBackSheetRenderTests). feat-dashboard-logo: the animated logo rides the
/// 30 fps beat on WPF's drive/clock (AnimatedLogoImage.cs:29-35) and parks when hidden or minimised.
/// </summary>
public sealed class WelcomeBackLogoTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    // ---- the trigger ---------------------------------------------------------------------------

    [Fact]
    public async Task TheSheetOffersOnceToAReturningAccountOnAFreshSettingsFile()
    {
        var s = CoreSettings.Current;
        var (level, id, nameProvider) = (s.PlayerLevel, CoreAccount.UnifiedUserId, CoreAccount.DisplayNameProvider);
        var dir = Directory.CreateTempSubdirectory("wb-").FullName;
        var shown = new List<WelcomeBackSheetContent>();
        try
        {
            void Reset()
            {
                WelcomeBackOffer.ResetForTests();
                WelcomeBackOffer.Present = c => { shown.Add(c); return Task.CompletedTask; };
                WelcomeBackOffer.NewBackup = WelcomeBackRestoreTests.NoBackupClient; // never the real proxy
            }

            // Not a fresh device: never armed.
            Reset();
            (s.PlayerLevel, CoreAccount.UnifiedUserId) = (24, "u1");
            CoreAccount.DisplayNameProvider = () => "Bambi";   // WPF App.UserDisplayName, with its provider fallbacks
            WelcomeBackOffer.Arm(settingsFileWasMissing: false, dir);
            await WelcomeBackOffer.TryOfferAsync("startup");
            Assert.Empty(shown);

            // A factory reset: the marker is consumed and nothing is offered.
            Reset();
            var marker = Path.Combine(dir, "settings.json.factory-reset");
            File.WriteAllText(marker, "x");
            WelcomeBackOffer.Arm(true, dir);
            await WelcomeBackOffer.TryOfferAsync("startup");
            Assert.Empty(shown);
            Assert.False(File.Exists(marker));

            // No account, or an account with nothing to welcome back to (level < 2): nothing.
            Reset();
            WelcomeBackOffer.Arm(true, dir);
            CoreAccount.UnifiedUserId = null;
            await WelcomeBackOffer.TryOfferAsync("startup");
            (CoreAccount.UnifiedUserId, s.PlayerLevel) = ("u1", 1);
            await WelcomeBackOffer.TryOfferAsync("startup");
            Assert.Empty(shown);

            // Level 2 with an identity: one greeting, no restore/flavour rows (no backup on this head).
            s.PlayerLevel = 2;
            await WelcomeBackOffer.TryOfferAsync("startup");
            await WelcomeBackOffer.TryOfferAsync("profile loaded");
            var c = Assert.Single(shown);
            Assert.Equal(("Bambi", 2), (c.DisplayName, c.Level));
            Assert.True(c.Plan.ShowSheet);
            Assert.False(c.Plan.ShowRestoreRow || c.Plan.ShowFlavourRow);

            // The second look: the profile loading (sign-in after startup) offers it too.
            shown.Clear();
            Reset();
            WelcomeBackOffer.Arm(true, dir);
            var loaded = (MulticastDelegate?)typeof(AccountSeed)
                .GetField("ProfileLoaded", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
            Assert.NotNull(loaded);
            loaded!.DynamicInvoke();
            Assert.Single(shown);
        }
        finally
        {
            WelcomeBackOffer.ResetForTests();
            (s.PlayerLevel, CoreAccount.UnifiedUserId, CoreAccount.DisplayNameProvider) = (level, id, nameProvider);
            Directory.Delete(dir, true);
        }
    }

    // ---- the sheet -----------------------------------------------------------------------------

    [Fact]
    public Task TheSheetsRowsAndChoicesFollowThePlan() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        WelcomeBackSheet Make(WelcomeBackPlan plan, string notes = "", string name = "Bambi") => new(new WelcomeBackSheetContent
        {
            DisplayName = name, Level = 24, BackupModName = "Circe", Plan = plan, VersionLabel = "7.1.5", PatchNotes = notes,
        });
        T F<T>(WelcomeBackSheet w, string n) where T : Control => w.FindControl<T>(n)!;

        var both = Make(new WelcomeBackPlan(true, true, true, "circe"), notes: "notes");
        Assert.True(F<Border>(both, "RowRestore").IsVisible && F<Border>(both, "RowFlavour").IsVisible);
        Assert.True(F<CheckBox>(both, "ChkRestore").IsChecked == true && F<CheckBox>(both, "ChkFlavour").IsChecked == true);
        Assert.Equal("Welcome back, Bambi.", F<TextBlock>(both, "TxtHeading").Text);
        Assert.Contains("24", F<TextBlock>(both, "TxtSubline").Text);
        Assert.Contains("Circe", F<TextBlock>(both, "TxtSubline").Text);
        Assert.True(F<StackPanel>(both, "RowWhatsNew").IsVisible);
        Assert.False(F<Border>(both, "NotesPanel").IsVisible);   // folded away
        F<CheckBox>(both, "ChkFlavour").IsChecked = false;
        both.Commit();
        Assert.True(both.RestoreChosen);
        Assert.False(both.BringFlavourChosen);

        // Hidden rows never report a choice; no notes means no what-changed row; anonymous is a sentence.
        var greet = Make(new WelcomeBackPlan(true, false, false, null), name: "");
        Assert.False(F<Border>(greet, "RowRestore").IsVisible || F<Border>(greet, "RowFlavour").IsVisible);
        Assert.False(F<StackPanel>(greet, "RowWhatsNew").IsVisible);
        Assert.DoesNotContain(",", F<TextBlock>(greet, "TxtHeading").Text);
        F<CheckBox>(greet, "ChkRestore").IsChecked = F<CheckBox>(greet, "ChkFlavour").IsChecked = true;   // ticked but hidden
        greet.Commit();
        Assert.False(greet.RestoreChosen || greet.BringFlavourChosen);

        // Esc is "Let's go with nothing ticked".
        var esc = Make(new WelcomeBackPlan(true, true, true, "circe"));
        esc.Show();
        esc.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(esc.IsVisible);
        Assert.False(esc.RestoreChosen || esc.BringFlavourChosen);
        return Task.CompletedTask;
    });

    // ---- the logo ------------------------------------------------------------------------------

    [Fact]
    public void TheLogoRestsAtADriveOfAThirdAndRunsThreeTimesFasterOnHover()
    {
        Assert.Equal(0.35, AnimatedLogoImage.Drive(0), 6);
        Assert.Equal(1.0, AnimatedLogoImage.Drive(1), 6);
        Assert.Equal(Math.Tau / 12, AnimatedLogoImage.PhaseRate(0), 6);
        Assert.Equal(3.0, AnimatedLogoImage.PhaseRate(1) / AnimatedLogoImage.PhaseRate(0), 6);
    }

    [Fact]
    public Task TheLogoAnimatesOnTheBeatAndParksWhenHiddenOrMinimised() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var time = new SteppedTime();
        BeatLoop.Time = time;
        Window? w = null;
        try
        {
            var logo = new AnimatedLogoImage { Width = 160, Height = 160 };
            w = new Window { Content = logo, Width = 300, Height = 300 };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(logo.IsAnimatedArtwork);
            Assert.False(logo.IsAnimating);           // the chrome gate is shut until the shell opens it
            logo.AmbientAllowed = true;
            Assert.True(logo.IsAnimating);

            var phase = typeof(AnimatedLogoImage).GetField("_phase", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var frame = typeof(AnimatedLogoImage).GetField("_frame", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.NotNull(logo.PendingFrame);                       // first frame queued off the UI thread on Start
            // Park the real FrameClock before draining the dispatcher so any off-beat UI post would still run,
            // while a real animation frame cannot.
            logo.IsVisible = false;
            Assert.True(logo.PendingFrame!.Wait(TimeSpan.FromSeconds(30)));
            Dispatcher.UIThread.RunJobs();
            Assert.Null(frame.GetValue(logo));                       // held until the next beat, never posted between beats
            Assert.NotNull(logo.PendingFrame);

            logo.IsVisible = true;
            time.Advance(TimeSpan.FromSeconds(0.1));
            BeatLoop.StepAll();
            Assert.Equal(AnimatedLogoImage.PhaseRate(0) * 0.1, (double)phase.GetValue(logo)!, 6);   // rest clock
            Assert.NotNull(frame.GetValue(logo));                    // published on the beat
            Assert.NotNull(logo.PendingFrame);                       // next frame queued off the UI thread
            logo.IsVisible = false;
            Assert.True(logo.PendingFrame!.Wait(TimeSpan.FromSeconds(30)));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(logo.PendingFrame);                       // still held until the next beat
            logo.IsVisible = true;
            BeatLoop.StepAll();                                      // dt == 0: publishes and stays idle
            Assert.Null(logo.PendingFrame);

            w.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.False(logo.IsAnimating);
            w.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.True(logo.IsAnimating);
            logo.IsVisible = false;
            Assert.False(logo.IsAnimating);
            logo.IsVisible = true;
            Assert.True(logo.IsAnimating);
            logo.AmbientAllowed = false;
            Assert.False(logo.IsAnimating);

            // A mod's own logo is drawn still, whatever the gate says (WPF SetArtwork :59).
            logo.AmbientAllowed = true;
            using var custom = new global::Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(8, 4), new Vector(96, 96));
            logo.SetArtwork(custom);
            Assert.False(logo.IsAnimatedArtwork);
            Assert.False(logo.IsAnimating);
        }
        finally
        {
            w?.Close();
            Dispatcher.UIThread.RunJobs();
            BeatLoop.Time = TimeProvider.System;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheRendererIsDeterministicPreservesClipInvalidatesOnResizeAndDisposesCleanly() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        using var stream = AssetLoader.Open(new Uri(AnimatedLogoImage.ArtworkUri));
        var renderer = new DashboardLogoRenderer(stream);
        try
        {
            byte[] Render(int size, double phase, double energy)
            {
                using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
                renderer.Draw(surface.Canvas, size, size, phase, energy);
                using var image = surface.Snapshot();
                using var pixels = SKBitmap.FromImage(image);
                Assert.Equal(0, pixels.GetPixel(0, 0).Alpha);
                Assert.Equal(255, pixels.GetPixel(size / 2, size / 2).Alpha);
                return pixels.Bytes;
            }

            var still = Render(360, 0, 0);
            var idle = Render(360, Math.PI / 2, AnimatedLogoImage.Drive(0));
            var hover = Render(360, Math.PI / 2, AnimatedLogoImage.Drive(1));
            Assert.False(still.SequenceEqual(idle));
            Assert.False(idle.SequenceEqual(hover));
            Assert.Equal(still, Render(360, 0, 0));

            // Resize rebuilds the scaled base bitmap cleanly and stays deterministic across size changes.
            var largeA = Render(512, 0.7, AnimatedLogoImage.Drive(0));
            var largeB = Render(512, 0.7, AnimatedLogoImage.Drive(0));
            Assert.Equal(largeA, largeB);
            Assert.Equal(still, Render(360, 0, 0));

            // Rest motion stays visibly stronger than the old energy=0 rest (matches WPF AnimatedLogoTests).
            static int Moved(byte[] a, byte[] b)
            {
                int moved = 0;
                for (int i = 0; i < a.Length; i += 4)
                    if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 24) moved++;
                return moved;
            }
            const double start = 1.1;
            double later = start + AnimatedLogoImage.PhaseRate(0) * .5;
            int rest = Moved(Render(360, start, AnimatedLogoImage.Drive(0)), Render(360, later, AnimatedLogoImage.Drive(0)));
            int old = Moved(Render(360, start, 0), Render(360, later, 0));
            Assert.True(rest > old * 1.3, $"rest motion {rest} px should clearly beat energy=0 motion {old} px");
        }
        finally
        {
            renderer.Dispose();
        }

        // Second Dispose is a no-op; drawing after Dispose throws ObjectDisposedException.
        renderer.Dispose();
        using var afterSurface = SKSurface.Create(new SKImageInfo(128, 128, SKColorType.Bgra8888, SKAlphaType.Premul));
        Assert.Throws<ObjectDisposedException>(() => renderer.Draw(afterSurface.Canvas, 128, 128, 0, 0));
        return Task.CompletedTask;
    });
}
