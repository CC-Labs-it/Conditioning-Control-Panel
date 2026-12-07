using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Icon-only buttons and toggles in Views/Windows and Views/Controls carry their WPF
/// tooltip Loc key as both ToolTip.Tip and AutomationProperties.Name, following language switches.</summary>
public sealed class IconButtonNameTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private static void AssertNamed(Control control, string expected)
    {
        Assert.Equal(expected, ToolTip.GetTip(control));
        Assert.Equal(expected, AutomationProperties.GetName(control));
    }

    [Fact]
    public Task MainShellWindowIconButtonsHaveLocalizedAccessibleNames() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var savedRemember = s.RememberedConfigJson;
        s.RememberedConfigJson = null;
        var shell = new MainShellWindow();
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            AssertNamed(shell.Named<Button>("BtnTitleBarBugReport")!, Loc.Get("btn_report_bug"));
            AssertNamed(shell.Named<Button>("BtnMinimize")!, Loc.Get("titlebar_minimize_tip"));
            AssertNamed(shell.Named<Button>("BtnMaximize")!, Loc.Get("titlebar_maximize_tip"));
            AssertNamed(shell.Named<Button>("BtnClose")!, Loc.Get("titlebar_close_tip"));
            AssertNamed(shell.Named<Button>("BtnMainHelp")!, Loc.Get("tooltip_how_to_use"));
            AssertNamed(shell.Named<Button>("BtnStartMenu")!, Loc.Get("tooltip_start_options"));

            var inbox = shell.Named<Button>("BtnInbox")!;
            AssertNamed(inbox, Loc.Get("inbox_tooltip"));
            shell.RefreshInboxBadge();
            AssertNamed(inbox, Loc.Get("inbox_tooltip"));

            var remember = shell.Named<Button>("BtnRemember")!;
            AssertNamed(remember, Loc.Get("tooltip_remember_save"));
            s.RememberedConfigJson = "{}";
            shell.SyncRememberButton();
            AssertNamed(remember, Loc.Get("tooltip_remember_recall"));

            var pause = shell.Named<Button>("BtnPauseSession")!;
            AssertNamed(pause, Loc.Get("tooltip_pause_session_100_xp_penalty_per_pause"));
            shell.SetPauseButton(true);
            AssertNamed(pause, Loc.Get("tooltip_resume_session"));
            shell.SetPauseButton(false);
            AssertNamed(pause, Loc.Get("tooltip_pause_session_100_xp_penalty_per_pause"));

            // Live language switch updates both ToolTip.Tip and AutomationProperties.Name.
            LocalizationManager.Instance.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            AssertNamed(shell.Named<Button>("BtnMinimize")!, Loc.Get("titlebar_minimize_tip"));
            AssertNamed(shell.Named<Button>("BtnStartMenu")!, Loc.Get("tooltip_start_options"));
            AssertNamed(inbox, Loc.Get("inbox_tooltip"));
            AssertNamed(remember, Loc.Get("tooltip_remember_recall"));
            AssertNamed(pause, Loc.Get("tooltip_pause_session_100_xp_penalty_per_pause"));
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("en");
            s.RememberedConfigJson = savedRemember;
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            shell.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AuxiliaryWindowIconButtonsHaveAccessibleNames() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var desk = new EmiDeskWindow();
        var book = new EmiBookWindow();
        var modCreator = new ModCreatorWindow();
        var sessionEditor = new SessionEditorWindow(null);
        var webcamCal = new WebcamCalibrationWindow();
        try
        {
            AssertNamed(desk.FindControl<Button>("BtnClose")!, Loc.Get("emi_desk_tip_close"));
            AssertNamed(desk.FindControl<Button>("BtnGear")!, Loc.Get("emi_desk_tip_gear"));
            AssertNamed(desk.FindControl<Button>("BtnHelp")!, Loc.Get("emi_desk_tip_help"));
            AssertNamed(book.FindControl<Button>("BtnClose")!, Loc.Get("emi_book_close"));
            AssertNamed(modCreator.FindControl<Button>("BtnHelp")!, Loc.Get("tooltip_mod_creator_tutorial"));
            AssertNamed(sessionEditor.FindControl<Button>("BtnHelp")!, Loc.Get("tooltip_how_to_use_the_session_editor"));
            AssertNamed(webcamCal.FindControl<Button>("BtnCalibrationHelp")!, "Calibration help");
        }
        finally
        {
            desk.Close();
            book.Close();
            modCreator.Close();
            sessionEditor.Close();
            webcamCal.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CompanionControlIconButtonsAndTogglesHaveAccessibleNames() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var savedAllowList = CoreSettings.Current.AwarenessTitleAllowList;
        CoreSettings.Current.AwarenessTitleAllowList = new();
        try
        {
            var perms = new AiPermissionsGrid();
            var effectsTip = Loc.Get("tooltip_lab_ai_effects");
            var memoryTip = Loc.Get("tooltip_lab_ai_memory");
            var helpButtons = perms.GetLogicalDescendants().OfType<Button>().ToList();
            AssertNamed(helpButtons.Single(b => Equals(ToolTip.GetTip(b), effectsTip)), effectsTip);
            AssertNamed(helpButtons.Single(b => Equals(ToolTip.GetTip(b), memoryTip)), memoryTip);

            var privacy = new AwarenessPrivacyView();
            var pageTitlesToggle = privacy.GetLogicalDescendants().OfType<ToggleButton>()
                .Single(t => t.GetType() == typeof(ToggleButton));
            AssertNamed(pageTitlesToggle, Loc.Get("companion_awareness_page_titles_hidden"));

            var makeHerYours = new MakeHerYoursView();
            var spiceToggle = makeHerYours.FindControl<ToggleButton>("SpiceToggle")!;
            AssertNamed(spiceToggle, Loc.Get("companion_personality_spice_subtitle"));

            var devices = new DevicesSettingsSection();
            var camRefresh = devices.FindControl<Button>("BtnWebcamDeviceRefresh")!;
            var micRefresh = devices.FindControl<Button>("BtnMicRefresh")!;
            AssertNamed(camRefresh, Loc.Get("tooltip_devices_cam_refresh"));
            AssertNamed(micRefresh, Loc.Get("tooltip_devices_mic_refresh"));

            LocalizationManager.Instance.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            AssertNamed(camRefresh, Loc.Get("tooltip_devices_cam_refresh"));
            AssertNamed(micRefresh, Loc.Get("tooltip_devices_mic_refresh"));
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("en");
            CoreSettings.Current.AwarenessTitleAllowList = savedAllowList;
        }
        return Task.CompletedTask;
    });
}
