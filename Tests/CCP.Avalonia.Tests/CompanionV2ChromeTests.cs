using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j8: the companion chrome WPF 7.4.5 changes under Companion V2 (always on in release).
/// Memory diary: WPF MemoryDiaryView.xaml.cs:30-37. Proof stills go to C:/Projects/ccp-p9-proof/j8/.
/// </summary>
public sealed class CompanionV2ChromeTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/j8";

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void Save(Window w, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        var size = new PixelSize((int)Math.Ceiling(w.Bounds.Width), (int)Math.Ceiling(w.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(w);
        rtb.Save(Path.Combine(ProofDir, name));
    }

    [Fact]
    public Task The_memory_diary_drops_the_train_tag_and_hint_and_asks_the_v2_wipe_question() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var diary = new MemoryDiaryView();
        var w = new Window { Width = 1100, Height = 900, Content = diary };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(ConditioningControlPanel.Services.Companion.CompanionExperience.IsV2Enabled);
            Assert.False(diary.FindControl<Border>("TrainTag")!.IsVisible);
            Assert.False(diary.FindControl<TextBlock>("DiaryHint")!.IsVisible);
            Assert.Equal(Loc.Get("companion_v2_memory_confirm"), diary.FindControl<TextBlock>("ForgetQuestion")!.Text);
            Assert.Equal(Loc.Get("companion_v2_clear"), diary.FindControl<TextBlock>("ForgetYes")!.Text);
            Assert.Equal(Loc.Get("companion_v2_cancel"), diary.FindControl<TextBlock>("ForgetNo")!.Text);
            Assert.Equal("Clear saved facts and this conversation? App progress can appear again.", Loc.Get("companion_v2_memory_confirm"));

            if (diary.ForgetConfirm.ArmCommand.CanExecute(null)) diary.ForgetConfirm.ArmCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Save(w, "3-memory-diary-v2.png");
        }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_engine_room_hides_the_cloud_daily_limit_and_names_an_unreachable_custom_provider() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        // WPF EngineRoomDrawer.xaml.cs:15-16: only the cloud row's daily-limit button goes; the local row keeps its own.
        var drawer = new EngineRoomDrawer();
        Assert.False(drawer.FindControl<Button>("CloudDailyLimit")!.IsVisible);

        // WPF MainWindow.Patreon.cs:427-442.
        var vm = EngineRoomVm.CreatePreview(drawer, "Collapsed");
        vm.Provider = ConditioningControlPanel.Views.Controls.Companion.CompanionProviderMode.Custom;
        vm.ApplyStatus(available: false, remaining: -1);
        Assert.Equal(Loc.Get("label_ai_custom_error"), vm.StatusLine);
        Assert.False(vm.IsHealthy);
        vm.Provider = ConditioningControlPanel.Views.Controls.Companion.CompanionProviderMode.LocalOllama;
        vm.ApplyStatus(available: false, remaining: -1);
        Assert.Equal(Loc.Get("label_ai_initializing"), vm.StatusLine);
        vm.Provider = ConditioningControlPanel.Views.Controls.Companion.CompanionProviderMode.Custom;
        vm.ApplyStatus(available: true, remaining: 12);
        Assert.Equal(Loc.GetF("companion_engine_status_ready_fmt", 12), vm.StatusLine);
        return Task.CompletedTask;
    });
}
