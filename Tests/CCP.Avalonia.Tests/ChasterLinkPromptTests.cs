using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaster;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c29 item 1: WPF opens the Chaster pages through BrowserLauncher.OpenUrlOrPrompt
/// (Helpers/BrowserLauncher.cs:62-82), so a machine with no browser gets the link copied AND a box that says so
/// (ChasterTabView.xaml.cs:923 "link Chaster", :963 "Chaster", ChasterTabView.Ladder.cs:393 the raffle rules,
/// AccountSettingsSection.xaml.cs:226 "link Chaster"). This head used to copy silently. No real browser, no real
/// Chaster call: the launch and the prompt are seams.</summary>
public sealed class ChasterLinkPromptTests
{
    private sealed record Prompted(Window Owner, string Url, string? Purpose);

    private static void Run(bool launches, bool refused, Action<List<Prompted>, List<string>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        var (oldLaunch, oldPrompt, oldRefused) = (MessageDialog.LaunchLink, MessageDialog.LinkCopiedPrompt, MessageDialog.LinkRefused);
        var prompts = new List<Prompted>();
        var launched = new List<string>();
        MessageDialog.LaunchLink = (_, url) => { launched.Add(url); return Task.FromResult(launches); };
        MessageDialog.LinkCopiedPrompt = (owner, url, purpose) => { prompts.Add(new(owner, url, purpose)); return Task.CompletedTask; };
        MessageDialog.LinkRefused = _ => refused;
        try { body(prompts, launched); }
        finally { (MessageDialog.LaunchLink, MessageDialog.LinkCopiedPrompt, MessageDialog.LinkRefused) = (oldLaunch, oldPrompt, oldRefused); }
    });

    [Fact]
    public void NoBrowser_TheChasterSiteLinkIsCopiedAndExplained() => Run(launches: false, refused: false, (prompts, launched) =>
    {
        // The loopback stand-in for chaster.app, as a sandbox profile opens it (ChasterHead.BrowserUrl).
        var oldApi = Environment.GetEnvironmentVariable(ConditioningControlPanel.Avalonia.Platform.ChasterHead.EnvVar);
        Environment.SetEnvironmentVariable(ConditioningControlPanel.Avalonia.Platform.ChasterHead.EnvVar, "http://127.0.0.1:47899");
        var tab = new ChasterTabView();
        var window = new Window { Content = tab };
        try
        {
            window.Show();
            tab.FindControl<Button>("BtnChasterSite")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var url = Assert.Single(launched);
            Assert.StartsWith("http://127.0.0.1:47899/", url);
            var p = Assert.Single(prompts);
            Assert.Same(window, p.Owner);
            Assert.Equal(url, p.Url);
            Assert.Equal("Chaster", p.Purpose);
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable(ConditioningControlPanel.Avalonia.Platform.ChasterHead.EnvVar, oldApi);
        }
    });

    [Fact]
    public void NoBrowser_TheRaffleRulesLinkNamesTheRulesAsItsPurpose() => Run(launches: false, refused: false, (prompts, _) =>
    {
        var tab = new ChasterTabView();
        var window = new Window { Content = tab };
        try
        {
            window.Show();
            tab.FindControl<Button>("LnkRaffleRules")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var p = Assert.Single(prompts);
            Assert.Equal(ChasterRaffle.RulesUrl, p.Url);
            Assert.Equal(Loc.Get("chaster_raffle_rules"), p.Purpose);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ABrowserThatOpens_NeverPrompts() => Run(launches: true, refused: false, (prompts, launched) =>
    {
        var window = new Window();
        try
        {
            window.Show();
            Assert.True(MessageDialog.OpenUrlOrPromptAsync(window, "https://chaster.app/", "Chaster").GetAwaiter().GetResult());
            Assert.Single(launched);
            Assert.Empty(prompts);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ASandboxRefusal_NeitherLaunchesNorPrompts() => Run(launches: false, refused: true, (prompts, launched) =>
    {
        var window = new Window();
        try
        {
            window.Show();
            Assert.False(MessageDialog.OpenUrlOrPromptAsync(window, "https://chaster.app/", "link Chaster").GetAwaiter().GetResult());
            Assert.Empty(launched);
            Assert.Empty(prompts);
        }
        finally { window.Close(); }
    });
}
