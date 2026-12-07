// PORTED from WPF Controls/Leash/LeashSelfCard.cs. Own-card safety and settings slice.
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;
using LeashUiRules = ConditioningControlPanel.Controls.Leash.LeashUiRules;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Leash;

public sealed class LeashSelfCard : Border
{
    private static readonly IBrush Ink = new ImmutableSolidColorBrush(Color.Parse("#0B0716"));
    private readonly Func<ILeashService?> _service;
    private readonly StackPanel _body = new();
    private readonly Canvas _sparks = new() { IsHitTestVisible = false, ClipToBounds = false, Tag = "leash-self-sparks" };
    private BeatLoop? _sparkLoop;
    internal Action? SparkOverride { get; set; }
    private MyLeash _me;
    private bool _preview;

    // RenderProof constructs every control in Views with a no-argument sample constructor.
    internal LeashSelfCard() : this(new MyLeash(new LeashPerson("sample", "Juno", null),
        LeashIntensity.Standard, DateTimeOffset.UtcNow.AddDays(-2), 3, null, LeashRemoteMode.Ask,
        Array.Empty<Punishment>(), null, 0, Array.Empty<Sticker>()), () => null) { }

    internal LeashSelfCard(MyLeash me, Func<ILeashService?> service)
    {
        _me = me;
        _service = service;
        Tag = "leash-self-card";
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#361433"), 0), new GradientStop(Color.Parse("#1F1528"), 1) },
        };
        BorderBrush = new SolidColorBrush(Color.Parse("#88FF5FB4"));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(12);
        Margin = new Thickness(0, 4, 0, 6);
        Child = new Grid { Children = { _body, _sparks } };
        DetachedFromVisualTree += (_, _) => StopSparks();
        Render();
    }

    internal void Update(MyLeash me) { _me = me; Render(); }

    private void Render()
    {
        _body.Children.Clear();
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { FontFamily = F.Display, FontSize = 16, Foreground = F.Text, TextTrimming = TextTrimming.CharacterEllipsis, Tag = "leash-self-title" };
        title.Inlines!.Add(new Run(_me.Holder.Name) { Foreground = F.Gold, FontWeight = FontWeight.SemiBold });
        title.Inlines.Add(new Run(" " + Loc.Get("leash_self_holds")));
        who.Children.Add(title);
        var day = Label(Loc.GetF("leash_self_day", _me.Day), 11, F.Pink, "leash-self-day");
        day.FontFamily = F.Mono; day.Margin = new Thickness(6, 0, 0, 0);
        who.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0), Children = { LeashSnapCard.Chain(44, 8), day } });
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var avatar = F.Avatar(_me.Holder.Name, 40, null, _me.Holder.Look, _me.Holder.AvatarUrl);
        avatar.Margin = new Thickness(0, 0, 10, 0);
        head.Children.Add(avatar);
        Grid.SetColumn(who, 1); head.Children.Add(who);
        var help = LeashExplainWindow.HelpButton("self", () => TopLevel.GetTopLevel(this) as Window);
        help.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(help, 2); head.Children.Add(help);
        _body.Children.Add(head);

        var cut = Button(Loc.Get("leash_cut"), "leash-cut", F.Mint, F.MintInk, IconKind.Cut);
        ToolTip.SetTip(cut, Loc.Get("leash_cut_tip"));
        cut.Click += async (_, _) => await CutAsync();
        _body.Children.Add(cut); // Always first, enabled, one click, no confirmation or price.

        var waiting = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Tag = "leash-self-waiting" };
        var pending = LeashUiRules.PendingGateCount(_me.Pending);
        if (pending > 0) waiting.Children.Add(Line(IconKind.Flash, Loc.GetF("leash_self_pending", pending), F.Red));
        if (_me.Assignment is { } a)
        {
            var key = a.Status switch { AssignStatus.Done => "leash_self_task_done", AssignStatus.Missed => "leash_self_task_missed", _ => "leash_self_task_open" };
            var color = a.Status switch { AssignStatus.Done => F.Mint, AssignStatus.Missed => F.Dim, _ => F.Gold };
            // The task-size wording already lives in Core; no second rules copy in this head.
            var sizeKey = LeashUiRules.AssignSizeKey(a.Kind);
            var what = a.Kind == AssignKind.Video ? Loc.Get(sizeKey) : Loc.GetF(sizeKey, a.Size);
            waiting.Children.Add(Line(IconKind.TaskList, Loc.GetF(key, what, _me.Holder.Name), color, "leash-self-assignment"));
            if (LeashAssignRule.OfferWatch(a))
            {
                var running = LeashTaskHost.Runner?.RunningAid == a.Aid;
                var watch = Button(Loc.Get(running ? "leash_self_watching" : "leash_self_watch"), "leash-self-watch", F.Gold, Ink, IconKind.Play);
                watch.IsEnabled = !running;
                watch.HorizontalAlignment = HorizontalAlignment.Left;
                watch.Click += (_, _) => StartWatch(a);
                waiting.Children.Add(watch);
            }
        }
        if (_me.Pardons > 0) waiting.Children.Add(Line(IconKind.Cut, Loc.GetF("leash_self_pardons", _me.Pardons), F.Lilac));
        if (waiting.Children.Count == 0) waiting.Children.Add(Line(IconKind.Heart, Loc.Get("leash_self_clear"), F.Muted));
        _body.Children.Add(waiting);

        _body.Children.Add(Caption(Loc.Get("leash_self_level")));
        _body.Children.Add(Segments(new[] { "leash_level_soft", "leash_level_standard", "leash_level_strict" },
            (int)_me.Intensity, "leash-level", i => _ = SetLevelAsync((LeashIntensity)i)));
        _body.Children.Add(new LeashLevelHelp(_me.Intensity, lines: true));
        var quiet = LeashUiRules.DndOn(_me.DndUntil, DateTimeOffset.UtcNow);
        var quietCaption = Caption(quiet && _me.DndUntil is { } u ? Loc.GetF("leash_self_quiet_until", LeashUiRules.DndUntilText(u)) : Loc.Get("leash_self_quiet"), "leash-self-quiet");
        if (quiet) quietCaption.Foreground = F.Lilac;
        _body.Children.Add(quietCaption);
        _body.Children.Add(Segments(new[] { "leash_dnd_off", "leash_dnd_1h", "leash_dnd_4h", "leash_dnd_today" },
            quiet ? -1 : 0, "leash-dnd", i => _ = SetDndAsync(i switch { 1 => LeashDnd.OneHour, 2 => LeashDnd.FourHours, 3 => LeashDnd.Today, _ => LeashDnd.Off })));
        var cap = new LeashCapSlider(Loc.Get("leash_video_max"), _me.VideoMax, "leash-video-max") { Margin = new Thickness(2, 10, 2, 0) };
        ToolTip.SetTip(cap, Loc.Get("leash_video_max_hint"));
        cap.Committed += m => _ = SetVideoMaxAsync(m);
        _body.Children.Add(cap);
        // WPF Controls/Leash/LeashSelfCard.cs:220-224; the head owns the hold route, but on Wayland the
        // shortcuts portal may be unbound or unable to report a key release, so point at the button above.
        _body.Children.Add(Caption(LeashHead.WaylandSession ? Loc.Get("leash_self_cut_wayland")
            : Loc.GetF("leash_self_hold_hint", LeashHoldToCut.KeyLabel(CoreSettings.Current.PanicKey)), "leash-self-hold"));
        if (_me.Stickers.Count > 0)
        {
            // WPF Controls/Leash/LeashSelfCard.cs:248-264: compact shelf, newest first.
            var shelf = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Tag = "leash-shelf" };
            var caption = Caption(Loc.GetF("leash_self_shelf", _me.Stickers.Count));
            caption.Margin = new Thickness(2, 0, 0, 4);
            shelf.Children.Add(caption);
            var wrap = new WrapPanel();
            int i = 0;
            foreach (var s in _me.Stickers.Reverse().Take(14))
            {
                var disc = StickerDisc(s.Id, i++);
                ToolTip.SetTip(disc, Loc.GetF("leash_sticker_from", s.From.Name));
                wrap.Children.Add(disc);
            }
            shelf.Children.Add(wrap);
            _body.Children.Add(shelf);
        }
        // WPF LeashSelfCard.cs:267-299: the local report, read-only, with no guessed week strip.
        var preview = Button(Loc.GetF(_preview ? "leash_self_preview_hide" : "leash_self_preview", _me.Holder.Name),
            "leash-preview-toggle", F.Raised, F.Text, IconKind.Eye);
        preview.Click += (_, _) => { _preview = !_preview; Render(); };
        _body.Children.Add(preview);
        if (_preview)
        {
            var report = (_service() as LeashService)?.LastReport;
            _body.Children.Add(new LeashHolderCard(new HeldLeash(new LeashPerson("me", Loc.Get("leash_you"), null), true,
                _me.Intensity, _me.Since, _me.Day, _me.DndUntil, report, Array.Empty<WeekDay>(), _me.Pending, _me.Assignment, 0),
                () => null, true) { IsHitTestVisible = false, Opacity = 0.92 });
            _body.Children.Add(Label(Loc.GetF("leash_self_preview_note", _me.Holder.Name), 11, F.Dim));
        }
    }

    // WPF Controls/Leash/LeashLook.cs:351-383: the same disc artwork and seeded tilt.
    internal static Grid StickerDisc(string id, int seed, double size = 36)
    {
        var (brush, word) = id switch
        {
            "good" => (F.Gold, "GOOD"), "star" => (F.Gold, ""),
            "pet" => (F.Lilac, "PET"), "heart" => (F.Pink, ""), "wow" => (F.Mint, "WOW"),
            _ => (F.Lilac, (id.Length > 4 ? id.Substring(0, 4) : id).ToUpperInvariant()),
        };
        var disc = new Grid
        {
            Width = size, Height = size, Margin = new Thickness(0, 0, 5, 5),
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = new RotateTransform(((seed * 37) % 21) - 10),
            Tag = "leash-sticker:" + id,
        };
        disc.Children.Add(new Ellipse
        {
            Fill = brush,
            Effect = new DropShadowEffect { Color = ((ISolidColorBrush)brush).Color, BlurRadius = 6, OffsetX = 0, OffsetY = 0, Opacity = 0.35 },
        });
        // WPF's star/heart faces (LeashLook.cs:356-358) use the head's semantic icon renderer.
        if (id is "star" or "heart")
            disc.Children.Add(new IconGlyph
            {
                Kind = id == "star" ? IconKind.Star : IconKind.Heart, Variant = IconVariant.Filled,
                Size = size * 0.5, Foreground = new SolidColorBrush(Color.Parse("#1B1026")),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
        else disc.Children.Add(new TextBlock
        {
            Text = word, FontFamily = F.Mono, FontWeight = FontWeight.Bold,
            FontSize = word.Length > 1 ? size * 0.3 : size * 0.5,
            Foreground = new SolidColorBrush(Color.Parse("#1B1026")),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        return disc;
    }

    internal async Task CutAsync()
    {
        try { if (SparkOverride is { } spark) spark(); else StartSparks(); } catch { }
        // The rail drawer's popup is not the shell window: route it through the shell's one cut path too.
        if ((TopLevel.GetTopLevel(this) as MainShellWindow ?? MainShellWindow.Current) is { } shell) await shell.CutLeashAsync();
        else
        {
            // The task shutdown can close the drawer and unbind it before the cut is sent.
            ILeashService? service = null;
            try { service = _service(); } catch { }
            // WPF LeashSurfaces.NoteCut ends the task and closes its window before the service cut.
            try { LeashTaskHost.EndTask("cut"); } catch { }
            try { App.Notifications?.Show(Loc.Get("leash_cut_done"), Helpers.NotificationType.Success); } catch { }
            try { LeashHead.NoteCut(); } catch { }
            try { if (service != null) await service.CutAsync(); } catch { }
        }
    }

    private void StopSparks() { _sparkLoop?.Stop(); _sparkLoop = null; _sparks.Children.Clear(); }

    private void StartSparks()
    {
        StopSparks();
        var amount = F.FeedMotionAmount;
        if (amount <= 0) return;
        var particles = new List<(Ellipse Dot, double X, double Y, double Duration)>();
        var rng = new Random();
        for (var i = 0; i < (int)(14 * amount); i++)
        {
            var size = 3 + rng.NextDouble() * 4;
            var angle = rng.NextDouble() * Math.PI * 2;
            var distance = (32 + rng.NextDouble() * 80) * amount;
            var dot = new Ellipse { Width = size, Height = size, Fill = i % 2 == 0 ? F.Mint : F.Lilac, RenderTransform = new TranslateTransform() };
            Canvas.SetLeft(dot, Bounds.Width / 2 - size / 2); Canvas.SetTop(dot, 70 - size / 2);
            _sparks.Children.Add(dot);
            particles.Add((dot, Math.Cos(angle) * distance, Math.Sin(angle) * distance, 520 + rng.Next(320)));
        }
        if (TopLevel.GetTopLevel(this) == null) return;
        _sparkLoop = new BeatLoop(this, seconds =>
        {
            foreach (var (dot, x, y, duration) in particles)
            {
                var p = Math.Clamp(seconds * 1000 / duration, 0, 1);
                var q = 1 - (1 - p) * (1 - p);
                var move = (TranslateTransform)dot.RenderTransform!;
                move.X = x * q; move.Y = (y + 10) * q; dot.Opacity = 1 - p;
            }
            if (seconds >= 0.84) StopSparks();
        });
        _sparkLoop.OnParked = StopSparks;
        _sparkLoop.Start();
    }

    private static Control Line(IconKind icon, string text, IBrush color, string? tag = null)
    {
        var glyph = new IconGlyph { Kind = icon, Size = 13, Foreground = color, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var label = Label(text, 12, color, tag); label.FontWeight = FontWeight.SemiBold;
        var row = new DockPanel { Margin = new Thickness(2, 2, 0, 2) };
        DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph); row.Children.Add(label);
        return row;
    }

    internal async Task SetLevelAsync(LeashIntensity level)
    {
        if (_me.Intensity == level) return;
        _me = _me with { Intensity = level }; Render();
        try { if (_service() is { } s) await s.SetIntensityAsync(level); } catch { }
    }

    internal async Task SetDndAsync(LeashDnd dnd)
    {
        try { if (_service() is { } s) await s.SetDndAsync(dnd); } catch { }
    }

    internal async Task SetVideoMaxAsync(int minutes)
    {
        if (_me.VideoMax == minutes) return;
        _me = _me with { VideoMax = minutes };
        try { if (_service() is { } s) await s.SetVideoMaxAsync(minutes); } catch { }
    }

    internal bool StartWatch(Assignment a)
    {
        var runner = LeashTaskHost.Runner;
        var ok = false;
        try { ok = runner?.StartAssignmentWatch(a) == true; } catch { }
        if (!ok) App.Notifications?.Show(Loc.Get(runner?.IsRunning == true ? "leash_self_watch_busy" : "leash_self_watch_cannot"), Helpers.NotificationType.Warning);
        Render();
        return ok;
    }

    private static TextBlock Label(string text, double size, IBrush color, string? tag = null) => new()
    {
        Text = text, FontSize = size, Foreground = color, FontFamily = F.Display,
        TextWrapping = TextWrapping.Wrap, Tag = tag, Margin = new Thickness(2, 2, 0, 2),
    };
    private static TextBlock Caption(string text, string? tag = null)
    {
        var caption = Label(text, 11.5, F.Muted, tag);
        caption.Margin = new Thickness(2, 10, 0, 4); return caption;
    }
    private static Button Button(string text, string tag, IBrush bg, IBrush ink, IconKind? icon = null)
    {
        object content = icon is { } k ? F.GlyphContent(k, text, center: true) : text;
        var b = F.Pill(content, bg, ink, tag, bg, bg == F.Raised ? null : bg);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.Padding = new Thickness(10, 7); b.CornerRadius = new CornerRadius(10);
        b.Margin = new Thickness(0, 10, 0, 0);
        return b;
    }
    private static Grid Segments(string[] keys, int selected, string tag, Action<int> pick)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", keys.Select(_ => "*"))) };
        for (var i = 0; i < keys.Length; i++)
        {
            var index = i;
            var b = Button(Loc.Get(keys[i]), tag + ":" + i, selected == i ? F.Lilac : F.Raised, selected == i ? Ink : F.Text);
            b.Margin = new Thickness(2, 0); b.Click += (_, _) => pick(index);
            Grid.SetColumn(b, i); row.Children.Add(b);
        }
        return row;
    }
}
