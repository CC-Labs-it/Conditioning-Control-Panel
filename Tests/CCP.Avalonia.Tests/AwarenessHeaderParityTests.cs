using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j7 (wave H, 2026-12-09): the Awareness header reads as WPF 7.4.5
/// (Views/Tabs/AwarenessTabView.xaml:93-125): Tutorial (tooltip awareness_tutorial_tooltip), then
/// the start-on-launch row with its own tooltip, then the status dot, the status word and the
/// master switch; the empty pulse line is awareness_pulse_empty and follows a language switch.
/// </summary>
public sealed class AwarenessHeaderParityTests
{
    [Fact]
    public void HeaderOrderTooltipsAndEmptyPulseUseWpfsKeys() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow? host = null;
        try
        {
            host = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            host.Show();
            host.ShowTab("awareness"); Dispatcher.UIThread.RunJobs();
            var view = host.FindControl<AwarenessTabView>("AwarenessTab")!;

            var tutorial = view.FindControl<Button>("BtnAwarenessTutorial")!;
            Assert.Equal(Loc.Get("awareness_tutorial_tooltip"), ToolTip.GetTip(tutorial));
            var row = view.FindControl<StackPanel>("AwarenessStartOnLaunchRow")!;
            Assert.Equal(Loc.Get("tooltip_awareness_start_on_launch"), ToolTip.GetTip(row));
            Assert.Same(row, view.FindControl<CheckBox>("ChkAwarenessStartOnLaunch")!.Parent);

            // WPF order: Tutorial, start-on-launch, dot, status word, master switch.
            var header = (StackPanel)tutorial.Parent!;
            var kids = header.Children.ToList();
            Assert.Equal(0, kids.IndexOf(tutorial));
            Assert.Equal(1, kids.IndexOf(row));
            var dot = view.FindControl<Ellipse>("AwarenessStatusDot")!;
            Assert.Equal(2, kids.IndexOf((Control)dot.Parent!));
            Assert.Equal(3, kids.IndexOf(view.FindControl<TextBlock>("TxtAwarenessStatus")!));
            Assert.Equal(4, kids.IndexOf((Control)view.FindControl<CheckBox>("ChkAwarenessMaster")!.Parent!));

            // The empty pulse line: WPF's key, kept live across a refresh and a language switch.
            var empty = view.FindControl<TextBlock>("TxtAwarenessPulseEmpty")!;
            view.RefreshAwarenessPulseFeed();
            if (view.FindControl<StackPanel>("AwarenessPulseFeed")!.Children.Contains(empty))
            {
                Assert.Equal(Loc.Get("awareness_pulse_empty"), empty.Text);
                LocalizationManager.Instance.SetLanguage("it");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Loc.Get("awareness_pulse_empty"), empty.Text);
                Assert.Equal(Loc.Get("awareness_tutorial_tooltip"), ToolTip.GetTip(tutorial));
            }
            else Assert.Equal(Loc.Get("awareness_pulse_empty"), empty.Text);
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("en");
            host?.Close(); Dispatcher.UIThread.RunJobs();
        }
    });

    // Lane z14: the pulse chips and fire count read WPF MainWindow.Awareness.cs:185,335-345 in English.
    [Fact]
    public void PulseChipsAndCountReadWpfsEnglish()
    {
        LocalizationManager.Instance.SetLanguage("en");
        Assert.Equal("3 fires today", Loc.GetF("awareness_pulse_count", 3));
        Assert.Equal("Draws a glowing box around the matched word on screen (OCR matches only)", AwarenessTabView.ActionChip("Highlight")!.Value.Tip);
        Assert.Equal("Makes the avatar comment on the matched word (AI + canned fallback)", AwarenessTabView.ActionChip("AvatarComment")!.Value.Tip);
        Assert.Equal("Extends the current session by 5 minutes", AwarenessTabView.ActionChip("ExtendSession:5")!.Value.Tip);
        Assert.Equal("Adds 10 minutes to the Chaster lock", AwarenessTabView.ActionChip("ChasterAddTime:10")!.Value.Tip);
    }
}
