using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Theory]
    [InlineData("en", "Goon Game could not start on this machine.\n\nwebgl init failed")]
    [InlineData("de", "Goon Game konnte auf diesem Rechner nicht gestartet werden.\n\nwebgl init failed")]
    public void GoonBootError_ClosesWindowAndShowsLocalizedWarningDialog(string language, string expected) => Run((_, launcher) =>
    {
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        var oldFailed = GameWindow.GoonBootFailedThisSession;
        LocalizationManager.Instance.SetLanguage(language);
        GameWindow.GoonBootFailedThisSession = false;
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server());
            w.Show();
            w.Web.OnNavigationCompleted(w.PageUrl);

            w.Web.OnWebMessage("{\"type\":\"boot-error\",\"msg\":\"webgl init failed\"}");
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain(w, GameWindow.OpenWindowsForTests());
            Assert.True(GameWindow.GoonBootFailedThisSession);
            var dialog = Assert.Single(launcher.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal("Goon Game", dialog.Title);
            Assert.Equal("Goon Game", dialog.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal(expected, dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.True(dialog.FindControl<Button>("BtnOk")!.IsVisible);
            Assert.False(dialog.FindControl<Button>("BtnCancel")!.IsVisible);

            dialog.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(launcher.OwnedWindows.OfType<MessageDialog>());
        }
        finally
        {
            GameWindow.GoonBootFailedThisSession = oldFailed;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    [Fact]
    public void GoonBootError_SeamClosesFirstAndSuppressesDuplicateOrPanic() => Run((_, launcher) =>
    {
        var oldShow = GameWindow.ShowGoonBootError;
        var oldFailed = GameWindow.GoonBootFailedThisSession;
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        GameWindow.GoonBootFailedThisSession = false;
        var calls = 0;
        Window? seenOwner = null;
        string? seenTitle = null;
        string? seenMessage = null;
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server());
            w.Show();
            w.Web.OnNavigationCompleted(w.PageUrl);

            GameWindow.ShowGoonBootError = (owner, title, message) =>
            {
                calls++;
                Assert.DoesNotContain(w, GameWindow.OpenWindowsForTests());
                seenOwner = owner;
                seenTitle = title;
                seenMessage = message;
            };

            w.Web.OnWebMessage("{\"type\":\"boot-error\"}");
            w.HandleMessage("{\"type\":\"boot-error\",\"msg\":\"duplicate\"}");
            Assert.Equal(1, calls);
            Assert.Same(launcher, seenOwner);
            Assert.Equal("Goon Game", seenTitle);
            Assert.Equal("Goon Game could not start on this machine.\n\n", seenMessage);
            Assert.True(GameWindow.GoonBootFailedThisSession);

            // Panic during Close suppresses the warning dialog.
            var w2 = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w2.Load(GameWindow.Server());
            w2.Show();
            w2.Web.OnNavigationCompleted(w2.PageUrl);
            w2.Closed += (_, _) => GameWindow.CloseAllForPanic();
            w2.Web.OnWebMessage("{\"type\":\"boot-error\",\"msg\":\"interrupted\"}");
            Assert.DoesNotContain(w2, GameWindow.OpenWindowsForTests());
            Assert.Equal(1, calls);

            // Post-panic boot-error on an already closed window does not show a warning.
            var w3 = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w3.Load(GameWindow.Server());
            w3.Show();
            w3.Web.OnNavigationCompleted(w3.PageUrl);
            GameWindow.CloseAllForPanic();
            w3.HandleMessage("{\"type\":\"boot-error\",\"msg\":\"after panic\"}");
            Assert.Equal(1, calls);
        }
        finally
        {
            GameWindow.ShowGoonBootError = oldShow;
            GameWindow.GoonBootFailedThisSession = oldFailed;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    [Fact]
    public void GoonBootError_PanicClosesOpenWarningDialog() => Run((_, launcher) =>
    {
        var oldFailed = GameWindow.GoonBootFailedThisSession;
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server());
            w.Show();
            w.Web.OnNavigationCompleted(w.PageUrl);

            w.Web.OnWebMessage("{\"type\":\"boot-error\",\"msg\":\"gpu unavailable\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Single(launcher.OwnedWindows.OfType<MessageDialog>());

            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(launcher.OwnedWindows.OfType<MessageDialog>());
        }
        finally
        {
            GameWindow.GoonBootFailedThisSession = oldFailed;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });
}
