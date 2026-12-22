using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)] // flips the session provider and the panic quiet
public sealed class OllamaNoticeTests
{
    private static Task OnShell(Func<MainShellWindow, AppSettings, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (oldSettings, oldSession) = (CoreSettings.ServiceProvider, CoreSession.IsSessionRunningProvider);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.Welcomed = s.HasAcceptedAgeVerification = s.FirstRunAssetsPromptShown = true;
        s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
        s.SeenFeatureIntros.RemoveAll(k => k == OllamaNotice.Key);
        s.CompanionPrompt.AiProvider = AiProviderType.Local;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            await body(shell, s);
        }
        finally
        {
            StartupLadder.CancelModal(OllamaNotice.Key);
            CoreSession.IsSessionRunningProvider = oldSession;
            PanicAftermath.EndQuiet();
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            shell.RequestExit();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    private static void AssertAtLocalAi(MainShellWindow shell)
    {
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("companionai", shell.CurrentTab);
        var page = shell.GetLogicalDescendants().OfType<AiPage>().Single();
        var section = page.FindControl<LocalAiSection>("LocalAi")!;
        var top = section.TranslatePoint(default, page)!.Value.Y;
        Assert.InRange(top, 0, page.Bounds.Height - 1);
    }

    private static void Press(Control root, string name) =>
        root.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task AFormerOllamaUserSeesOneNoteThatLeadsToLocalAi() => OnShell(async (shell, s) =>
    {
        var before = (s.CompanionPrompt.AiModel, s.CompanionPrompt.AiOllamaHost);
        var shown = OllamaNotice.ShowAsync(shell, shell.ShowLocalAi);
        var dialog = Assert.IsType<MessageDialog>(OllamaNotice.Dialog);
        Assert.Equal(Loc.Get("ollama_notice_title"), dialog.FindControl<TextBlock>("TxtTitle")!.Text);
        Assert.False(OllamaNotice.Owed);   // spent as it opens: closing the app with it up still counts
        Picture(dialog);
        Press(dialog, "BtnOk");
        await shown;
        AssertAtLocalAi(shell);
        await OllamaNotice.ShowAsync(shell, () => Assert.Fail("shown twice"));
        Assert.Null(OllamaNotice.Dialog);
        Assert.Equal(before, (s.CompanionPrompt.AiModel, s.CompanionPrompt.AiOllamaHost));   // WPF still reads these
    });

    [Fact]
    public Task WhoeverPicksLocalLaterNeverSeesTheNote() => OnShell((shell, s) =>
    {
        s.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        OllamaNotice.Start(shell);
        // Non-Local profiles must not mutate SeenFeatureIntros or trigger a startup save.
        Assert.DoesNotContain(OllamaNotice.Key, s.SeenFeatureIntros);
        s.CompanionPrompt.AiProvider = AiProviderType.Local;
        Assert.False(OllamaNotice.Owed);
        // Picking Local through the new UI persists the key so future launches never show the notice either.
        OllamaNotice.MarkNotFormerOllama();
        Assert.Contains(OllamaNotice.Key, s.SeenFeatureIntros);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ASessionOrAPanicKeepsTheNoteForLater() => OnShell(async (shell, s) =>
    {
        CoreSession.IsSessionRunningProvider = () => true;
        await OllamaNotice.ShowAsync(shell, () => { });
        CoreSession.IsSessionRunningProvider = () => false;
        PanicAftermath.ArmQuiet();
        await OllamaNotice.ShowAsync(shell, () => { });
        PanicAftermath.EndQuiet();
        Assert.Null(OllamaNotice.Dialog);
        Assert.True(OllamaNotice.Owed);

        var shown = OllamaNotice.ShowAsync(shell, () => Assert.Fail("a panic is not a yes"));
        Assert.NotNull(OllamaNotice.Dialog);
        PanicSurfaces.All.Single(p => p.Id == "ollama-notice").Stop(null);
        await shown;
        Assert.Null(OllamaNotice.Dialog);
    });

    [Fact]
    public Task EverySetupButtonLeadsToTheLocalAiSection() => OnShell((shell, s) =>
    {
        s.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        shell.ShowTab("permissions");
        Dispatcher.UIThread.RunJobs();
        Press(shell.GetLogicalDescendants().OfType<AiPermissionsGrid>().First(), "BtnLabEffectsSetupLocal");
        AssertAtLocalAi(shell);

        shell.ShowTab("dashboard");
        ((EngineRoomVm)shell.RoomView()!.FindControl<EngineRoomDrawer>("EngineZone")!.DataContext!).SetupLocalCommand.Execute(null);
        AssertAtLocalAi(shell);
        return Task.CompletedTask;
    });

    private static void Picture(Window window)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        Dispatcher.UIThread.RunJobs();
        foreach (var (scale, name) in new[] { (1.0, "ollama-notice"), (1.3, "ollama-notice-130") })
        {
            using var image = new RenderTargetBitmap(new PixelSize((int)(window.Bounds.Width * scale), (int)(window.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
            image.Render(window);
            image.Save(Path.Combine(dir, name + ".png"));
        }
    }
}
