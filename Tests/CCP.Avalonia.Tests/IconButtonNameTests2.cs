using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Icon-only buttons in Views/Chaos and Views/Deeper expose their WPF tooltip text
/// as both ToolTip.Tip and AutomationProperties.Name, updating on language switches.</summary>
public sealed class IconButtonNameTests2
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private static void AssertNamed(Window window, string controlName, string expected)
    {
        var control = window.FindControl<Button>(controlName);
        Assert.NotNull(control);
        Assert.Equal(expected, ToolTip.GetTip(control));
        Assert.Equal(expected, AutomationProperties.GetName(control));
    }

    [Fact]
    public Task ChaosHubWindowIconButtonsHaveAccessibleNames() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var hub = new ChaosHubWindow();
        try
        {
            var guide = hub.FindControl<Button>("BtnGuide");
            Assert.NotNull(guide);
            var tip = Assert.IsType<string>(ToolTip.GetTip(guide));
            Assert.StartsWith("How to play", tip);
            Assert.Equal(tip, AutomationProperties.GetName(guide));
            AssertNamed(hub, "BtnMin", "Minimize");
        }
        finally
        {
            hub.Close();
            LocalizationManager.Instance.SetLanguage("en");
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeeperEditorWindowHelpButtonsHaveLocalizedAccessibleNames() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var editor = new DeeperEditorWindow(new Enhancement(), null);
        try
        {
            var checks = new (string Control, string Key)[]
            {
                ("BtnEditorHelp", "deeper_editor_help_tooltip"),
                ("BtnTriggerHelp", "deeper_editor_help_browse_triggers"),
                ("BtnActionHelp", "deeper_editor_help_browse_actions"),
                ("BtnRegionHelp", "deeper_editor_help_region"),
            };

            var enValues = new string[checks.Length];
            for (int i = 0; i < checks.Length; i++)
            {
                enValues[i] = Loc.Get(checks[i].Key);
                AssertNamed(editor, checks[i].Control, enValues[i]);
            }

            LocalizationManager.Instance.SetLanguage("it");
            Dispatcher.UIThread.RunJobs();
            for (int i = 0; i < checks.Length; i++)
            {
                var itValue = Loc.Get(checks[i].Key);
                Assert.NotEqual(enValues[i], itValue);
                AssertNamed(editor, checks[i].Control, itValue);
            }
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("en");
            editor.ForceClose();
        }
        return Task.CompletedTask;
    });
}
