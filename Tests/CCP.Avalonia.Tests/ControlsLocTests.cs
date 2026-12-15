using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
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
        global::ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel rl => rl.Text ?? "",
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
        Assert.Equal(Loc.Get("setting_speed"), ((Grid)c.FindControl<Slider>("SliderSpeed")!.Parent!).Children.OfType<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel>().First().Text);
        var triggerRow = (Grid)c.FindControl<CheckBox>("ChkTriggers")!.Parent!;
        Assert.Equal(Loc.Get("tooltip_trigger_bubbles"), ToolTip.GetTip(triggerRow));
        Assert.Equal(Loc.Get("setting_trigger_bubbles"), triggerRow.Children.OfType<StackPanel>().First().Children.OfType<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel>().First().Text);
        Assert.StartsWith("Vorsicht,", c.FindControl<TextBlock>("TxtTriggerEggHint")!.Text);
        Assert.Equal(Loc.Get("label_pink_filter_2"), ContentText(c.FindControl<CheckBox>("ChkTypePink")!));
        Assert.Equal(Loc.Get("label_spiral"), ContentText(c.FindControl<CheckBox>("ChkTypeSpiral")!));
        SwitchLang("ru");
        foreach (var (name, key) in new[] { ("ChkTypeFlash", "label_flash"), ("ChkTypeSubliminal", "label_allow_subliminal"),
            ("ChkTypePink", "label_pink_filter_2"), ("ChkTypeSpiral", "label_spiral"),
            ("ChkTypeGlitch", "option_flash_exit_glitch"), ("ChkTypeVideo", "setting_video") })
        {
            var box = c.FindControl<CheckBox>(name)!;
            Assert.IsType<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel>(box.Content);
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
            try
            {
                SwitchLang("de"); Assert.Equal(Loc.Get("lockcard_voice_hint_off"), c.FindControl<TextBlock>("TxtVoiceHint")!.Text);
                Assert.Equal(LocText("setting_lockcard_solve_by_voice"), ((Grid)c.FindControl<CheckBox>("ChkVoiceMode")!.Parent!).Children.OfType<ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel>().First().Text);
            }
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
                Assert.Equal(LocText("label_mind_wipe_custom_audio"), ((Grid)txt.Parent!).Children.OfType<TextBlock>().First().Text);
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
                var refresh = c.FindControl<Button>("BtnRefreshSpirals")!;
                Assert.Equal(LocText("label_spiral_library"), ((Grid)refresh.Parent!).Children.OfType<TextBlock>().First().Text);
                Assert.Equal(Loc.Get("btn_refresh"), ContentText(refresh));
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
        Assert.Equal(LocText("btn_subliminal_messages"), ContentText(c.FindControl<Button>("BtnManageMessages")!));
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
                Assert.Equal(Loc.Get("chaster_switch_off"), c.FindControl<ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtVideoMinDur")!.Text);
                Assert.Equal(Loc.Get("chaster_switch_off"), c.FindControl<ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtVideoMaxDur")!.Text);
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

    private static string LocText(string key) { var v = Loc.Get(key); Assert.NotEqual(key, v); return v; }
    private static void Press(Control c, string name) { c.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
    private static IStorageFile FakeFile(string path) { var f = DispatchProxy.Create<IStorageFile, NewEnhancementSourceTests.ItemProxy>(); ((NewEnhancementSourceTests.ItemProxy)(object)f).PathValue = new Uri(path); return f; }
    private static void AssertMsg(Window host, string? titleKey, string closeBtn, string? okKey = null, string? cancelKey = null)
    {
        var d = Assert.Single(host.OwnedWindows.OfType<MessageDialog>());
        if (titleKey != null) Assert.Equal(Loc.Get(titleKey), d.Title);
        if (okKey != null) Assert.Equal(Loc.Get(okKey), ContentText(d.FindControl<Button>("BtnOk")!));
        if (cancelKey != null) Assert.Equal(Loc.Get(cancelKey), ContentText(d.FindControl<Button>("BtnCancel")!));
        Click(d, closeBtn); Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task FlyoutWindowsAndWebHost_FollowLanguage() => WithHost(() => new StackPanel { Children = { new InboxFlyout(), new WebHost() } }, panel =>
    {
        var (inbox, web, recap, popup) = ((InboxFlyout)panel.Children[0], (WebHost)panel.Children[1], new SeasonRecapWindow(), new FeaturePopupWindow());
        recap.Show(); popup.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            SwitchLang("de");
            Assert.Equal(Loc.Get("inbox_title"), inbox.FindControl<TextBlock>("TxtInboxTitle")!.Text);
            Assert.Equal(Loc.Get("inbox_empty"), inbox.FindControl<TextBlock>("TxtInboxEmpty")!.Text);
            Assert.Equal(Loc.Get("recap_btn_view"), recap.Title);
            var close = popup.FindControl<Button>("BtnClose")!;
            Assert.Equal(LocText("btn_close_esc"), ToolTip.GetTip(close)); Assert.Equal(LocText("btn_close_esc"), AutomationProperties.GetName(close));
            Assert.Equal(LocText("webhost_unavailable_title"), web.FindControl<Border>("Fallback")!.GetVisualDescendants().OfType<TextBlock>().First().Text);
            Assert.Equal(LocText("webhost_copy_command"), ContentText(web.FindControl<Button>("BtnCopyCommand")!));
            var noEng = LocText("webhost_unavailable_no_engine");
            if (WebHost.UnavailableReason == WebHost.NoEngineReason && !web.FindControl<Button>("BtnCopyCommand")!.IsVisible) Assert.Equal(noEng, web.FindControl<TextBlock>("TxtReason")!.Text);
        }
        finally { recap.Close(); popup.Close(); }
    });

    /// <summary>Runs <paramref name="body"/> against a private settings file, never the shared settings.json.</summary>
    private static async Task WithPrivateSettings(Func<Task> body)
    {
        var prev = CoreSettings.ServiceProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-controls-loc-").FullName;
        var service = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        try { await body(); }
        finally
        {
            SettingsService.DisarmAllPendingSaves();
            CoreSettings.ServiceProvider = prev;
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public Task DevicesDataAndUpdatesSettings_FollowLanguage() => WithPrivateSettings(async () =>
    {
        var prev = (CoreSpeech.EnumerateInputDevicesProvider, CoreWebcam.IsAvailableProvider);
        (CoreSpeech.EnumerateInputDevicesProvider, CoreWebcam.IsAvailableProvider) = (() => Array.Empty<SpeechInputDevice>(), () => true);
        var tmp = Path.Combine(Path.GetTempPath(), $"ccp_loc_{Guid.NewGuid():N}.ccpphrases.json");
        try
        {
            new PhraseBackupService().Export(CoreSettings.Current, tmp);
            var proxy = DispatchProxy.Create<IStorageProvider, BackupPickerProxy>(); var state = (BackupPickerProxy)(object)proxy;
            // The export target sits under a file, so the export fails on every OS (a missing folder would be created).
            (state.SaveFile, state.OpenFile) = (FakeFile(Path.Combine(tmp, "bad.ccpphrases.json")), FakeFile(tmp));
            await WithHostAsync(() => new StackPanel { Children = { new DevicesSettingsSection(), new DataSettingsSection(), new UpdatesSettingsSection() } }, async (panel, host) =>
            {
                using var scope = NewEnhancementSourceTests.BindStorageProvider(new NewEnhancementSourceTests.Factory(proxy));
                var (dev, data, upd) = ((DevicesSettingsSection)panel.Children[0], (DataSettingsSection)panel.Children[1], (UpdatesSettingsSection)panel.Children[2]);
                SwitchLang("de");
                var mic = dev.FindControl<ComboBox>("CmbMicDevice")!;
                Assert.Equal(Loc.Get("set2_mic_system_default"), ContentText((ComboBoxItem)mic.Items[0]!));
                CoreSpeech.EnumerateInputDevicesProvider = () => new[] { new SpeechInputDevice(-1, "System default"), new SpeechInputDevice(1, "USB Mic") };
                SwitchLang("en"); Press(dev, "BtnMicRefresh");
                await dev.MicRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
                Dispatcher.UIThread.RunJobs();
                SwitchLang("de");
                Assert.Equal(Loc.Get("set2_mic_system_default"), ContentText((ComboBoxItem)mic.Items[0]!));
                Assert.Equal("USB Mic", ContentText((ComboBoxItem)mic.Items[1]!)); Assert.Equal(-1, ((ComboBoxItem)mic.SelectedItem!).Tag);
                Press(dev, "BtnWebcamRevokeConsent"); AssertMsg(host, "blink_trainer_consent_revoke_confirm_title", "BtnCancel");
                Press(upd, "BtnViewPatchNotes"); var wn = Assert.Single(host.OwnedWindows.OfType<WhatsNewDialog>());
                Assert.Equal(Loc.Get("upgrade_notes_tour_button"), wn.FindControl<TextBlock>("TourLabel")!.Text); Click(wn, "BtnOk"); Dispatcher.UIThread.RunJobs();
                Press(data, "BtnExportPhrases"); Assert.Equal("Phrase backup (*.ccpphrases.json)", state.SaveOpts!.FileTypeChoices![0].Name) /* WPF MainWindow.PresetIO.cs:71, an English literal in every language */;
                AssertMsg(host, "title_export_failed", "BtnOk");
                Press(data, "BtnImportPhrases"); Assert.Equal("Phrase backup (*.ccpphrases.json)", state.OpenOpts!.FileTypeFilter![0].Name) /* WPF MainWindow.PresetIO.cs:102 */;
                AssertMsg(host, null, "BtnCancel", "btn_import", "btn_cancel");
            });
        }
        finally { (CoreSpeech.EnumerateInputDevicesProvider, CoreWebcam.IsAvailableProvider) = prev; if (File.Exists(tmp)) File.Delete(tmp); }
    });

    [Fact]
    public Task WorkshopCellsAndPhrasePresets_FollowLanguage() => WithPrivateSettings(async () =>
    {
        var s = CoreSettings.Current;
        var prevMode = CoreMods.ModeDisplayNameProvider;
        (s.AwarenessCooldownMaxSeconds, s.CurrentPhrasePresetId, CoreMods.ModeDisplayNameProvider) = (0, null, () => null); s.PhrasePresets.Clear();
        try
        {
            await WithHostAsync(() => { var acc = new WorkshopAccordion(); ((WorkshopRuntimeVm)acc.DataContext!).IsExpanded = true; return new StackPanel { Children = { new WorkshopAwarenessCell(), new WorkshopLibraryCell(), acc } }; }, (panel, host) =>
            {
                var (aware, lib, acc) = ((WorkshopAwarenessCell)panel.Children[0], (WorkshopLibraryCell)panel.Children[1], (WorkshopAccordion)panel.Children[2]);
                var triggers = ((WorkshopRuntimeVm)acc.DataContext!).Parts.Triggers;
                SwitchLang("de");
                Assert.Equal(Loc.Get("label_cooldown_off"), aware.FindControl<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtAwarenessCooldownMax")!.Text);
                Assert.Equal(Loc.Get("btn_click_to_reveal"), aware.FindControl<TextBlock>("TxtPrivacySpoiler")!.Text);
                Assert.Equal(Loc.Get("modpicker_name_ccp_default"), lib.FindControl<TextBlock>("TxtHypnotubeModeLabel")!.Text);
                Press(triggers, "BtnSavePhrasePreset"); var saveDlg = Assert.Single(host.OwnedWindows);
                Assert.Equal(new[] { Loc.Get("btn_save"), Loc.Get("btn_cancel") }, saveDlg.GetVisualDescendants().OfType<Button>().Select(ContentText).ToArray());
                saveDlg.Close(); Dispatcher.UIThread.RunJobs();
                Press(triggers, "BtnDeletePhrasePreset"); AssertMsg(host, "title_no_preset_selected", "BtnOk");
                var p = new PhrasePreset { Name = "Demo" }; s.PhrasePresets.Add(p); s.CurrentPhrasePresetId = p.Id; acc.RefreshPhrasePresets();
                Press(triggers, "BtnDeletePhrasePreset"); AssertMsg(host, "title_delete_preset", "BtnCancel", "btn_yes", "btn_no");
                return Task.CompletedTask;
            });
        }
        finally { CoreMods.ModeDisplayNameProvider = prevMode; }
    });

    public class BackupPickerProxy : DispatchProxy
    {
        internal IStorageFile SaveFile = null!, OpenFile = null!; internal FilePickerSaveOptions? SaveOpts; internal FilePickerOpenOptions? OpenOpts;
        protected override object? Invoke(MethodInfo? m, object?[]? a) => m?.Name switch
        {
            "SaveFilePickerAsync" => Task.FromResult<IStorageFile?>((SaveOpts = (FilePickerSaveOptions)a![0]!) != null ? SaveFile : null),
            "OpenFilePickerAsync" => Task.FromResult<IReadOnlyList<IStorageFile>>((OpenOpts = (FilePickerOpenOptions)a![0]!) != null ? new[] { OpenFile } : Array.Empty<IStorageFile>()),
            "get_CanOpen" or "get_CanSave" => true, "Dispose" => null, _ => throw new NotSupportedException(m?.Name),
        };
    }

    private sealed class StubVideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }
}
