using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion;

/// <summary>Local AI on Companion > AI. It paints <see cref="LocalAiManager.Snapshot"/> and calls the manager; it decides nothing else.</summary>
public partial class LocalAiSection : UserControl
{
    private sealed record Status(IconKind Icon, string Title, string Detail = "", string? Button = null, Action? Do = null,
        bool Quiet = false, bool Warn = false);
    private sealed record Row(RadioButton Radio, TextBlock Detail);

    private readonly LocalAiManager _manager;
    private readonly Dictionary<string, Row> _rows = [];
    private TopLevel? _topLevel;
    private IDisposable? _visibility, _watch;
    private DownloadRate? _rate;
    private Action? _do;
    private string? _preview;   // picked but not downloaded: choosing it for real would stop the model that runs now
    private bool _painting, _cancelling, _closed;
    private bool? _statusWarn, _leftWarn;
    private int _queued;
    private long _lastPress;

    /// <summary>Tests show a state without bringing a manager into it.</summary>
    internal Func<string?, LocalAiSnapshot> Read { get; set; }

    /// <summary>Start made Local the chat provider.</summary>
    public event Action? ProviderChanged;

    public LocalAiSection() : this(LocalAiHead.Manager) { }

    internal LocalAiSection(LocalAiManager manager)
    {
        _manager = manager;
        Read = manager.Snapshot;
        InitializeComponent();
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
            var usable = now.Hardware != null && !NoEngine(now);
            ModelPanel.IsVisible = TuningPanel.IsVisible = usable;
            if (usable) PaintModels(now);
            PaintTuning(now, gpu);
        }
        finally { _painting = false; }
    }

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

        Progress.IsVisible = now.Download is { Active: true };
        if (now.Download is { Active: true, Progress: { Total: > 0 } p }) Progress.Value = (double)p.Received / p.Total;
        else Progress.Value = 0;

        SpeedText.IsVisible = now.Engine.State == EngineState.Ready;
        SpeedText.Text = now.TokensPerSecond is not { } speed ? Loc.Get("local_ai_speed_wait")
            : Loc.GetF(speed < LocalModelPicker.MinTokensPerSecond ? "local_ai_speed_slow_fmt" : "local_ai_speed_fmt",
                Math.Round(speed), LocalModelPicker.MinTokensPerSecond);
    }

    private Status StatusOf(LocalAiSnapshot now)
    {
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
        string? size = null;
        string Size() => size ??= Bytes(_manager.DownloadBytes(build) ?? build.DownloadBytes);
        void Download() => _ = _manager.DownloadAsync(build.Id);
        var (go, act) = now.SelectedInstalled ? (Loc.Get("btn_start"), (Action)Start) : (Loc.GetF("local_ai_btn_download_fmt", Size()), Download);

        var misfit = selected.Verdict == LocalBuildVerdict.NotEnoughVram;

        if (now.InUseElsewhere)
            return new(IconKind.Warning, Loc.Get("local_ai_in_use"), Loc.Get("local_ai_in_use_detail"), Loc.Get("btn_try_again"), act, Warn: true);
        if (selected.Verdict == LocalBuildVerdict.EngineNotAllowed)
            return new(IconKind.Warning, Loc.Get("local_ai_no_engine"), Loc.Get("local_ai_no_engine_detail"), Warn: true);
        if (now.Panicked) return new(IconKind.Prohibited, Loc.Get("local_ai_panic"), Loc.Get("local_ai_panic_detail"), go, act, Warn: true);
        if (!now.SelectedInstalled)
        {
            if (now.Download is { Error: { } error } && now.Download.BuildId == build.Id)
            {
                var key = (error as DownloadException)?.Reason switch
                {
                    DownloadFailure.DiskFull => "local_ai_disk",
                    DownloadFailure.Network => "local_ai_offline",
                    DownloadFailure.Mismatch => "local_ai_damaged",
                    _ => "local_ai_failed",
                };
                return new(IconKind.Warning, Loc.Get(key), Loc.GetF(key + "_detail", Size()), Loc.Get("btn_try_again"), Download, Warn: true);
            }
            var running = _preview != null && now.Engine.State == EngineState.Ready ? Read(null).Selected?.Model.Name : null;
            return new(IconKind.ArrowDownload, Loc.GetF("local_ai_missing_fmt", selected.Model.Name),
                misfit ? Loc.Get("local_ai_no_fit_detail") : running == null ? Loc.Get("local_ai_missing_detail") : Loc.GetF("local_ai_keeps_fmt", running),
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
            _ => new(IconKind.Play, Loc.GetF("local_ai_ready_fmt", selected.Model.Name), Loc.Get(misfit ? "local_ai_no_fit_detail" : now.IsProvider ? "local_ai_ready_detail" : "local_ai_ready_switch_detail"),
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
        var (received, total) = (download.Progress.Received, download.Progress.Total);
        var speed = (_rate ??= new()).Add(Environment.TickCount64, received);
        var name = now.Options.FirstOrDefault(o => o.Build.Id == download.BuildId)?.Model.Name ?? download.BuildId;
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

    // ---- Models ----

    private void PaintModels(LocalAiSnapshot now)
    {
        if (_rows.Count == 0)
        {
            ModelList.Children.Clear();
            OtherList.Children.Clear();
            foreach (var option in now.Options) AddRow(option);
        }
        bool HasModel(LocalModelBuild b) => now.InstalledBuilds?.Contains(b.Id) ?? _manager.HasModel(b);
        foreach (var option in now.Options)
        {
            if (!_rows.TryGetValue(option.Build.Id, out var row)) continue;
            List<string> parts = [VerdictText(option, now)];
            if (option.Build.Id == now.Recommended?.Build.Id) parts.Insert(0, Loc.Get("local_ai_recommended"));
            parts.Add(Loc.GetF("local_ai_row_needs_fmt", Gb(option.Vram.Mib)));
            parts.Add(HasModel(option.Build) ? Loc.Get("local_ai_downloaded") : Loc.GetF("local_ai_btn_download_fmt", Bytes(option.Build.DownloadBytes)));
            row.Detail.Text = string.Join(" · ", parts);
            row.Radio.IsEnabled = option.Verdict != LocalBuildVerdict.EngineNotAllowed;
            row.Radio.Opacity = row.Radio.IsEnabled ? 1 : 0.6;
            row.Radio.IsChecked = option.Build.Id == now.Selected?.Build.Id;
            AutomationProperties.SetName(row.Radio, $"{NameOf(option)}, {string.Join(", ", parts)}");
        }

        // Only what runs here is on offer, plus what the user already has or picked.
        var offered = now.Options.Where(o => o.Verdict == LocalBuildVerdict.Fits || o.Build.Id == now.Selected?.Build.Id || HasModel(o.Build))
            .Select(o => o.Build.Id).ToHashSet();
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
        Others.IsVisible = hidden > 0;
        var header = Loc.GetF("local_ai_others_fmt", hidden);
        if (Others.Header as string != header) Others.Header = header;
        AutomationProperties.SetName(Others, header);
    }

    private void AddRow(LocalBuildOption option)
    {
        var name = new TextBlock { Text = NameOf(option), FontSize = 14, FontWeight = global::Avalonia.Media.FontWeight.SemiBold, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap };
        name[!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextLightBrush").ToBinding();
        var detail = new TextBlock { FontSize = 12.5, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap };
        detail[!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextSecondaryBrush").ToBinding();
        var radio = new RadioButton
        {
            GroupName = "LocalAiModel", Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0, 5),
            Content = new StackPanel { Children = { name, detail } },
        };
        radio.IsCheckedChanged += (_, _) => { if (!_painting && radio.IsChecked == true) Pick(option.Build); };
        _rows[option.Build.Id] = new(radio, detail);
    }

    private void Pick(LocalModelBuild build)
    {
        _preview = _manager.HasModel(build) ? null : build.Id;
        if (_preview == null) _manager.Choose(build.Id);
        Queue();
    }

    /// <summary>A model with two builds shows which engine each one is for.</summary>
    private static string NameOf(LocalBuildOption o) => o.Model.Builds.Count > 1 ? $"{o.Model.Name} ({o.Build.Engine})" : o.Model.Name;

    private static string VerdictText(LocalBuildOption option, LocalAiSnapshot now) => Loc.Get(option.Verdict switch
    {
        LocalBuildVerdict.Fits => KnowsVram(now) ? "local_ai_fits" : "local_ai_fit_unknown",
        LocalBuildVerdict.EngineNotAllowed => "local_ai_no_engine",
        LocalBuildVerdict.ContextTooLong => "local_ai_context_long",
        LocalBuildVerdict.NotEnoughVram => "local_ai_no_fit",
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
        ExtraText.Text = Gb(vram.NeededMib - selected.Build.VramAt(LocalAiManager.MinContext).Mib);
        LeftText.Text = vram.LeftMib switch
        {
            null => Loc.Get("local_ai_unknown"),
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
