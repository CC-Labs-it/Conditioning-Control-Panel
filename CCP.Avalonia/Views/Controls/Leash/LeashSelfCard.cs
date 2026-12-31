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
        // WPF LeashSelfCard.cs:44 FriendsLook.Glow(Pink, 18, 0.16): the card's own box shadow, not an Effect.
        BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, Color = Color.FromArgb(41, 0xFF, 0x5F, 0xB4) });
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

        // WPF LeashSelfCard.cs:105-113: the mint chunky scissors, first under the name.
        var cut = LeashLook.Chunky(Loc.Get("leash_cut"), LeashLook.Tone.Mint, "scissors", size: 14);
        (cut.Tag, cut.Margin, cut.HorizontalAlignment) = ("leash-cut", new Thickness(0, 10, 0, 0), HorizontalAlignment.Stretch);
        ToolTip.SetTip(cut, Loc.Get("leash_cut_tip"));
        cut.Click += async (_, _) => await CutAsync();
        _body.Children.Add(cut); // Always first, enabled, one click, no confirmation or price.

        var waiting = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Tag = "leash-self-waiting" };
        var pending = LeashUiRules.PendingGateCount(_me.Pending);
        if (pending > 0) waiting.Children.Add(Line("bolt", Loc.GetF("leash_self_pending", pending), F.Red));
        if (_me.Assignment is { } a)
        {
            var key = a.Status switch { AssignStatus.Done => "leash_self_task_done", AssignStatus.Missed => "leash_self_task_missed", _ => "leash_self_task_open" };
            var color = a.Status switch { AssignStatus.Done => F.Mint, AssignStatus.Missed => F.Dim, _ => F.Gold };
            // The task-size wording already lives in Core; no second rules copy in this head.
            var sizeKey = LeashUiRules.AssignSizeKey(a.Kind);
            var what = a.Kind == AssignKind.Video ? Loc.Get(sizeKey) : Loc.GetF(sizeKey, a.Size);
            waiting.Children.Add(Line("task", Loc.GetF(key, what, _me.Holder.Name), color, "leash-self-assignment"));
            if (LeashAssignRule.OfferWatch(a))
            {
                // WPF LeashSelfCard.cs:148-158: a gold chunky with the play mark, indented 20.
                var running = LeashTaskHost.Runner?.RunningAid == a.Aid;
                var watch = LeashLook.Chunky(Loc.Get(running ? "leash_self_watching" : "leash_self_watch"), LeashLook.Tone.Gold, "play", size: 12.5);
                (watch.Tag, watch.Margin, watch.HorizontalAlignment) = ("leash-self-watch", new Thickness(20, 4, 0, 4), HorizontalAlignment.Left);
                watch.IsEnabled = !running;
                watch.Click += (_, _) => StartWatch(a);
                waiting.Children.Add(watch);
            }
        }
        if (_me.Pardons > 0) waiting.Children.Add(Line("scissors", Loc.GetF("leash_self_pardons", _me.Pardons), F.Lilac));
        if (waiting.Children.Count == 0) waiting.Children.Add(Line("heart", Loc.Get("leash_self_clear"), F.Muted));
        _body.Children.Add(waiting);

        // WPF LeashSelfCard.cs:187-226: mono captions over segmented switches.
        var switches = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var level = LeashLook.Caption(Loc.Get("leash_self_level"));
        level.Margin = new Thickness(2, 0, 0, 4);
        switches.Children.Add(level);
        switches.Children.Add(LeashLook.Segmented(new[] { Loc.Get("leash_level_soft"), Loc.Get("leash_level_standard"), Loc.Get("leash_level_strict") },
            (int)_me.Intensity, i => _ = SetLevelAsync((LeashIntensity)i), "leash-level"));
        switches.Children.Add(new LeashLevelHelp(_me.Intensity, lines: true));
        var quiet = LeashUiRules.DndOn(_me.DndUntil, DateTimeOffset.UtcNow);
        var quietCaption = LeashLook.Caption(quiet && _me.DndUntil is { } u ? Loc.GetF("leash_self_quiet_until", LeashUiRules.DndUntilText(u)) : Loc.Get("leash_self_quiet"),
            quiet ? F.Lilac : null);
        (quietCaption.Margin, quietCaption.Tag) = (new Thickness(2, 8, 0, 4), "leash-self-quiet");
        switches.Children.Add(quietCaption);
        switches.Children.Add(LeashLook.Segmented(new[] { Loc.Get("leash_dnd_off"), Loc.Get("leash_dnd_1h"), Loc.Get("leash_dnd_4h"), Loc.Get("leash_dnd_today") },
            quiet ? -1 : 0, i => _ = SetDndAsync(i switch { 1 => LeashDnd.OneHour, 2 => LeashDnd.FourHours, 3 => LeashDnd.Today, _ => LeashDnd.Off }), "leash-dnd", 11.5));
        var cap = new LeashCapSlider(Loc.Get("leash_video_max"), _me.VideoMax, "leash-video-max") { Margin = new Thickness(2, 10, 2, 0) };
        ToolTip.SetTip(cap, Loc.Get("leash_video_max_hint"));
        cap.Committed += m => _ = SetVideoMaxAsync(m);
        switches.Children.Add(cap);
        // WPF Controls/Leash/LeashSelfCard.cs:220-224; the head owns the hold route, but on Wayland the
        // shortcuts portal may be unbound or unable to report a key release, so point at the button above.
        var hold = LeashLook.Caption(LeashHead.WaylandSession ? Loc.Get("leash_self_cut_wayland")
            : Loc.GetF("leash_self_hold_hint", LeashHoldToCut.KeyLabel(CoreSettings.Current.PanicKey)), F.Muted);
        (hold.Margin, hold.TextWrapping, hold.TextTrimming, hold.Tag) = (new Thickness(2, 10, 0, 0), TextWrapping.Wrap, TextTrimming.None, "leash-self-hold");
        switches.Children.Add(hold);
        _body.Children.Add(switches);
        if (_me.Stickers.Count > 0)
        {
            // WPF Controls/Leash/LeashSelfCard.cs:248-264: compact shelf, newest first.
            var shelf = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Tag = "leash-shelf" };
            var caption = LeashLook.Caption(Loc.GetF("leash_self_shelf", _me.Stickers.Count));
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
        // WPF LeashSelfCard.cs:267-280: a quiet outlined pill, the eye and the words in lilac, centred.
        var eye = LeashLook.Icon("eye", F.Lilac, 13);
        eye.Margin = new Thickness(0, 0, 6, 0);
        var previewWords = F.Label(Loc.GetF(_preview ? "leash_self_preview_hide" : "leash_self_preview", _me.Holder.Name), 12, F.Lilac, F.Display);
        var preview = F.Pill(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { eye, previewWords } },
            Brushes.Transparent, F.Lilac, "leash-preview-toggle", F.Line2);
        (preview.CornerRadius, preview.Padding, preview.Margin) = (new CornerRadius(10), new Thickness(8, 5, 8, 5), new Thickness(0, 10, 0, 0));
        (preview.HorizontalAlignment, preview.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Center);
        preview.Click += (_, _) => { _preview = !_preview; Render(); };
        _body.Children.Add(preview);
        if (_preview)
        {
            // WPF LeashSelfCard.cs:284-299: the card 8 px under the pill, then a 10.5 Dim note.
            var report = (_service() as LeashService)?.LastReport;
            _body.Children.Add(new LeashHolderCard(new HeldLeash(new LeashPerson("me", Loc.Get("leash_you"), null), true,
                _me.Intensity, _me.Since, _me.Day, _me.DndUntil, report, Array.Empty<WeekDay>(), _me.Pending, _me.Assignment, 0),
                () => null, true) { IsHitTestVisible = false, Opacity = 0.92, Margin = new Thickness(0, 8, 0, 0), Tag = "leash-preview" });
            var note = F.Label(Loc.GetF("leash_self_preview_note", _me.Holder.Name), 10.5, F.Dim);
            (note.Margin, note.TextWrapping, note.TextTrimming) = (new Thickness(2, 4, 0, 0), TextWrapping.Wrap, TextTrimming.None);
            _body.Children.Add(note);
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

    // WPF LeashSelfCard.cs:177-185: the mockup's line icon, then 12 SemiBold words in the drawer's Segoe UI.
    private static Control Line(string icon, string text, IBrush color, string? tag = null)
    {
        var glyph = LeashLook.Icon(icon, color, 13);
        (glyph.Margin, glyph.VerticalAlignment) = (new Thickness(0, 0, 7, 0), VerticalAlignment.Center);
        var label = F.Label(text, 12, color, null, FontWeight.SemiBold);
        label.Tag = tag;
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
}
