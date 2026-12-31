// PORTED from ConditioningControlPanel/Windows/AssetsNudgeCard.xaml.cs (WPF 7.4.5): the assets
// nudge's table, its one-time rule and the small card with the arrow.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>One card of the assets nudge. <paramref name="Tab"/> is the ShowTab key the
    /// control lives on; <paramref name="Target"/> names the control the arrow points at
    /// (resolved by MainShellWindow, so this table stays pure).</summary>
    public sealed record AssetsNudgeStep(string Id, string Tab, string Target, string TitleKey, string TextKey);

    /// <summary>
    /// WPF AssetsNudgePlan (AssetsNudgeCard.xaml.cs:24-53), verbatim: the cards and the one-time
    /// rule (2026-11-25, after a new member could not find how to get pictures in or switch the
    /// Scrolller ones on).
    /// </summary>
    public static class AssetsNudgePlan
    {
        public const string TargetSourceBar = "sourcebar";
        public const string TargetFolders = "folders";
        public const string TargetStart = "start";

        public static readonly IReadOnlyList<AssetsNudgeStep> Steps = new[]
        {
            new AssetsNudgeStep("source", "assets", TargetSourceBar, "assetsnudge_source_title", "assetsnudge_source_text"),
            new AssetsNudgeStep("add", "assets", TargetFolders, "assetsnudge_add_title", "assetsnudge_add_text"),
            new AssetsNudgeStep("enable", "settings", TargetStart, "assetsnudge_enable_title", "assetsnudge_enable_text"),
        };

        /// <summary>Offered once per profile. A fresh install gets it after Start here; an upgrade
        /// only when the library is still empty. Never during Lockdown or Strict Lock.</summary>
        public static bool ShouldOffer(bool alreadyShown, bool ageAccepted, bool freshInstall,
                                       bool libraryEmpty, bool lockdownActive, bool strictLock)
        {
            if (alreadyShown || !ageAccepted) return false;
            if (lockdownActive || strictLock) return false;
            return freshInstall || libraryEmpty;
        }

        /// <summary>The arrow moves only when the app's motion setting is Full and the system has
        /// animations on; otherwise it is drawn still.</summary>
        public static bool ArrowMoves(Models.MotionLevel level, bool systemAnimations)
            => level == Models.MotionLevel.Full && systemAnimations;
    }

    /// <summary>
    /// WPF AssetsNudgeCard: a small owned card that sits next to one control with an arrow pointing
    /// at it. Non-modal and never activated, so it never takes the keyboard and never blocks the
    /// app; it is placed beside the target, never over it, so the control stays clickable. Next
    /// moves on, Skip (or the last Next) closes it. Replay lives in Help.
    /// </summary>
    public partial class AssetsNudgeCard : Window
    {
        private readonly IReadOnlyList<AssetsNudgeStep> _steps;
        private readonly Func<AssetsNudgeStep, Control?> _resolve;
        private readonly bool _arrowMoves;
        private int _index;
        private Control? _target;
        private Window? _followed;
        private bool _closed;
        private BeatLoop? _bob;

        private readonly Path _arrowUp, _arrowDown;
        private readonly TextBlock _title, _count, _body;
        private readonly Button _next, _skip;

        /// <summary>Render constructor (--render-all): the first card, no target, still arrow.</summary>
        public AssetsNudgeCard() : this(AssetsNudgePlan.Steps, _ => null, arrowMoves: false) { }

        public AssetsNudgeCard(IReadOnlyList<AssetsNudgeStep> steps, Func<AssetsNudgeStep, Control?> resolve, bool arrowMoves)
        {
            AvaloniaXamlLoader.Load(this);
            _steps = steps;
            _resolve = resolve;
            _arrowMoves = arrowMoves;
            _arrowUp = this.FindControl<Path>("ArrowUp")!;
            _arrowDown = this.FindControl<Path>("ArrowDown")!;
            _title = this.FindControl<TextBlock>("TxtTitle")!;
            _count = this.FindControl<TextBlock>("TxtCount")!;
            _body = this.FindControl<TextBlock>("TxtBody")!;
            _next = this.FindControl<Button>("BtnNext")!;
            _skip = this.FindControl<Button>("BtnSkip")!;
            _next.Click += (_, _) => ShowStep(_index + 1);
            _skip.Click += (_, _) => Close();
            // WPF Window_PreviewKeyDown: Escape is the panic key's job and reaches it on its own;
            // the card closes with it.
            AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) Close(); }, RoutingStrategies.Tunnel);
            Opened += (_, _) => { Follow(Owner as Window); ShowStep(0); };
            Closed += (_, _) => { _closed = true; Follow(null); StopBob(); };
        }

        /// <summary>The card went off screen without being closed: the panel was hidden, or the shop sheet put it away.
        /// It would come back without its owner, so the host closes it and offers it again.</summary>
        internal event Action? WentHidden;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && !IsVisible)
                Dispatcher.UIThread.Post(() => { if (!_closed) WentHidden?.Invoke(); });
        }

        // The panel is moved or maximised right after launch, and an owned window does not travel with it.
        private void Follow(Window? owner)
        {
            if (_followed is { } old) { old.PositionChanged -= OnOwnerMoved; old.SizeChanged -= OnOwnerSized; }
            _followed = owner;
            if (owner != null) { owner.PositionChanged += OnOwnerMoved; owner.SizeChanged += OnOwnerSized; }
        }

        private void OnOwnerMoved(object? sender, PixelPointEventArgs e) => PlaceSoon();
        private void OnOwnerSized(object? sender, SizeChangedEventArgs e) => PlaceSoon();
        private void PlaceSoon() => Dispatcher.UIThread.Post(() => PlaceNear(_target), DispatcherPriority.Loaded);

        /// <summary>Next, for a host that saw the user do what the card asks.</summary>
        internal void Advance() => ShowStep(_index + 1);

        /// <summary>The card currently shown (0-based); for the tests and the log.</summary>
        internal int Index => _index;

        /// <summary>The page the current card points at.</summary>
        internal string StepTab => _steps[_index].Tab;

        /// <summary>True while the arrow bobs (tests).</summary>
        internal bool ArrowBobbing => _bob?.IsRunning == true;

        /// <summary>The arrow on screen, or null when the card is centred without one (tests).</summary>
        internal Path? VisibleArrow => _arrowUp.IsVisible ? _arrowUp : _arrowDown.IsVisible ? _arrowDown : null;

        /// <summary>Fills the card's words for card <paramref name="i"/> (no navigation, no
        /// placement), so the render test draws exactly what a user reads.</summary>
        internal void FillStep(int i)
        {
            _index = i;
            var step = _steps[i];
            // WPF sets these from Loc.Get per card; bound live here so a language switch with the
            // card up repaints it, as the {loc:Str} markup does.
            BindLoc(_title, TextBlock.TextProperty, step.TitleKey);
            BindLoc(_body, TextBlock.TextProperty, step.TextKey);
            _count.Text = $"{i + 1} / {_steps.Count}";
            BindLoc(_next, ContentControl.ContentProperty, i == _steps.Count - 1 ? "assetsnudge_done" : "assetsnudge_next");
            _skip.IsVisible = i != _steps.Count - 1;
        }

        private static void BindLoc(AvaloniaObject target, AvaloniaProperty property, string key) =>
            target.Bind(property, (Binding)new StrExtension(key).ProvideValue(null!));

        /// <summary>Shows the arrow on one side, for the render test (placement does it live).</summary>
        internal void ShowArrow(bool up)
        {
            _arrowUp.IsVisible = up;
            _arrowDown.IsVisible = !up;
            (up ? _arrowUp : _arrowDown).Margin = new Thickness(40, up ? 0 : -4, 0, up ? -4 : 0);
        }

        private void ShowStep(int i)
        {
            if (i >= _steps.Count) { Close(); return; }
            FillStep(i);
            var step = _steps[i];

            Control? target = null;
            try { target = _resolve(step); }
            catch (Exception ex) { Log.Debug("Assets nudge: {Id} target failed: {E}", step.Id, ex.Message); }
            if (!IsVisible) return;   // the resolver closed us (a Lockdown started)
            _target = target;

            // The tab switch lays out on the next pass: place the card once it has.
            Dispatcher.UIThread.Post(() => PlaceNear(target), DispatcherPriority.Loaded);
        }

        /// <summary>WPF PlaceNear: below the target when it sits in the top half of the window,
        /// above it otherwise, with the arrow's tip over the target's centre. Positions are in
        /// physical pixels (PointToScreen and Position both are), sizes in DIPs times the scaling.</summary>
        internal void PlaceNear(Control? target)
        {
            if (Owner is not Window owner || !IsVisible) return;
            StopBob();
            _arrowUp.IsVisible = false;
            _arrowDown.IsVisible = false;
            double scale = owner.RenderScaling > 0 ? owner.RenderScaling : 1;

            var box = TargetBox(target);
            var ownerBox = OwnerBox(owner);
            if (box == null || ownerBox == null)
            {
                // No target on screen (a tab that failed to open): centre on the owner, no arrow.
                var o = ownerBox ?? new Rect(owner.Position.X, owner.Position.Y, owner.Bounds.Width * scale, owner.Bounds.Height * scale);
                var s = CardSize();
                Position = new PixelPoint((int)Math.Round(o.X + (o.Width - s.Width * scale) / 2),
                                          (int)Math.Round(o.Y + (o.Height - s.Height * scale) / 2));
                return;
            }

            var b = box.Value;
            var ob = ownerBox.Value;
            bool below = b.Center.Y < ob.Center.Y;
            var arrow = below ? _arrowUp : _arrowDown;
            arrow.IsVisible = true;
            var size = CardSize();
            double w = size.Width * scale, h = size.Height * scale;

            var left = Math.Max(ob.Left + 8 * scale, Math.Min(b.Center.X - w / 2, ob.Right - w - 8 * scale));
            var top = below ? b.Bottom + 2 * scale : b.Top - h - 2 * scale;
            Position = new PixelPoint((int)Math.Round(left), (int)Math.Round(top));
            // The arrow's tip sits over the target's centre, clamped inside the card.
            var tipX = Math.Max(14, Math.Min((b.Center.X - left) / scale - 13, size.Width - 40));
            arrow.Margin = new Thickness(tipX, below ? 0 : -4, 0, below ? -4 : 0);

            if (arrow.RenderTransform is not TranslateTransform shift) arrow.RenderTransform = shift = new TranslateTransform();
            shift.Y = 0;
            if (_arrowMoves)
            {
                // WPF: 0 -> 7 DIP over 550 ms, sine in-out, auto-reverse, forever. BeatLoop.Breath
                // is that curve; on the 30 fps shared beat, never an Avalonia Animation on a transform.
                // The card is never activated, so the loop must not pause on an inactive window.
                double sign = below ? -7 : 7;
                _bob = new BeatLoop(arrow, t => shift.Y = sign * BeatLoop.Breath(t, 0.55), pauseWhenInactive: false);
                _bob.Start();
            }
        }

        private void StopBob()
        {
            _bob?.Stop();
            _bob = null;
        }

        /// <summary>The card's size in DIPs at its fixed width, with the arrow now shown or hidden.</summary>
        private Size CardSize()
        {
            if (Content is not Control root) return new Size(Width, Bounds.Height);
            root.InvalidateMeasure();
            root.Measure(new Size(Width, double.PositiveInfinity));
            return new Size(Width, root.DesiredSize.Height);
        }

        /// <summary>The target's box on screen, in physical pixels.</summary>
        private static Rect? TargetBox(Control? t)
        {
            if (t == null || !t.IsEffectivelyVisible || t.Bounds.Width < 1 || t.Bounds.Height < 1) return null;
            if (TopLevel.GetTopLevel(t) == null) return null;
            var tl = t.PointToScreen(new Point(0, 0));
            var br = t.PointToScreen(new Point(t.Bounds.Width, t.Bounds.Height));
            return new Rect(new Point(tl.X, tl.Y), new Point(br.X, br.Y));
        }

        private static Rect? OwnerBox(Window owner)
        {
            if (!owner.IsVisible) return null;
            var tl = owner.PointToScreen(new Point(0, 0));
            var br = owner.PointToScreen(new Point(owner.ClientSize.Width, owner.ClientSize.Height));
            return new Rect(new Point(tl.X, tl.Y), new Point(br.X, br.Y));
        }
    }
}
