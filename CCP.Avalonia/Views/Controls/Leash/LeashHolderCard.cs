// WPF LeashHolderCard.cs:83, 233-284, 339, 423, 432, 474-481, 526-769: holder report, header, sheets, sends and card FX.
// Flat cards reuse FriendsDrawer chrome. The header "..." menu replays the snap and lets go (WPF :264-337).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Controls.Friends;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Leash;
using ConditioningControlPanel.Services.Safety;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;
using R = ConditioningControlPanel.Controls.Leash.LeashUiRules;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Leash;

internal static class LeashCardUi
{
    internal static TextBlock Text(string text, string? tag = null, IBrush? ink = null) => new()
    {
        Text = text, Tag = tag, Foreground = ink ?? F.Text, FontSize = 12.5,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4),
    };
    internal static Button Action(string text, string tag, Func<Task> run, IconKind? icon = null, Action<Button>? onPress = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (icon is { } k) content.Children.Add(new IconGlyph { Kind = k, Size = 15 });
        content.Children.Add(Text(text));
        var b = F.Pill(content, F.Raised, F.Text, tag, F.Line2);
        b.Margin = new Thickness(2, 3);
        b.Click += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false;
            try { onPress?.Invoke(b); await run(); }
            catch (Exception ex) { Serilog.Log.Debug("Leash action failed: {E}", ex.Message); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }
    internal static WrapPanel Choices(IEnumerable<(string Text, string Tag, Func<Task> Run)> choices, Action<Button>? onPress = null)
    {
        var row = new WrapPanel();
        foreach (var c in choices) row.Children.Add(Chip(c.Text, c.Tag, c.Run, onPress));
        return row;
    }
    /// <summary>WPF LeashHolderCard.SizeRow :522-528: a sheet chip is mono 11.5 semibold on the button ground, radius 8,
    /// padding 7/4, at least 40 wide, 4 apart.</summary>
    internal static Button Chip(string text, string tag, Func<Task> run, Action<Button>? onPress = null)
    {
        var face = new TextBlock { Text = text, FontFamily = F.Mono, FontSize = 11.5, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var b = F.Pill(face, ChipGround, F.Text, tag, F.Line2);
        (b.Padding, b.MinWidth, b.Margin) = (new Thickness(7, 4, 7, 4), 40, new Thickness(4, 0, 0, 0));
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.Click += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false;
            try { onPress?.Invoke(b); await run(); }
            catch (Exception ex) { Serilog.Log.Debug("Leash action failed: {E}", ex.Message); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }
    internal static readonly IBrush ChipGround = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(0x1C, 0x12, 0x33));   // WPF FriendsLook.ButtonBrush
    /// <summary>WPF LeashLook.Wrap(FriendsLook.Label(text, size, brush)): a wrapped line at the given size and ink.</summary>
    internal static TextBlock Note(string text, double size, IBrush ink, string? tag = null, Thickness? margin = null) => new()
    {
        Text = text, Tag = tag, Foreground = ink, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? default,
    };
    internal static void Frame(Border card, Control content, string tag)
    {
        card.Tag = tag;
        card.Background = F.Foot;
        card.BorderBrush = F.Line2;
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = new CornerRadius(14);
        card.Padding = new Thickness(12);
        card.Margin = new Thickness(0, 4, 0, 6);
        card.Child = content;
    }
    internal static string TaskText(Assignment a) => a.Kind switch
    {
        AssignKind.Minutes => Loc.GetF("leash_assign_minutes_n", a.Size),
        AssignKind.Quests => Loc.GetF("leash_assign_quests_n", a.Size),
        _ => Loc.Get("leash_assign_video_n"),
    };
}

/// <summary>One held friend. Open sheets and feedback survive polls; receipts repaint in place.</summary>
public sealed class LeashHolderCard : Border
{
    internal LeashHolderIntro? Intro { get; private set; }
    private HeldLeash _held;
    private readonly Func<ILeashService?> _service;
    private readonly bool _readOnly;
    private readonly Grid _root = new();
    private readonly StackPanel _body = new();
    private readonly Canvas _fx = new() { IsHitTestVisible = false, ClipToBounds = false, Tag = "leash-holder-fx" };
    private readonly DispatcherTimer _resultTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private static readonly LeashTugThrottle TugThrottle = new();
    private static readonly Random Rng = new();
    private sealed record Spark(Ellipse Dot, TranslateTransform Move, long Born, double Dx, double Dy, double DurMs);
    private readonly List<Spark> _sparks = new();
    private Control? _tag, _sheetPanel, _popChip;
    private BeatLoop? _swing, _stagger, _pop, _sparkLoop, _tugLoop;

    /// <summary>WPF Sheet() background (FriendsLook.Rgb(0x24, 0x18, 0x38)); immutable, it is static.</summary>
    private static readonly IBrush SheetBack = new ImmutableSolidColorBrush(Color.FromRgb(0x24, 0x18, 0x38));
    private static readonly IBrush HelpFill = new ImmutableSolidColorBrush(Color.FromArgb(0x22, 0xB9, 0x9C, 0xFF));   // WPF LeashLook.cs:117
    private static readonly IBrush HelpRim = new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0xB9, 0x9C, 0xFF));

    /// <summary>WPF Sheet() head: LeashLook.Caption (upper case, 9.5 mono semibold, dim), 6 under, trimmed.</summary>
    internal static TextBlock SheetCaption(string title)
    {
        var head = F.Label(title.ToUpperInvariant(), 9.5, F.Dim, F.Mono, FontWeight.SemiBold);
        head.Margin = new Thickness(0, 0, 0, 6);
        head.TextTrimming = TextTrimming.CharacterEllipsis;
        head.TextWrapping = TextWrapping.NoWrap;
        return head;
    }
    private ScaleTransform? _popScale;
    private ITransform? _tugPrior;
    private RelativePoint _tugOrigin;
    private TransformGroup? _tugGroup;
    private RotateTransform? _tugTurn;
    private TranslateTransform? _tugMove;
    private double _tugAmount;
    private string? _sheet, _result, _videoFor;
    private bool _resultGood;
    /// <summary>Closes the Let go help slip after 60 s (WPF ToolTipService.ShowDuration 60000).</summary>
    internal DispatcherTimer? ReleaseHelpTimer { get; private set; }
    internal DispatcherTimer ResultTimer => _resultTimer;
    internal LeashHolderCard() : this(new HeldLeash(new("friend", "Friend", null), true, LeashIntensity.Standard,
        DateTimeOffset.UtcNow, 1, null, new DayReport("20261023", 30, 2, 3, 4, false, null, null, false, DateTimeOffset.UtcNow),
        Array.Empty<WeekDay>(), Array.Empty<Punishment>(), null, 0), () => null) { }
    public LeashHolderCard(HeldLeash held, Func<ILeashService?> service, bool readOnly = false)
    {
        (_held, _service, _readOnly) = (held, service, readOnly);
        _root.Children.Add(_body);
        _root.Children.Add(_fx);
        LeashCardUi.Frame(this, _root, readOnly ? "leash-preview" : "leash-holder-card:" + held.Who.Id);
        Background = LeashAskCard.Card; // WPF LeashLook.CardBrush, gold over violet
        BorderBrush = LeashAskCard.GoldDeep;
        // WPF LeashHolderCard.cs:63 FriendsLook.Glow(Gold, 18, 0.18): the card's own box shadow, not an Effect.
        BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, Color = Color.FromArgb(46, 0xFF, 0xCF, 0x6B) });
        _resultTimer.Tick += (_, _) => { _resultTimer.Stop(); _result = null; Render(); };
        AttachedToVisualTree += (_, _) => { AmbientFxCanvas.Env.MotionGateChanged += OnAmbientChanged; StartSwing(); };
        DetachedFromVisualTree += (_, _) =>
        {
            AmbientFxCanvas.Env.MotionGateChanged -= OnAmbientChanged;
            _resultTimer.Stop();
            StopAllFx();
            if (_result != null) { _result = null; Render(); }
            StopAllFx();
        };
        Render();
    }
    private void ShowIntro()
    {
        if (Intro != null) { Intro.Activate(); return; }
        Intro = new LeashHolderIntro(_held.Who.Name, null);
        var intro = Intro;
        intro.Closed += (_, _) => { if (ReferenceEquals(Intro, intro)) Intro = null; };
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner?.IsVisible == true) intro.Show(owner); else intro.Show();
    }
    internal void Update(HeldLeash held) { _held = held; Render(); }
    internal void Fold() { _sheet = _videoFor = null; Render(); }
    internal void ToggleSheet(string id)
    {
        _sheet = _sheet == id ? null : id;
        _videoFor = null;
        Render();
        if (_sheet != null && _sheetPanel != null) StartStagger(_sheetPanel);
    }
    private void Render()
    {
        StopSwing();
        StopStagger();
        StopPop();
        _tag = null;
        _sheetPanel = null;
        _body.Children.Clear();
        var h = _held;
        var dnd = R.DndOn(h.DndUntil, DateTimeOffset.UtcNow);
        // WPF LeashHolderCard.cs:233-284: avatar + online dot + swinging heart tag, name/day/state, tools.
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Tag = "leash-holder-header" };
        var av = new Grid { Width = 48, Height = 56, Margin = new Thickness(0, 0, 10, 0) };
        var face = F.Avatar(h.Who.Name, 46, h.Online, h.Who.Look, h.Who.AvatarUrl);
        face.VerticalAlignment = VerticalAlignment.Top;
        av.Children.Add(face);
        _tag = LeashSnapCard.HeartTag(22, new Thickness(-2, 0, 0, -4));
        av.Children.Add(_tag);
        header.Children.Add(av);
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(F.Label(h.Who.Name, 18, F.Text, F.Display, FontWeight.SemiBold));
        var day = F.Label(Loc.GetF("leash_holder_day", h.Day), 11.5, F.Gold, weight: FontWeight.SemiBold);
        day.Tag = "leash-holder-day";
        who.Children.Add(day);
        var state = F.Label(Loc.Get(dnd ? "leash_state_quiet" : h.Online ? "leash_state_online" : "leash_state_offline"),
            10.5, dnd ? F.Lilac : h.Online ? F.Mint : F.Dim, F.Mono);
        state.Tag = "leash-holder-state";
        who.Children.Add(state);
        Grid.SetColumn(who, 1);
        header.Children.Add(who);
        if (!_readOnly)
        {
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            // WPF LeashLook.Help (LeashLook.cs:105-123): a 22 px round "?", Display Bold 12 lilac on lilac 0x22, rim 0x66.
            var help = F.Pill(new TextBlock { Text = "?", FontFamily = F.Display, FontWeight = FontWeight.Bold, FontSize = 12, Foreground = F.Lilac,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                HelpFill, F.Lilac, "leash-holder-help", HelpRim, hoverBg: HelpFill);
            (help.Width, help.Height, help.Padding, help.CornerRadius) = (22, 22, new Thickness(0), new CornerRadius(11));
            help.VerticalAlignment = VerticalAlignment.Center;
            help.HorizontalContentAlignment = HorizontalAlignment.Center; help.VerticalContentAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(help, Loc.Get("leash_help")); // WPF LeashLook.cs:122
            help.Click += (_, _) => ShowIntro();
            tools.Children.Add(help); tools.Children.Add(MoreButton(h));
            Grid.SetColumn(tools, 2); header.Children.Add(tools);
        }
        _body.Children.Add(header);
        StartSwing();
        var r = h.Report;
        _body.Children.Add(Figures());
        if (h.Assignment is { } a)
        {
            var (key, brush) = a.Status switch
            {
                AssignStatus.Done => ("leash_task_done", F.Mint),
                AssignStatus.Missed => ("leash_task_missed", F.Red),
                _ => ("leash_task_open", F.Gold),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 10, 0, 0) };
            row.Children.Add(new IconGlyph { Kind = IconKind.TaskList, Size = 13, Foreground = brush, Margin = new Thickness(0, 0, 6, 0) });
            var label = F.Label(Loc.GetF(key, LeashCardUi.TaskText(a)), 11.5, brush, weight: FontWeight.SemiBold);
            label.Tag = "leash-holder-task";
            row.Children.Add(label);
            _body.Children.Add(row);
        }
        var week = new global::Avalonia.Controls.Primitives.UniformGrid { Columns = 7, Tag = "leash-week", Margin = new Thickness(0, 10, 0, 0) };
        foreach (var dayItem in h.Week.TakeLast(7)) week.Children.Add(WeekCell(dayItem));
        _body.Children.Add(week);
        if (dnd && h.DndUntil is { } quietUntil)
            _body.Children.Add(LeashCardUi.Note(Loc.GetF("leash_holder_dnd", h.Who.Name, R.DndUntilText(quietUntil)), 11.5, F.Lilac, "leash-holder-dnd", new Thickness(2, 8, 0, 0)));   // WPF :93-100
        if (_readOnly) { _body.Children.Add(LeashCardUi.Text(Loc.Get("leash_preview_buttons"), ink: F.Dim)); return; }
        // WPF LeashHolderCard.cs:432-447, 466: the row sits 10 below the week, the buttons 3 apart.
        var buttons = new global::Avalonia.Controls.Primitives.UniformGrid { Columns = 4, Tag = "leash-holder-actions", Margin = new Thickness(0, 10, 0, 0) };
        foreach (var id in new[] { "assign", "reward", "punish", "tug" })
        {
            var icon = id switch { "assign" => IconKind.TaskList, "reward" => IconKind.Star, "punish" => IconKind.Flash, _ => IconKind.HandRight };
            var button = LeashCardUi.Action(Loc.Get("leash_btn_" + id), "leash-btn:" + id, async () =>
            {
                if (id == "tug")
                {
                    // WPF LeashHolderCard.cs:751-759: a throttled tug is Denied, a sent one wobbles and jingles before the call.
                    if (!TugThrottle.TryTug(h.Who.Id, DateTime.UtcNow)) { Cue(LeashCue.Denied); Word(new(LeashSendStatus.TooFast), ""); return; }
                    StartTug();
                    Cue(LeashCue.Jingle);
                    await Send(s => s.TugAsync(h.Who.Id), Honest("leash_done_tug"), close: false, sentCue: false);
                }
                else ToggleSheet(id);
            }, icon);
            // WPF LeashHolderCard.cs:432-471 and LeashLook.cs:51-99: stacked icon, word and tone.
            var ink = id == "punish" ? Brushes.White : id == "tug" ? F.Muted : new SolidColorBrush(Color.FromRgb(0x0B, 0x07, 0x16));
            var (top, bottom) = id switch
            {
                "assign" => (Color.Parse("#FFE3A0"), Color.Parse("#FFCF6B")),
                "reward" => (Color.Parse("#A8FFE6"), Color.Parse("#5FFFD0")),
                "punish" => (Color.Parse("#FF8A9E"), Color.Parse("#FF5F7A")),
                _ => (Color.Parse("#2E2046"), Color.Parse("#261A3C")),
            };
            button.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) } };
            button.BorderBrush = _sheet == id ? F.Text : new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)); button.Foreground = ink;
            button.HorizontalAlignment = HorizontalAlignment.Stretch; button.VerticalAlignment = VerticalAlignment.Stretch;
            button.Padding = new Thickness(5, 8, 5, 7);
            button.Margin = new Thickness(buttons.Children.Count == 0 ? 0 : 3, 0, id == "tug" ? 0 : 3, 0);
            if (button.Content is StackPanel content)
            {
                content.Orientation = Orientation.Vertical; content.HorizontalAlignment = HorizontalAlignment.Center;
                if (content.Children.FirstOrDefault() is IconGlyph glyph) { glyph.Size = 20; glyph.HorizontalAlignment = HorizontalAlignment.Center; }
                if (content.Children.LastOrDefault() is TextBlock label)
                {
                    label.Foreground = ink; label.TextAlignment = TextAlignment.Center; content.Children.Remove(label);
                    content.Children.Add(new Viewbox { Child = label, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
                }
            }
            button.IsEnabled = id == "reward" || !dnd;
            buttons.Children.Add(WithHelp(button, id));
        }
        _body.Children.Add(buttons);
        if (_sheet is { } sheet)
        {
            // WPF LeashHolderCard.cs:485-500 Sheet(): every sheet is a rounded dark card (#241838, radius 12,
            // padding 10) headed by its caption; the card carries the tag and takes the stagger.
            var panel = new StackPanel();
            var sheetCard = new Border
            {
                Background = SheetBack, CornerRadius = new CornerRadius(12), Padding = new Thickness(10),
                Tag = "leash-sheet:" + sheet, Child = panel,
            };
            _sheetPanel = sheetCard;
            if (sheet == "punish")
            {
                panel.Children.Add(SheetCaption(Loc.GetF("leash_sheet_punish", Math.Min(h.PunishedToday, 3), Loc.Get(R.Key(h.Intensity)))));
                // WPF :547-558: the cap line muted 12, the waiting line gold 11 with 4 under.
                if (h.PunishedToday >= 3) panel.Children.Add(LeashCardUi.Note(Loc.Get("leash_sheet_punish_cap"), 12, F.Muted));
                else
                {
                    if (h.Pending.Count > 0) panel.Children.Add(LeashCardUi.Note(Loc.GetF("leash_sheet_waiting", h.Pending.Count), 11, F.Gold, "leash-sheet-waiting", new Thickness(0, 0, 0, 4)));
                    foreach (var kind in R.VisiblePunishments(h.Intensity, r?.ChasterLinked == true))
                    {
                        var choices = kind == PunishKind.Video
                            ? Pick("punish", "leash-punish:video:1", F.Red)
                            : LeashCardUi.Choices(R.Sizes(kind).Select(size =>
                                (R.SizeText(kind, size), $"leash-punish:{kind.ToString().ToLowerInvariant()}:{size}", (Func<Task>)(() => Send(s => s.PunishAsync(h.Who.Id, kind, size), Punished)))), ChipFx(F.Red));
                        panel.Children.Add(Row(Label(Loc.Get(R.Key(kind)), LeashHelpCatalog.ForPunish(kind), kind switch { PunishKind.Lines => IconKind.LockClosed, PunishKind.Pink => IconKind.Eye, PunishKind.Bubbles => IconKind.BubbleMultiple, PunishKind.Video => IconKind.Play, PunishKind.Chaster => IconKind.Flash, _ => IconKind.Clock }, F.Red), choices, "leash-row:punish:" + kind));
                        if (kind == PunishKind.Video && _videoFor == "punish") panel.Children.Add(VideoPicker(w => Send(s => s.PunishAsync(h.Who.Id, kind, _videoCap, w), Punished), true));
                    }
                }
            }
            else if (sheet == "assign")
            {
                panel.Children.Add(SheetCaption(Loc.GetF("leash_sheet_assign", h.Who.Name)));
                if (h.Assignment is { Status: AssignStatus.Open } current) panel.Children.Add(LeashCardUi.Note(Loc.GetF("leash_sheet_replaces", LeashCardUi.TaskText(current)), 11, F.Gold, null, new Thickness(0, 0, 0, 4)));   // WPF :588-593
                foreach (var kind in R.AssignOrder)
                {
                    var choices = kind == AssignKind.Video
                        ? Pick("assign", "leash-assign:video:1", F.Gold)
                        : LeashCardUi.Choices(R.Sizes(kind).Select(size =>
                            (size.ToString(), $"leash-assign:{kind.ToString().ToLowerInvariant()}:{size}", (Func<Task>)(() => Send(s => s.AssignAsync(h.Who.Id, kind, size), Honest("leash_done_assign"))))), ChipFx(F.Gold));
                    panel.Children.Add(Row(Label(Loc.Get(R.Key(kind)), LeashHelpCatalog.ForAssign(kind), kind switch { AssignKind.Minutes => IconKind.Clock, AssignKind.Quests => IconKind.TaskList, _ => IconKind.Play }, F.Gold), choices, "leash-row:assign:" + kind));
                    if (kind == AssignKind.Video && _videoFor == "assign") panel.Children.Add(VideoPicker(w => Send(s => s.AssignAsync(h.Who.Id, kind, 1, w), Honest("leash_done_assign")), false));
                }
            }
            else
            {
                panel.Children.Add(SheetCaption(Loc.Get("leash_sheet_reward")));   // WPF RewardSheet :610
                panel.Children.Add(Helped(StickerChoices(), RewardKind.Sticker));
                panel.Children.Add(Row(Label(Loc.Get("leash_rew_praise"), LeashHelpCatalog.ForReward(RewardKind.Praise), IconKind.Heart, F.Pink), LeashCardUi.Choices(R.Praise.Select(id =>
                    (Loc.Get("leash_praise_" + id), "leash-reward:praise:" + id, (Func<Task>)(() => Reward(RewardKind.Praise, id)))), ChipFx(F.Pink)), "leash-row:reward:praise"));
                panel.Children.Add(Row(Label(Loc.Get("leash_rew_pardon"), LeashHelpCatalog.ForReward(RewardKind.Pardon), IconKind.Cut, F.Lilac), LeashCardUi.Chip(Loc.Get("leash_give"), "leash-reward:pardon", () => Reward(RewardKind.Pardon), ChipFx(F.Lilac)), "leash-row:reward:pardon"));
                if (r?.ChasterLinked == true) panel.Children.Add(Row(Label(Loc.Get("leash_rew_credit"), LeashHelpCatalog.ForReward(RewardKind.Credit), IconKind.LockClosed, F.Mint), LeashCardUi.Choices(R.CreditSizes.Select(size =>
                    ("-" + R.Span(size), "leash-reward:credit:" + size, (Func<Task>)(() => Reward(RewardKind.Credit, size: size)))), ChipFx(F.Mint)), "leash-row:reward:credit"));
            }
            _body.Children.Add(sheetCard);
        }
        if (_result != null) _body.Children.Add(LeashCardUi.Text(_result, "leash-holder-result", _resultGood ? F.Mint : F.Gold));
        if (LeashSentList.For(_service(), h.Who.Id) is { } receipts) _body.Children.Add(receipts);
    }
    // WPF LeashHolderCard.cs:339-397: three figures, with goal-relative minutes and unknowns kept unknown.
    private Control Figures()
    {
        var r = _held.Report;
        var row = new global::Avalonia.Controls.Primitives.UniformGrid { Columns = 3, Tag = "leash-figures", Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(Fig(LeashHoldRing.Ring(R.RingFraction(r?.Minutes ?? 0, R.MinutesGoal(_held.Assignment)),
            r?.Minutes.ToString() ?? "-", ((ISolidColorBrush)F.Pink).Color, 48), "leash_fig_minutes", null, "leash-fig-minutes"));
        row.Children.Add(Fig(Figure(r == null ? "-" : r.QuestsDone.ToString(), r == null ? "" : "/" + r.QuestsTotal, F.Text), "leash_fig_quests",
            r == null ? null : Loc.GetF("leash_fig_streak", r.Streak), "leash-fig-quests"));
        if (r?.ChasterLinked == true)
            row.Children.Add(Fig(Figure(r.LockLeftSeconds is int left ? R.LockLeft(left) : "-", "", F.Gold, 17), "leash_fig_lock",
                r.TabSeconds is int tab ? Loc.GetF("leash_fig_tab", R.Tab(tab)) : null, "leash-fig-lock",
                r.TabSeconds > 0 ? F.Red : F.Mint));
        else row.Children.Add(Fig(Figure(r == null ? "-" : r.Streak.ToString(), r == null ? "" : "d", F.Lilac), "leash_fig_streak_label", null, "leash-fig-streak"));
        return row;
    }
    // WPF LeashHolderCard.cs:362-368: the figure in Mono Bold, its unit ("/3", "d") a 0.7 size Dim run after it.
    private static Control Figure(string big, string small, IBrush ink, double size = 21)
    {
        var t = new TextBlock { FontFamily = F.Mono, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (small.Length == 0) (t.Text, t.FontSize, t.Foreground) = (big, size, ink);
        else
        {
            t.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(big) { FontSize = size, Foreground = ink });
            t.Inlines.Add(new global::Avalonia.Controls.Documents.Run(small) { FontSize = size * 0.7, Foreground = F.Dim });
        }
        return new Grid { Height = 48, Children = { t } };
    }
    // WPF :370-394: on the 0x66 black shade, the label a centred caption 4 below, the extra a caption in its own colour.
    private static readonly IBrush Shade = new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
    private static Border Fig(Control visual, string key, string? extra, string tag, IBrush? extraInk = null)
    {
        var body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        visual.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(visual);
        var label = LeashLook.Caption(Loc.Get(key));
        (label.HorizontalAlignment, label.Margin) = (HorizontalAlignment.Center, new Thickness(0, 4, 0, 0));
        body.Children.Add(label);
        if (extra != null)
        {
            var e = LeashLook.Caption(extra, extraInk ?? F.Muted);
            e.HorizontalAlignment = HorizontalAlignment.Center;
            body.Children.Add(e);
        }
        return new Border { Child = body, Tag = tag, Background = Shade, CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 8, 4, 7), Margin = new Thickness(3, 0) };
    }
    // WPF LeashHolderCard.cs:423-430, LeashLook.cs:385-412: seven columns, a dot over its letter; Today is a dashed gold ring.
    private static readonly IBrush Idle = new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0x3D, 0x61));
    // WPF LeashLook.WeekCell (:392-420): a done or punished day glows in its own colour (Glow 6, 0.5), here a box shadow.
    private static Control WeekCell(WeekDay d) => new StackPanel { Tag = "leash-week:" + d.Mark, HorizontalAlignment = HorizontalAlignment.Center, Children = {
        d.Mark is WeekMark.Did or WeekMark.Punished
            ? new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(7.5), Background = d.Mark == WeekMark.Did ? F.Mint : F.Red, Tag = "leash-week-dot",
                BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, Color = d.Mark == WeekMark.Did ? Color.FromArgb(128, 0x5F, 0xFF, 0xD0) : Color.FromArgb(128, 0xFF, 0x5F, 0x7A) }) }
            : new global::Avalonia.Controls.Shapes.Ellipse { Width = 15, Height = 15, Fill = d.Mark == WeekMark.Today ? Brushes.Transparent : Idle,
                Stroke = d.Mark == WeekMark.Today ? F.Gold : null, StrokeThickness = 2, StrokeDashArray = d.Mark == WeekMark.Today ? new() { 1.6, 1.2 } : null },
        new TextBlock { Text = R.DayLetter(d.Day), FontFamily = F.Mono, FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = F.Dim, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) } } };
    // WPF LeashHolderCard.cs:449-461, 507-516, 632-645: the "?" sits on an action or row icon corner.
    private Button Help(LeashHelpEntry e) => LeashHelpButton.Create(e, () => _held.Who.Name);
    private Control WithHelp(Control b, string id) { var q = Help(LeashHelpCatalog.Get(id)!);
        // WPF :455: 5 above the button, 4 into its right margin.
        (q.HorizontalAlignment, q.VerticalAlignment, q.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, -5, b.Margin.Right - 4, 0)); return new Grid { Children = { b, q } }; }
    private Control Label(string text, LeashHelpEntry e, IconKind icon, IBrush ink)
    {
        var face = new IconGlyph { Kind = icon, Size = 13, Foreground = ink };
        var help = LeashHelpButton.Badged(face, e, () => _held.Who.Name);
        help.Margin = new Thickness(0, 0, 6, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { help, LeashCardUi.Text(text) } };
    }
    private Control Helped(WrapPanel row, RewardKind k) { row.Children.Insert(0, Help(LeashHelpCatalog.ForReward(k))); return row; }
    // WPF LeashHolderCard.cs:560-578, 660-665: a Pick chip opens or closes the picker; it stays open across polls.
    private Control Pick(string forWhat, string tag, IBrush accent) => LeashCardUi.Chip(Loc.Get("leash_pick"), tag, () =>
    { _videoFor = _videoFor == forWhat ? null : forWhat; Render(); return Task.CompletedTask; }, onPress: ChipFx(accent));
    // WPF LeashHolderCard.cs:505-539: label and help at left, presets at right.
    private static Grid Row(Control label, Control choices, string tag)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Tag = tag, Margin = new Thickness(0, 2) };
        row.Children.Add(label); Grid.SetColumn(choices, 1); row.Children.Add(choices); return row;
    }
    // WPF LeashHolderCard.cs:613-634: the disc is the button, with its localized name as tooltip.
    private WrapPanel StickerChoices()
    {
        var row = new WrapPanel();
        foreach (var (id, seed) in R.Stickers.Select((id, i) => (id, i)))
        {
            var disc = LeashSelfCard.StickerDisc(id, seed, 36); disc.Margin = new Thickness(0);
            var button = LeashCardUi.Action("", "leash-reward:sticker:" + id, () => Reward(RewardKind.Sticker, id),
                onPress: b => { StartPop(b); EmitSparks(b, 10, F.Gold, F.Mint); });
            button.Content = disc; button.Background = Brushes.Transparent; button.BorderBrush = Brushes.Transparent;
            button.Padding = new Thickness(2); button.CornerRadius = new CornerRadius(18); button.Margin = new Thickness(0, 0, 3, 0);
            ToolTip.SetTip(button, Loc.Get("leash_rew_sticker_" + id)); row.Children.Add(button);
        }
        return row;
    }
    private int _videoCap = LeashVideoCap.Default;
    private Control VideoPicker(Func<LeashWatch, Task> send, bool punish)
    {
        var panel = new StackPanel { Tag = "leash-video-picker" };
        if (punish)
        {
            _videoCap = Math.Min(_videoCap, _held.VideoMax);
            var cap = new LeashCapSlider(Loc.Get("leash_video_cap_label"), _videoCap, "leash-video-cap") { Ceiling = _held.VideoMax };
            ToolTip.SetTip(cap, Loc.Get("leash_video_max_hint"));
            cap.Committed += v => _videoCap = v;
            panel.Children.Add(cap);
        }
        foreach (var (id, title) in FriendsInviteCodes.CatalogueWatches().Take(5))
            panel.Children.Add(LeashCardUi.Action(title, "leash-video:" + id, () => send(new("catalogue", id, title))));
        // WPF Controls/Leash/LeashHolderCard.cs:692: the hint is the box's tooltip; the box draws no placeholder.
        var box = new TextBox { Tag = "leash-ht-box" };
        ToolTip.SetTip(box, Loc.Get("leash_video_ht_hint"));
        var go = LeashCardUi.Action(Loc.Get("leash_send"), "leash-video-send", () => send(new("ht", FriendsDrawerRules.NormaliseHtId(box.Text), null)));
        go.IsEnabled = false;
        // Text property, not TextChanged (raised a frame later): same as FriendsDrawer.Pickers.
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            var id = FriendsDrawerRules.NormaliseHtId(box.Text);
            if (id != box.Text) { box.Text = id; box.CaretIndex = id.Length; }
            go.IsEnabled = id.Length > 0;
        };
        panel.Children.Add(box);
        panel.Children.Add(go);
        return panel;
    }
    // WPF LeashHolderCard.cs:264-318: the "..." pill opens the menu below it: replay the snap, then Let go with its
    // help slip as a chromeless tooltip (AsToolTip, 250 ms delay, 60 s). Letting go asks first (2026-09-28): it ends
    // the leash for both and sets a 24 h cooldown.
    private Button MoreButton(HeldLeash h)
    {
        var replay = new MenuItem { Header = Loc.Get("leash_menu_replay"), Tag = "leash-menu-replay" };
        // WPF LeashDrawerSection.cs:139, :153-156: the holder (me) on the left, this friend on the right.
        replay.Click += (_, _) => LeashAskWindow.OpenSnap(LeashAskWindow.Me(), _held.Who, TopLevel.GetTopLevel(this) as Window);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        heading.Children.Add(new TextBlock { Text = Loc.GetF("leash_menu_release", h.Who.Name), VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), BorderBrush = F.Lilac, BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Tag = "leash-slip-help:" + LeashHelpCatalog.LetGoId,
            Child = new TextBlock { Text = "?", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = F.Lilac,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        var release = new MenuItem { Header = heading, Tag = "leash-release" };
        ToolTip.SetTip(release, new ToolTip
        {
            Content = new LeashHelpSlip(LeashHelpCatalog.Get(LeashHelpCatalog.LetGoId)!, h.Who.Name),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 0, 8, 10),
        });
        WpfPlacement.ApplyToolTip(release, WpfPlacementMode.Right);   // WPF LeashHelpSlip.cs:570 Right: top edges level, not centred
        ToolTip.SetShowDelay(release, 250);
        var tipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        ReleaseHelpTimer = tipTimer;
        tipTimer.Tick += (_, _) => { tipTimer.Stop(); ToolTip.SetIsOpen(release, false); };
        release.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToolTip.IsOpenProperty) return;
            if (ToolTip.GetIsOpen(release)) tipTimer.Start(); else tipTimer.Stop();
        };
        release.DetachedFromVisualTree += (_, _) => tipTimer.Stop();
        release.Click += (_, _) => LeashCutConfirmWindow.Confirm(
            Loc.GetF("leash_release_confirm_title", h.Who.Name), Loc.GetF("leash_release_confirm_body", h.Who.Name),
            Loc.Get("leash_release_confirm_yes"), Loc.Get("leash_cut_confirm_no"), "leash-release-confirm", () => _ = Release(h.Who));
        var menu = WpfPlacement.Apply(new ContextMenu { Items = { replay, release } }, WpfPlacementMode.Bottom);   // WPF :277 Bottom
        // WPF LeashHolderCard.cs:267-272: a 22 px round "…" (13, Muted) on Transparent, 4 px after the "?".
        var more = F.Pill(new TextBlock { Text = "…", FontSize = 13, Foreground = F.Muted, HorizontalAlignment = HorizontalAlignment.Center },
            Brushes.Transparent, F.Muted, "leash-holder-more", Brushes.Transparent);
        global::Avalonia.Automation.AutomationProperties.SetName(more, Loc.Get("friends_action_more"));   // an icon-only button needs its name
        (more.Width, more.Height, more.Padding, more.CornerRadius, more.Margin) = (22, 22, new Thickness(0), new CornerRadius(11), new Thickness(4, 0, 0, 0));
        more.HorizontalContentAlignment = HorizontalAlignment.Center; more.VerticalContentAlignment = VerticalAlignment.Center;
        more.VerticalAlignment = VerticalAlignment.Top;
        more.ContextMenu = menu;
        more.Click += (_, _) => menu.Open(more);
        return more;
    }
    private async Task Release(LeashPerson who)
    {
        var ok = false;
        try { ok = _service() is { } s && await s.ReleaseAsync(who.Id); }
        catch (Exception ex) { Serilog.Log.Debug("[Leash] release failed: {E}", ex.Message); }
        LeashSound.Release(ok, DateTime.UtcNow);   // WPF :322-327: the cut only when the server took it, else Denied
        App.Notifications?.Show(Loc.GetF(ok ? "leash_release_done" : "leash_release_failed", who.Name),
            ok ? Helpers.NotificationType.Info : Helpers.NotificationType.Warning);
    }
    private Task Reward(RewardKind kind, string? token = null, int? size = null) =>
        Send(s => s.RewardAsync(_held.Who.Id, kind, token, size), Honest("leash_done_reward"));
    // WPF LeashHolderCard.cs:722/744: a punishment always names its friend; other sends say "Sent." once receipts exist.
    private string Punished(LeashSendResult r) => Loc.GetF(r.Status == LeashSendStatus.Queued ? "leash_done_punish_queued" : "leash_done_punish", _held.Who.Name);
    private Func<LeashSendResult, string> Honest(string oldKey) => _ =>
        _service()?.ReceiptsSupported == true ? Loc.Get("leash_res_sent") : Loc.GetF(oldKey, _held.Who.Name);
    /// <summary>Test seam: the holder's own action cues (WPF LeashFx.Sent / Denied / Jingle).</summary>
    internal Action<LeashCue> PlayCue { get; set; } = cue =>
    {
        var now = DateTime.UtcNow;
        if (cue == LeashCue.Sent) LeashSound.Sent(now);
        else if (cue == LeashCue.Jingle) LeashSound.Jingle(now);
        else if (cue == LeashCue.Denied) LeashSound.Denied(now);
    };
    private void Cue(LeashCue cue) { try { PlayCue(cue); } catch { } }
    // WPF LeashHolderCard.Guarded (:765-780): Sent when the server took it, Denied on TooFast / Dnd / Failed or a throw.
    private async Task Send(Func<ILeashService, Task<LeashSendResult>> call, Func<LeashSendResult, string> good, bool close = true, bool sentCue = true)
    {
        LeashSendResult result;
        try
        {
            if (_service() is { } s)
            {
                result = await call(s);
                if (R.IsGood(result.Status)) { if (sentCue) Cue(LeashCue.Sent); }
                else if (result.Status is LeashSendStatus.TooFast or LeashSendStatus.Dnd or LeashSendStatus.Failed) Cue(LeashCue.Denied);
            }
            else result = new(LeashSendStatus.Off);
        }
        catch { Cue(LeashCue.Denied); result = new(LeashSendStatus.Failed); }
        if (close && R.IsGood(result.Status)) _sheet = _videoFor = null;
        Word(result, R.IsGood(result.Status) ? good(result) : "");
    }
    private void Word(LeashSendResult result, string goodText)
    {
        _resultGood = R.IsGood(result.Status);
        _result = _resultGood ? goodText
            : result.Status == LeashSendStatus.Dnd && result.DndUntil is { } until
                ? Loc.GetF("leash_res_dnd_until", _held.Who.Name, R.DndUntilText(until)) : Loc.Get(R.ResultKey(result.Status));
        _resultTimer.Stop();
        _resultTimer.Start(); // WPF Word: always, so a send finishing on a dismissed drawer still clears
        Render();
    }

    // ---- card FX (WPF LeashFx.Swing / Pop / Sparks / Tug, MotionFx.StaggerIn) -------------------
    private static double MotionAmount() => RenderProof.Rendering ? 0 : F.FeedMotionAmount;
    private bool Attached => TopLevel.GetTopLevel(this) != null;
    private Action<Button> ChipFx(IBrush accent) => b => { StartPop(b); EmitSparks(b, 8, accent, F.Gold); };
    private void OnAmbientChanged() { if (!AmbientFxCanvas.Env.AllowAmbientLoops) StopSwing(); else if (_swing == null) StartSwing(); }
    private void StopAllFx() { StopSwing(); StopStagger(); StopPop(); ClearSparks(); StopTug(); }

    private void StartSwing()
    {
        StopSwing();
        if (_tag == null || !Attached || RenderProof.Rendering || !AmbientFxCanvas.Env.AllowAmbientLoops) return;
        _tag.RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative);
        var rot = new RotateTransform(); _tag.RenderTransform = rot;
        (_swing = new BeatLoop(_tag, s => rot.Angle = -8 * Math.Cos(s * Math.PI / 1.5))).Start();
    }
    private void StopSwing() { _swing?.Stop(); _swing = null; if (_tag?.RenderTransform is RotateTransform r) r.Angle = 0; }

    private void StartStagger(Control sheet)
    {
        StopStagger();
        if (!Attached || MotionAmount() <= 0) return;
        var move = new TranslateTransform(0, 10);
        (sheet.RenderTransform, sheet.Opacity) = (move, 0);
        double fadeMs = GentleVisuals.RiseMs(220, CoreSettings.Current.GentleVisuals), riseMs = 260, endMs = Math.Max(fadeMs, riseMs);
        (_stagger = new BeatLoop(sheet, s =>
        {
            double ms = s * 1000, fp = Math.Clamp(ms / fadeMs, 0, 1), rp = Math.Clamp(ms / riseMs, 0, 1);
            sheet.Opacity = 1 - (1 - fp) * (1 - fp); move.Y = 10 * (1 - rp) * (1 - rp);
            if (ms >= endMs) StopStagger();
        }) { OnParked = StopStagger }).Start();
    }
    private void StopStagger()
    {
        _stagger?.Stop(); _stagger = null;
        if (_sheetPanel == null) return;
        _sheetPanel.Opacity = 1;
        if (_sheetPanel.RenderTransform is TranslateTransform m) m.Y = 0;
        _sheetPanel.ClearValue(RenderTransformProperty);
    }

    private void StartPop(Control chip)
    {
        StopPop();
        var k = MotionAmount();
        if (!Attached || k <= 0) return;
        // Theme/Styles.xaml attaches TransformOperationsTransition on Button.RenderTransform; pause it while Pop owns the scale.
        (chip.Transitions, chip.RenderTransformOrigin) = (null, RelativePoint.Center);
        var scale = new ScaleTransform(1, 1);
        (chip.RenderTransform, _popChip, _popScale) = (scale, chip, scale);
        (_pop = new BeatLoop(chip, s =>
        {
            double ms = s * 1000, p = Math.Clamp(ms / 100, 0, 1), q = Math.Clamp((ms - 100) / 260, 0, 1);
            double v = ms <= 100 ? 1 - (1 - p) * (1 - p) : Math.Exp(-4 * q) * Math.Cos(2 * Math.PI * q);
            scale.ScaleX = scale.ScaleY = ms >= 360 ? 1 : 1 + 0.18 * k * v;
            if (ms >= 360) StopPop();
        }) { OnParked = StopPop }).Start();
    }
    private void StopPop()
    {
        _pop?.Stop(); _pop = null;
        if (_popScale != null) { _popScale.ScaleX = _popScale.ScaleY = 1; _popScale = null; }
        if (_popChip != null)
        {
            _popChip.ClearValue(RenderTransformProperty); _popChip.ClearValue(RenderTransformOriginProperty);
            _popChip.ClearValue(TransitionsProperty); _popChip = null;
        }
    }

    private void EmitSparks(Control from, int baseCount, IBrush first, IBrush second)
    {
        var k = MotionAmount();
        int count = (int)(baseCount * k);
        if (!Attached || count <= 0) return; // WPF LeashFx.Sparks: Gentle caps Level at Reduced (halved), never zero
        var centre = from.TranslatePoint(new Point(from.Bounds.Width / 2, from.Bounds.Height / 2), _fx) ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var born = BeatLoop.Time.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            double size = 3 + Rng.NextDouble() * 4, ang = Rng.NextDouble() * Math.PI * 2, dist = (24 + Rng.NextDouble() * 60) * k;
            var move = new TranslateTransform();
            var dot = new Ellipse { Width = size, Height = size, Fill = i % 2 == 0 ? first : second, IsHitTestVisible = false, Tag = "leash-spark", RenderTransform = move };
            Canvas.SetLeft(dot, centre.X - size / 2); Canvas.SetTop(dot, centre.Y - size / 2);
            _fx.Children.Add(dot);
            _sparks.Add(new Spark(dot, move, born, Math.Cos(ang) * dist, Math.Sin(ang) * dist, 520 + Rng.Next(320)));
        }
        if (_sparkLoop == null) (_sparkLoop = new BeatLoop(_fx, _ => StepSparks()) { OnParked = ClearSparks }).Start();
    }
    private void StepSparks()
    {
        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            var s = _sparks[i];
            double p = Math.Clamp(BeatLoop.Time.GetElapsedTime(s.Born).TotalMilliseconds / s.DurMs, 0, 1), q = 1 - (1 - p) * (1 - p);
            (s.Move.X, s.Move.Y, s.Dot.Opacity) = (s.Dx * q, (s.Dy + 10) * q, 1 - p);
            if (p >= 1) { _fx.Children.Remove(s.Dot); _sparks.RemoveAt(i); }
        }
        if (_sparks.Count == 0) { _sparkLoop?.Stop(); _sparkLoop = null; }
    }
    private void ClearSparks()
    {
        _sparkLoop?.Stop(); _sparkLoop = null;
        foreach (var s in _sparks) _fx.Children.Remove(s.Dot);
        _sparks.Clear();
    }

    private void StartTug()
    {
        var k = MotionAmount();
        if (!Attached || k <= 0) return;
        StopTug();
        (_tugPrior, _tugOrigin, _tugTurn, _tugMove, _tugGroup, _tugAmount) = (RenderTransform, RenderTransformOrigin, new RotateTransform(), new TranslateTransform(), new TransformGroup(), k);
        _tugGroup.Children.Add(_tugPrior as Transform ?? new MatrixTransform { Matrix = _tugPrior?.Value ?? Matrix.Identity });
        _tugGroup.Children.Add(_tugTurn); _tugGroup.Children.Add(_tugMove);
        (RenderTransformOrigin, RenderTransform) = (RelativePoint.Center, _tugGroup);
        (_tugLoop = new BeatLoop(this, s => StepTug(s * 1000)) { OnParked = StopTug }).Start();
    }
    private void StepTug(double ms)
    {
        if (_tugTurn == null || _tugMove == null) return;
        if (ms >= 520 || MotionAmount() <= 0) { StopTug(); return; }
        double t = Math.Clamp(ms / 520, 0, 1), x, angle;
        if (t <= 0.3) { var q = t / 0.3; (x, angle) = (-12 * (1 - (1 - q) * (1 - q)), -2.2 * q); }
        else if (t <= 0.6) { var q = (t - 0.3) / 0.3; var ease = q < 0.5 ? 2 * q * q : 1 - 2 * (1 - q) * (1 - q); (x, angle) = (-12 + 17 * ease, -2.2 + 3.3 * q); }
        else { var q = (t - 0.6) / 0.4; (x, angle) = (5 * (1 - BillboardTiming.Thud(q)), 1.1 * (1 - q)); }
        (_tugMove.X, _tugTurn.Angle) = (x * _tugAmount, angle * _tugAmount);
    }
    private void StopTug()
    {
        var loop = _tugLoop; _tugLoop = null; loop?.Stop();
        if (ReferenceEquals(RenderTransform, _tugGroup)) (RenderTransform, RenderTransformOrigin) = (_tugPrior, _tugOrigin);
        (_tugGroup, _tugMove, _tugTurn, _tugPrior) = (null, null, null, null);
    }
}
