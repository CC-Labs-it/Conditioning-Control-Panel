using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row Y34-R (wave p9 y40): a consent or deletion ask wears WPF's Yes / No buttons, order and icon, but
/// is never answered Yes by Enter, Escape, a window close or a lost owner (docs/avalonia-decisions.html,
/// "Consent and deletion asks default to No"). A plain OK / Cancel box answers Escape with Cancel, as the native
/// box does (IDCANCEL); WPF's Yes / No and relabelled boxes assign no Escape answer.</summary>
public sealed class MessageDialogConsentTests
{
    private static Button Btn(MessageDialog d, string name) => d.FindControl<Button>(name)!;
    private static string? Label(Button b) => b.Content switch { TextBlock t => t.Text, string s => s, _ => null };

    [Fact]
    public Task AConsentAskIsYesNoWithNoAsTheDefaultAndTheEscapeAnswer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var d = MessageDialog.BuildConsent("t", "m", MessageIcon.Question);
        Assert.Equal(MessageIcon.Question, d.Icon);
        Assert.Equal(Loc.Get("btn_yes"), Label(Btn(d, "BtnOk")));
        Assert.Equal(Loc.Get("btn_no"), Label(Btn(d, "BtnCancel")));
        Assert.True(Grid.GetColumn(Btn(d, "BtnOk")) < Grid.GetColumn(Btn(d, "BtnCancel")));
        Assert.False(Btn(d, "BtnOk").IsDefault);
        Assert.False(Btn(d, "BtnOk").IsCancel);
        Assert.True(Btn(d, "BtnCancel").IsDefault);
        Assert.True(Btn(d, "BtnCancel").IsCancel);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Escape)]
    public Task EnterAndEscapeNeverAnswerAConsentAskYes(Key key) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var ask = MessageDialog.AskConsentAsync(owner, "t", "m", MessageIcon.Warning);
            Dispatcher.UIThread.RunJobs();
            var d = Assert.Single(owner.OwnedWindows.OfType<MessageDialog>());
            d.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = d });
            Dispatcher.UIThread.RunJobs();
            if (d.IsVisible) d.Close(true);   // a miss would read as Yes and fail below
            Assert.False(await ask);
        }
        finally { owner.Close(); }
    });

    [Fact]
    public Task ClosingTheWindowOrLosingTheOwnerIsNo() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var owner = new Window();
        owner.Show();
        var ask = MessageDialog.AskConsentAsync(owner, "t", "m", MessageIcon.Question);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(owner.OwnedWindows.OfType<MessageDialog>()).Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(await ask);

        // No visible owner (the panel in the tray): the ask opens ownerless, and closing it is still No.
        var lost = MessageDialog.BuildConsent("t", "m", MessageIcon.Question);
        var shown = lost.ShowDialogSafe<bool?>(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(lost.IsVisible);
        lost.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(true, await shown);
        owner.Close();
    });

    [Fact]
    public Task APlainOkCancelBoxAnswersEscapeWithCancel() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var plain = new MessageDialog("t", "m", showCancel: true);
        Assert.True(Btn(plain, "BtnOk").IsDefault);
        Assert.True(Btn(plain, "BtnCancel").IsCancel);

        var yesNo = new MessageDialog("t", "m", showCancel: true, okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"));
        Assert.False(Btn(yesNo, "BtnCancel").IsCancel);
        var styled = new MessageDialog("t", "m", showCancel: true, okText: "Delete");
        styled.UseStyledYesNoOrder();
        Assert.False(Btn(styled, "BtnCancel").IsCancel);
        var okOnly = new MessageDialog("t", "m", showCancel: false);
        Assert.False(Btn(okOnly, "BtnCancel").IsCancel);
        Assert.True(Btn(okOnly, "BtnOk").IsCancel);   // the native OK-only box closes on Escape (IDOK)
        Assert.False(Btn(plain, "BtnOk").IsCancel);
        return Task.CompletedTask;
    });
}
