// WPF: Services/Possession/Effects/DeleteDialogEffect.cs:30-170, 340-414.
using System;
using System.Threading;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using ConditioningControlPanel.Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Possession;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    public partial class DeleteDialogWindow : Window
    {
        internal static readonly string[] CaptionKeys = { "possession_delete_caption_tidy", "possession_delete_caption_remove", "possession_delete_caption_housekeeping" };
        internal static readonly string[] FakeNames = { "Velvet Reverie", "Crimson Daydream", "Ember Waltz", "Midnight Bloom" };
        private readonly DispatcherTimer _timer = new();
        private readonly DispatcherTimer _failsafe = new();
        private readonly TaskCompletionSource _walk = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TextBlock[] _rows;
        private int _index;
        private readonly string[] _names;

        public DeleteDialogWindow() : this(FakeNames, TimeSpan.FromSeconds(8)) { }

        internal DeleteDialogWindow(string[] names, TimeSpan? hold = null, Random? rng = null)
        {
            _names = names;
            var holdFor = hold ?? TimeSpan.FromSeconds(8);
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(280, (holdFor.TotalMilliseconds - 900) / names.Length));
            _failsafe.Interval = holdFor + TimeSpan.FromSeconds(3);
            InitializeComponent();
            // WPF DeleteDialogEffect.cs:306-328: use the companion portrait, or the trash icon.
            var source = ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.Live
                ?.FindControl<Image>("ImgAvatar")?.Source;
            this.FindControl<ContentControl>("Face")!.Content = source != null
                ? new Image { Source = source, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false }
                : new IconGlyph { Kind = IconKind.Delete, Size = 48, Foreground = Brush.Parse("#DC143C"), IsHitTestVisible = false };
            this.FindControl<TextBlock>("Caption")!.Text = Loc.Get(CaptionKeys[(rng ?? Random.Shared).Next(CaptionKeys.Length)]);
            var list = this.FindControl<StackPanel>("Names")!;
            _rows = new TextBlock[_names.Length];
            for (int i = 0; i < _names.Length; i++)
            {
                _rows[i] = new TextBlock { Text = "  " + _names[i], Foreground = Brush.Parse("#C09A92"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
                list.Children.Add(_rows[i]);
            }
            this.FindControl<TextBlock>("Status")!.Text = Loc.GetF("possession_delete_removing", _names[0]);
            this.FindControl<Button>("Cancel")!.Click += (_, _) => Close();
            _timer.Tick += (_, _) => Step();
            _failsafe.Tick += (_, _) => Close();
            // WPF DeleteDialogEffect.cs:122-125: the ember bar eases (cubic in-out) toward the next name over each step.
            var progress = this.FindControl<ProgressBar>("Progress")!;
            progress.Transitions = new Transitions { new DoubleTransition { Property = RangeBase.ValueProperty, Duration = _timer.Interval, Easing = new CubicEaseInOut() } };
            Opened += (_, _) => { progress.Value = 100.0 / _rows.Length; _timer.Start(); _failsafe.Start(); };
            Closed += (_, _) => { _timer.Stop(); _failsafe.Stop(); _walk.TrySetResult(); };
        }

        internal Task Walk => _walk.Task;

        internal void Step()
        {
            if (_index >= _rows.Length) { Close(); return; }
            _rows[_index].TextDecorations = TextDecorations.Strikethrough;
            _rows[_index].Opacity = 0.35;
            _index++;
            this.FindControl<ProgressBar>("Progress")!.Value = 100.0 * Math.Min(_index + 1, _rows.Length) / _rows.Length;
            this.FindControl<TextBlock>("Status")!.Text = _index == _rows.Length
                ? Loc.Get("possession_delete_closing")
                : Loc.GetF("possession_delete_removing", _names[_index]);
            if (_index == _rows.Length)
            {
                _timer.Stop();
                _walk.TrySetResult();
            }
        }
    }
}

namespace ConditioningControlPanel.Avalonia.Possession
{
    internal sealed class DeleteDialogEffect : PossessionEffectBase
    {
        private static readonly HashSet<DeleteDialogEffect> Fading = new();
        private Views.Dialogs.DeleteDialogWindow? _dialog;
        private IFrameSource? _fadeFrames;
        private IDisposable? _fadeTimeout;
        private TaskCompletionSource? _faded;
        private TimeSpan? _fadeStart;
        private double _fadeMs;
        private readonly Func<string[]> _names;
        public DeleteDialogEffect() : this(() => ReadSessionNames(SessionFileService.CustomSessionsFolder)) { }
        internal DeleteDialogEffect(Func<string[]> names) => _names = names;

