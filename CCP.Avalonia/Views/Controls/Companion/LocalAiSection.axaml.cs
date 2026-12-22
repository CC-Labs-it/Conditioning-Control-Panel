using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion;

/// <summary>Local AI on Companion > AI. It paints <see cref="LocalAiManager.Snapshot"/> and calls the manager; it decides nothing else.</summary>
public partial class LocalAiSection : UserControl
{
    private sealed record Status(IconKind Icon, string Title, string Detail = "", string? Button = null, Action? Do = null,
        bool Quiet = false, bool Warn = false);
    private sealed record Row(RadioButton Radio, TextBlock[] Cells, TextBlock Recommended, TextBlock Detail);

    // Fixed, so the headings, the list and the closed list line up.
    private const string TableColumns = "60,*,90,78,90,76";
    private static readonly string[] Headings =
        ["local_ai_col_card", "local_ai_models", "local_ai_col_gpu", "local_ai_col_ram", "local_ai_col_free_ram", "local_ai_col_disk"];

    private readonly LocalAiManager _manager;
    private readonly Dictionary<string, Row> _rows = [];
    private readonly TextBlock[][] _heads;
    private TopLevel? _topLevel;
    private IDisposable? _visibility, _watch;
    private DownloadRate? _rate;
    private Action? _do;
    private string? _preview;   // picked, but its model or engine is not downloaded: choosing it for real would stop the model that runs now
    private bool _painting, _cancelling, _asking, _closed;
    private bool? _statusWarn, _leftWarn;
    private int _queued;
    private long _lastPress;

    /// <summary>Tests show a state without bringing a manager into it.</summary>
    internal Func<string?, LocalAiSnapshot> Read { get; set; }

    /// <summary>A question with No as the default: title, text.</summary>
    internal Func<string, string, Task<bool>> Ask { get; set; }

    /// <summary>What the stress test shows, whether something else has the screen, and the test itself.</summary>
    internal Func<Task<LocalStressLoad>> Prepare { get; set; } = LocalStressLoad.PrepareAsync;
    internal Func<bool> Busy { get; set; } = LocalStressLoad.Busy;
    internal Func<ILocalStressLoad, Task> Stress { get; set; }
    internal Action CancelStress { get; set; }

    /// <summary>Start made Local the chat provider.</summary>
    public event Action? ProviderChanged;

    public LocalAiSection() : this(LocalAiHead.Manager) { }

