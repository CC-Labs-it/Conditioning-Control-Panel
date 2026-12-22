using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;
using ConditioningControlPanel.Tests;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The section against a manager with a fake GPU and no network, or against a made-up snapshot.</summary>
public sealed class LocalAiSectionTests : IDisposable
{
    private static readonly GpuInfo Card = new(GpuVendor.Nvidia, "GeForce RTX 4080", 16376, 14800, false, false);
    private static readonly LocalModelBuild Small = Build("castor-e4b-gguf"), Other = Build("nyx-rp-9b-gguf"), Big = Build("dark-thoughts-v2-31b-exl3");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-local-ai-" + Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings = new() { AiChatEnabled = true };
    private readonly FakePc _pc = new();
    private readonly LocalAiManager _manager;

    public LocalAiSectionTests()
    {
        var http = new HttpClient(new NoNet());
        _manager = new([new FakeEngine()], LocalModelCatalog.Models, _pc, new EngineSupervisor(new NoHost(), http), http, () => _settings, () => { },
            _dir, () => false) { PollInterval = TimeSpan.FromMilliseconds(20) };
    }

    public void Dispose()
    {
        _manager.CloseAsync().Wait(TimeSpan.FromSeconds(5));
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static LocalModelBuild Build(string id) => LocalModelCatalog.Models.SelectMany(m => m.Builds).Single(b => b.Id == id);

    /// <summary>The recommended model, installed and stopped, on a card with room. Each state changes what it needs.</summary>
    private static LocalAiSnapshot Base(LocalModelBuild? selected = null, IReadOnlyList<LocalEngineKind>? engines = null, int budget = 13776)
    {
        var pick = LocalModelPicker.Pick(LocalModelCatalog.Models, engines ?? [LocalEngineKind.LlamaCpp], budget, 32768);
        var chosen = pick.Options.FirstOrDefault(o => o.Build == selected) ?? pick.Recommended;
        return new(new HardwareReport(HostOs.Linux, [Card], 64000, 32000), pick.Options, pick.Recommended, chosen, true, 32768, 1024,
            chosen == null ? null : new(chosen.Vram.Mib, true, budget - chosen.Vram.Mib, false), new(EngineState.Stopped), null, null, false, IsProvider: true);
    }

    private static LocalAiSnapshot Failed(DownloadFailure why) => Base() with
    { SelectedInstalled = false, Download = new(Small.Id, new(1_000_000_000, 5_400_000_000), false, new DownloadException(why, "")) };

    // state: snapshot, title key, button key (null: no button)
    private static readonly Dictionary<string, (LocalAiSnapshot Now, string Title, string? Button)> States = new()
    {
        ["checking"] = (Base() with { Hardware = null }, "local_ai_checking", null),
        ["no-card"] = (Base(engines: []) with { Hardware = new(HostOs.Linux, [], null, null), Selected = null, Vram = null }, "local_ai_no_card", null),
        ["full"] = (Base(budget: 2000), "local_ai_full", null),
        ["pick"] = (Base() with { Hardware = new(HostOs.Linux, [Card with { FreeVramMib = null, TotalVramMib = null }], null, null), Selected = null, Recommended = null, Vram = null }, "local_ai_pick", null),
        ["no-fit"] = (Base(Other, budget: 5000) with { SelectedInstalled = false }, "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["missing"] = (Base() with { SelectedInstalled = false }, "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["no-engine"] = (Base(Big) with { SelectedInstalled = false }, "local_ai_no_engine", null),
        ["engine-download"] = (Base() with { SelectedInstalled = false, Download = new(Small.Id, new(30_000_000, 5_400_000_000), true, IsEngine: true) }, "local_ai_getting_engine", "btn_cancel"),
        ["downloading"] = (Base() with { SelectedInstalled = false, Download = new(Small.Id, new(2_100_000_000, 5_400_000_000), true) }, "local_ai_getting_fmt", "btn_cancel"),
        ["disk"] = (Failed(DownloadFailure.DiskFull), "local_ai_disk", "btn_try_again"),
        ["offline"] = (Failed(DownloadFailure.Network), "local_ai_offline", "btn_try_again"),
        ["damaged"] = (Failed(DownloadFailure.Mismatch), "local_ai_damaged", "btn_try_again"),
        ["failed"] = (Failed(DownloadFailure.NotFound), "local_ai_failed", "btn_try_again"),
        ["ready"] = (Base(), "local_ai_ready_fmt", "btn_start"),
        ["loading"] = (Base() with { Engine = new(EngineState.Starting) }, "local_ai_loading_fmt", "btn_stop"),
        ["running"] = (Base() with { Engine = new(EngineState.Ready), TokensPerSecond = 41.6 }, "local_ai_running_fmt", "btn_stop"),
        ["restarting"] = (Base() with { Engine = new(EngineState.Restarting) }, "local_ai_restarting", "btn_stop"),
        ["broken"] = (Base() with { Engine = new(EngineState.Broken, EngineFault.Crashed) }, "local_ai_broken", "btn_try_again"),
        ["panic"] = (Base() with { Panicked = true }, "local_ai_panic", "btn_start"),
        ["panic-missing"] = (Base() with { Panicked = true, SelectedInstalled = false }, "local_ai_panic", "local_ai_btn_download_fmt"),
        ["panic-stuck"] = (Base() with { Panicked = true, Engine = new(EngineState.Broken, EngineFault.CouldNotStop) }, "local_ai_broken", "btn_try_again"),
        ["in-use"] = (Base() with { InUseElsewhere = true }, "local_ai_in_use", "btn_try_again"),
    };

    public static TheoryData<string> StateNames => new(States.Keys);

    private static Task OnUi(Func<Task> test) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(ConditioningControlPanel.Avalonia.Platform.AppFonts.Options()).ConfigureFonts(ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        await test();
    });

    private static Window Show(Control section)
    {
        var window = new Window { Width = 820, Height = 820, Content = new ScrollViewer { Content = section } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Get<T>(LocalAiSection section, string name) where T : Control => section.FindControl<T>(name)!;
    private static string Text(LocalAiSection section, string name) => Get<TextBlock>(section, name).Text ?? "";
    private static string? ButtonText(LocalAiSection section) => (Get<Button>(section, "MainButton").Content as TextBlock)?.Text;
    private static bool Matches(string key, string? text) => text != null && text.Contains(Loc.Get(key).Replace("{0}", "").Trim());

    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!done()) { await Task.Delay(5, limit.Token); Dispatcher.UIThread.RunJobs(); }
    }

    [Theory, MemberData(nameof(StateNames))]
    public Task EveryStateSaysWhatIsGoingOnAndOffersOneStep(string name) => OnUi(() =>
    {
        var (now, title, button) = States[name];
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            Assert.True(Matches(title, Text(section, "StatusTitle")), Text(section, "StatusTitle"));
            Assert.Equal(button != null, Get<Button>(section, "MainButton").IsVisible);
            if (button != null)
            {
                Assert.True(Matches(button, ButtonText(section)), ButtonText(section));
                Assert.Equal(ButtonText(section), AutomationProperties.GetName(Get<Button>(section, "MainButton")));
            }
            Assert.Equal(name == "running", Get<TextBlock>(section, "SpeedText").IsVisible);
            Assert.Equal(now.Download is { Active: true }, Get<ProgressBar>(section, "Progress").IsVisible);
            Assert.DoesNotContain(section.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("local_ai_") == true);
            Picture(window, name);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    private static void Picture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(dir, $"local-ai-{name}.png"));
        window.Width /= 1.3;   // 130% leaves less room, not only bigger letters
        Dispatcher.UIThread.RunJobs();
        using var large = new RenderTargetBitmap(new PixelSize(820, (int)(window.Height * 1.3)), new Vector(96 * 1.3, 96 * 1.3));
        large.Render(window);
        large.Save(Path.Combine(dir, $"local-ai-{name}-130.png"));
    }

    [Fact]
    public Task EveryModelShowsItsVerdictAndOnlyUsableOnesCanBePicked() => OnUi(() =>
    {
        var now = Base();
        LocalBuildVerdict[] all = Enum.GetValues<LocalBuildVerdict>();
        now = now with { Options = now.Options.Select((o, i) => o with { Verdict = all[i % all.Length] }).ToList() };
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            var (offered, others) = (Get<StackPanel>(section, "ModelList").Children, Get<StackPanel>(section, "OtherList").Children);
            var rows = now.Options.Select(o => offered.Concat(Get<StackPanel>(section, "OtherList").Children).Cast<RadioButton>()
                .Single(r => AutomationProperties.GetName(r)!.StartsWith(o.Model.Builds.Count > 1 ? $"{o.Model.Name} ({o.Build.Engine})" : o.Model.Name))).ToList();
            Assert.False(Get<Expander>(section, "Others").IsExpanded);
            Assert.Equal(Loc.GetF("local_ai_others_fmt", others.Count), Get<Expander>(section, "Others").Header);
            Assert.Equal(now.Options.Count, rows.Count);
            string[] texts = ["local_ai_fits", "local_ai_no_engine", "local_ai_context_long", "local_ai_no_fit", "local_ai_slow", "local_ai_drops"];
            for (var i = 0; i < rows.Count; i++)
            {
                Assert.Contains(Loc.Get(texts[(int)now.Options[i].Verdict]), AutomationProperties.GetName(rows[i]));
                Assert.Equal(now.Options[i].Verdict != LocalBuildVerdict.EngineNotAllowed, rows[i].IsEnabled);
                Assert.Equal(now.Options[i].Verdict == LocalBuildVerdict.Fits || now.Options[i].Build.Id == now.Selected!.Build.Id, offered.Contains(rows[i]));
                Assert.Equal(now.Options[i].Build.Id == now.Selected!.Build.Id, rows[i].IsChecked);
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheControlsDriveTheManagerAndLookingAtAModelDoesNotChooseIt() => OnUi(async () =>
    {
        _settings.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        var section = new LocalAiSection(_manager);
        var window = Show(section);
        try
        {
            await Until(() => Get<StackPanel>(section, "ModelList").Children.Count > 0);
            Assert.Equal(16384, Get<Slider>(section, "ContextSlider").Value);
            Get<Slider>(section, "ContextSlider").Value = 65536;
            Get<Slider>(section, "ReserveSlider").Value = 2048;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((65536, 2048), (_settings.CompanionPrompt.LocalAiContext, _settings.CompanionPrompt.LocalAiReserveMib));
            // 4413 at 64k and 3599 at 16k, both measured.
            Assert.Equal(("4.3 GB (" + Loc.Get("local_ai_measured") + ")", "0.8 GB"), (Text(section, "NeedsText"), Text(section, "ExtraText")));

            var rows = Get<StackPanel>(section, "ModelList").Children.Cast<RadioButton>();
            rows.Single(r => AutomationProperties.GetName(r)!.StartsWith("Nyx")).IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Nyx", Text(section, "StatusTitle"));
            Assert.Null(_settings.CompanionPrompt.LocalAiBuild);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task StartMakesLocalTheProviderAndADoubleClickDoesNotStopItAgain() => OnUi(() =>
    {
        _settings.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        var (changed, now) = (0, Base());
        var section = new LocalAiSection(_manager) { Read = _ => now };
        section.ProviderChanged += () => changed++;
        var window = Show(section);
        try
        {
            void Click() { Get<Button>(section, "MainButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
            now = now with { Engine = new(EngineState.Starting) };
            Click();
            Assert.Equal(Loc.Get("btn_stop"), ButtonText(section));
            Click();
            Assert.Equal((AiProviderType.Local, true, 1), (_settings.CompanionPrompt.AiProvider, _settings.CompanionPrompt.LocalAiEnabled, changed));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AfterACancelTheButtonWaitsUntilTheDownloadIsReallyOver() => OnUi(async () =>
    {
        var now = States["downloading"].Now;
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            var button = Get<Button>(section, "MainButton");
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(button.IsEnabled);

            now = now with { Download = now.Download! with { Active = false } };
            _manager.SetReserve(1024);   // raises Changed
            await Until(() => button.IsEnabled);
            Assert.True(Matches("local_ai_btn_download_fmt", ButtonText(section)));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task APanicShowsAtOnceAndPollingStopsWithThePage() => OnUi(async () =>
    {
        var section = new LocalAiSection(_manager);
        var page = new Panel { Children = { section } };
        var window = Show(page);
        try
        {
            await Until(() => _pc.Reads > 2);
            _manager.Panic();
            await Until(() => Text(section, "StatusTitle") == Loc.Get("local_ai_panic"));

            page.IsVisible = false;   // the page hides, not the section itself
            await Task.Delay(100);
            var reads = _pc.Reads;
            await Task.Delay(200);
            Assert.Equal(reads, _pc.Reads);

            page.IsVisible = true;
            await Until(() => _pc.Reads > reads);
        }
        finally { window.Close(); }

        // Window.Close() does not fire DetachedFromVisualTree in Avalonia 12: TopLevel.Closed must stop polling too.
        await Task.Delay(100);
        var afterClose = _pc.Reads;
        await Task.Delay(200);
        Assert.Equal(afterClose, _pc.Reads);
    });

    [Fact]
    public Task BrokenEngineSurfacesFaultExitCodeAndOutputTail() => OnUi(() =>
    {
        var now = Base() with { Engine = new(EngineState.Broken, EngineFault.ExitedEarly, 1, ["init ok", "CUDA out of memory"]) };
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            var detail = Text(section, "StatusDetail");
            Assert.Contains("ExitedEarly", detail);
            Assert.Contains("exit 1", detail);
            Assert.Contains("CUDA out of memory", detail);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ShortContextModelClampsSliderMinimumBeforeMaximum() => OnUi(() =>
    {
        var shortModel = new LocalModel("s8k", "Short 8k", 8192,
            [new("s8k-b", LocalEngineKind.LlamaCpp, "r/s", new string('a', 40), [new(4096, 2000, true), new(8192, 2500, true)], [new("m.gguf", 100)])]);
        var opt = new LocalBuildOption(shortModel, shortModel.Builds[0], LocalBuildVerdict.Fits, new(8192, 2500, true));
        var now = Base() with { Options = [opt], Recommended = opt, Selected = opt, Context = 8192, Vram = new(2500, false, 10000, false) };
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            Assert.Equal((8192, 8192), (Get<Slider>(section, "ContextSlider").Minimum, Get<Slider>(section, "ContextSlider").Maximum));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void EveryTextExistsInAllTenLanguagesWithTheSameArguments()
    {
        var files = Directory.GetFiles(Path.Combine(SourceRoots.RepoRoot, "CCP.Core", "Localization", "Languages"), "*.json");
        Assert.Equal(10, files.Length);
        var english = JObject.Parse(File.ReadAllText(files.Single(f => f.EndsWith("en.json"))));
        var keys = english.Properties().Where(p => p.Name.StartsWith("local_ai_")).ToList();
        Assert.True(keys.Count > 50);
        foreach (var file in files)
        {
            var json = JObject.Parse(File.ReadAllText(file));
            foreach (var key in keys)
            {
                var text = (string?)json[key.Name];
                Assert.False(string.IsNullOrWhiteSpace(text), $"{file}: {key.Name}");
                Assert.DoesNotContain(text!, c => c is '\u2013' or '\u2014' or '!');
                for (var i = 0; i < 4; i++) Assert.Equal(((string)key.Value!).Contains($"{{{i}}}"), text!.Contains($"{{{i}}}"));
            }
        }
    }

    private sealed class FakePc : IHardwareProbe
    {
        public volatile int Reads;
        public Task<HardwareReport> ReadAsync()
        {
            Interlocked.Increment(ref Reads);
            return Task.FromResult(new HardwareReport(HostOs.Linux, [Card], 64000, 32000));
        }
    }

    private sealed class FakeEngine : ILocalEngine
    {
        public LocalEngineKind Kind => LocalEngineKind.LlamaCpp;
        public IReadOnlyList<DownloadFile> PackagesFor(HardwareReport pc) => [];
        public long UnpackedBytes(HardwareReport pc) => 0;
        public bool IsInstalled(HardwareReport pc) => true;
        public Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib) => throw new NotSupportedException();
    }

    private sealed class NoHost : IEngineProcessHost
    {
        public IEngineProcess Start(EngineLaunch launch) => throw new NotSupportedException();
    }

    private sealed class NoNet : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new NotSupportedException();
    }
}