        internal static string[] ReadSessionNames(string folder)
        {
            var names = new List<string>();
            try
            {
                if (Directory.Exists(folder))
                {
                    var files = new SessionFileService();
                    foreach (var path in Directory.GetFiles(folder, "*.session.json"))
                    {
                        string? name = null;
                        try { name = files.ImportSession(path)?.Name; } catch { }
                        if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                        if (names.Count >= 6) break;
                    }
                }
                foreach (var session in ConditioningControlPanel.Models.Session.GetAllSessions())
                {
                    if (names.Count >= 6) break;
                    var name = session?.Name;
                    if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                }
            }
            catch { }
            return names.Count > 0 ? names.ToArray() : Views.Dialogs.DeleteDialogWindow.FakeNames;
        }
        public override string Id => "deletedialog";
        public override PossessionRung MinRung => PossessionRung.ItKnows;
        public override PossessionIntensity MinIntensity => PossessionIntensity.FullDoki;
        public override bool IsBig => true;
        protected override string? NameOverride => Loc.Get("possession_delete_target");
        public override double Weight => 2;
        public override TimeSpan HoldFor => TimeSpan.FromSeconds(8);
        protected override bool CanApplyCore(PossessionContext ctx, PossessionTarget? target) =>
            _dialog == null && (ctx.Host as IAvaloniaPossessionHost)?.PossessionWindow is { IsVisible: true };
        protected override async Task ApplyCoreAsync(PossessionContext ctx, PossessionTarget? target, CancellationToken ct)
        {
            var owner = (ctx.Host as IAvaloniaPossessionHost)?.PossessionWindow;
            if (owner == null) return;
            var dialog = _dialog = new Views.Dialogs.DeleteDialogWindow(_names(), HoldFor, ctx.Rng);
            dialog.Closed += (_, _) => { if (ReferenceEquals(_dialog, dialog)) CloseDialog(); try { ctx.Name("deletedialog_closed", Loc.Get("possession_delete_target")); } catch { } };
            _fadeFrames = ((IAvaloniaPossessionHost)ctx.Host).PossessionFrames;
            dialog.Show(owner);
            await dialog.Walk.WaitAsync(ct).ConfigureAwait(true);
        }
        private void CloseDialog()
        {
            _fadeFrames?.Unsubscribe(FadeFrame); _fadeFrames = null;
            _fadeTimeout?.Dispose(); _fadeTimeout = null;
            _fadeStart = null; Fading.Remove(this);
            var faded = _faded; _faded = null; faded?.TrySetResult();
            var dialog = _dialog; _dialog = null;
            dialog?.Close();
        }

        protected override Task UndoCoreAsync(TimeSpan duration)
        {
            if (_dialog == null || duration <= TimeSpan.Zero || _fadeFrames == null)
            {
                CloseDialog();
                return Task.CompletedTask;
            }
            _fadeMs = Math.Clamp(duration.TotalMilliseconds, 120, 320);
            _fadeStart = null;
            var faded = _faded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Fading.Add(this);
            _fadeFrames.Subscribe(FadeFrame);
            _fadeTimeout = DispatcherTimer.RunOnce(() => { if (ReferenceEquals(_faded, faded)) CloseDialog(); },
                TimeSpan.FromMilliseconds(_fadeMs + 100));
            return faded.Task;
        }

        private void FadeFrame(TimeSpan now)
        {
            if (_dialog == null) return;
            _fadeStart ??= now;
            var t = Math.Clamp((now - _fadeStart.Value).TotalMilliseconds / _fadeMs, 0, 1);
            var ease = t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            _dialog.Opacity = 1 - ease;
            if (t >= 1) CloseDialog();
        }

        internal static void StopFades(IPossessionHost? host = null)
        {
            foreach (var effect in Fading.ToArray())
                if (host == null || ReferenceEquals(effect.Context?.Host, host)) effect.CloseDialog();
        }
    }
}
