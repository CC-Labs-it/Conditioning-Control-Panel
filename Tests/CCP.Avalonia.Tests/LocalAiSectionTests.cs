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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.AIService;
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

    private readonly List<string> _dirs = [];
    private readonly List<LocalAiManager> _managers = [];
    private readonly AppSettings _settings = new() { AiChatEnabled = true };
    private readonly FakePc _pc = new();
    private readonly LocalAiManager _manager;

    public LocalAiSectionTests() => _manager = Manager(new FakeEngine());

    private LocalAiManager Manager(params FakeEngine[] engines)
    {
        var http = new HttpClient(new NoNet());
        var dir = Path.Combine(Path.GetTempPath(), "ccp-local-ai-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(dir);
        var manager = new LocalAiManager(engines, LocalModelCatalog.Models, _pc, new EngineSupervisor(new NoHost(), http), http, () => _settings, () => { },
            dir, () => false) { PollInterval = TimeSpan.FromMilliseconds(20) };
        _managers.Add(manager);
        return manager;
    }

    public void Dispose()
    {
        foreach (var manager in _managers) manager.CloseAsync().Wait(TimeSpan.FromSeconds(5));
        foreach (var dir in _dirs) if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private static LocalModelBuild Build(string id) => LocalModelCatalog.Models.SelectMany(m => m.Builds).Single(b => b.Id == id);

    /// <summary>The recommended model, installed and stopped, on a card with room. Each state changes what it needs.</summary>
    private static LocalAiSnapshot Base(LocalModelBuild? selected = null, IReadOnlyList<LocalEngineKind>? engines = null, int budget = 7000,
        string? id = null, long freeRam = 32000)
    {
        var pick = LocalModelPicker.Pick(LocalModelCatalog.Models, engines ?? [LocalEngineKind.LlamaCpp], budget, 32768, freeRamMib: freeRam);
        var chosen = pick.Options.FirstOrDefault(o => id != null ? o.Id == id : o.Build == selected) ?? pick.Recommended;
        return new(new HardwareReport(HostOs.Linux, [Card], 64000, freeRam), pick.Options, pick.Recommended, chosen, true, 32768, 1024,
            chosen == null ? null : new(chosen.Vram.Mib, true, budget - chosen.Vram.Mib, false, chosen.Vram.RamMib), new(EngineState.Stopped), null, null, false, IsProvider: true);
    }

    /// <summary>The Qwen4 offload choice for this card picked, on a PC with 32 GB of RAM.</summary>
    private static LocalAiSnapshot OnCard(int gb, int freeVram, long freeRam) =>
        Base(engines: Nvidia, budget: freeVram - 1024, id: $"qwen4-35b-unbound-exl3@{gb}", freeRam: freeRam) with
        {
            SelectedInstalled = false,
            Hardware = new(HostOs.Linux, [Card with { Name = $"GeForce RTX, {gb} GB", TotalVramMib = gb * 1024, FreeVramMib = freeVram }], 32000, freeRam),
        };

    private static LocalAiSnapshot Failed(DownloadFailure why) => Base() with
    { SelectedInstalled = false, Download = new(Small.Id, new(1_000_000_000, 5_400_000_000), false, new DownloadException(why, "")) };

    private static readonly LocalEngineKind[] Nvidia = [LocalEngineKind.ExLlamaV3, LocalEngineKind.LlamaCpp];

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
        ["unpacking"] = (Base() with { SelectedInstalled = false, Download = new(Small.Id, new(700_000_000, 5_400_000_000, Unpacking: true), true, IsEngine: true) }, "local_ai_unpacking", "btn_cancel"),
        ["downloading"] = (Base() with { SelectedInstalled = false, Download = new(Small.Id, new(2_100_000_000, 5_400_000_000), true) }, "local_ai_getting_fmt", "btn_cancel"),
        ["disk"] = (Failed(DownloadFailure.DiskFull), "local_ai_disk", "btn_try_again"),
        ["offline"] = (Failed(DownloadFailure.Network), "local_ai_offline", "btn_try_again"),
        ["damaged"] = (Failed(DownloadFailure.Mismatch), "local_ai_damaged", "btn_try_again"),
        ["failed"] = (Failed(DownloadFailure.NotFound), "local_ai_failed", "btn_try_again"),
        ["ready"] = (Base(), "local_ai_ready_fmt", "btn_start"),
        ["loading"] = (Base() with { Engine = new(EngineState.Starting) }, "local_ai_loading_fmt", "btn_stop"),
        ["running"] = (Base() with { Engine = new(EngineState.Ready), TokensPerSecond = 41.6 }, "local_ai_running_fmt", "btn_stop"),
        ["running-slow"] = (Base() with { Engine = new(EngineState.Ready), TokensPerSecond = 14.6 }, "local_ai_running_fmt", "btn_stop"),
        ["restarting"] = (Base() with { Engine = new(EngineState.Restarting) }, "local_ai_restarting", "btn_stop"),
        ["broken"] = (Base() with { Engine = new(EngineState.Broken, EngineFault.Crashed) }, "local_ai_broken", "btn_try_again"),
        ["panic"] = (Base() with { Panicked = true }, "local_ai_panic", "btn_start"),
        ["panic-missing"] = (Base() with { Panicked = true, SelectedInstalled = false }, "local_ai_panic", "local_ai_btn_download_fmt"),
        ["panic-cancelled"] = (Base() with { Panicked = true, SelectedInstalled = false, Download = new(Small.Id, new(1, 2), false) }, "local_ai_panic", "local_ai_btn_download_fmt"),
        ["panic-offline"] = (Failed(DownloadFailure.Network) with { Panicked = true }, "local_ai_offline", "btn_try_again"),
        ["panic-stuck"] = (Base() with { Panicked = true, Engine = new(EngineState.Broken, EngineFault.CouldNotStop) }, "local_ai_broken", "btn_try_again"),
        ["table-shipped"] = (Base(engines: Nvidia) with { SelectedInstalled = false }, "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["table-offload"] = (Base(engines: Nvidia, id: "qwen4-35b-unbound-exl3@12") with { SelectedInstalled = false }, "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["card-8"] = (OnCard(8, 7707, 24000), "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["card-12"] = (OnCard(12, 10760, 24000), "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["card-16"] = (OnCard(16, 14848, 24000), "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["card-8-no-ram"] = (OnCard(8, 7707, 12000), "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["in-use"] = (Base() with { InUseElsewhere = true }, "local_ai_in_use", "btn_try_again"),
        ["resetting"] = (Base() with { Reset = new(true, []), Download = new(Small.Id, new(1, 2), true) }, "local_ai_reset_busy", null),
        ["reset-left"] = (Base() with { SelectedInstalled = false, Reset = new(false, ["/home/user/.local/share/ConditioningControlPanel/engines/exllamav3-1.7.5-29d9c46a-linux.removing"]) }, "local_ai_missing_fmt", "local_ai_btn_download_fmt"),
        ["blocked"] = (Base() with { FolderBlocked = true }, "local_ai_blocked", "btn_try_again"),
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
    private static string Size(long bytes) => OllamaSetupService.FormatBytes(bytes);

    /// <summary>The whole text, with the size on a download button and the model's name in a title.</summary>
    private static string Full(string key, LocalAiSnapshot now) => !key.EndsWith("_fmt") ? Loc.Get(key)
        : Loc.GetF(key, key.Contains("btn") ? Size(now.Selected!.Build.DownloadBytes) : now.Selected!.Model.Name);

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
            Assert.Equal(Full(title, now), Text(section, "StatusTitle"));
            Assert.Equal(button != null, Get<Button>(section, "MainButton").IsVisible);
            if (button != null)
            {
                Assert.Equal(Full(button, now), ButtonText(section));
                Assert.Equal(ButtonText(section), AutomationProperties.GetName(Get<Button>(section, "MainButton")));
            }
            Assert.Equal(name.StartsWith("running"), Get<TextBlock>(section, "SpeedText").IsVisible);
            // Rounded up, 14.6 would read as "15, below the recommended 15".
            if (name.StartsWith("running")) Assert.Equal(name == "running" ? Loc.GetF("local_ai_speed_fmt", 41, 15) : Loc.GetF("local_ai_speed_slow_fmt", 14, 15), Text(section, "SpeedText"));
            if (name != "resetting" && now.Download is { Active: true, Progress: { Unpacking: false } p }) Assert.Equal(Loc.GetF("local_ai_progress_fmt", Size(p.Received), Size(p.Total)), Text(section, "StatusDetail"));
            Assert.Equal(name == "unpacking", Get<ProgressBar>(section, "Progress").IsIndeterminate);
            Assert.Equal(now.Download is { Active: true } && name != "resetting", Get<ProgressBar>(section, "Progress").IsVisible);
            Assert.Equal(name != "resetting", Get<Button>(section, "ResetButton").IsEnabled);
            Assert.Equal(name == "reset-left" ? Loc.GetF("local_ai_reset_left_fmt", now.Reset!.Left[0]) : "", Text(section, "ResetLeft"));
            Assert.DoesNotContain(section.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("local_ai_") == true);
            Picture(window, name);
            if (name.StartsWith("reset"))
            {
                window.Width = 820;
                window.Height = 1100;
                Dispatcher.UIThread.RunJobs();
                Picture(window, name + "-whole");
            }
            if (name.StartsWith("table"))
            {
                Get<Expander>(section, "Others").IsExpanded = true;
                window.Width = 820;
                window.Height = 1100;
                Dispatcher.UIThread.RunJobs();
                Picture(window, name + "-open");
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory, InlineData(true), InlineData(false)]
    public Task TheDiskSpaceCountsTheUnpackedEngineToo(bool full) => OnUi(async () =>
    {
        var manager = Manager(new FakeEngine { Installed = false, Unpacked = 3_000_000_000 });
        await manager.RefreshAsync();
        var now = full ? Failed(DownloadFailure.DiskFull) : Base() with { SelectedInstalled = false };
        var section = new LocalAiSection(manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            // 3 GB of unpacked engine next to the model. The engine's 2 GB download is gone by then.
            var needed = Size(Small.DownloadBytes + 3_000_000_000);
            Assert.Equal(full ? Loc.GetF("local_ai_disk_detail", needed) : $"{Loc.Get("local_ai_missing_detail")} {Loc.GetF("local_ai_space_fmt", needed)}", Text(section, "StatusDetail"));
            if (!full) Assert.Equal(Loc.GetF("local_ai_btn_download_fmt", Size(Small.DownloadBytes + 2_000_000_000)), ButtonText(section));
            Picture(window, full ? "disk-engine" : "space");
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(CudaProblemKind.CardTooOld, null, null)]
    [InlineData(CudaProblemKind.DriverTooOld, 580, 620)]
    [InlineData(null, null, null)]
    public Task ThePageSaysWhyCudaIsOutAndWhatToDo(CudaProblemKind? why, int? exl3, int? llama) => OnUi(async () =>
    {
        CudaProblem? Problem(int? driver) => why is { } kind ? new(kind, driver) : null;
        var manager = Manager(new FakeEngine { Kind = LocalEngineKind.ExLlamaV3, Runs = why == null, Problem = Problem(exl3) }, new FakeEngine { Problem = Problem(llama) });
        await manager.RefreshAsync();
        var section = new LocalAiSection(manager) { Read = _ => Base() };
        var window = Show(section);
        try
        {
            Assert.Equal(why switch
            {
                CudaProblemKind.CardTooOld => Loc.Get("local_ai_exl3_card") + "\n" + Loc.Get("local_ai_llama_card"),
                CudaProblemKind.DriverTooOld => Loc.GetF("local_ai_exl3_driver_fmt", 580) + "\n" + Loc.GetF("local_ai_llama_driver_fmt", 620),
                _ => "",
            }, Text(section, "CudaNote"));
            Assert.Equal(why != null, Get<TextBlock>(section, "CudaNote").IsVisible);
            Picture(window, "cuda-" + why);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(CudaProblemKind.DriverTooOld, 580)]
    [InlineData(CudaProblemKind.SystemTooOld, null)]
    public Task ThePageSaysWhyBasaltIsOut(CudaProblemKind why, int? driver) => OnUi(async () =>
    {
        var manager = Manager(new FakeEngine { Kind = LocalEngineKind.Basalt, Runs = false, Problem = new(why, driver) }, new FakeEngine());
        await manager.RefreshAsync();
        var section = new LocalAiSection(manager) { Read = _ => Base() };
        var window = Show(section);
        try
        {
            Assert.Equal(driver is { } d ? Loc.GetF("local_ai_basalt_driver_fmt", d) : Loc.Get("local_ai_basalt_system"), Text(section, "CudaNote"));
            Assert.True(Get<TextBlock>(section, "CudaNote").IsVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(HostOs.Linux, true, true)]
    [InlineData(HostOs.Linux, false, false)]
    [InlineData(HostOs.Windows, true, false)]
    public Task AmdLinuxWithExLlamaV3ShowsUntestedNoticeAndFallbackHidesIt(HostOs os, bool exl3Allowed, bool shown) => OnUi(() =>
    {
        var engines = exl3Allowed ? Nvidia : [LocalEngineKind.LlamaCpp];
        var now = Base(engines: engines) with
        {
            Hardware = new(os, [new GpuInfo(GpuVendor.Amd, "AMD Radeon RX 7900 XTX", 24560, 23000, false, false, 0) { GfxTarget = "gfx1100" }], 64000, 32000),
        };
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            Assert.Equal(shown ? Loc.Get("local_ai_exl3_amd_untested") : "", Text(section, "CudaNote"));
            Assert.Equal(shown, Get<TextBlock>(section, "CudaNote").IsVisible);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    public Task Rtx50WithBasaltShowsUntestedNoticeUnlessCudaProblemOrDisallowed(bool blackwell, bool basaltAllowed, bool hasCudaProblem, bool shown) => OnUi(async () =>
    {
        var manager = Manager(
            new FakeEngine { Kind = LocalEngineKind.Basalt, Runs = basaltAllowed, Problem = hasCudaProblem ? new(CudaProblemKind.DriverTooOld, 580) : null },
            new FakeEngine());
        await manager.RefreshAsync();
        var engines = basaltAllowed ? new[] { LocalEngineKind.Basalt, LocalEngineKind.ExLlamaV3, LocalEngineKind.LlamaCpp } : Nvidia;
        var now = Base(engines: engines, budget: 7000) with
        {
            Hardware = new(HostOs.Linux, [Card with { Name = blackwell ? "RTX 5070" : "RTX 4080", IsBlackwell = blackwell }], 64000, 32000),
        };
        var section = new LocalAiSection(manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            var note = Text(section, "CudaNote");
            if (shown) Assert.Equal(Loc.Get("local_ai_basalt_untested"), note);
            else if (hasCudaProblem) Assert.Equal(Loc.GetF("local_ai_basalt_driver_fmt", 580), note);
            else Assert.Equal("", note);
            Assert.Equal(shown || hasCudaProblem, Get<TextBlock>(section, "CudaNote").IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TheTermsShowOnlyWhereADownloadWouldAcceptThem() => OnUi(async () =>
    {
        string[] terms = ["https://docs.nvidia.com/cuda/eula/index.html", "https://docs.nvidia.com/deeplearning/cudnn/latest/reference/eula.html"];
        var manager = Manager(new FakeEngine { Kind = LocalEngineKind.ExLlamaV3, Installed = false, Terms = terms }, new FakeEngine());
        await manager.RefreshAsync();
        var missing = Base(Big, Nvidia, budget: 40000) with { SelectedInstalled = false };
        var now = missing;
        var section = new LocalAiSection(manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            void Now(LocalAiSnapshot next) { now = next; manager.SetReserve(1024); Dispatcher.UIThread.RunJobs(); }   // raises Changed
            bool Shown() => Get<StackPanel>(section, "TermsPanel").IsVisible;
            Assert.True(Shown());
            var links = Get<StackPanel>(section, "TermsLinks").Children.Cast<SafeHyperlinkButton>().ToList();
            Assert.Equal(terms, links.Select(l => l.NavigateUri!.AbsoluteUri));
            Assert.Equal(terms, links.Select(l => ((TextBlock)l.Content!).Text));
            Picture(window, "terms");
            Now(missing with { Panicked = true });
            Assert.True(Shown());
            Assert.Same(links[0], Get<StackPanel>(section, "TermsLinks").Children[0]);   // a repaint keeps the focus

            Now(missing with { Download = new(Big.Id, new(1, 2), true, IsEngine: true) });
            Assert.False(Shown());
            Now(Base() with { SelectedInstalled = false });   // a llama.cpp model
            Assert.False(Shown());
        }
        finally { window.Close(); }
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
                .Single(r => AutomationProperties.GetName(r)!.StartsWith(NameOf(o)) && Cells(r)[0] == $"{o.CardGb} GB")).ToList();
            Assert.False(Get<Expander>(section, "Others").IsExpanded);
            Assert.Equal(Loc.GetF("local_ai_others_fmt", others.Count), Get<Expander>(section, "Others").Header);
            Assert.Equal(now.Options.Count, rows.Count);
            string[] texts = ["local_ai_fits", "local_ai_no_engine", "local_ai_context_long", "local_ai_no_fit", "local_ai_slow", "local_ai_drops", "local_ai_no_ram"];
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
    public Task TooLittleRamHasItsOwnTextAndAnOffloadedModelSaysItsSpeedIsUnknown() => OnUi(() =>
    {
        var section = new LocalAiSection(_manager) { Read = _ => States["card-8-no-ram"].Now };
        var window = Show(section);
        try
        {
            Assert.StartsWith(Loc.Get("local_ai_no_ram_detail"), Text(section, "StatusDetail"));
            var picked = Assert.Single(Rows(section, "ModelList"), r => r.IsChecked == true);
            Assert.Contains($"{Loc.Get("local_ai_no_ram")} · {Loc.Get("local_ai_speed_unknown")}", Cells(picked));
            Assert.All(Rows(section, "ModelList").Where(r => r != picked), r => Assert.DoesNotContain(Loc.Get("local_ai_speed_unknown"), AutomationProperties.GetName(r)));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PreviewingUndownloadedOffloadWhileAnotherRunsDoesNotMisattributeSpeedAndShowsExtraRam() => OnUi(() =>
    {
        var now = Base(engines: Nvidia, budget: 15000, id: "qwen4-35b-unbound-exl3@8", freeRam: 24000) with
        {
            SelectedInstalled = false,
            Context = 65536,
            Vram = new(LocalModelCatalog.Models.SelectMany(m => m.Builds).Single(b => b.Id == "qwen4-35b-unbound-exl3").Offload!.Single(o => o.CardGb == 8).Vram.Last().Mib,
                true, 5000, false, LocalModelCatalog.Models.SelectMany(m => m.Builds).Single(b => b.Id == "qwen4-35b-unbound-exl3").Offload!.Single(o => o.CardGb == 8).Vram.Last().RamMib),
            Engine = new(EngineState.Ready),
            TokensPerSecond = 41.6,
        };
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            Assert.False(Get<TextBlock>(section, "SpeedText").IsVisible);
            var picked = Assert.Single(Rows(section, "ModelList"), r => r.IsChecked == true);
            Assert.Contains(Loc.Get("local_ai_speed_unknown"), AutomationProperties.GetName(picked));
            Assert.Contains("RAM", Text(section, "ExtraText"));
            Assert.DoesNotContain("-", Text(section, "ExtraText"));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task UnknownAvailableRamMarksOffloadRowAsFitUnknown() => OnUi(() =>
    {
        var baseNow = Base(engines: Nvidia, budget: 15000, id: "qwen4-35b-unbound-exl3@8", freeRam: 24000);
        var now = baseNow with { Hardware = baseNow.Hardware! with { AvailableRamMib = null } };
        var section = new LocalAiSection(_manager) { Read = _ => now };
        var window = Show(section);
        try
        {
            var picked = Assert.Single(Rows(section, "ModelList"), r => r.IsChecked == true);
            Assert.Contains(Loc.Get("local_ai_fit_unknown"), AutomationProperties.GetName(picked));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    private static string NameOf(LocalBuildOption o) => o.Model.Builds.Count > 1
        ? $"{o.Model.Name} ({(o.Build.Engine == LocalEngineKind.LlamaCpp ? "llama.cpp" : o.Build.Engine.ToString())})" : o.Model.Name;

    private static List<RadioButton> Rows(LocalAiSection section, string list) => Get<StackPanel>(section, list).Children.Cast<RadioButton>().ToList();
    private static List<string?> Cells(RadioButton row) => row.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

    [Fact]
    public Task AModelThatOffloadsHasARowForEachCardSizeAndTheRowsStayWhenASliderMoves() => OnUi(() =>
    {
        string? asked = null;
        var now = Base(engines: Nvidia, budget: 40000) with { SelectedInstalled = false };
        var section = new LocalAiSection(_manager) { Read = preview => { asked = preview; return now; } };
        var window = Show(section);
        try
        {
            var rows = Rows(section, "ModelList");
            List<int> Sizes() => Rows(section, "ModelList").Select(r => int.Parse(Cells(r)[0]!.Split(' ')[0])).ToList();
            var sizes = Sizes();
            Assert.Equal(sizes.Order(), sizes);
            var qwen = rows.Where(r => AutomationProperties.GetName(r)!.StartsWith("Qwen4 35B Unbound v2.0 (ExLlamaV3)")).ToList();
            Assert.Equal(["8 GB", "12 GB", "16 GB", "24 GB"], qwen.Select(r => Cells(r)[0]));
            var at32 = now.Options.Single(o => o.Id == "qwen4-35b-unbound-exl3@8").Vram;
            string Gb(int mib) => $"{mib / 1024.0:0.0} GB";
            Assert.Equal([$"≈ {Gb(at32.Mib)}", $"≈ {Gb(at32.RamMib)}", $"≈ {Gb(at32.FreeRamMib)}", "36.2 GB"], Cells(qwen[0])[^4..]);
            Assert.Contains($"{Loc.Get("local_ai_col_ram")}: {Gb(at32.RamMib)} ({Loc.Get("local_ai_estimated")})", AutomationProperties.GetName(qwen[0]));
            Assert.Equal(["-", "-"], Cells(qwen[3])[^3..^1]);
            Assert.Contains($"{Loc.Get("local_ai_col_ram")}: {Loc.Get("local_ai_none")}", AutomationProperties.GetName(qwen[3]));

            qwen[0].IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("qwen4-35b-unbound-exl3@8", asked);

            now = Base(engines: Nvidia, budget: 40000, id: asked) with { SelectedInstalled = false };
            now = now with { Options = LocalModelPicker.Pick(LocalModelCatalog.Models, Nvidia, 40000, 65536).Options };
            _manager.SetReserve(1024);   // raises Changed
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(rows, Rows(section, "ModelList"));
            Assert.Equal(sizes, Sizes());
            Assert.Contains("≈ 11.7 GB", Cells(qwen[0]));
            Assert.True(Get<StackPanel>(section, "RamPanel").IsVisible);
            Assert.Equal($"{Gb(at32.RamMib)} ({Loc.Get("local_ai_estimated")})", Text(section, "RamText"));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheKeyboardReachesEveryRowAndSpacePicksIt() => OnUi(() =>
    {
        string? asked = null;
        var section = new LocalAiSection(_manager) { Read = p => { asked = p; return Base(engines: Nvidia, id: p) with { SelectedInstalled = false }; } };
        var window = Show(section);
        try
        {
            void Press(Key key, PhysicalKey physical) { window.KeyPress(key, RawInputModifiers.None, physical, null); window.KeyRelease(key, RawInputModifiers.None, physical, null); Dispatcher.UIThread.RunJobs(); }
            var rows = Rows(section, "ModelList");
            rows[0].Focus(NavigationMethod.Tab);
            for (var i = 1; i < rows.Count; i++)
            {
                Press(Key.Tab, PhysicalKey.Tab);
                Assert.Same(rows[i], window.FocusManager!.GetFocusedElement());
            }
            var other = rows.First(r => r.IsChecked != true);
            other.Focus(NavigationMethod.Tab);
            Press(Key.Space, PhysicalKey.Space);
            Assert.True(other.IsChecked);
            Assert.NotNull(asked);
            Assert.Same(other, window.FocusManager!.GetFocusedElement());
            Picture(window, "keyboard");

            Rows(section, "ModelList")[^1].Focus(NavigationMethod.Tab);
            Press(Key.Tab, PhysicalKey.Tab);
            Press(Key.Space, PhysicalKey.Space);
            Assert.True(Get<Expander>(section, "Others").IsExpanded);
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.Same(Rows(section, "OtherList").First(r => r.IsEnabled), window.FocusManager!.GetFocusedElement());
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory, InlineData("de"), InlineData("en"), InlineData("es"), InlineData("fr"), InlineData("it"), InlineData("ja"), InlineData("ko"), InlineData("pt-BR"), InlineData("ru"), InlineData("zh-CN")]
    public Task TheTableFitsTheNarrowestPageAt130PercentInEveryLanguage(string language) => OnUi(() =>
    {
        var before = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage(language);
        var section = new LocalAiSection(_manager) { Read = _ => States["table-offload"].Now };
        var window = Show(section);
        try
        {
            Get<Expander>(section, "Others").IsExpanded = true;
            window.Height = 1100;
            Dispatcher.UIThread.RunJobs();
            Picture(window, "language-" + language);
            window.Width = 820 / 1.3;
            Dispatcher.UIThread.RunJobs();
            foreach (var cell in Get<StackPanel>(section, "ModelPanel").GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0))
            {
                // A word wider than its column would be cut or broken in the middle.
                var widest = cell.Text!.Split(' ').Max(word => new global::Avalonia.Media.TextFormatting.TextLayout(word,
                    new global::Avalonia.Media.Typeface(cell.FontFamily, cell.FontStyle, cell.FontWeight), cell.FontSize, null).Width);
                if (language is not ("ja" or "zh-CN")) Assert.True(widest <= cell.Bounds.Width + 0.5, $"{cell.Text}: {widest} in {cell.Bounds.Width}");
            }
        }
        finally
        {
            window.Close();
            LocalizationManager.Instance.SetLanguage(before);
        }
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
            // On 16 GB llama.cpp-only at 64k with 2 GB reserve (budget 12752), Starry Ocean 12B fits (9500 at 64k, 8600 at 16k).
            Assert.Equal(("9.3 GB (" + Loc.Get("local_ai_estimated") + ")", "0.9 GB"), (Text(section, "NeedsText"), Text(section, "ExtraText")));

            var rows = Get<StackPanel>(section, "ModelList").Children.Cast<RadioButton>();
            rows.Single(r => AutomationProperties.GetName(r)!.StartsWith("Nyx")).IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Nyx", Text(section, "StatusTitle"));
            Assert.Null(_settings.CompanionPrompt.LocalAiBuild);
        }
        finally { window.Close(); }
    });

    [Theory, InlineData(true), InlineData(false)]
    public Task PickingADownloadedModelChoosesItOnlyWhenItsEngineIsThere(bool engine) => OnUi(async () =>
    {
        LocalModel Tiny(string id) => new(id, id, 40000, [new(id, LocalEngineKind.LlamaCpp, "me/" + id, "r", [new(16384, 4000, true)], [new("m.gguf", 3)])]);
        var root = Directory.CreateTempSubdirectory("ccp-local-ai-").FullName;
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "local-models", "second-r")).FullName, "m.gguf"), new byte[3]);
        var http = new HttpClient(new NoNet());
        var manager = new LocalAiManager([new FakeEngine { Installed = engine }], [Tiny("first"), Tiny("second")], _pc, new EngineSupervisor(new NoHost(), http), http,
            () => _settings, () => { }, root, () => false);
        _settings.CompanionPrompt.LocalAiBuild = "first";
        await manager.RefreshAsync();
        var section = new LocalAiSection(manager);
        var window = Show(section);
        try
        {
            Rows(section, "ModelList").Single(r => AutomationProperties.GetName(r)!.StartsWith("second")).IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(engine ? "second" : "first", _settings.CompanionPrompt.LocalAiBuild);
            Assert.Contains("second", Text(section, "StatusTitle"));
            Assert.Equal(engine ? Loc.Get("btn_start") : Loc.GetF("local_ai_btn_download_fmt", Size(2_000_000_000)), ButtonText(section));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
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
            Assert.Equal(Full("local_ai_btn_download_fmt", now), ButtonText(section));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false, true, null)]   // no to the first question: nothing happens
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public Task TheResetAsksTwiceAndDeletesModelsOnlyAfterTheSecondYes(bool reset, bool models, bool? modelLeft) => OnUi(async () =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-local-ai-").FullName;
        var http = new HttpClient(new NoNet());
        var manager = new LocalAiManager([new FakeEngine()], LocalModelCatalog.Models, _pc, new EngineSupervisor(new NoHost(), http), http,
            () => _settings, () => { }, root, () => true);
        var model = Directory.CreateDirectory(Path.Combine(root, "local-models", "a-model")).FullName;
        _settings.CompanionPrompt.LocalAiContext = 32768;
        List<string> asked = [];
        var section = new LocalAiSection(manager) { Ask = (title, _) => { asked.Add(title); return Task.FromResult(asked.Count == 1 ? reset : models); } };
        var window = Show(section);
        try
        {
            Get<Button>(section, "ResetButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (modelLeft == null) await Task.Delay(100); else await Until(() => _settings.CompanionPrompt.LocalAiContext == 16384 && manager.Snapshot().Reset == null);
            Assert.Equal(reset ? [Loc.Get("local_ai_reset_title"), Loc.Get("local_ai_reset_models_title")] : [Loc.Get("local_ai_reset_title")], asked);
            Assert.Equal(modelLeft ?? true, Directory.Exists(model));
            Assert.Equal(reset ? 16384 : 32768, _settings.CompanionPrompt.LocalAiContext);
        }
        finally
        {
            window.Close();
            await manager.CloseAsync();
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task PanicDuringResetConsentCancelsTheReset() => OnUi(async () =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-reset-panic-").FullName;
        var model = Path.Combine(root, "local-models", $"m1-{new string('a', 40)}");
        Directory.CreateDirectory(model);
        File.WriteAllBytes(Path.Combine(model, "m.gguf"), new byte[10]);
        _settings.CompanionPrompt.LocalAiContext = 32768;
        var manager = new LocalAiManager([new FakeEngine()],
            [new("m", "Model", 65536, [new("m1", LocalEngineKind.LlamaCpp, "r/m", new string('a', 40), [new(16384, 4000, true), new(65536, 5000, true)], [new("m.gguf", 10)])])],
            _pc, new(new NoHost(), new HttpClient(new NoNet())), new HttpClient(new NoNet()), () => _settings, () => { }, root, () => true);
        var asked = 0;
        var section = new LocalAiSection(manager)
        {
            Ask = (_, _) =>
            {
                asked++;
                ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
                return Task.FromResult(true);
            },
        };
        var window = Show(section);
        try
        {
            Get<Button>(section, "ResetButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(120);
            Assert.Equal(1, asked);
            Assert.True(Directory.Exists(model));
            Assert.Equal(32768, _settings.CompanionPrompt.LocalAiContext);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            window.Close();
            await manager.CloseAsync();
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task PanicDuringStressConsentCancelsTheStressTest() => OnUi(async () =>
    {
        var started = false;
        var now = Base() with { Engine = new(EngineState.Ready), Stress = new(false, null, null, null, null, null) };
        var section = new LocalAiSection(_manager)
        {
            Read = _ => now,
            Busy = () => false,
            Prepare = () => Task.FromResult(new LocalStressLoad([], false, null, () => null)),
            Ask = (_, _) =>
            {
                ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
                return Task.FromResult(true);
            },
            Stress = _ => { started = true; return Task.CompletedTask; },
        };
        var window = Show(section);
        try
        {
            Get<Button>(section, "StressButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(120);
            Assert.False(started);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            window.Close();
        }
    });

    [Theory, InlineData("title", "text", "reset-ask"), InlineData("models_title", "models_text", "reset-ask-models")]
    public Task BothQuestionsAnswerNoOnEnterAndEscape(string title, string text, string picture) => OnUi(() =>
    {
        foreach (var (key, physical) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Escape, PhysicalKey.Escape) })
        {
            var dialog = ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog.BuildConsent(Loc.Get("local_ai_reset_" + title), Loc.Get("local_ai_reset_" + text),
                ConditioningControlPanel.Avalonia.Views.Dialogs.MessageIcon.Warning);
            bool? answer = null;
            dialog.Closing += (_, _) => answer = false;
            dialog.FindControl<Button>("BtnOk")!.Click += (_, _) => answer = true;
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            if (key == Key.Enter) DialogPicture(dialog, picture);
            dialog.KeyPress(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(answer);
            Assert.False(dialog.IsVisible);
        }
        return Task.CompletedTask;
    });

    private static void DialogPicture(Window dialog, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        foreach (var (scale, suffix) in new[] { (1.0, ""), (1.3, "-130") })
        {
            using var picture = new RenderTargetBitmap(PixelSize.FromSize(dialog.ClientSize, scale), new Vector(96 * scale, 96 * scale));
            picture.Render(dialog);
            picture.Save(Path.Combine(dir, $"local-ai-{name}{suffix}.png"));
        }
    }

    // ---- Stress test ----

    private static LocalStressRun Tested(LocalStressEnd end = LocalStressEnd.Completed, int dropped = 0, string at = "all") => new("card", 580, 64000, Small.Id, "r", 0, 32768, at,
        [new("video", new(990, 10), 42.9, 6300, 21000), new("all", new(1000 - dropped, dropped), 31.7, 5324, 18432)], end);

    private static LocalAiSnapshot Stressed(LocalStressEnd? last = null, LocalStressRun? result = null, LocalStressRun? crash = null, LocalStressAdvice? lighter = null, LocalStressProgress? step = null) =>
        Base() with { Engine = new(EngineState.Ready), Stress = new(step != null, step, last, result, crash, lighter, null, new[] { result, crash }.OfType<LocalStressRun>().ToList()) };

    private static string Choices(LocalAiSection section) => string.Join("\n", Get<StackPanel>(section, "ChoiceList").GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));

    private static LocalStressLoad Shown(int videos = 3, bool pictures = true, bool reads = true) => new(Enumerable.Repeat("/none.mp4", videos).ToList(), pictures,
        reads ? _ => Task.FromResult<IReadOnlyList<ScreenOcrService.Word>>([]) : null, () => null);

    private static string? StressLabel(LocalAiSection section) => (Get<Button>(section, "StressButton").Content as TextBlock)?.Text;
    private static void Press(LocalAiSection section, string name) { Get<Button>(section, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
    private static void StressPicture(Window window, string name) { window.Height = 1300; Dispatcher.UIThread.RunJobs(); Picture(window, "stress-" + name); }

    [Theory]
    [InlineData(false, false, 0)]   // no
    [InlineData(true, false, 1)]
    [InlineData(true, true, 0)]     // a session started while the question was open
    public Task NothingStartsWithoutAYes(bool yes, bool busyByThen, int starts) => OnUi(async () =>
    {
        var (busy, started, asked) = (false, 0, new List<string>());
        var section = new LocalAiSection(_manager)
        {
            Read = _ => Stressed(), Prepare = () => Task.FromResult(Shown()), Busy = () => busy,
            Stress = _ => { started++; return Task.CompletedTask; },
            Ask = (_, text) => { Assert.Equal(0, started); asked.Add(text); busy = busyByThen; return Task.FromResult(yes); },
        };
        var window = Show(section);
        try
        {
            Assert.Equal(Loc.Get("local_ai_stress_btn"), StressLabel(section));
            Press(section, "StressButton");
            await Until(() => asked.Count == 1 && (busyByThen || Get<Button>(section, "StressButton").IsEnabled));
            Assert.Equal(starts, started);
            Assert.Equal(Loc.GetF("local_ai_stress_ask_fmt", 4, LocalStressLoad.StopKey), asked[0]);
            Assert.Contains(LocalStressLoad.StopKey, asked[0]);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TheQuestionSaysWhatIsMissing() => OnUi(async () =>
    {
        foreach (var (load, texts) in new[]
        {
            (Shown(videos: 0), new[] { Loc.Get("local_ai_stress_no_videos") }),
            (Shown(videos: 2, pictures: false, reads: false), [Loc.GetF("local_ai_stress_few_videos_fmt", 2, 3), Loc.Get("local_ai_stress_no_pictures"), Loc.Get("local_ai_stress_no_reading")]),
        })
        {
            string? asked = null;
            var section = new LocalAiSection(_manager) { Read = _ => Stressed(), Prepare = () => Task.FromResult(load), Busy = () => false, Ask = (_, text) => { asked = text; return Task.FromResult(false); } };
            var window = Show(section);
            try
            {
                Press(section, "StressButton");
                await Until(() => asked != null);
                Assert.Equal(texts, asked!.Split("\n\n")[^texts.Length..]);
            }
            finally { window.Close(); }
        }
        var dialog = ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog.BuildConsent(Loc.Get("local_ai_stress_ask_title"), Loc.GetF("local_ai_stress_ask_fmt", 4, LocalStressLoad.StopKey),
            ConditioningControlPanel.Avalonia.Views.Dialogs.MessageIcon.Warning);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        DialogPicture(dialog, "stress-question");
        dialog.Close();
    });

    [Theory, InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public Task TheTestIsOnlyOfferedWhenTheModelRunsAndNothingElseDoes(bool busy, bool stopped) => OnUi(() =>
    {
        var now = Stressed() with { Engine = new(stopped ? EngineState.Stopped : EngineState.Ready) };
        var section = new LocalAiSection(_manager) { Read = _ => now, Busy = () => busy };
        var window = Show(section);
        try
        {
            Assert.Equal(!busy && !stopped, Get<Button>(section, "StressButton").IsVisible);
            Assert.Equal(Loc.Get("local_ai_stress_text") + (busy ? " " + Loc.Get("local_ai_stress_busy") : stopped ? " " + Loc.Get("local_ai_stress_start_first") : ""), Text(section, "StressText"));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ARunningTestShowsItsStepAndCanBeCancelledWhileItsOwnLoadIsUp() => OnUi(() =>
    {
        var cancelled = 0;
        var section = new LocalAiSection(_manager) { Read = _ => Stressed(step: new("videos", 2, 4)), Busy = () => true, CancelStress = () => cancelled++, Ask = (_, _) => throw new InvalidOperationException() };
        var window = Show(section);
        try
        {
            Assert.Equal(Loc.GetF("local_ai_stress_progress_fmt", 3, 4, Loc.Get("local_ai_stress_step_videos")), Text(section, "StressText"));
            var bar = Get<ProgressBar>(section, "StressProgress");
            Assert.Equal((true, 2d, 4d), (bar.IsVisible, bar.Value, bar.Maximum));
            Assert.Equal(Loc.Get("btn_cancel"), StressLabel(section));
            Press(section, "StressButton");
            Assert.Equal(1, cancelled);
            StressPicture(window, "running");
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(LocalStressEnd.Completed, 10, "local_ai_stress_ok", null)]
    [InlineData(LocalStressEnd.Completed, 200, "local_ai_stress_drops", null)]
    [InlineData(LocalStressEnd.LowRam, 0, "local_ai_stress_low_ram_fmt", "all")]
    [InlineData(LocalStressEnd.EngineFailed, 0, "local_ai_stress_engine_fmt", "all")]
    [InlineData(LocalStressEnd.Cancelled, 0, "local_ai_stress_cancelled", null)]
    [InlineData(LocalStressEnd.LoadFailed, 0, "local_ai_stress_load_failed", null)]
    [InlineData(LocalStressEnd.CouldNotSave, 0, "local_ai_stress_not_saved", null)]
    public Task EveryEndIsSaidInPlainWords(LocalStressEnd end, int dropped, string key, string? step) => OnUi(() =>
    {
        var saved = end is LocalStressEnd.Completed or LocalStressEnd.LowRam or LocalStressEnd.EngineFailed;
        var section = new LocalAiSection(_manager) { Read = _ => Stressed(end, saved ? Tested(end, dropped) : null), Busy = () => false };
        var window = Show(section);
        try
        {
            Assert.Equal(step != null ? Loc.GetF(key, Loc.Get("local_ai_stress_step_" + step)) : Loc.Get(key) + (saved ? " " + Loc.GetF("local_ai_stress_see_fmt", Loc.Get("local_ai_choose_title")) : ""), Text(section, "StressText"));
            if (!saved) Assert.DoesNotContain(Loc.GetF("local_ai_tested_fmt", "32k"), Choices(section));
            // The slowest reply, the worst step, and the lowest that was free: in one place.
            else Assert.Contains(Loc.GetF("local_ai_tested_fmt", "32k") + " " + (end == LocalStressEnd.Completed
                ? Loc.GetF("local_ai_stress_figures_fmt", 31, dropped / 10, "5.2 GB", "18.0 GB") + " " + Loc.Get(dropped > 50 ? "local_ai_stress_drops" : "local_ai_means_ok")
                : Loc.GetF(key, Loc.Get("local_ai_stress_step_" + step))), Choices(section));
            StressPicture(window, "result-" + end + dropped);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AResultSaysWhatWasLeftOut() => OnUi(() =>
    {
        foreach (var (parts, texts) in new (LocalStressParts, string[])[]
        {
            (new(3, true, true), [Loc.Get("local_ai_means_ok")]),
            (new(0, true, false), [Loc.Get("local_ai_means_part"), Loc.Get("local_ai_stress_no_videos"), Loc.Get("local_ai_stress_no_reading")]),
            (new(2, false, true), [Loc.Get("local_ai_means_part"), Loc.GetF("local_ai_stress_few_videos_fmt", 2, 3), Loc.Get("local_ai_stress_no_pictures")]),
        })
        {
            var section = new LocalAiSection(_manager) { Read = _ => Stressed(result: Tested() with { Parts = parts }), Busy = () => false };
            var window = Show(section);
            try
            {
                Assert.Contains(" " + string.Join(" ", texts) + "\n", Choices(section) + "\n");
                Assert.StartsWith(Loc.Get(texts.Length == 1 ? "local_ai_stress_ok" : "local_ai_stress_ok_part"), Text(section, "StressText"));
            }
            finally { window.Close(); }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EscapeEndsTheTestAlsoBeforeItsFirstStep() => OnUi(async () =>
    {
        var (running, cancelled) = (new TaskCompletionSource(), 0);
        var section = new LocalAiSection(_manager)
        {
            Read = _ => Stressed(), Prepare = () => Task.FromResult(Shown()), Busy = () => false, Ask = (_, _) => Task.FromResult(true),
            Stress = _ => running.Task, CancelStress = () => { cancelled++; running.TrySetResult(); },
        };
        var window = Show(section);
        try
        {
            Press(section, "StressButton");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal(1, cancelled);
        }
        finally { running.TrySetResult(); window.Close(); }
    });

    [Theory, InlineData("model"), InlineData("context"), InlineData("reserve"), InlineData("dismiss")]
    public Task AfterACrashThePageNamesTheStepAndOffersSomethingLighter(string how) => OnUi(() =>
    {
        var prompt = _settings.CompanionPrompt;
        prompt.LocalAiContext = 32768;
        LocalStressAdvice advice = how switch { "context" => new(Context: 16384), "reserve" => new(ReserveMib: 2048), _ => new(Other.Id) };
        var section = new LocalAiSection(_manager) { Read = _ => Stressed(crash: Tested(LocalStressEnd.Unfinished, at: "videos"), lighter: advice), Busy = () => false };
        var window = Show(section);
        try
        {
            Assert.Equal(Loc.GetF("local_ai_stress_crashed_fmt", Loc.Get("local_ai_stress_step_videos")), Text(section, "StressText"));
            Assert.Equal(how switch
            {
                "context" => Loc.GetF("local_ai_stress_lighter_context_fmt", "16k"),
                "reserve" => Loc.GetF("local_ai_stress_lighter_reserve_fmt", "2.0 GB"),
                _ => Loc.GetF("local_ai_stress_lighter_model_fmt", NameOf(Stressed().Options.First(o => o.Id == Other.Id))),
            }, (Get<Button>(section, "LighterButton").Content as TextBlock)?.Text);
            StressPicture(window, "crash-" + how);
            var before = (prompt.LocalAiBuild, prompt.LocalAiContext, prompt.LocalAiReserveMib);
            Press(section, how == "dismiss" ? "DismissButton" : "LighterButton");
            Assert.Equal(how switch
            {
                "model" => before with { LocalAiBuild = Other.Id },
                "context" => before with { LocalAiContext = 16384 },
                "reserve" => before with { LocalAiReserveMib = 2048 },
                _ => before,
            }, (prompt.LocalAiBuild, prompt.LocalAiContext, prompt.LocalAiReserveMib));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WhatATestMeasuredReplacesTheEstimates() => OnUi(() =>
    {
        const string id = "qwen4-35b-unbound-exl3@8";
        var now = Base(engines: Nvidia, id: id);
        now = now with
        {
            Vram = now.Vram! with { NeededEstimated = true, LeftMib = 2048, LeftMeasured = true },
            Stress = new(false, null, null, null, null, null, new Dictionary<string, LocalBuildMeasurement> { [id] = new(17.8, false) }),
        };
        var section = new LocalAiSection(_manager) { Read = _ => now, Busy = () => false };
        var window = Show(section);
        try
        {
            Assert.Equal($"2.0 GB ({Loc.Get("local_ai_measured")})", Text(section, "LeftText"));
            var row = AutomationProperties.GetName(Assert.Single(Rows(section, "ModelList"), r => r.IsChecked == true));
            Assert.DoesNotContain(Loc.Get("local_ai_speed_unknown"), row);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    // ---- What to pick when ----

    private static LocalStressRun Ran(string id, int context, double speed = 31.7, int dropped = 0, LocalStressEnd end = LocalStressEnd.Completed, LocalStressParts? parts = null) =>
        Tested(end, dropped, "videos") with { Build = id, Context = context, Parts = parts, Steps = end == LocalStressEnd.Unfinished ? [] : [new("all", new(1000 - dropped, dropped), speed, 1240, 9100)] };

    /// <summary>An 8 GB card, with the picker's own verdicts on these results.</summary>
    private static LocalAiSnapshot Choosing(int context, string? id, int freeVram = 7707, params LocalStressRun[] runs)
    {
        const long freeRam = 24000;
        var measured = runs.Where(r => r.Context == context).ToDictionary(r => r.Build, r => r.Measured);
        var pick = LocalModelPicker.Pick(LocalModelCatalog.Models, Nvidia, freeVram - 1024, context, measured, freeRam);
        var chosen = pick.Options.FirstOrDefault(o => o.Id == id) ?? pick.Recommended!;
        return Base() with
        {
            Hardware = new(HostOs.Linux, [Card with { Name = "GeForce RTX 5070 Laptop", TotalVramMib = 8151, FreeVramMib = freeVram }], 32000, freeRam),
            Options = pick.Options, Recommended = pick.Recommended, Selected = chosen, Context = context, FreeVramMib = freeVram, FreeRamMib = freeRam,
            Vram = new(chosen.Vram.Mib, !chosen.Vram.Measured, freeVram - 1024 - chosen.Vram.Mib, false, chosen.Vram.RamMib),
            Engine = new(EngineState.Ready), Stress = new(false, null, null, runs.FirstOrDefault(r => (r.Build, r.Context) == (chosen.Id, context)), null, null, measured, runs),
        };
    }

    private const string Qwen = "qwen4-35b-unbound-exl3@8", Castor = "castor-e4b-gguf";

    private static readonly Dictionary<string, Func<LocalAiSnapshot>> Pictures = new()
    {
        ["one"] = () => Choosing(16384, null, 5500),
        ["untested"] = () => Choosing(16384, null),
        ["results"] = () => Choosing(16384, Qwen, 7707, Ran(Castor, 16384, 88), Ran(Qwen, 16384, parts: new(0, true, false)), Ran(Qwen, 65536, 12.4)),
        ["trouble"] = () => Choosing(16384, Castor, 7707, Ran(Qwen, 16384, dropped: 200), Ran("meromero-26b-exl3@8", 16384, end: LocalStressEnd.Unfinished)),
        ["qwen-16k"] = () => Choosing(16384, Qwen),
        ["qwen-64k"] = () => Choosing(65536, Qwen),
    };

    private Task OnChoice(string name, Action<LocalAiSection, LocalAiSnapshot> check) => OnUi(() =>
    {
        var now = Pictures[name]();
        var section = new LocalAiSection(_manager) { Read = _ => now, Busy = () => false };
        var window = Show(section);
        try
        {
            check(section, now);
            window.Height = 1700;
            Dispatcher.UIThread.RunJobs();
            Picture(window, "choice-" + name);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    private static List<string> Choice(LocalAiSection section, string name) => Get<StackPanel>(section, "ChoiceList").Children.Cast<StackPanel>()
        .Select(r => r.Children.Cast<TextBlock>().Select(t => t.Text!).ToList()).Single(r => r[0].StartsWith(name));

    [Fact]
    public Task WithOneModelThereIsNothingToExplain() => OnChoice("one", (section, _) => Assert.False(Get<Border>(section, "ChoicePanel").IsVisible));

    [Fact]
    public Task EveryUsableModelSaysWhenToPickItAndThatItIsNotTested() => OnChoice("untested", (section, now) =>
    {
        Assert.True(Get<Border>(section, "ChoicePanel").IsVisible);
        var castor = Choice(section, "Castor");
        Assert.Equal(Loc.Get("local_ai_pick_on_card") + " " + Loc.Get("local_ai_pick_room"), castor[1]);
        Assert.Equal(string.Join(" ", Loc.GetF("local_ai_score_fmt", $"{48.6:0.0}"), Loc.Get("local_ai_on_card"), Loc.GetF("local_ai_room_fmt", "4.0 GB")) + "\n" + Loc.GetF("local_ai_not_tested_fmt", "16k"), castor[2]);
        Assert.Equal(Loc.Get("local_ai_pick_best"), Choice(section, "MeroMero")[1]);
        Assert.Equal(castor[1], AutomationProperties.GetHelpText(Rows(section, "ModelList").Single(r => AutomationProperties.GetName(r)!.StartsWith("Castor"))));
        Assert.StartsWith(Loc.GetF("local_ai_score_estimated_fmt", $"{66.9:0.0}") + " " + Loc.GetF("local_ai_in_ram_fmt", "≈ 16.7 GB", "23.4 GB"), Choice(section, "Qwen4")[2]);
        Assert.Equal(Loc.GetF("local_ai_pick_better_fmt", "Castor E4B v1a"), Choice(section, "Nyx")[1]);
        Assert.DoesNotContain(Loc.GetF("local_ai_tested_fmt", "16k"), Choices(section));
    });

    [Fact]
    public Task TestedModelsShowTheirResultsAtEveryContextAndTheChoiceStays() => OnChoice("results", (section, now) =>
    {
        var qwen = Choice(section, "Qwen4")[2].Split('\n');
        Assert.Equal(3, qwen.Length);
        Assert.Equal(string.Join(" ", Loc.GetF("local_ai_tested_fmt", "16k"), Loc.GetF("local_ai_stress_figures_fmt", 31, 0, "1.2 GB", "8.9 GB"), Loc.Get("local_ai_means_part"),
            Loc.Get("local_ai_stress_no_videos"), Loc.Get("local_ai_stress_no_reading")), qwen[1]);
        Assert.Equal(string.Join(" ", Loc.GetF("local_ai_tested_fmt", "64k"), Loc.GetF("local_ai_stress_figures_fmt", 12, 0, "1.2 GB", "8.9 GB"), Loc.GetF("local_ai_means_slow_fmt", 15)), qwen[2]);
        Assert.Contains(Loc.GetF("local_ai_not_tested_fmt", "16k"), Choice(section, "MeroMero")[2]);
        Assert.StartsWith("Qwen4", AutomationProperties.GetName(Rows(section, "ModelList").Single(r => r.IsChecked == true)));
    });

    [Fact]
    public Task ACrashOrStutterIsSaidPlainlyAndGetsNoAdviceToPickIt() => OnChoice("trouble", (section, _) =>
    {
        Assert.Contains(Loc.Get("local_ai_stress_drops"), Choice(section, "Qwen4")[2]);
        Assert.Contains(Loc.GetF("local_ai_means_crash_fmt", Loc.Get("local_ai_stress_step_videos")), Choice(section, "MeroMero")[2]);
        Assert.Equal(("", ""), (Choice(section, "Qwen4")[1], Choice(section, "MeroMero")[1]));
    });

    [Theory, InlineData("qwen-16k", null), InlineData("qwen-64k", "0.7 GB")]
    public Task MoreContextOnAnOffloadedModelSaysWhatMovesToRam(string name, string? more) => OnChoice(name, (section, _) =>
        Assert.Equal(more == null ? "0.0 GB" : $"{Loc.GetF("local_ai_extra_ram_fmt", more)} ({Loc.Get("local_ai_estimated")})", Text(section, "ExtraText")));

    [Fact]
    public Task RamStaysEstimatedWhereOnlyTheGraphicsMemoryWasMeasured() => OnUi(() =>
    {
        const string id = "qwen4-35b-unbound-exl3@8";
        var now = Base(engines: Nvidia, id: id);
        now = now with { Options = LocalModelPicker.Pick(LocalModelCatalog.Models, Nvidia, 13776, 16384, freeRamMib: 32000).Options };
        var option = now.Options.Single(o => o.Id == id);
        Assert.True(option.Vram.Measured);
        now = now with { Selected = option, Vram = new(option.Vram.Mib, false, 1000, false, option.Vram.RamMib) };
        var section = new LocalAiSection(_manager) { Read = _ => now, Busy = () => false };
        var window = Show(section);
        try
        {
            var cells = Cells(Assert.Single(Rows(section, "ModelList"), r => r.IsChecked == true))[^4..];
            Assert.Equal([false, true, true], cells[..3].Select(c => c!.StartsWith('≈')));
            Assert.EndsWith($"({Loc.Get("local_ai_measured")})", Text(section, "NeedsText"));
            Assert.EndsWith($"({Loc.Get("local_ai_estimated")})", Text(section, "RamText"));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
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
        public LocalEngineKind Kind { get; init; } = LocalEngineKind.LlamaCpp;
        public bool Installed { get; init; } = true;
        public bool Runs { get; init; } = true;
        public long Unpacked { get; init; }
        public string[] Terms { get; init; } = [];
        public CudaProblem? Problem { get; init; }
        public CudaProblem? CudaProblem(HardwareReport pc) => Problem;
        public IReadOnlyList<DownloadFile>? PackagesFor(HardwareReport pc) => !Runs ? null
            : [new("https://engine.invalid/", "e", 2_000_000_000), .. Terms.Select(t => new DownloadFile("https://engine.invalid/t", "t", 0) { Terms = t })];
        public long UnpackedBytes(HardwareReport pc) => Unpacked;
        public bool IsInstalled(HardwareReport pc) => Installed;
        public Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null) => throw new NotSupportedException();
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
