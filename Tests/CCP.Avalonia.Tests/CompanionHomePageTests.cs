using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.V2;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion.Brain;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>The Companion page as rebuilt on 24 December 2026: switches that show their state, a door to every
/// sub-page, and a chat that says what it waits for. CCP_PROOF_SHOTS=dir also writes the page as a member sees it.</summary>
public sealed class CompanionHomePageTests
{
    private static Task InShell(Action<MainShellWindow, ConversationPage> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.Welcomed = s.HasAcceptedAgeVerification = true;
        s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
        s.AssetsNudgeShown = s.FirstRunAssetsPromptShown = true;
        (s.AwarenessModeEnabled, s.AiChatEnabled, s.OfflineMode, s.UseCompanionBrain) = (false, true, false, true);
        (s.AvatarEnabled, s.AvatarMuted) = (true, false);
        (s.CompanionPrompt.AiProvider, s.CompanionPrompt.ChatMemoryEnabled) = (AiProviderType.Cloud, true);
        var (ai, brain, user, language) = (AvApp.Ai, AvApp.Brain, CoreAccount.UnifiedUserId, LocalizationManager.Instance.CurrentLanguage);
        CoreAccount.UnifiedUserId = null;
        var shell = new MainShellWindow { Width = 1532, Height = 1002 };
        try
        {
            shell.Show();
            shell.ShowTab("companion");
            shell.CompleteTabTransition();
            Dispatcher.UIThread.RunJobs();
            body(shell, shell.GetLogicalDescendants().OfType<ConversationPage>().Single());
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(language);
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            shell.RequestExit();
            Dispatcher.UIThread.RunJobs();
            (AvApp.Ai, AvApp.Brain) = (ai, brain);
            CoreAccount.UnifiedUserId = user;
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    private static void Proof(MainShellWindow shell, string name)
    {
        for (int i = 0; i < 4; i++) HeadlessFrame.Publish(shell);
        if (Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is { Length: > 0 } dir)
            shell.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
    }

    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

    /// <summary>No word on the page is wider than the room it got, and nothing hangs over the page's sides.</summary>
    private static void AssertNothingClipped(ConversationPage page)
    {
        foreach (var text in page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            if (text.TranslatePoint(default, page) is not { } at) continue;
            Assert.True(at.X >= -.5 && at.X + text.Bounds.Width <= page.Bounds.Width + .5, $"'{text.Text}' hangs over the side");
            if (text.FindAncestorOfType<SignButton>() is not { } button || text.TranslatePoint(default, button) is not { } inside) continue;
            if (text.Name is not ("LabelText" or "LineText")) continue;   // the tier sign leans on purpose
            Assert.True(global::ConditioningControlPanel.Avalonia.Controls.Rows.RowComboFit.LongestWord(text) <= text.Bounds.Width + 1.5, $"'{text.Text}' is broken inside a word");
            Assert.True(inside.X >= 0 && inside.X + text.Bounds.Width <= button.Bounds.Width + .5
                && inside.Y >= 0 && inside.Y + text.Bounds.Height <= button.Bounds.Height + .5, $"'{text.Text}' leaves its button");
        }
    }

    [Fact]
    public Task Signed_out_the_page_says_so_once_and_every_door_opens_its_page() => InShell((shell, page) =>
    {
        Assert.True(page.Vm.NeedsSignIn);
        Assert.True(page.FindControl<Button>("StartButton")!.IsEffectivelyVisible);
        Assert.False(page.FindControl<Button>("SendButton")!.IsEffectivelyVisible);
        Assert.Equal(Loc.Get("comp2_wait_signin"), page.Vm.ComposerHint);
        AssertNothingClipped(page);
        // All seven doors stand in the app's normal window, the last one included.
        var side = page.FindControl<ScrollViewer>("SideScroll")!;
        Assert.True(side.Extent.Height <= side.Viewport.Height + .5, $"the left half needs {side.Extent.Height:0} px and has {side.Viewport.Height:0}");
        Proof(shell, "companion-signed-out");

        // The three switches read the companion's own state.
        var (shown, voice) = (page.FindControl<SignButton>("ShownSwitch")!, page.FindControl<SignButton>("VoiceSwitch")!);
        Assert.True(shown.Lit && voice.Lit);
        voice.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(CoreSettings.Current.AvatarMuted);
        Assert.False(voice.Lit);
        Assert.Equal(Loc.Get("set2_chip_off"), voice.Line);
        voice.Command!.Execute(null);
        shown.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(CoreSettings.Current.AvatarEnabled);
        Assert.False(shown.Lit);
        shown.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shown.Lit);

        // A starter writes its words into the message box.
        var starter = page.FindControl<Panel>("Starters")!.Children.OfType<SignButton>().First();
        Click(starter);
        Assert.Equal(Loc.Get("companion_v2_chat"), page.Vm.Draft);
        page.Vm.Draft = "";

        var doors = page.FindControl<Panel>("Doors")!.Children.OfType<SignButton>().ToArray();
        var pages = new[] { "personality", "permissions", "companionlinks", "companionai", "bambitakeover", "shelistening", "awareness" };
        Assert.Equal(pages.Length, doors.Length);
        Assert.Equal(new[] { false, false, false, false, true, true, true }, doors.Select(d => d.Locked));
        for (int i = 0; i < doors.Length; i++)
        {
            Click(doors[i]);
            Assert.Equal(pages[i], shell.CurrentTab);
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            shell.ShowTab("companion");
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task A_conversation_fills_the_panel() => InShell((shell, page) =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-comp2-").FullName;
        CoreAccount.UnifiedUserId = "comp2-A";
        var path = MemoryStore.PreviewAccountDirectory("comp2-A", dir);
        new CompanionSessionStore(Path.Combine(path, "session.json"), Path.Combine(path, "no-import.json")).Save(new[]
        {
            CompanionTurn.Create(TurnKind.UserChat, "Hi! What should I try tonight?"),
            CompanionTurn.Create(TurnKind.AssistantChat, "Something slow. Put the spiral on, get comfortable, and let ten minutes go by before you do anything else."),
            CompanionTurn.Create(TurnKind.UserChat, "Sounds good.")
        });
        var ai = new AiService("http://127.0.0.1:9");
        var brain = new CompanionBrain(ai, preview: () => true, accountDirectory: dir);
        (AvApp.Ai, AvApp.Brain) = (ai, brain);
        try
        {
            page.Vm.Refresh();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, page.Vm.Turns.Count);
            Assert.True(page.FindControl<Control>("Messages")!.IsEffectivelyVisible);
            Assert.True(page.FindControl<Button>("NewButton")!.IsEffectivelyVisible);
            if (!page.Vm.ShowStart) Assert.True(page.FindControl<Button>("SendButton")!.IsEffectivelyVisible);
            Proof(shell, "companion-conversation");
        }
        finally
        {
            CoreAccount.UnifiedUserId = null;
            (AvApp.Ai, AvApp.Brain) = (null, null);
            page.Vm.Refresh();
            brain.Dispose();
            ai.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    });

    [Fact]
    public Task German_and_Russian_fit_a_small_window_in_another_mod() => InShell((shell, page) =>
    {
        var start = CoreMods.ActiveModId;
        try
        {
            shell.SwitchActiveModFromLauncher(BuiltInMods.LockedId);
            shell.ShowTab("companion");
            Proof(shell, "companion-locked");
            shell.Width = 1000;
            foreach (var language in new[] { "de", "ru" })
            {
                LocalizationManager.Instance.SetLanguage(language);
                page.Vm.Refresh();
                Proof(shell, "companion-small-" + language);
                AssertNothingClipped(page);
            }
        }
        finally { if (start is { Length: > 0 }) shell.SwitchActiveModFromLauncher(start); }
    });

    [Theory]
    [InlineData("#FF69B4", false)]
    [InlineData("#DC143C", true)]
    [InlineData("#8B0000", true)]
    [InlineData("#5FF2FF", false)]
    public void The_main_button_ink_reads_on_any_accent(string accent, bool white) =>
        Assert.Equal(white, ConversationPage.InkOn(Color.Parse(accent)) == Colors.White);
}
