using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Newtonsoft.Json;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>The neon icon switch (owner, 2026-12-24): on for CCP Default, off for every mod that is loaded, one switch
/// for the whole board, and a one-time arrow after the update that shows where the switch is.</summary>
public class NeonIconsTests
{
    [Fact]
    public void EveryModOpensOnItsOwnPicturesAndCcpDefaultOnNeon()
    {
        var s = new AppSettings();
        Assert.True(NeonIcons.IsOnFor(s, BuiltInMods.CCPDefaultId));
        Assert.False(NeonIcons.IsOnFor(s, BuiltInMods.BambiSleepId));

        s.ActiveModId = BuiltInMods.BambiSleepId;
        s.NeonIconsMod = BuiltInMods.BambiSleepId;
        Assert.True(NeonIcons.IsOnFor(s, BuiltInMods.BambiSleepId));
        Assert.False(NeonIcons.IsOnFor(s, BuiltInMods.SissyHypnoId));

        // A restart keeps the pick, in whichever order the file lists the two.
        var json = JsonConvert.SerializeObject(s);
        Assert.True(NeonIcons.IsOnFor(JsonConvert.DeserializeObject<AppSettings>(json)!, BuiltInMods.BambiSleepId));
        foreach (var order in new[]
                 {
                     $$"""{"NeonIconsMod":"{{BuiltInMods.BambiSleepId}}","ActiveModId":"{{BuiltInMods.BambiSleepId}}"}""",
                     $$"""{"ActiveModId":"{{BuiltInMods.BambiSleepId}}","NeonIconsMod":"{{BuiltInMods.BambiSleepId}}"}""",
                 })
            Assert.True(NeonIcons.IsOnFor(JsonConvert.DeserializeObject<AppSettings>(order)!, BuiltInMods.BambiSleepId));

        // Another mod and back: the pictures again.
        s.ActiveModId = BuiltInMods.SissyHypnoId;
        s.ActiveModId = BuiltInMods.BambiSleepId;
        Assert.False(NeonIcons.IsOnFor(s, BuiltInMods.BambiSleepId));

        // Off on CCP Default is the person's own choice and stays off.
        s.NeonIconsOnDefault = false;
        s.ActiveModId = BuiltInMods.CCPDefaultId;
        Assert.False(NeonIcons.IsOnFor(s, BuiltInMods.CCPDefaultId));
    }

    [Fact]
    public Task TheSwitchTurnsTheWholeBoardAndAModSwitchTurnsItOff() => Shell(shell =>
    {
        void Wear(string id)
        {
            shell.SwitchActiveModFromLauncher(id);
            Settle(shell);
            Assert.Equal(id, CoreMods.ActiveModId);
        }
        Wear(BuiltInMods.CCPDefaultId);
        shell.ShowTab("settings");
        Settle(shell);
        Assert.Equal(12, Signs(shell));
        Proof(shell, "neon-ccp-default");

        var box = Switch(shell);
        Assert.True(box.IsChecked);
        box.IsChecked = false;
        shell.ShowTab("settings");
        Settle(shell);
        Assert.Equal(0, Signs(shell));
        AssertPictures(shell);
        Proof(shell, "neon-ccp-default-off");
        box.IsChecked = true;
        Settle(shell);
        Assert.Equal(12, Signs(shell));

        // A mod opens on its own pictures, whether it carries all of them or none, and the switch says so.
        foreach (var id in new[] { BuiltInMods.BambiSleepId, BuiltInMods.LockedId })
        {
            Wear(id);
            shell.ShowTab("settings");
            Settle(shell);
            Assert.Equal(0, Signs(shell));
            AssertPictures(shell);
            Proof(shell, "neon-" + id + "-off");
            Assert.False(Switch(shell).IsChecked);

            Switch(shell).IsChecked = true;   // the person asks for neon: over the mod's pictures too
            shell.ShowTab("settings");
            Settle(shell);
            Assert.Equal(12, Signs(shell));
            Proof(shell, "neon-" + id + "-on");
        }

        Wear(BuiltInMods.BambiSleepId);   // picked before, and off again after the switch
        Assert.Equal(0, Signs(shell));
        Assert.False(Switch(shell).IsChecked);
        Wear(BuiltInMods.CCPDefaultId);   // with Settings open the switch moves by itself
        Assert.Equal("appsettings", shell.CurrentTab);
        Assert.True(Switch(shell).IsChecked);
        Assert.Equal(12, Signs(shell));
    });