    internal LocalAiSection(LocalAiManager manager)
    {
        _manager = manager;
        Read = manager.Snapshot;
        (Stress, CancelStress) = (manager.StressAsync, manager.CancelStress);
        Ask = (title, text) => MessageDialog.AskConsentAsync(TopLevel.GetTopLevel(this) as Window, title, text, MessageIcon.Warning);
        InitializeComponent();
        _heads = new[] { ModelHead, OtherHead }.Select(head =>
        {
            var cells = NewCells(12, "TextSecondaryBrush");
            head.Child = TableRow(cells, cells[1]);
            head.Padding = new Thickness(25, 0, 4, 0);   // a row's radio circle and padding
            return cells;
        }).ToArray();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _closed = false;
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel != null) _topLevel.Closed += OnTopLevelClosed;
        _visibility = EffectiveVisibility.Watch(this, () => Follow(IsEffectivelyVisible));
        Follow(IsEffectivelyVisible);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        TearDown();
    }

    private void OnTopLevelClosed(object? sender, EventArgs e)
    {
        _closed = true;
        TearDown();
    }

    private void TearDown()
    {
        if (_topLevel != null) { _topLevel.Closed -= OnTopLevelClosed; _topLevel = null; }
        _visibility?.Dispose();
        _visibility = null;
        Follow(false);
    }

    private void Follow(bool visible)
    {
        if (visible == (_watch != null)) return;
        if (visible)
        {
            _manager.Changed += Queue;
            LocalizationManager.Instance.LanguageChanged += OnLanguage;
            _watch = _manager.Watch();
            Paint();
        }
        else
        {
            _manager.Changed -= Queue;
            LocalizationManager.Instance.LanguageChanged -= OnLanguage;
            _watch!.Dispose();
            _watch = null;
            _rate = null;
        }
    }

    private void OnLanguage(object? sender, EventArgs e) => Queue();

    /// <summary>From any thread, and often: one repaint waits at a time.</summary>
    private void Queue()
    {
        if (_closed || Interlocked.Exchange(ref _queued, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _queued, 0);
            if (_closed || _watch == null) return;
            try { Paint(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Local AI section: paint failed"); }
        });
    }

    private void Paint()
    {
        var now = Read(_preview);
        if (_preview != null && now.SelectedInstalled) now = Read(_preview = null);   // downloaded, so the manager chose it

        _painting = true;
        try
        {
            var gpu = now.Hardware?.Gpus.FirstOrDefault();
            CardText.IsVisible = gpu != null;
            CardText.Text = gpu is { FreeVramMib: { } free, TotalVramMib: { } total }
                ? Loc.GetF("local_ai_card_fmt", gpu.Name, Gb(free), Gb(total)) : gpu?.Name;

            PaintStatus(now);
            var notes = new List<string?>
            {
                CudaText(LocalEngineKind.Basalt, "local_ai_basalt"),
                CudaText(LocalEngineKind.ExLlamaV3, "local_ai_exl3"),
                CudaText(LocalEngineKind.LlamaCpp, "local_ai_llama"),
            };
            if (now.Hardware is { Os: HostOs.Linux } && gpu?.Vendor == GpuVendor.Amd
                && now.Options.Any(o => o.Build.Engine == LocalEngineKind.ExLlamaV3 && o.Verdict != LocalBuildVerdict.EngineNotAllowed))
                notes.Add(Loc.Get("local_ai_exl3_amd_untested"));
            if (notes.All(n => n == null) && gpu is { Vendor: GpuVendor.Nvidia, IsBlackwell: true }
                && now.Options.Any(o => o.Build.Engine == LocalEngineKind.Basalt && o.Verdict != LocalBuildVerdict.EngineNotAllowed))
                notes.Add(Loc.Get("local_ai_basalt_untested"));
            CudaNote.Text = string.Join("\n", notes.OfType<string>());
            CudaNote.IsVisible = CudaNote.Text.Length > 0;
            var usable = now.Hardware != null && !NoEngine(now);
            ModelPanel.IsVisible = TuningPanel.IsVisible = usable;
            if (usable) PaintModels(now);
            PaintTuning(now, gpu);
            PaintStress(now);
            PaintReset(now);
        }
        finally { _painting = false; }
    }

    private string? CudaText(LocalEngineKind engine, string key) => _manager.CudaProblem(engine) switch
    {
        null => null,
        { DriverDisplay: { } driver } => Loc.GetF(key + "_driver_fmt", driver),
        { Kind: CudaProblemKind.SystemTooOld } => Loc.Get(key + "_system"),
        _ => Loc.Get(key + "_card"),
    };

    // ---- Status ----

    private void PaintStatus(LocalAiSnapshot now)
    {
        var status = StatusOf(now);
        StatusIcon.Kind = status.Icon;
        if (_statusWarn != status.Warn)
        {
            _statusWarn = status.Warn;
            StatusIcon[!IconGlyph.ForegroundProperty] = this.GetResourceObservable(status.Warn ? "IconWarnBrush" : "PinkBrush").ToBinding();
        }
        if (StatusTitle.Text != status.Title) StatusTitle.Text = status.Title;
        StatusDetail.Text = status.Detail;
        StatusDetail.IsVisible = status.Detail.Length > 0;

        _do = status.Do;
        // A cancel takes a moment, and until it is done a new download would be ignored.
        _cancelling &= now.Download is { Active: true };
        MainButton.IsEnabled = !_cancelling;
        MainButton.Opacity = _cancelling ? 0.5 : 1;
        MainButton.IsVisible = status.Button != null;
        Label(MainButton, status.Button);
        if (this.TryFindResource(status.Quiet ? "SecondaryButton" : "ActionButton", out var theme)) MainButton.Theme = theme as ControlTheme;

        Progress.IsVisible = now is { Download.Active: true, Reset: not { Active: true } };
        Progress.IsIndeterminate = now.Download is { Active: true, Progress.Unpacking: true };
        if (now.Download is { Active: true, Progress: { Total: > 0 } p }) Progress.Value = (double)p.Received / p.Total;
        else Progress.Value = 0;

        PaintTerms(!now.SelectedInstalled && now.Selected is { } selected && status.Button != null && now.Download is not { Active: true }
            ? _manager.EngineTerms(selected.Build) : []);

        var selectedRunning = _preview == null && now.SelectedInstalled && now.Engine.State == EngineState.Ready;
        SpeedText.IsVisible = selectedRunning;
        SpeedText.Text = now.TokensPerSecond is not { } speed ? Loc.Get("local_ai_speed_wait")
            : Loc.GetF(speed < LocalModelPicker.MinTokensPerSecond ? "local_ai_speed_slow_fmt" : "local_ai_speed_fmt",
                Math.Floor(speed), LocalModelPicker.MinTokensPerSecond);
    }

    private void PaintTerms(IReadOnlyList<string> terms)
    {
        TermsPanel.IsVisible = terms.Count > 0;
        if (terms.SequenceEqual(TermsLinks.Children.Select(link => (string)link.Tag!))) return;   // new links would lose the focus
        TermsLinks.Children.Clear();
        foreach (var url in terms)
        {
            var text = NewText(12, "PinkBrush");
            (text.Text, text.TextDecorations) = (url, TextDecorations.Underline);
            var link = new SafeHyperlinkButton { Content = text, NavigateUri = new Uri(url), Tag = url, Padding = new Thickness(0, 4, 0, 0) };
            AutomationProperties.SetName(link, url);
            TermsLinks.Children.Add(link);
        }
    }

    private Status StatusOf(LocalAiSnapshot now)
    {
        if (now.Reset is { Active: true }) return new(IconKind.HourglassHalf, Loc.Get("local_ai_reset_busy"));
        if (now.Download is { Active: true } download) return Downloading(now, download);
        _rate = null;
        if (now.Hardware == null) return new(IconKind.HourglassHalf, Loc.Get("local_ai_checking"));
        // Before a panic: the user must know that the engine is still there.
        if (now.Engine is { State: EngineState.Broken, Fault: EngineFault.CouldNotStop })
            return new(IconKind.Warning, Loc.Get("local_ai_broken"), Loc.Get("local_ai_stuck_detail"), Loc.Get("btn_try_again"), Start, Warn: true);
        if (NoEngine(now)) return new(IconKind.Warning, Loc.Get("local_ai_no_card"), Loc.Get("local_ai_no_card_detail"), Warn: true);
        if (now.Selected is not { } selected)
            return KnowsVram(now) ? new(IconKind.Warning, Loc.Get("local_ai_full"), Loc.Get("local_ai_full_detail"), Warn: true)
                : new(IconKind.QuestionCircle, Loc.Get("local_ai_pick"), Loc.Get("local_ai_pick_detail"));

        var build = selected.Build;
        long? bytes = null, space = null;
        long DownloadSize() => bytes ??= _manager.DownloadBytes(build) ?? build.DownloadBytes;
        long SpaceNeeded() => space ??= _manager.SpaceNeeded(build) ?? DownloadSize();   // more than the download when an engine is unpacked too
        void Download() => _ = _manager.DownloadAsync(selected.Id);
        var (go, act) = now.SelectedInstalled ? (Loc.Get("btn_start"), (Action)Start) : (Loc.GetF("local_ai_btn_download_fmt", Bytes(DownloadSize())), Download);

        var misfit = selected.Verdict is LocalBuildVerdict.NotEnoughVram or LocalBuildVerdict.NotEnoughRam;
        var misfitDetail = selected.Verdict == LocalBuildVerdict.NotEnoughRam ? "local_ai_no_ram_detail" : "local_ai_no_fit_detail";

        if (now.InUseElsewhere)
            return new(IconKind.Warning, Loc.Get("local_ai_in_use"), Loc.Get("local_ai_in_use_detail"), Loc.Get("btn_try_again"), act, Warn: true);
        if (now.FolderBlocked)
            return new(IconKind.Warning, Loc.Get("local_ai_blocked"), Loc.Get("local_ai_blocked_detail"), Loc.Get("btn_try_again"), act, Warn: true);
        if (selected.Verdict == LocalBuildVerdict.EngineNotAllowed)
            return new(IconKind.Warning, Loc.Get("local_ai_no_engine"), Loc.Get("local_ai_no_engine_detail"), Warn: true);
        // Before a panic: this download was started after it, because a panic clears an older error.
        if (!now.SelectedInstalled && now.Download is { Error: { } error } && now.Download.BuildId == selected.Id)
        {
            var key = (error as DownloadException)?.Reason switch
            {
                DownloadFailure.DiskFull => "local_ai_disk",
                DownloadFailure.Network => "local_ai_offline",
                DownloadFailure.Mismatch => "local_ai_damaged",
                _ => "local_ai_failed",
            };
            return new(IconKind.Warning, Loc.Get(key), Loc.GetF(key + "_detail", Bytes(SpaceNeeded())), Loc.Get("btn_try_again"), Download, Warn: true);
        }
        if (now.Panicked) return new(IconKind.Prohibited, Loc.Get("local_ai_panic"), Loc.Get("local_ai_panic_detail"), go, act, Warn: true);
        if (!now.SelectedInstalled)
        {
            var running = _preview != null && now.Engine.State == EngineState.Ready ? Read(null).Selected?.Model.Name : null;
            return new(IconKind.ArrowDownload, Loc.GetF("local_ai_missing_fmt", selected.Model.Name),
                (misfit ? Loc.Get(misfitDetail) : running == null ? Loc.Get("local_ai_missing_detail") : Loc.GetF("local_ai_keeps_fmt", running))
                    + (SpaceNeeded() > DownloadSize() ? " " + Loc.GetF("local_ai_space_fmt", Bytes(SpaceNeeded())) : ""),
                go, act, Quiet: misfit, Warn: misfit);
        }
        return now.Engine.State switch
        {
            EngineState.Ready => new(IconKind.CheckmarkCircle, Loc.GetF("local_ai_running_fmt", selected.Model.Name), "", Loc.Get("btn_stop"), _manager.Stop, Quiet: true),
            EngineState.Starting => new(IconKind.HourglassHalf, Loc.GetF("local_ai_loading_fmt", selected.Model.Name), Loc.Get("local_ai_loading_detail"),
                Loc.Get("btn_stop"), _manager.Stop, Quiet: true),
            EngineState.Restarting => new(IconKind.HourglassHalf, Loc.Get("local_ai_restarting"), Loc.Get("local_ai_loading_detail"),
                Loc.Get("btn_stop"), _manager.Stop, Quiet: true),
            EngineState.Broken => new(IconKind.Warning, Loc.Get("local_ai_broken"), EngineErrorDetail(now.Engine), Loc.Get("btn_try_again"), Start, Warn: true),
            _ => new(IconKind.Play, Loc.GetF("local_ai_ready_fmt", selected.Model.Name), Loc.Get(misfit ? misfitDetail : now.IsProvider ? "local_ai_ready_detail" : "local_ai_ready_switch_detail"),
                go, act, Quiet: misfit, Warn: misfit),
        };
    }

    private static string EngineErrorDetail(EngineStatus engine)
    {
        var detail = Loc.Get("local_ai_broken_detail");
        var parts = new List<string>();
        if (engine.Fault != EngineFault.None) parts.Add(engine.Fault.ToString());
        if (engine.ExitCode is { } code) parts.Add($"exit {code}");
        var tail = engine.Output?.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (!string.IsNullOrWhiteSpace(tail)) parts.Add(tail.Trim());
        return parts.Count == 0 ? detail : $"{detail}\n{string.Join(": ", parts)}";
    }

    private static void Label(Button button, string? text)
    {
        if ((button.Content as TextBlock)?.Text != text) button.Content = new TextBlock { Text = text };
        AutomationProperties.SetName(button, text);
    }

    private Status Downloading(LocalAiSnapshot now, LocalDownloadState download)
    {
        if (download.Progress.Unpacking)
            return new(IconKind.HourglassHalf, Loc.Get("local_ai_unpacking"), Loc.Get("local_ai_unpacking_detail"), Loc.Get("btn_cancel"), Cancel, Quiet: true);
        var (received, total) = (download.Progress.Received, download.Progress.Total);
        var speed = (_rate ??= new()).Add(Environment.TickCount64, received);
        var name = now.Options.FirstOrDefault(o => o.Id == download.BuildId)?.Model.Name ?? download.BuildId;
        var detail = total <= 0 ? "" : Loc.GetF("local_ai_progress_fmt", Bytes(received), Bytes(total))
            + (speed is > 0 and var s ? $" ({DownloadRate.FormatRate(s)})" : "");
        return new(IconKind.ArrowDownload, download.IsEngine ? Loc.Get("local_ai_getting_engine") : Loc.GetF("local_ai_getting_fmt", name),
            detail, Loc.Get("btn_cancel"), Cancel, Quiet: true);
    }

    private void Cancel()
    {
        _cancelling = true;
        _manager.CancelDownload();
    }

    private void Start()
    {
        OllamaNotice.MarkNotFormerOllama();
        _manager.Start();
        ProviderChanged?.Invoke();
    }

    private void MainButton_Click(object? sender, RoutedEventArgs e)
    {
        // The button turns into Cancel or Stop at once, which the second half of a double click must not press.
        if (Environment.TickCount64 - _lastPress < 500) return;
        _lastPress = Environment.TickCount64;
        _do?.Invoke();
        Queue();
    }

    // ---- Stress test ----

    private static string StepName(string step) => Loc.Get("local_ai_stress_step_" + step);

    private void PaintStress(LocalAiSnapshot now)
    {
        var stress = now.Stress;
        var active = stress is { Active: true };
        var crashed = active ? null : stress?.Unfinished;
        var ready = now.Engine.State == EngineState.Ready && _preview == null;
        StressPanel.IsVisible = active || crashed != null || (now.Selected != null && now.SelectedInstalled);
        if (!StressPanel.IsVisible) return;

        var busy = !active && Busy();
        var result = active || crashed != null ? null : stress?.Result;
        var text = active ? stress!.Progress is { } p ? Loc.GetF("local_ai_stress_progress_fmt", p.Index + 1, p.Count, StepName(p.Step)) : Loc.Get("local_ai_stress_preparing")
            : crashed != null ? Loc.GetF("local_ai_stress_crashed_fmt", StepName(crashed.At))
            : stress?.LastEnd switch
            {
                LocalStressEnd.Cancelled => Loc.Get("local_ai_stress_cancelled"),
                LocalStressEnd.LoadFailed => Loc.Get("local_ai_stress_load_failed"),
                LocalStressEnd.CouldNotSave => Loc.Get("local_ai_stress_not_saved"),
                _ => result switch
                {
                    { End: LocalStressEnd.Completed } => string.Join(" ", [Loc.Get(result.DropsFrames ? "local_ai_stress_drops" : LeftOut(result.Parts).Any() ? "local_ai_stress_ok_part" : "local_ai_stress_ok"),
                        Loc.GetF("local_ai_stress_see_fmt", Loc.Get("local_ai_choose_title"))]),
                    { End: LocalStressEnd.LowRam } => Loc.GetF("local_ai_stress_low_ram_fmt", StepName(result.At)),
                    { End: LocalStressEnd.EngineFailed } => Loc.GetF("local_ai_stress_engine_fmt", StepName(result.At)),
                    _ => Loc.Get("local_ai_stress_text"),
                },
            };
        if (!active && crashed == null && (busy || !ready)) text += " " + Loc.Get(busy ? "local_ai_stress_busy" : "local_ai_stress_start_first");
        if (StressText.Text != text) StressText.Text = text;

        StressProgress.IsVisible = active;
        StressProgress.Maximum = stress?.Progress?.Count ?? 1;
        StressProgress.Value = stress?.Progress?.Index ?? 0;
        Label(StressButton, Loc.Get(active ? "btn_cancel" : "local_ai_stress_btn"));
        StressButton.IsVisible = active || (ready && !busy);
        StressButton.IsEnabled = active || !_asking;
        DismissButton.IsVisible = crashed != null;
        var lighter = crashed == null ? null : stress!.Lighter;
        LighterButton.IsVisible = lighter != null;
        if (lighter != null)
            Label(LighterButton, lighter.BuildId is { } id ? Loc.GetF("local_ai_stress_lighter_model_fmt", now.Options.FirstOrDefault(o => o.Id == id) is { } o ? NameOf(o) : id)
                : lighter.Context is { } context ? Loc.GetF("local_ai_stress_lighter_context_fmt", $"{context / 1024}k")
                : Loc.GetF("local_ai_stress_lighter_reserve_fmt", Gb(lighter.ReserveMib ?? 0)));
    }

    private async void StressButton_Click(object? sender, RoutedEventArgs e)
    {
        if (Read(null).Stress is { Active: true }) { CancelStress(); return; }
        if (_asking) return;
        _asking = true;
        try
        {
            var panicBefore = ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount;
            var load = await Prepare();
            if (_closed || ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount != panicBefore) return;
            if (!await Ask(Loc.Get("local_ai_stress_ask_title"), Question(load))) return;
            if (_closed || ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount != panicBefore || Busy()) return;   // something may have started behind the question; the repaint says so
            var test = Stress(load);
            _asking = false;
            using (LocalStressLoad.EscapeEnds(CancelStress)) await test;
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Local AI: the stress test could not start"); }
        finally { _asking = false; Queue(); }
    }

    private static string Question(LocalStressLoad load)
    {
        // A step is 45 seconds, plus its start and the last reply: about a minute.
        return string.Join("\n\n", [Loc.GetF("local_ai_stress_ask_fmt", load.Steps.Count, LocalStressLoad.StopKey), .. LeftOut(load.Parts)]);
    }

    private static IEnumerable<string> LeftOut(LocalStressParts? parts)
    {
        if (parts == null) yield break;
        if (parts.Videos == 0) yield return Loc.Get("local_ai_stress_no_videos");
        else if (parts.Videos < LocalStressLoad.MostVideos) yield return Loc.GetF("local_ai_stress_few_videos_fmt", parts.Videos, LocalStressLoad.MostVideos);
        if (!parts.Pictures) yield return Loc.Get("local_ai_stress_no_pictures");
        if (!parts.Reading) yield return Loc.Get("local_ai_stress_no_reading");
    }

    private void LighterButton_Click(object? sender, RoutedEventArgs e)
    {
        if (Read(null).Stress?.Lighter is not { } lighter) return;
        _preview = null;
        if (lighter.BuildId is { } id) _manager.Choose(id);
        else if (lighter.Context is { } context) _manager.SetContext(context);
        else if (lighter.ReserveMib is { } reserve) _manager.SetReserve(reserve);
        _manager.DismissUnfinishedStress();
        Queue();
    }

    private void DismissButton_Click(object? sender, RoutedEventArgs e)
    {
        _manager.DismissUnfinishedStress();
        Queue();
    }

    // ---- Reset ----

    private void PaintReset(LocalAiSnapshot now)
    {
        ModelPanel.IsEnabled = TuningPanel.IsEnabled = ResetButton.IsEnabled = now.Reset is not { Active: true };
        ResetButton.Opacity = ResetButton.IsEnabled ? 1 : 0.5;
        ResetLeft.IsVisible = now.Reset is { Left.Count: > 0 };
        ResetLeft.Text = ResetLeft.IsVisible ? Loc.GetF("local_ai_reset_left_fmt", string.Join("\n", now.Reset!.Left)) : "";
    }

    private async void ResetButton_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var panicBefore = ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount;
            if (!await Ask(Loc.Get("local_ai_reset_title"), Loc.Get("local_ai_reset_text"))) return;
            if (_closed || ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount != panicBefore) return;
            var models = _manager.HasModels && await Ask(Loc.Get("local_ai_reset_models_title"), Loc.Get("local_ai_reset_models_text"));
            if (_closed || ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount != panicBefore) return;
            _preview = null;
            await _manager.ResetAsync(models);
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Local AI: the reset could not start"); }
    }

    // ---- Models ----

    private void PaintModels(LocalAiSnapshot now)
    {
        if (_rows.Count == 0)
        {
            ModelList.Children.Clear();
            OtherList.Children.Clear();
            foreach (var option in now.Options.OrderBy(o => o.CardGb)) AddRow(option);
        }
        // Set here, because a language change repaints but keeps the rows.
        foreach (var cells in _heads)
            for (var i = 0; i < cells.Length; i++) cells[i].Text = Loc.Get(Headings[i]);

        bool HasModel(LocalModelBuild b) => now.InstalledBuilds?.Contains(b.Id) ?? _manager.HasModel(b);
        var selectedRunning = _preview == null && now.SelectedInstalled && now.Engine.State == EngineState.Ready;
        foreach (var option in now.Options)
        {
            if (!_rows.TryGetValue(option.Id, out var row)) continue;
            List<string> notes = [VerdictText(option, now)];
            if (option.Offload != null && now.Stress?.Measured?.GetValueOrDefault(option.Id)?.TokensPerSecond == null
                && (option.Id != now.Selected?.Id || !selectedRunning || now.TokensPerSecond == null))
                notes.Add(Loc.Get("local_ai_speed_unknown"));
            if (HasModel(option.Build)) notes.Add(Loc.Get("local_ai_downloaded"));
            row.Detail.Text = string.Join(" · ", notes);
            row.Recommended.IsVisible = option.Id == now.Recommended?.Id;
            row.Recommended.Text = Loc.Get("local_ai_recommended");
            if (row.Recommended.IsVisible) notes.Insert(0, row.Recommended.Text);

            var need = option.Vram;
            string?[] figures = [null, null, Gb(need.Mib), need.RamMib > 0 ? Gb(need.RamMib) : null, need.RamMib > 0 ? Gb(need.FreeRamMib) : null];
            List<string> spoken = [$"{NameOf(option)}, {string.Join(", ", notes)}", $"{Loc.Get(Headings[0])}: {option.CardGb} GB"];
            for (var i = 2; i < figures.Length; i++)
            {
                var measured = need.Measured && i == 2;   // the catalog measured graphics memory only
                row.Cells[i].Text = figures[i] == null ? "-" : measured ? figures[i] : $"≈ {figures[i]}";
                var said = figures[i] == null ? Loc.Get("local_ai_none") : measured ? figures[i]! : $"{figures[i]} ({Loc.Get("local_ai_estimated")})";
                AutomationProperties.SetName(row.Cells[i], said);
                spoken.Add($"{Loc.Get(Headings[i])}: {said}");
            }
            spoken.Add($"{Loc.Get(Headings[5])}: {row.Cells[5].Text}");
            AutomationProperties.SetName(row.Radio, string.Join(", ", spoken));

            row.Radio.IsEnabled = option.Verdict != LocalBuildVerdict.EngineNotAllowed;
            row.Radio.Opacity = row.Radio.IsEnabled ? 1 : 0.6;
            row.Radio.IsChecked = option.Id == now.Selected?.Id;
        }
        EstimatedNote.IsVisible = now.Options.Any(o => !o.Vram.Measured || o.Vram.RamMib > 0);

        // Only what runs here is on offer, plus the picked row, plus one row for a downloaded model that does not run now.
        var running = now.Options.Where(o => o.Verdict == LocalBuildVerdict.Fits).Select(o => o.Build.Id).ToHashSet();
        var offered = now.Options.Where(o => o.Verdict == LocalBuildVerdict.Fits || o.Id == now.Selected?.Id
            || (o.Offload == null && !running.Contains(o.Build.Id) && HasModel(o.Build))).Select(o => o.Id).ToHashSet();
        var (shown, hidden) = (0, 0);
        foreach (var (id, row) in _rows)
        {
            var (list, index) = offered.Contains(id) ? (ModelList, shown++) : (OtherList, hidden++);
            if (row.Radio.Parent == list) continue;
            var focused = row.Radio.IsFocused;
            (row.Radio.Parent as Panel)?.Children.Remove(row.Radio);
            list.Children.Insert(index, row.Radio);
            if (focused) row.Radio.Focus();
        }
        ModelHead.IsVisible = shown > 0;
        Others.IsVisible = hidden > 0;
        var header = Loc.GetF("local_ai_others_fmt", hidden);
        if (Others.Header as string != header) Others.Header = header;
        AutomationProperties.SetName(Others, header);
        PaintChoice(now);
    }

    // ---- What to pick when ----

    private void PaintChoice(LocalAiSnapshot now)
    {
        var results = (now.Stress?.Results ?? []).ToLookup(r => r.Build);
        var advice = LocalModelPicker.Explain(now.Options, now.Selected?.Id, results.Select(r => r.Key).ToHashSet(), now.Stress?.Measured);
        // With an unknown card every model seems to fit, so only the test results say anything.
        if (!KnowsVram(now)) advice = advice.Where(a => results.Contains(a.Option.Id)).Select(a => new LocalPickAdvice(a.Option, LocalPickReason.None)).ToList();
        foreach (var row in _rows.Values) AutomationProperties.SetHelpText(row.Radio, "");
        ChoicePanel.IsVisible = results.Count > 0 || advice.Count(a => a.Option.Runs) > 1;
        if (!ChoicePanel.IsVisible) return;

        ChoiceText.Text = Loc.GetF("local_ai_choose_fmt", Loc.Get("local_ai_recommended"));
        while (ChoiceList.Children.Count > advice.Count) ChoiceList.Children.RemoveAt(advice.Count);
        while (ChoiceList.Children.Count < advice.Count)
        {
            var (name, when) = (NewText(13, "TextLightBrush"), NewText(13, "PinkBrush"));
            name.FontWeight = FontWeight.SemiBold;
            ChoiceList.Children.Add(new StackPanel { Margin = new Thickness(0, 12, 0, 0), Spacing = 2, Children = { name, when, NewText(12, "TextSecondaryBrush") } });
        }
        foreach (var (item, row) in advice.Zip(ChoiceList.Children.Cast<StackPanel>()))
        {
            var texts = row.Children.Cast<TextBlock>().ToList();
            texts[0].Text = $"{NameOf(item.Option)} · {Loc.Get(Headings[0])}: {item.Option.CardGb} GB";
            texts[1].Text = string.Join(" ", WhenToPick(item, now));
            texts[1].IsVisible = texts[1].Text!.Length > 0;
            if (_rows.TryGetValue(item.Option.Id, out var choice)) AutomationProperties.SetHelpText(choice.Radio, texts[1].Text);
            var tests = results[item.Option.Id].Select(ResultText).ToList();
            var ctx = Math.Min(item.Option.Vram.Context, item.Option.Model.MaxContext);
            if (results[item.Option.Id].All(r => r.Context != ctx)) tests.Insert(0, Loc.GetF("local_ai_not_tested_fmt", $"{ctx / 1024}k"));
            texts[2].Text = string.Join("\n", [string.Join(" ", Facts(item.Option, now)), .. tests]);
        }
    }

    private static IEnumerable<string> WhenToPick(LocalPickAdvice item, LocalAiSnapshot now)
    {
        if (!item.Option.Runs) yield return VerdictText(item.Option, now);
        if (item.Reasons.HasFlag(LocalPickReason.BestRoleplay)) yield return Loc.Get("local_ai_pick_best");
        if (item.Reasons.HasFlag(LocalPickReason.BestOnCard)) yield return Loc.Get("local_ai_pick_on_card");
        if (item.Reasons.HasFlag(LocalPickReason.MostRoom)) yield return Loc.Get("local_ai_pick_room");
        if (item.Reasons.HasFlag(LocalPickReason.Between)) yield return Loc.Get("local_ai_pick_between");
        if (item.Better is { } better) yield return Loc.GetF("local_ai_pick_better_fmt", NameOf(better));
    }

    private static IEnumerable<string> Facts(LocalBuildOption option, LocalAiSnapshot now)
    {
        yield return option.Model.RpScore is { } score ? Loc.GetF(option.Model.RpScoreEstimated ? "local_ai_score_estimated_fmt" : "local_ai_score_fmt", $"{score:0.0}")
            : Loc.Get("local_ai_score_none");
        var need = option.Vram;
        yield return need.RamMib == 0 ? Loc.Get("local_ai_on_card")
            : Loc.GetF("local_ai_in_ram_fmt", $"≈ {Gb(need.FreeRamMib)}", now.FreeRamMib is { } ram ? Gb(ram) : Loc.Get("local_ai_unknown"));
        if (now.FreeVramMib - need.Mib is >= 0 and var room) yield return Loc.GetF("local_ai_room_fmt", (need.Measured ? "" : "≈ ") + Gb(room));
    }

    private static string ResultText(LocalStressRun run)
    {
        List<string> said = [Loc.GetF("local_ai_tested_fmt", $"{run.Context / 1024}k")];
        switch (run.End)
        {
            case LocalStressEnd.LowRam: said.Add(Loc.GetF("local_ai_stress_low_ram_fmt", StepName(run.At))); break;
            case LocalStressEnd.EngineFailed: said.Add(Loc.GetF("local_ai_stress_engine_fmt", StepName(run.At))); break;
            case LocalStressEnd.Completed:
                string Lowest(long? mib) => mib is { } m ? Gb(m) : Loc.Get("local_ai_unknown");
                var slow = run.TokensPerSecond < LocalModelPicker.MinTokensPerSecond;
                said.Add(Loc.GetF("local_ai_stress_figures_fmt", run.TokensPerSecond is { } speed ? Math.Floor(speed) : Loc.Get("local_ai_unknown"),
                    Math.Ceiling((run.Steps.Max(s => s.Frames?.DroppedShare) ?? 0) * 100), Lowest(run.LowestFreeVramMib), Lowest(run.LowestFreeRamMib)));
                if (run.DropsFrames) said.Add(Loc.Get("local_ai_stress_drops"));
                if (slow) said.Add(Loc.GetF("local_ai_means_slow_fmt", LocalModelPicker.MinTokensPerSecond));
                if (!run.DropsFrames && !slow) said.Add(Loc.Get(LeftOut(run.Parts).Any() ? "local_ai_means_part" : "local_ai_means_ok"));
                said.AddRange(LeftOut(run.Parts));
                break;
            default: said.Add(Loc.GetF("local_ai_means_crash_fmt", StepName(run.At))); break;
        }
        return string.Join(" ", said);
    }

    private void AddRow(LocalBuildOption option)
    {
        var cells = NewCells(13, "TextLightBrush");
        cells[0].Text = $"{option.CardGb} GB";
        cells[1].Text = NameOf(option);
        cells[5].Text = Bytes(option.Build.DownloadBytes);
        cells[0].FontWeight = cells[1].FontWeight = FontWeight.SemiBold;
        var (recommended, detail) = (NewText(12, "PinkBrush"), NewText(12, "TextSecondaryBrush"));
        recommended.FontWeight = FontWeight.Bold;
        var radio = new RadioButton
        {
            GroupName = "LocalAiModel", Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = TableRow(cells, new StackPanel { Children = { cells[1], recommended, detail } }),
        };
        radio.IsCheckedChanged += (_, _) => { if (!_painting && radio.IsChecked == true) Pick(option); };
        _rows[option.Id] = new(radio, cells, recommended, detail);
    }

    private TextBlock[] NewCells(double size, string brush) => Headings.Select(_ => NewText(size, brush)).ToArray();

    private TextBlock NewText(double size, string brush)
    {
        var text = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        text[!TextBlock.ForegroundProperty] = this.GetResourceObservable(brush).ToBinding();
        return text;
    }

    private static Grid TableRow(TextBlock[] cells, Control model)
    {
        var grid = new Grid { ColumnDefinitions = new(TableColumns) };
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = i == 1 ? model : cells[i];
            Grid.SetColumn(cell, i);
            if (i > 1) (cells[i].TextAlignment, cell.Margin) = (TextAlignment.Right, new Thickness(10, 0, 0, 0));
            grid.Children.Add(cell);
        }
        return grid;
    }

    private void Pick(LocalBuildOption option)
    {
        _preview = Read(option.Id).SelectedInstalled ? null : option.Id;
        if (_preview == null) _manager.Choose(option.Id);
        Queue();
    }

    /// <summary>A model with two builds shows which engine each one is for.</summary>
    private static string NameOf(LocalBuildOption o) => o.Model.Builds.Count > 1
        ? $"{o.Model.Name} ({EngineLabel(o.Build.Engine)})" : o.Model.Name;

    private static string EngineLabel(LocalEngineKind engine) => engine switch
    {
        LocalEngineKind.LlamaCpp => "llama.cpp",
        LocalEngineKind.ExLlamaV3 => "ExLlamaV3",
        LocalEngineKind.Basalt => "Basalt",
        _ => engine.ToString(),
    };

    private static string VerdictText(LocalBuildOption option, LocalAiSnapshot now) => Loc.Get(option.Verdict switch
    {
        LocalBuildVerdict.Fits => KnowsVram(now) && (option.Offload == null || now.Hardware?.AvailableRamMib != null) ? "local_ai_fits" : "local_ai_fit_unknown",
        LocalBuildVerdict.EngineNotAllowed => "local_ai_no_engine",
        LocalBuildVerdict.ContextTooLong => "local_ai_context_long",
        LocalBuildVerdict.NotEnoughVram => "local_ai_no_fit",
        LocalBuildVerdict.NotEnoughRam => "local_ai_no_ram",
        LocalBuildVerdict.TooSlow => "local_ai_slow",
        _ => "local_ai_drops",
    });

    // ---- Sliders ----

    private void PaintTuning(LocalAiSnapshot now, GpuInfo? gpu)
    {
        var maxCtx = Math.Min(LocalAiManager.MaxContext, now.Selected?.Model.MaxContext ?? LocalAiManager.MaxContext);
        ContextSlider.Minimum = Math.Min(LocalAiManager.MinContext, maxCtx);
        ContextSlider.Maximum = maxCtx;
        ContextSlider.Value = now.Context;
        ContextValue.Text = $"{now.Context / 1024}k";
        ReserveSlider.Maximum = Math.Max(1024, (gpu?.TotalVramMib ?? 8192) / 512 * 512);
        ReserveSlider.Value = now.ReserveMib;
        ReserveValue.Text = Gb(now.ReserveMib);

        Figures.IsVisible = now is { Selected: not null, Vram: not null };
        if (now is not { Selected: { } selected, Vram: { } vram }) return;
        string Marked(string figure, bool estimated) => $"{figure} ({Loc.Get(estimated ? "local_ai_estimated" : "local_ai_measured")})";
        NeedsText.Text = Marked(Gb(vram.NeededMib), vram.NeededEstimated);
        RamPanel.IsVisible = vram.RamMib > 0;
        RamText.Text = Marked(Gb(vram.RamMib), estimated: true);
        // An offloaded model keeps its graphics memory about the same: what grows is the part in RAM.
        var least = selected.VramAt(LocalAiManager.MinContext);
        var (extra, extraRam) = (Gb(Math.Max(0, vram.NeededMib - least.Mib)), Math.Max(0, vram.RamMib - least.RamMib));
        var moved = Marked(Loc.GetF("local_ai_extra_ram_fmt", Gb(extraRam)), estimated: true);
        ExtraText.Text = extraRam == 0 ? extra : extra == Gb(0) ? moved : $"{extra} + {moved}";
        LeftText.Text = vram.LeftMib switch
        {
            null => Loc.Get("local_ai_unknown"),
            var tested when vram.LeftMeasured => Marked(tested < 0 ? Loc.GetF("local_ai_short_fmt", Gb(-tested.Value)) : Gb(tested.Value), estimated: false),
            // The need is part of this figure, so an estimated need makes it an estimate too.
            < 0 and var left => Marked(Loc.GetF("local_ai_short_fmt", Gb(-left)), vram.LeftEstimated || vram.NeededEstimated),
            var left => Marked(Gb(left.Value), vram.LeftEstimated || vram.NeededEstimated),
        };
        var leftWarn = vram.LeftMib < 0;
        if (_leftWarn != leftWarn)
        {
            _leftWarn = leftWarn;
            LeftText[!TextBlock.ForegroundProperty] = this.GetResourceObservable(leftWarn ? "IconWarnBrush" : "TextLightBrush").ToBinding();
        }
    }

    private void ContextSlider_Changed(object? sender, RangeBaseValueChangedEventArgs e) { if (!_painting && _watch != null) _manager.SetContext((int)e.NewValue); }
    private void ReserveSlider_Changed(object? sender, RangeBaseValueChangedEventArgs e) { if (!_painting && _watch != null) _manager.SetReserve((int)e.NewValue); }

    private static bool NoEngine(LocalAiSnapshot now) => now.Options.All(o => o.Verdict == LocalBuildVerdict.EngineNotAllowed);
    private static bool KnowsVram(LocalAiSnapshot now) => now.Hardware?.Gpus.FirstOrDefault() is { } gpu && (gpu.FreeVramMib ?? gpu.TotalVramMib) != null;
    private static string Gb(long mib) => $"{mib / 1024.0:0.0} GB";
    private static string Bytes(long bytes) => DownloadRate.FormatBytes(bytes);
}
