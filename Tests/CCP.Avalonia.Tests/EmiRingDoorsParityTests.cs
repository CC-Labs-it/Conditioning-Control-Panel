using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j7 (wave H, 2026-12-09): EMI's ring carries WPF 7.4.5's four last doors (WPF
/// Services/EmiDesk/EmiTargets.cs:157-160, 186-187, 197-200, 218-235): The Arcademy first of the six
/// a new user sees, behind its Lab gate prompt; Spiral firing the overlay for six seconds at the
/// user's opacity with a floor; Goon Game and the Back Room never locked. The proof still of the
/// first six cards goes to C:/Projects/ccp-p9-proof/j7/ when C:/Projects exists.
/// </summary>
public sealed class EmiRingDoorsParityTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/j7";

    private static Task WithState(bool lab, bool premium, Action body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage("en");
        var st = EmiState.Current;
        var pins = st.Pins.ToList();
        var score = new Dictionary<string, double>(st.OpenScore);
        var at = new Dictionary<string, long>(st.UsageAt);
        var saved = (CoreEntitlement.HasLabProvider, CoreEntitlement.HasPremiumProvider, EmiTargets.Moment, EmiTargets.SpiralShow, EmiTargets.ShellProvider);
        try
        {
            st.Pins.Clear(); st.OpenScore.Clear(); st.UsageAt.Clear();
            CoreEntitlement.HasLabProvider = () => lab;
            CoreEntitlement.HasPremiumProvider = () => premium;
            body();
        }
        finally
        {
            (CoreEntitlement.HasLabProvider, CoreEntitlement.HasPremiumProvider, EmiTargets.Moment, EmiTargets.SpiralShow, EmiTargets.ShellProvider) = saved;
            st.Pins.Clear(); st.Pins.AddRange(pins);
            st.OpenScore.Clear(); foreach (var kv in score) st.OpenScore[kv.Key] = kv.Value;
            st.UsageAt.Clear(); foreach (var kv in at) st.UsageAt[kv.Key] = kv.Value;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ANewUserWithTheTiersSeesWpfsSixFirstCards() => WithState(lab: true, premium: true, () =>
    {
        var ring = EmiSuggester.Compose(EmiTargets.All);
        Assert.Equal(new[] { "arcademy", "loom", "fyp", "sessions", "flashes", "codex" }, ring.Select(s => s.Target.Id));
        Assert.All(ring, s => Assert.False(s.Locked));

        // The still: the real ring window dealt from the real catalogue, settled at rest.
        var win = new EmiRingWindow(new PixelRect(590, 290, 220, 420), new PixelPoint(700, 500))
        {
            StartDismissListener = _ => null,
            ReadPointer = () => null,
        };
        try
        {
            win.OpenRing();
            Dispatcher.UIThread.RunJobs();
            typeof(EmiRingWindow).GetMethod("SettleCards", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(win, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(6, win.Cards.Count);
            SaveOnDark(win, "EmiRing-first-six.png");
        }
        finally { win.Kill(); }
    });

    [Fact]
    public Task TheArcademyIsPadlockedBehindItsLabPrompt() => WithState(lab: false, premium: true, () =>
    {
        var door = EmiTargets.Find("arcademy")!;
        Assert.True(door.IsAvailable());
        Assert.True(door.IsLocked());
        var moments = new List<string>();
        EmiTargets.Moment = (m, _) => moments.Add(m);
        door.Open();   // a padlocked card shows the Lab refusal and is not counted as an open
        Assert.Equal(new[] { "lockedCardTapped" }, moments);
        Assert.Equal(0, EmiSuggester.ScoreOf("arcademy"));
    });

    [Fact]
    public Task SpiralFiresTheOverlayForSixSecondsWithAnOpacityFloor() => WithState(lab: false, premium: false, () =>
    {
        var service = new SettingsService();
        var oldSettings = CoreSettings.ServiceProvider;
        CoreSettings.ServiceProvider = () => service;
        try
        {
            var calls = new List<(Visual Host, int Ms, double Opacity)>();
            EmiTargets.SpiralShow = (h, ms, o) => calls.Add((h, ms, o));
            EmiTargets.ShellProvider = () => null;
            var moments = new List<string>();
            EmiTargets.Moment = (m, _) => moments.Add(m);

            var door = EmiTargets.Find("spiral")!;
            Assert.True(door.IsAvailable());
            Assert.False(door.IsLocked());

            // No panel, nothing to draw over: nothing fires, the pick still counts (WPF: Overlay null).
            door.Open();
            Assert.Empty(calls);

            var shell = new MainShellWindow();
            EmiTargets.ShellProvider = () => shell;
            CoreSettings.Current.SpiralOpacity = 0;
            door.Open();
            CoreSettings.Current.SpiralOpacity = 60;
            door.Open();
            Assert.Equal(2, calls.Count);
            Assert.All(calls, c => { Assert.Same(shell, c.Host); Assert.Equal(6000, c.Ms); });
            Assert.Equal(0.15, calls[0].Opacity, 3);
            Assert.Equal(0.60, calls[1].Opacity, 3);
            Assert.All(moments, m => Assert.Equal("ringPick", m));
            shell.Close();
        }
        finally { CoreSettings.ServiceProvider = oldSettings; }
    });

    [Fact]
    public Task GoonAndTheBackRoomAreNeverLocked() => WithState(lab: false, premium: false, () =>
    {
        foreach (var id in new[] { "goon", "backroom" })
        {
            var door = EmiTargets.Find(id)!;
            Assert.True(door.IsAvailable());
            Assert.False(door.IsLocked());
        }
    });

    private static void SaveOnDark(Window w, string name)
    {
        if (!Directory.Exists("C:/Projects") || w.Content is not Control root) return;
        Directory.CreateDirectory(ProofDir);
        var size = new PixelSize((int)Math.Ceiling(root.Bounds.Width), (int)Math.Ceiling(root.Bounds.Height));
        using var art = new RenderTargetBitmap(size);
        art.Render(root);
        using var rtb = new RenderTargetBitmap(size);
        using (var ctx = rtb.CreateDrawingContext())
        {
            ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x2A)), new Rect(0, 0, size.Width, size.Height));
            ctx.DrawImage(art, new Rect(0, 0, size.Width, size.Height));
        }
        rtb.Save(Path.Combine(ProofDir, name));
    }
}