    [Fact]
    public Task AfterTheUpdateTheArrowWalksToTheSwitchOnce() => Shell(shell =>
    {
        shell.ShowTab("settings");
        Settle(shell);
        Offer(shell);
        var card = shell.NeonNudgeCardOpen!;
        Assert.True(card.IsVisible);
        Assert.True(CoreSettings.Current.NeonIconsNudgeShown);
        Assert.Equal((0, "settings"), (card.Index, shell.CurrentTab));
        AssertPointsAt(shell, card, shell.Named<Button>("DoorSettings")!);
        Composite(shell, card, "neon-hint-1");

        // It follows the panel when that is moved.
        var before = card.Position;
        shell.Position = new PixelPoint(shell.Position.X + 60, shell.Position.Y + 40);
        Settle(shell);
        Assert.Equal(new PixelPoint(before.X + 60, before.Y + 40), card.Position);

        // Opening Settings by hand is what the card asks for: it moves on by itself.
        shell.ShowTab("appsettings");
        Settle(shell);
        Assert.Same(card, shell.NeonNudgeCardOpen);
        Assert.Equal(1, card.Index);
        AssertPointsAt(shell, card, Switch(shell));
        Composite(shell, card, "neon-hint-2");
        Next(card);
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.False(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));

        shell.WatchForNeonNudge();   // once per profile
        Assert.False(shell.NeonNudgeWaiting);
    });

    [Fact]
    public Task BehindTheLauncherItWaitsForThePanel() => Shell(shell =>
    {
        StartupLadder.Hold();
        Offer(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.False(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));   // an arrow, not an Inbox row
        Assert.True(shell.NeonNudgeWaiting);
        StartupLadder.Release();
        Offer(shell);
        Assert.NotNull(shell.NeonNudgeCardOpen);
        Assert.False(shell.NeonNudgeWaiting);
    });

    [Fact]
    public Task HiddenWithThePanelOrUnderTheShopSheetItComesBackWhole() => Shell(shell =>
    {
        void Later() => ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(30));
        Offer(shell);
        var first = shell.NeonNudgeCardOpen!;
        shell.Hide();   // to the tray
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.False(CoreSettings.Current.NeonIconsNudgeShown);
        Later();
        Offer(shell);
        Assert.Null(shell.NeonNudgeCardOpen);   // nothing to point at yet
        shell.Show();
        Settle(shell);
        Offer(shell);
        var second = shell.NeonNudgeCardOpen!;
        Assert.NotSame(first, second);
        AssertPointsAt(shell, second, shell.Named<Button>("DoorSettings")!);

        second.Hide();   // what the shop sheet does to it
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Later();
        Offer(shell);
        Assert.Same(shell, shell.NeonNudgeCardOpen!.Owner);
        AssertPointsAt(shell, shell.NeonNudgeCardOpen!, shell.Named<Button>("DoorSettings")!);

        Next(shell.NeonNudgeCardOpen!);   // the switch was shown: hidden now, it stays away
        Settle(shell);
        shell.NeonNudgeCardOpen!.Hide();
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.True(CoreSettings.Current.NeonIconsNudgeShown);
        Assert.False(shell.NeonNudgeWaiting);
    });

    [Fact]
    public Task ALinkToAnotherSettingsSectionIsLeftAlone() => Shell(shell =>
    {
        Offer(shell);
        shell.OpenAppSettingsSection("account");
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.True(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));
        Assert.Equal(1, shell.AppSettingsPage!.FocusRequests);   // nobody scrolled away from what was asked for
    });

    [Fact]
    public Task PanicTakesTheHintDownAndNothingPopsAfterIt() => Shell(shell =>
    {
        Offer(shell);
        PanicSurfaces.All.Single(x => x.Id == "arrow-cards").Stop(shell);
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.True(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));

        CoreSettings.Current.NeonIconsNudgeShown = false;
        shell.WatchForNeonNudge();
        Assert.True(shell.NeonNudgeWaiting);
        PanicSurfaces.All.Single(x => x.Id == "arrow-cards").Stop(shell);
        Assert.False(shell.NeonNudgeWaiting);
    });

    [Fact]
    public Task RestoredSettingsMoveTheTilesAndTheSwitchTogether() => Shell(shell =>
    {
        shell.ShowTab("settings");
        Settle(shell);
        NeonIcons.Set(false);
        Settle(shell);
        Assert.Equal(0, Signs(shell));
        var backup = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(CoreSettings.Current))!;
        backup.NeonIconsOnDefault = true;   // a backup from before the switch has no such line: the default
        CoreSettings.Service!.RestoreFrom(backup);
        Settle(shell);
        Assert.Equal(12, Signs(shell));
        Assert.True(Switch(shell).IsChecked);
    });

    [Fact]
    public Task NextWalksThereTooAndAnUnreadHintWaitsInTheInbox() => Shell(shell =>
    {
        shell.ShowNeonNudge();
        Settle(shell);
        Next(shell.NeonNudgeCardOpen!);
        Settle(shell);
        Assert.Equal((1, "appsettings"), (shell.NeonNudgeCardOpen!.Index, shell.CurrentTab));
        AssertPointsAt(shell, shell.NeonNudgeCardOpen!, Switch(shell));
        shell.ShowTab("quests");   // the switch was shown: nothing is owed
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.False(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));

        shell.ShowNeonNudge();
        Settle(shell);
        shell.ShowTab("studio");
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.True(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));
        Assert.False(CoreSettings.Current.NeonIconsNudgeShown);   // the row dies with the app, the next launch offers it
    });

    [Fact]
    public Task TheInboxRowIsKeptUnderStrictLockAndWaitsForADialog() => Shell(shell =>
    {
        CoreSettings.Current.StrictLockEnabled = true;
        shell.ShowNeonNudge();
        Assert.True(StartupLadder.Inbox.Contains(MainShellWindow.NeonNudgeKey));
        CoreSettings.Current.StrictLockEnabled = false;

        var dialog = new Window { Width = 200, Height = 100 };
        _ = dialog.ShowDialog(shell);
        Settle(shell);
        StartupLadder.Inbox.Open(StartupLadder.Inbox.Items.Single(i => i.Key == MainShellWindow.NeonNudgeKey));
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.True(shell.NeonNudgeWaiting);
        dialog.Close();
        Settle(shell);
        Offer(shell);
        Assert.NotNull(shell.NeonNudgeCardOpen);
    });

    [Fact]
    public Task FreshInstallsAndStrictLockNeverSeeIt() => Shell(shell =>
    {
        CoreSettings.Current.StrictLockEnabled = true;
        Offer(shell);
        shell.ShowNeonNudge();
        Settle(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.False(CoreSettings.Current.NeonIconsNudgeShown);   // owed until Strict Lock is off
        CoreSettings.Current.StrictLockEnabled = false;
        shell.HookNeonIcons(freshInstall: true);
        Offer(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        Assert.True(CoreSettings.Current.NeonIconsNudgeShown);
    });

    [Fact]
    public Task ItWaitsUnderAnyDialog() => Shell(shell =>
    {
        var dialog = new Window { Width = 200, Height = 100 };
        _ = dialog.ShowDialog(shell);
        Settle(shell);
        Offer(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        dialog.Close();
        Settle(shell);
        Offer(shell);
        Assert.NotNull(shell.NeonNudgeCardOpen);
    });

    [Fact]
    public Task TheHintAndThePicturesCardTakeTurns() => Shell(shell =>
    {
        shell.ShowAssetsNudge();
        Settle(shell);
        Offer(shell);
        Assert.Null(shell.NeonNudgeCardOpen);
        shell.AssetsNudgeCardOpen!.Close();
        Offer(shell);
        Assert.NotNull(shell.NeonNudgeCardOpen);
    });

    [Theory]
    [InlineData("de"), InlineData("fr"), InlineData("ru"), InlineData("ja")]
    public Task TheWordsFitInOtherLanguages(string language) => Shell(shell =>
    {
        LocalizationManager.Instance.SetLanguage(language);
        shell.ShowNeonNudge();
        Settle(shell);
        AssertPointsAt(shell, shell.NeonNudgeCardOpen!, shell.Named<Button>("DoorSettings")!);
        Next(shell.NeonNudgeCardOpen!);
        Settle(shell);
        AssertPointsAt(shell, shell.NeonNudgeCardOpen!, Switch(shell));
        Composite(shell, shell.NeonNudgeCardOpen!, "neon-hint-2-" + language);
    });

    // ------------------------------------------------------------------ helpers

    /// <summary>The once-a-second look for a free moment, asked now.</summary>
    private static void Offer(MainShellWindow shell)
    {
        shell.WatchForNeonNudge();
        shell.NeonNudgeTick();
        Settle(shell);
    }

    private static int Signs(MainShellWindow shell) => shell.TabRoot("settings")!.GetVisualDescendants()
        .OfType<NeonTile>().Select(x => x.Key).Distinct().Count();

    /// <summary>Every face that lost its sign shows its picture again, never an empty tile.</summary>
    private static void AssertPictures(MainShellWindow shell)
    {
        var home = shell.TabRoot("settings")!;
        var hosts = new[] { "CardFlash", "CardBubblePop", "CardBouncingText", "CardSubliminal", "CardLockCard", "CardSessions" }
            .Select(n => home.FindControl<FeatureCard>(n)!.FindControl<Border>("ImgIconHost")!)
            .Concat(new[] { "ComboVideoBubble", "ComboSpiralPink", "ComboMindDrain" }
                .Select(n => home.FindControl<SplitFeatureCard>(n)!)
                .SelectMany(c => new[] { c.FindControl<Border>("HalfHostA")!, c.FindControl<Border>("HalfHostB")! }));
        Assert.All(hosts, h =>
        {
            Assert.True(h.IsVisible);
            Assert.IsType<ImageBrush>(h.Background);
        });
    }

    private static CheckBox Switch(MainShellWindow shell)
    {
        if (shell.CurrentTab != "appsettings") { shell.ShowTab("appsettings"); Settle(shell); }
        return shell.AppSettingsPage!.SectionGeneral.FindControl<CheckBox>("ChkNeonIcons")!;
    }

    private static void Next(AssetsNudgeCard card) =>
        card.FindControl<Button>("BtnNext")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void AssertPointsAt(MainShellWindow shell, AssetsNudgeCard card, Control target)
    {
        var scale = shell.RenderScaling;
        var tl = target.PointToScreen(new Point(0, 0));
        var br = target.PointToScreen(new Point(target.Bounds.Width, target.Bounds.Height));
        var arrow = card.VisibleArrow!;
        Assert.NotNull(arrow);
        Assert.InRange(card.Position.X + (arrow.Bounds.X + arrow.Bounds.Width / 2) * scale, tl.X, br.X);
        double top = card.Position.Y, bottom = top + card.Bounds.Height * scale;
        Assert.True(bottom <= tl.Y + 1 || top >= br.Y - 1, $"the card ({top}..{bottom}) lies on its target ({tl.Y}..{br.Y})");
        var owner = shell.PointToScreen(new Point(0, 0));
        Assert.InRange(top, owner.Y, owner.Y + shell.ClientSize.Height * scale);
        Assert.InRange(bottom, owner.Y, owner.Y + shell.ClientSize.Height * scale);
    }

    private static void Settle(Window w)
    {
        for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); HeadlessFrame.Publish(w); }
    }

    private static string? ProofDir => Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS");

    private static void Proof(Window w, string name)
    {
        if (ProofDir is not { } dir) return;
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name + ".png"));
    }

    private static void Composite(MainShellWindow shell, Window card, string name)
    {
        if (ProofDir is not { } dir) return;
        HeadlessFrame.Publish(card);
        using var under = shell.CaptureRenderedFrame();
        using var over = card.CaptureRenderedFrame();
        if (under == null || over == null) return;
        using var both = new global::Avalonia.Media.Imaging.RenderTargetBitmap(under.PixelSize);
        using (var dc = both.CreateDrawingContext())
        {
            dc.DrawImage(under, new Rect(under.Size));
            var at = card.Position - shell.PointToScreen(new Point(0, 0));
            dc.DrawImage(over, new Rect(new Point(at.X, at.Y), over.Size));
        }
        both.Save(Path.Combine(dir, name + ".png"));
    }

    private static Task Shell(Action<MainShellWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.Welcomed = s.HasAcceptedAgeVerification = s.FirstRunAssetsPromptShown = s.StartHereShown = s.AssetsNudgeShown = true;
        s.WhatMovedCardShown = 1;
        s.StrictLockEnabled = s.NeonIconsNudgeShown = false;
        s.NeonIconsOnDefault = true;
        s.NeonIconsMod = "";
        var snapshot = new CoreModsSnapshot();
        MainShellWindow? shell = null;
        try
        {
            AvApp.StartMods();
            AvApp.Mods!.ActivateMod(BuiltInMods.CCPDefaultId);
            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (var w in shell.OwnedWindows.OfType<ConditioningControlPanel.Services.Startup.IPassiveStartupSurface>().Cast<Window>().ToList()) w.Close();
            StartupLadder.ResetForTests();
            MainShellWindow.NeonNudgeDisabled = false;
            body(shell);
        }
        finally
        {
            MainShellWindow.NeonNudgeDisabled = true;
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            StartupLadder.ResetForTests();
            snapshot.Dispose();
            CoreSettings.ServiceProvider = oldSettings;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
        return Task.CompletedTask;
    });
}
