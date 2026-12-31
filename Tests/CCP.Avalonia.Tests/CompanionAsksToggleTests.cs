using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.V2;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>`companion_asks_toggle` (the companion's offers off switch, #4078). WPF 7.4.5 draws it twice: on
/// Companion > Permissions, and inside ConversationPage's SheetOverlay. That sheet only opens where the Companion
/// pages are NOT registered (WPF ConversationPage.OpenSheet: "the sheets stay only as a fallback where the pages are
/// not registered (preview harness)"), and MainWindow.CompanionTabs registers them unconditionally, so in the app a
/// player reaches the switch on the Permissions page only. This head pins that same reachable switch.</summary>
public sealed class CompanionAsksToggleTests
{
    [Fact]
    public void ThePermissionsPageCarriesTheAsksSwitchAndWritesIt() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var old = s.CompanionAsksEnabled;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            // The conversation page's settings doors go to the registered pages, as WPF OpenSheet does.
            Assert.Equal("permissions", ConversationPage.PageFor("permissions"));

            s.CompanionAsksEnabled = false;
            shell.ShowTab("permissions");
            Dispatcher.UIThread.RunJobs();
            var page = shell.GetLogicalDescendants().OfType<PermissionsPage>().Single();
            Assert.True(page.IsEffectivelyVisible);
            var chk = page.FindControl<CheckBox>("ChkAsks")!;
            // Roomy since 24 Dec 2026: the name stands beside the switch, and the switch still says it to a screen reader.
            var label = Assert.IsType<Grid>(chk.Parent).GetLogicalDescendants().OfType<RowLabel>().Single();
            Assert.Equal(label.Text, global::Avalonia.Automation.AutomationProperties.GetName(chk));
            Assert.Equal(Loc.Get("companion_asks_toggle"), label.Text);
            Assert.Equal(ConditioningControlPanel.Emblems.EmblemKind.Bell, label.Emblem);
            Assert.Equal(Loc.Get("companion_asks_toggle_hint"), ToolTip.GetTip(chk));
            Assert.False(chk.IsChecked);   // OnShown seeds it from the setting

            chk.IsChecked = true;
            chk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(s.CompanionAsksEnabled);
            chk.IsChecked = false;
            chk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(s.CompanionAsksEnabled);
        }
        finally
        {
            s.CompanionAsksEnabled = old;
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
