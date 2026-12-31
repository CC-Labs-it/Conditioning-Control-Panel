using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Consent ground (lane z20, mic consent callers): WPF LockCardFeatureControl.ChkVoiceMode_Changed (:250-277) asks for mic
/// consent every time the box goes on without it, and has no early return. A saved LockCardVoiceMode with no consent loads the
/// box OFF (:72), so on WPF ticking it asks; this head returned early because the setting already read on, and the box sat
/// ticked with no ask (the same stale-flag case ChkAutonomyVoice_Changed fixed for #3969).
/// </summary>
public sealed class LockCardVoiceConsentTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task VoiceModeAsksForTheMicEvenWithAStaleSetting(bool savedOn) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.LockCardVoiceMode, s.MicConsentGiven);
        Window? host = null;
        try
        {
            (s.LockCardVoiceMode, s.MicConsentGiven) = (savedOn, false);
            var feature = new LockCardFeatureControl();
            host = new Window { Content = feature };
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var box = feature.FindControl<CheckBox>("ChkVoiceMode")!;
            Assert.False(box.IsChecked);   // WPF :72: no consent, the box reads off

            box.IsChecked = true;
            var dialog = Assert.Single(host.OwnedWindows.OfType<MicConsentDialog>());
            dialog.FindControl<Button>("BtnCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
            Assert.False(box.IsChecked);   // declined: the box goes back off
            Assert.False(s.MicConsentGiven);
            Assert.Equal(savedOn, s.LockCardVoiceMode);   // and nothing is written
        }
        finally
        {
            foreach (var w in host?.OwnedWindows.ToList() ?? new()) w.Close();
            host?.Close();
            (s.LockCardVoiceMode, s.MicConsentGiven) = saved;
        }
    });
}
