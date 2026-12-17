using System;
using System.Collections.Generic;
using System.IO;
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
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class ShellSettingsWiringTests
{
    [Theory]
    [InlineData(MotionLevel.Full)]
    [InlineData(MotionLevel.Off)]
    public Task SaveDrawsTheTickAndRippleUnlessMotionIsOff(MotionLevel level) => Run(async (shell, service) =>
    {
        service.Current.MotionLevel = level;
        var tick = shell.Named<global::Avalonia.Controls.Shapes.Path>("SaveTick")!;
        var ripple = shell.Named<Border>("SaveRipple")!;
        Click(shell.Named<Button>("BtnSaveAll")!);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        if (level == MotionLevel.Off)
        {
            Assert.Equal(0, tick.Opacity);
            Assert.Equal(0, ripple.Opacity);
        }
        else
        {
            Assert.True(tick.Opacity > 0.5, $"tick opacity {tick.Opacity}");
            // The ripple fades 0.75 -> 0 in 520ms of wall clock; a slow runner reads it late (0.097 seen
            // in rgate 39872884951), so only "it started" is stable. Off stays exactly 0.
            Assert.True(ripple.Opacity > 0, $"ripple opacity {ripple.Opacity}");
        }
        (await Dialog<MessageDialog>(shell)).Close();
    });

    // WPF EmiTourNarrator.cs:133-136 and MainWindow.Settings.cs:570-577.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HelpTourSummonsOnlyEnabledEmiAndDetachesOnClose(bool enabled) => Run(async (shell, service) =>
    {
        var desk = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance;
        desk.Window?.ShutDown();
        service.Current.EmiDeskEnabled = enabled;
        service.Current.EmiDeskMuteAvatar = false;
        try
        {
            Click(shell.Named<Button>("BtnMainHelp")!);
            Click(shell.Named<Button>("BtnTutorialGettingStarted")!);
            Assert.True(CoreTutorial.IsActive);
            Assert.NotNull(EmiTourPresence.Active);
            Assert.Equal(enabled, desk.IsOut);
            if (enabled) Assert.True(desk.Window!.IsVisible);
            PanicSurfaces.All.Single(s => s.Id == "tour").Stop(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(EmiTourPresence.Active);
            Assert.False(CoreTutorial.IsActive);
        }
        finally { desk.Window?.ShutDown(); }
        await Task.CompletedTask;
    });

    // WPF EmiTourNarrator.cs:134-139, MainWindow.Settings.cs:572-573.
    [Theory]
    [InlineData("continue")]
    [InlineData("panic")]
    [InlineData("close")]
    public Task MuteQuestionFinishesBeforeFirstCardAndOverlay(string ending) => Run(async (shell, service) =>
    {
        var desk = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance;
        var oldAsk = desk.AskMute;
        var answer = new TaskCompletionSource<ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiMuteChoice>();
        int asked = 0, started = 0, activated = 0;
        EventHandler onStarted = (_, _) => started++;
        EventHandler<ConditioningControlPanel.Avalonia.Tours.TutorialStep> onStep = (_, _) => activated++;
        TutorialHead.Service.TutorialStarted += onStarted;
        TutorialHead.Service.StepChanged += onStep;
        desk.Window?.ShutDown();
        desk.ResetMutePrompt();
        desk.AskMute = () => { asked++; return answer.Task; };
        service.Current.EmiDeskEnabled = true;
        service.Current.EmiDeskMuteAvatar = true;
        service.Current.EmiDeskMuteDontAsk = false;
        service.Current.AiChatEnabled = true;
        try
        {
            Click(shell.Named<Button>("BtnMainHelp")!);
            Click(shell.Named<Button>("BtnTutorialGettingStarted")!);
            Assert.Equal(1, asked);
            Assert.Equal(1, started);
            Assert.Equal(0, activated);
            Assert.Null(TutorialHead.ShellOverlay);
            Assert.False(TutorialHead.ShellStartup.IsCompleted);
            Assert.False(desk.Window!.IsVisible);
            TutorialHead.StartOnShell(TutorialType.FullTour);
            Assert.Equal(1, started); // no second startup behind the pending question
            if (ending == "panic") TutorialHead.OnPanic();
            if (ending == "close") shell.Close();
            answer.SetResult(ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiMuteChoice.Keep);
            await TutorialHead.ShellStartup;
            Dispatcher.UIThread.RunJobs();
            if (ending == "continue")
            {
                Assert.True(desk.Window.IsVisible);
                Assert.Equal(1, activated);
                Assert.NotNull(TutorialHead.ShellOverlay);
                TutorialHead.OnPanic();
            }
            else
            {
                Assert.Equal(0, activated);
                Assert.Null(TutorialHead.ShellOverlay);
                Assert.False(CoreTutorial.IsActive);
            }
            Assert.Null(EmiTourPresence.Active);
        }
        finally
        {
            answer.TrySetResult(ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiMuteChoice.Keep);
            await TutorialHead.ShellStartup;
            TutorialHead.OnPanic();
            TutorialHead.Service.TutorialStarted -= onStarted;
            TutorialHead.Service.StepChanged -= onStep;
            desk.AskMute = oldAsk;
            desk.ResetMutePrompt();
            desk.Window?.ShutDown();
        }
    });

    [Fact]
    public Task HelpRowsStartTheirTourAndPanicRestoresTheBrowser() => Run(async (shell, _) =>
    {
        var browser = shell.Named<SettingsTabView>("SettingsTab")!.BrowserContainer;
        foreach (var name in new[] { "GettingStarted", "Settings", "Presets", "Progression", "Achievements", "Companion", "Patreon", "Avatar" })
        {
            Click(shell.Named<Button>("BtnMainHelp")!);
            Assert.True(shell.Named<Control>("MainTutorialOverlay")!.IsVisible);
            Assert.False(browser.IsVisible);
            // WPF 7.4.5's footer is "Got it" alone: no door to the full tour on either head.
            Assert.False(shell.Named<Button>("BtnStartTutorial")!.IsVisible);
            Click(shell.Named<Button>("BtnTutorial" + name)!);
            Assert.True(CoreTutorial.IsActive);
            Assert.Equal(name, CoreTutorial.CurrentTourName);
            Assert.False(shell.Named<Control>("MainTutorialOverlay")!.IsVisible);
            Assert.False(browser.IsVisible);
            PanicSurfaces.All.Single(s => s.Id == "tour").Stop(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(CoreTutorial.IsActive);
            Assert.True(browser.IsVisible);
        }
        await Task.CompletedTask;
    });

    [Fact]
    public Task SavePersistsBeforeOfferingANewPresetAndKeepsItsSnapshot() => Run(async (shell, service) =>
    {
        service.Current.CurrentPresetName = "";
        service.Current.FlashFrequency = 42;
        Click(shell.Named<Button>("BtnSaveAll")!);
        var offer = await Dialog<MessageDialog>(shell);
        Assert.Equal(Loc.Get("title_settings_saved"), offer.Title);
        Assert.True(service.HasPendingSave); // saved before the offer, not after it
        Click(offer.FindControl<Button>("BtnOk")!);
        var input = await Dialog<InputDialog>(shell);
        input.FindControl<TextBox>("TxtInput")!.Text = "Saved from shell";
        Click(input.FindControl<Button>("BtnOK")!);
        var notice = await Dialog<MessageDialog>(shell);
        Assert.Equal(Loc.Get("title_preset_saved"), notice.Title);
        var preset = Assert.Single(service.Current.UserPresets);
        Assert.Equal("Saved from shell", preset.Name);
        Assert.Equal(42, preset.FlashFrequency);
        notice.Close();
    });

    [Fact]
    public Task SaveOverwriteCancelAndSaveAsKeepPresetIdentity() => Run(async (shell, service) =>
    {
        var original = Preset.FromSettings(service.Current, "Mine", "original description");
        service.Current.UserPresets.Add(original);
        service.Current.CurrentPresetName = original.Name;
        service.Current.FlashFrequency = 17;
        Click(shell.Named<Button>("BtnSaveAll")!);
        var overwriteOffer = await Dialog<MessageDialog>(shell);
        if (Environment.GetEnvironmentVariable("CCP_SETTINGS_EVIDENCE_DIR") is { Length: > 0 } evidence)
        {
            Directory.CreateDirectory(evidence);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var frame = overwriteOffer.CaptureRenderedFrame();
            frame?.Save(Path.Combine(evidence, "SettingsPresetOffer.png"));
        }
        Click(overwriteOffer.FindControl<Button>("BtnOk")!);
        var notice = await Dialog<MessageDialog>(shell);
        var updated = Assert.Single(service.Current.UserPresets);
        Assert.Equal((original.Id, original.CreatedAt, original.Description, 17),
            (updated.Id, updated.CreatedAt, updated.Description, updated.FlashFrequency));
        notice.Close();

        service.Current.FlashFrequency = 19;
        Click(shell.Named<Button>("BtnSaveAll")!);
        Click((await Dialog<MessageDialog>(shell)).FindControl<Button>("BtnCancel")!);
        Assert.Same(updated, Assert.Single(service.Current.UserPresets));
        Assert.Equal(17, updated.FlashFrequency);

        Click(shell.Named<Button>("BtnSaveAll")!);
        Click((await Dialog<MessageDialog>(shell)).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BtnNo"));
        var input = await Dialog<InputDialog>(shell);
        input.FindControl<TextBox>("TxtInput")!.Text = "Another";
        Click(input.FindControl<Button>("BtnOK")!);
        notice = await Dialog<MessageDialog>(shell);
        Assert.Equal(2, service.Current.UserPresets.Count);
        Assert.Equal(19, service.Current.UserPresets.Single(p => p.Name == "Another").FlashFrequency);
        Assert.Equal(17, service.Current.UserPresets.Single(p => p.Name == "Mine").FlashFrequency);
        notice.Close();

        service.Current.CurrentPresetName = "";
        Click(shell.Named<Button>("BtnSaveAll")!);
        Click((await Dialog<MessageDialog>(shell)).FindControl<Button>("BtnOk")!);
        input = await Dialog<InputDialog>(shell);
        input.FindControl<TextBox>("TxtInput")!.Text = "mine";
        Click(input.FindControl<Button>("BtnOK")!);
        notice = await Dialog<MessageDialog>(shell);
        Assert.Equal(Loc.Get("title_name_taken"), notice.Title);
        Assert.Equal(2, service.Current.UserPresets.Count);
        notice.Close();
    });

    [Fact]
    public Task AwarenessGuideOpensPuppyOnlyAfterNaturalCompletion() => Run(async (shell, _) =>
    {
        void Start() { Click(shell.Named<Button>("BtnMainHelp")!); Click(shell.Named<Button>("BtnTutorialAwareness")!); }
        Start();
        Assert.Equal("Awareness", CoreTutorial.CurrentTourName);
        CoreTutorial.Skip();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.OwnedWindows.OfType<AwarenessPresetDetailDialog>());
        Start();
        Assert.True(CoreTutorial.IsActive);
        while (CoreTutorial.IsActive) CoreTutorial.Next();
        var puppy = await Dialog<AwarenessPresetDetailDialog>(shell);
        Assert.True(puppy.IsVisible);
        puppy.Close();
    });

    [Fact]
    public Task ModdingAndReportRowsOpenTheirOwnedWindows() => Run(async (shell, _) =>
    {
        Click(shell.Named<Button>("BtnMainHelp")!);
        Click(shell.Named<Button>("BtnTutorialModding")!);
        var creator = await Dialog<ModCreatorWindow>(shell);
        Assert.Equal("Modding", CoreTutorial.CurrentTourName);
        Assert.True(CoreTutorial.IsActive);
        PanicSurfaces.All.Single(s => s.Id == "tour").Stop(shell);
        Assert.False(CoreTutorial.IsActive);
        creator.Close();
        Click(shell.Named<Button>("BtnMainHelp")!);
        Click(shell.Named<Button>("BtnTutorialReportBug")!);
        var report = await Dialog<BugReportWindow>(shell);
        Assert.False(shell.Named<Control>("MainTutorialOverlay")!.IsVisible);
        report.Close();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FolderChangeOffersPacksFromBothRootsAndRespectsTheAnswer(bool move) => Run(async (shell, service) =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-settings-move-").FullName;
        var old = Path.Combine(root, "old");
        var defaults = Path.Combine(root, "default");
        var selected = Path.Combine(root, "new");
        WritePack(old, "one"); WritePack(defaults, "two");
        var oldProvider = CorePaths.EffectiveAssetsProvider;
        var oldStore = ContentPackStore.Current;
        service.Current.CustomAssetsPath = old;
        CorePaths.EffectiveAssetsProvider = () => service.Current.CustomAssetsPath;
        ContentPackStore.Current = new ContentPackStore(() => CorePaths.EffectiveAssets, () => service.Current, () => { });
        try
        {
            var apply = MainShellWindow.ApplyAssetsFolder(shell, selected, old, defaults);
            var offer = await Dialog<MessageDialog>(shell);
            Assert.Null(await MainShellWindow.ApplyAssetsFolder(shell, selected, old, defaults));
            Assert.Equal(Loc.Get("title_move_downloaded_packs"), offer.Title);
            var question = offer.FindControl<TextBlock>("TxtMessage")!.Text!;
            Assert.Contains("Pack one", question); Assert.Contains("Pack two", question);
            Click(offer.FindControl<Button>(move ? "BtnOk" : "BtnCancel")!);
            var done = await Dialog<MessageDialog>(shell);
            Assert.Equal(Loc.Get("title_assets_folder_set"), done.Title);
            Assert.Equal(selected, service.Current.CustomAssetsPath);
            Assert.True(Directory.Exists(Path.Combine(selected, "images")));
            Assert.True(Directory.Exists(Path.Combine(selected, "videos")));
            Assert.Equal(move, Directory.Exists(Path.Combine(selected, ".packs", new string('1', 32))));
            Assert.Equal(move, Directory.Exists(Path.Combine(selected, ".packs", new string('2', 32))));
            Assert.Equal(!move, Directory.Exists(Path.Combine(old, ".packs", new string('1', 32))));
            Assert.Equal(!move, Directory.Exists(Path.Combine(defaults, ".packs", new string('2', 32))));
            Assert.Equal(move ? 2 : 0, ContentPackStore.Current.GetActivePackIds().Count);
            done.Close();
            Assert.Equal(selected, await apply);
        }
        finally
        {
            CorePaths.EffectiveAssetsProvider = oldProvider;
            ContentPackStore.Current = oldStore;
            Directory.Delete(root, true);
        }
    });

    /// <summary>Lane z31 (WPF MainWindow.UiUpdates.cs:2126-2135): a drive root is refused with WPF's own words on
    /// Windows; the "your system's own / home folder" wording is the Linux reading, as the Takeover wallpaper picker.</summary>
    [Fact]
    public Task APersonalFolderIsRefusedInWpfWordsOnWindows() => Run(async (shell, service) =>
    {
        Assert.Equal("That folder is one of Windows' own - your Desktop, Documents, Pictures, " +
            "Downloads, your user folder or a whole drive." + Environment.NewLine + Environment.NewLine +
            "The app both reads and writes here, so pick or make a folder that holds nothing but your assets.",
            MainShellWindow.AssetsFolderRefusal(windows: true));
        var before = service.Current.CustomAssetsPath;
        var drive = Path.GetPathRoot(Path.GetTempPath())!;
        var apply = MainShellWindow.ApplyAssetsFolder(shell, drive, drive, drive);
        var refusal = await Dialog<MessageDialog>(shell);
        Assert.Equal("Pick a folder of your own", refusal.Title);
        Assert.Equal(MainShellWindow.AssetsFolderRefusal(OperatingSystem.IsWindows()),
            refusal.FindControl<TextBlock>("TxtMessage")!.Text);
        refusal.Close();
        Assert.Null(await apply);
        Assert.Equal(before, service.Current.CustomAssetsPath);
    });

    private static void WritePack(string root, string id)
    {
        var guid = id == "one" ? new string('1', 32) : new string('2', 32);
        var path = Path.Combine(root, ".packs", guid);
        Directory.CreateDirectory(Path.Combine(path, "content"));
        File.WriteAllBytes(Path.Combine(path, "content", "one.enc"), PackEncryptionService.Encrypt(new byte[] { 1, 2, 3 }));
        var manifest = new InstalledPackManifest { PackId = id, PackGuid = guid, PackName = "Pack " + id,
            Files = new() { new PackFileEntry { OriginalName = "one.png", FileType = "image", Extension = ".png", ObfuscatedName = "one.enc" } } };
        PackEncryptionService.SaveEncryptedManifest(Newtonsoft.Json.JsonConvert.SerializeObject(manifest), Path.Combine(path, ".manifest.enc"));
    }

    private sealed class Store : TutorialService.ITourCompletionStore
    {
        private readonly HashSet<string> _walked = new();
        public bool Has(string name) => _walked.Contains(name);
        public void Latch(string name) => _walked.Add(name);
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<T> Dialog<T>(Window shell) where T : Window
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            if (shell.OwnedWindows.OfType<T>().FirstOrDefault(w => w.IsVisible) is { } dialog) return dialog;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        throw new InvalidOperationException("Expected owned " + typeof(T).Name);
    }

    private static Task Run(Func<MainShellWindow, SettingsService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var oldSettings = CoreSettings.ServiceProvider;
        var oldShell = TutorialHeadHooks.ShellProvider;
        var oldStore = TutorialService.CompletionStore;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        service.Current.PerformanceMode = true;
        // Unrelated shell tests keep the desk away; the presence theory opts in explicitly.
        service.Current.EmiDeskEnabled = false;
        service.Current.UserPresets.Clear();
        service.Current.CurrentPresetName = "";
        TutorialService.CompletionStore = new Store();
        TutorialHead.Seed();
        TutorialHead.ResetForTests();
        var shell = new MainShellWindow();
        TutorialHeadHooks.ShellProvider = () => shell;
        try { shell.Show(); Dispatcher.UIThread.RunJobs(); await body(shell, service); }
        finally
        {
            TutorialHead.ResetForTests();
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            service.SealForReset();
            CoreSettings.ServiceProvider = oldSettings;
            TutorialHeadHooks.ShellProvider = oldShell;
            TutorialService.CompletionStore = oldStore;
        }
    });
}
