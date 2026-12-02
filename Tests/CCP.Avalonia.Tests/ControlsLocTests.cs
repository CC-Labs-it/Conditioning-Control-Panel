using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ControlsLocTests
{
    private static Task WithHost<T>(Func<T> create, Action<T> body) where T : Control =>
        WithHostAsync(create, (c, _) => { body(c); return Task.CompletedTask; });

    private static Task WithHostAsync<T>(Func<T> create, Func<T, Window, Task> body) where T : Control =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var loc = LocalizationManager.Instance;
            var prev = loc.CurrentLanguage;
            loc.SetLanguage("en");
            var control = create();
            var host = new Window { Content = control, Width = 800, Height = 700 };
            host.Show();
            Dispatcher.UIThread.RunJobs();
            try { await body(control, host); }
            finally
            {
                foreach (var w in host.OwnedWindows.ToArray()) w.Close();
                host.Close();
                loc.SetLanguage(prev);
                Dispatcher.UIThread.RunJobs();
            }
        });

    private static void SwitchLang(string lang) { LocalizationManager.Instance.SetLanguage(lang); Dispatcher.UIThread.RunJobs(); }
    private static void Click(Window w, string name) => w.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static string ContentText(ContentControl c) => c.Content switch
    {
        TextBlock tb => tb.Text ?? "",
        IconLabel il => il.Label.Text ?? "",
        _ => c.Content?.ToString() ?? "",
    };

    [Fact]
    public Task BouncingText_FontTooltip_FollowsLanguage() => WithHost(() => new BouncingTextFeatureControl(), c =>
    {
        SwitchLang("de");
        Assert.Equal(Loc.Get("tooltip_bouncing_font_any_installed"), ToolTip.GetTip((Control)c.FindControl<ComboBox>("CmbFont")!.Parent!));
    });

    [Fact]
    public Task BubblePop_LabelsTooltipsAndTriggerTypes_FollowLanguage() => WithHost(() => new BubblePopFeatureControl(), c =>
    {
        SwitchLang("de");
        Assert.Equal(Loc.Get("setting_speed"), ((Grid)c.FindControl<Slider>("SliderSpeed")!.Parent!).Children.OfType<TextBlock>().First().Text);
        var triggerRow = (Grid)c.FindControl<CheckBox>("ChkTriggers")!.Parent!;
        Assert.Equal(Loc.Get("tooltip_trigger_bubbles"), ToolTip.GetTip(triggerRow));
        Assert.Equal(Loc.Get("setting_trigger_bubbles"), triggerRow.Children.OfType<StackPanel>().First().Children.OfType<TextBlock>().First().Text);
        Assert.StartsWith("Vorsicht,", c.FindControl<TextBlock>("TxtTriggerEggHint")!.Text);
        Assert.Equal(Loc.Get("label_pink_filter_2"), ContentText(c.FindControl<CheckBox>("ChkTypePink")!));
        Assert.Equal(Loc.Get("label_spiral"), ContentText(c.FindControl<CheckBox>("ChkTypeSpiral")!));
        SwitchLang("ru");
        foreach (var (name, key) in new[] { ("ChkTypeFlash", "label_flash"), ("ChkTypeSubliminal", "label_allow_subliminal"),
            ("ChkTypePink", "label_pink_filter_2"), ("ChkTypeSpiral", "label_spiral"),
            ("ChkTypeGlitch", "option_flash_exit_glitch"), ("ChkTypeVideo", "setting_video") })
        {
            var box = c.FindControl<CheckBox>(name)!;
            Assert.IsType<TextBlock>(box.Content);
            Assert.Equal(Loc.Get(key), ContentText(box));
        }
    });

    [Fact]
    public Task FeatureCard_LockLabel_FollowsLanguage() => WithHost(() => new FeatureCard { IsLocked = true, LockLevel = 0 }, c =>
    {
        var label = c.FindControl<TextBlock>("TxtLockLabel")!;
        SwitchLang("de");
        Assert.Equal(Loc.Get("dialog_locked"), label.Text);
        c.LockLevel = 5;
        SwitchLang("ru");
        Assert.Equal(Loc.GetF("label_lvl_0", 5), label.Text);
    });

    [Fact]
    public Task LockCard_VoiceHint_FollowsLanguage()
    {
        var saved = CoreSettings.Current.LockCardVoiceMode;
        CoreSettings.Current.LockCardVoiceMode = false;
        return WithHost(() => new LockCardFeatureControl(), c =>
        {
            try { SwitchLang("de"); Assert.Equal(Loc.Get("lockcard_voice_hint_off"), c.FindControl<TextBlock>("TxtVoiceHint")!.Text); }
            finally { CoreSettings.Current.LockCardVoiceMode = saved; }
        });
    }
    [Fact]
    public Task MindWipe_AudioCardLabelsAndTooltip_FollowLanguage()
    {
        var saved = CoreSettings.Current.MindWipeAudioPath;
        CoreSettings.Current.MindWipeAudioPath = "";
        return WithHost(() => new MindWipeFeatureControl(), c =>
        {
            try
            {
                SwitchLang("de");
                var txt = c.FindControl<TextBlock>("TxtAudioFile")!;
                var card = txt.GetVisualAncestors().OfType<Border>().First(b => ToolTip.GetTip(b) is not null);
                Assert.Equal(Loc.Get("tooltip_mind_wipe_custom_audio"), ToolTip.GetTip(card));
                Assert.Equal(Loc.Get("label_mind_wipe_audio_default"), txt.Text);
                var reset = c.FindControl<Button>("BtnClearAudio")!;
                Assert.IsType<TextBlock>(reset.Content);
                Assert.Equal(Loc.Get("btn_reset"), ContentText(reset));
            }
            finally { CoreSettings.Current.MindWipeAudioPath = saved; }
        });
    }

    [Fact]
    public Task Spiral_RefreshDefaultCardAndPickedDialog_FollowLanguage()
    {
        var prev = (CoreSettings.Current.SpiralPath, CoreSettings.Current.SpiralEnabled);
        CoreSettings.Current.SpiralEnabled = false;
        return WithHostAsync(() => new SpiralFeatureControl(), async (c, host) =>
        {
            try
            {
                SwitchLang("de");
                Assert.Equal(Loc.Get("btn_refresh"), ContentText(c.FindControl<Button>("BtnRefreshSpirals")!));
                var def = c.FindControl<WrapPanel>("SpiralLibraryPanel")!.Children.OfType<Border>().First(b => b.Tag as string == "");
                Assert.Equal(Loc.Get("label_default"), def.GetVisualDescendants().OfType<TextBlock>().First().Text);
                var pickTask = c.SelectPickedSpiral("/tmp/demo.gif");
                await Task.Yield();
                var dlg = Assert.Single(host.OwnedWindows.OfType<MessageDialog>());
                Assert.Equal(Loc.GetF("msg_selected_0", "demo.gif"), dlg.FindControl<TextBlock>("TxtMessage")!.Text);
                Click(dlg, "BtnOk");
                await pickTask;
            }
            finally { (CoreSettings.Current.SpiralPath, CoreSettings.Current.SpiralEnabled) = prev; }
        });
    }

    [Fact]
    public Task Subliminal_FontTooltipAndAdvancedButton_FollowLanguage() => WithHost(() => new SubliminalFeatureControl(), c =>
    {
        SwitchLang("de");
        Assert.Equal(Loc.Get("tooltip_subliminal_font_any_installed"), ToolTip.GetTip((Control)c.FindControl<ComboBox>("CmbFont")!.Parent!));
        Assert.Equal(Loc.Get("label_advanced_2"), ContentText(c.FindControl<Button>("BtnAdvanced")!));
    });

    [Fact]
    public Task Video_DurationOffStrictLockAndStuckPrompt_FollowLanguage()
    {
        var s = CoreSettings.Current;
        var saved = (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds, s.StrictLockEnabled, CoreEngine.Video);
        (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds, s.StrictLockEnabled) = (0, 0, false);
        var scheduler = new MandatoryVideoScheduler(new StubVideoHost(), library: () => new[] { "/tmp/a.mp4" });
        CoreEngine.Video = scheduler;
        return WithHostAsync(() => new VideoFeatureControl(), async (c, host) =>
        {
            try
            {
                SwitchLang("de");
                Assert.Equal(Loc.Get("chaster_switch_off"), c.FindControl<TextBlock>("TxtVideoMinDur")!.Text);
                Assert.Equal(Loc.Get("chaster_switch_off"), c.FindControl<TextBlock>("TxtVideoMaxDur")!.Text);
                c.FindControl<CheckBox>("ChkStrict")!.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                var warn = Assert.Single(host.OwnedWindows.OfType<WarningDialog>());
                Assert.Contains(Loc.Get("setting_strict_lock"), warn.FindControl<IconLabel>("TxtTitle")!.Label.Text);
                Click(warn, "BtnCancel");
                Dispatcher.UIThread.RunJobs();
                Assert.True(scheduler.Trigger(strictOverride: false));
                c.FindControl<Button>("BtnTestVideo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var confirm = Assert.Single(host.OwnedWindows.OfType<MessageDialog>());
                Assert.Equal(Loc.Get("btn_yes"), ContentText(confirm.FindControl<Button>("BtnOk")!));
                Assert.Equal(Loc.Get("btn_no"), ContentText(confirm.FindControl<Button>("BtnCancel")!));
                Click(confirm, "BtnCancel");
                await c.TestVideoRun;
            }
            finally
            {
                scheduler.ForceCleanup();
                (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds, s.StrictLockEnabled, CoreEngine.Video) = saved;
            }
        });
    }

    private sealed class StubVideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }
}
