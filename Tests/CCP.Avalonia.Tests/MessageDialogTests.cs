using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The head's MessageBox: WPF's native box puts the affirmative button first ([OK][Cancel], [Yes][No],
/// [Yes][No][Cancel]), makes the first button the default unless a defaultResult is passed, shows the
/// MessageBoxImage beside the text and sounds that icon's system alert as it opens (audit-c23 item 4).
/// </summary>
public sealed class MessageDialogTests
{
    private static Button Btn(MessageDialog d, string name) => d.FindControl<Button>(name)!;
    private static int Col(MessageDialog d, string name) => Grid.GetColumn(Btn(d, name));
    private static string? Label(Button b) => b.Content switch { TextBlock t => t.Text, string s => s, _ => null };

    [Fact]
    public Task AffirmativeButtonComesFirstAndIsTheDefault() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var d = new MessageDialog("t", "m", showCancel: true);
        Assert.True(Col(d, "BtnOk") < Col(d, "BtnCancel"));
        Assert.True(Btn(d, "BtnOk").IsDefault);
        Assert.False(Btn(d, "BtnCancel").IsDefault);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DefaultNoMovesTheDefaultButKeepsTheOrder() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var d = new MessageDialog("t", "m", showCancel: true, defaultToCancel: true);
        Assert.True(Col(d, "BtnOk") < Col(d, "BtnCancel"));
        Assert.False(Btn(d, "BtnOk").IsDefault);
        Assert.True(Btn(d, "BtnCancel").IsDefault);
        return Task.CompletedTask;
    });

    [Fact]
    public Task StyledOrderHasNoDefaultButton() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var d = new MessageDialog("t", "m", showCancel: true, okText: "Delete");
        d.UseStyledYesNoOrder();
        Assert.True(Col(d, "BtnOk") < Col(d, "BtnCancel"));
        Assert.False(Btn(d, "BtnOk").IsDefault);
        Assert.False(Btn(d, "BtnCancel").IsDefault);
        return Task.CompletedTask;
    });

    [Fact]
    public Task YesNoCancelReadsYesNoCancel() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var ask = MessageDialog.AskYesNoCancelAsync(owner, "t", "m", MessageIcon.Information);
            var d = Assert.Single(owner.OwnedWindows.OfType<MessageDialog>());
            Assert.True(Btn(d, "BtnNo").IsVisible);
            Assert.True(Col(d, "BtnOk") < Col(d, "BtnNo"));
            Assert.True(Col(d, "BtnNo") < Col(d, "BtnCancel"));
            Assert.Equal(MessageIcon.Information, d.Icon);
            Btn(d, "BtnNo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(await ask);
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AskYesNoIsLabelledYesNo(bool defaultNo) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var ask = MessageDialog.AskYesNoAsync(owner, "t", "m", MessageIcon.Question, defaultNo);
            var d = Assert.Single(owner.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal(Loc.Get("btn_yes"), Label(Btn(d, "BtnOk")));
            Assert.Equal(Loc.Get("btn_no"), Label(Btn(d, "BtnCancel")));
            Assert.Equal(!defaultNo, Btn(d, "BtnOk").IsDefault);
            Assert.Equal(defaultNo, Btn(d, "BtnCancel").IsDefault);
            Btn(d, "BtnOk").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(await ask);
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(MessageIcon.Information)]
    [InlineData(MessageIcon.Warning)]
    [InlineData(MessageIcon.Error)]
    [InlineData(MessageIcon.Question)]
    public Task TheIconShowsAloneBesideTheText(MessageIcon icon) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var d = new MessageDialog("t", "m", showCancel: false, icon: icon);
        Assert.True(d.FindControl<Panel>("IconHost")!.IsVisible);
        foreach (var other in new[] { MessageIcon.Information, MessageIcon.Warning, MessageIcon.Error, MessageIcon.Question })
            Assert.Equal(other == icon, d.FindControl<Panel>("Icon" + other)!.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task NoIconLeavesTheTextAlone() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var d = new MessageDialog("t", "m", showCancel: false);
        Assert.False(d.FindControl<Panel>("IconHost")!.IsVisible);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(MessageIcon.Information, SystemSound.Kind.Asterisk)]
    [InlineData(MessageIcon.Warning, SystemSound.Kind.Exclamation)]
    [InlineData(MessageIcon.Error, SystemSound.Kind.Hand)]
    [InlineData(MessageIcon.Question, SystemSound.Kind.Question)]
    public Task OpeningSoundsTheIconsAlertOnWindows(MessageIcon icon, SystemSound.Kind kind) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (oldIsWin, oldBeep) = (SystemSound.IsWindows, SystemSound.Beep);
        var played = new List<SystemSound.Kind>();
        var owner = new Window();
        try
        {
            SystemSound.IsWindows = () => true;
            SystemSound.Beep = k => played.Add(k);
            owner.Show();
            _ = MessageDialog.ShowAsync(owner, "t", "m", icon);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { kind }, played);
            owner.OwnedWindows.OfType<MessageDialog>().Single().Close();
        }
        finally { (SystemSound.IsWindows, SystemSound.Beep) = (oldIsWin, oldBeep); owner.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task NoIconAndLinuxAndUnarmedStaySilent() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (oldIsWin, oldBeep) = (SystemSound.IsWindows, SystemSound.Beep);
        var played = new List<SystemSound.Kind>();
        var owner = new Window();
        try
        {
            owner.Show();
            SystemSound.Beep = k => played.Add(k);
            SystemSound.IsWindows = () => true;
            _ = MessageDialog.ShowAsync(owner, "t", "m");                       // no icon: the native box is silent
            SystemSound.IsWindows = () => false;
            _ = MessageDialog.ShowAsync(owner, "t", "m", MessageIcon.Warning);  // Linux: no system scheme to ask
            SystemSound.IsWindows = () => true;
            SystemSound.Beep = null;
            _ = MessageDialog.ShowAsync(owner, "t", "m", MessageIcon.Error);    // tests and probes: unarmed
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(played);
            foreach (var d in owner.OwnedWindows.OfType<MessageDialog>().ToArray()) d.Close();
        }
        finally { (SystemSound.IsWindows, SystemSound.Beep) = (oldIsWin, oldBeep); owner.Close(); }
        return Task.CompletedTask;
    });
}
