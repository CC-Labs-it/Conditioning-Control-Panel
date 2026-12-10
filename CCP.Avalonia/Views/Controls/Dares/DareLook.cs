using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Theme;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.Transformation;
using ConditioningControlPanel.Controls.Dares;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Dares;

// WPF c2cf10de4d Controls/Dares/DareLook.cs:31-73, 307-318.
internal static class DareLook
{
    // WPF 6247691138 Controls/Dares/DareLook.cs:165-201.
    public static Color ToneColor(DareTone tone) => tone switch
    {
        DareTone.Cant or DareTone.Dare => Color.FromRgb(0xC2, 0x2B, 0x2B),
        DareTone.Duel or DareTone.CameraOn => Color.FromRgb(0x2C, 0x8A, 0x57),
        DareTone.Pics => Color.FromRgb(0xE0, 0x66, 0x3A),
        DareTone.Minutes => Color.FromRgb(0x1F, 0x8A, 0x8A),
        DareTone.Video => Color.FromRgb(0xCC, 0x3D, 0x7A),
        DareTone.Session => Color.FromRgb(0x8A, 0x3F, 0x8F),
        DareTone.Bubbles => Color.FromRgb(0x2F, 0x86, 0xC9),
        DareTone.Sp => Color.FromRgb(0xB0, 0x7A, 0x00),
        DareTone.Lock => Color.FromRgb(0x33, 0x61, 0x8F),
        DareTone.CameraOff => Color.FromRgb(0x7A, 0x6A, 0x8F),
        _ => Color.FromRgb(0x3A, 0x1D, 0x78),
    };

    // WPF DareLook.cs:183-198 ToneIcon (the one map WPF uses, :346 and :695), its names as Fluent kinds. Owner decision
    // 2026-12-07 (follow-up 156): this replaced an older MDL2-based map (Lock key, Lockdown shield, When calendar,
    // Who person); CB to confirm. WPF draws "ldn" as a screen with a lock; here it is the lock, as IconMap's lockdown.
    public static IconKind ToneIcon(DareTone tone) => tone switch
    {
        DareTone.Pics => IconKind.Image,                          // picture
        DareTone.Minutes or DareTone.When => IconKind.Clock,      // clock
        DareTone.Video => IconKind.Video,                         // video
        DareTone.Session => IconKind.Play,                        // play
        DareTone.Bubbles => IconKind.BubbleMultiple,              // bubble
        DareTone.Sp => IconKind.Star,                             // star
        DareTone.Lock or DareTone.Lockdown => IconKind.LockClosed, // lock, ldn
        DareTone.CameraOn => IconKind.Eye,                        // eye
        DareTone.CameraOff => IconKind.EyeOff,                    // eyeoff
        DareTone.Cant => IconKind.Dismiss,                        // cross
        DareTone.Duel => IconKind.ArrowSwap,                      // versus
        _ => IconKind.Mail,                                       // envelope
    };

    /// <summary>WPF e0065f6b76 DareLook.cs:783: a compact choice's word size before any shrink to fit.</summary>
    public const double CompactWord = 15;

    // WPF 8d480c7d3f Controls/Dares/DareLook.cs:774-799.
    public static Button Choice(string label, Color color, string? tip, Action onClick, string tag, bool compact = false, bool on = false)
    {
        if (compact) return WordStamp(label, color, tip, onClick, tag, on);
        // Retain the original lane API; WPF's later light-card design uses a shared edge color.
        _ = color;
        var tile = new SolidColorBrush(Color.FromRgb(0xF7, 0xEE, 0xF8));
        var face = new Border
        {
            Background = tile,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0xC6, 0xDD)),
            BorderThickness = new Thickness(1, 1, 1, 4),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(14, 6, 14, 5),
            Child = new TextBlock
            {
                Text = label,
                FontFamily = PrintFont,   // WPF DareLook.Words: Barlow Condensed
                FontSize = 19,
                FontWeight = FontWeight.Bold,
                FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") },
                Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x18, 0x3A)),
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            },
        };
        var shadow = new Border
        {
            Background = tile,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(8, 6, 8, 1),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 3, Blur = 7, Color = Color.FromArgb(102, 0, 0, 0) }),
            IsHitTestVisible = false,
        };
        // WPF :808: through Bare, so a disabled choice fades to 0.45 like every other piece.
        var button = Bare(new Grid { Children = { shadow, face } }, tag);
        (button.Margin, button.Focusable) = (new Thickness(0, 0, 8, 8), false);
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, tip);
        button.PointerEntered += (_, _) => face.Background = Brushes.White;
        button.PointerExited += (_, _) => face.Background = tile;
        button.Click += (_, _) => onClick();
        return button;
    }

    // ---- the friend card (WPF 67fadbf70f DareLook.cs:784-905): one family of light tiles, no ovals ----

    /// <summary>WPF Choice(compact): a word stamp, 15 px bold print on a light face with an <paramref name="edge"/>
    /// base, pressing onto it; <paramref name="on"/> sits pressed in, white, outlined in ink. The word shrinks to fit.</summary>
    private static Button WordStamp(string label, Color edge, string? tip, Action onClick, string tag, bool on)
    {
        var t = new TextBlock { Text = label, FontFamily = PrintFont, FontSize = CompactWord, FontWeight = FontWeight.Bold, Foreground = CardInkBrush,
            FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") } };   // WPF :789 tabular figures
        var face = new Border
        {
            Background = on ? Brushes.White : new SolidColorBrush(TileFace), BorderBrush = on ? InkBrush : new SolidColorBrush(edge),
            BorderThickness = on ? new Thickness(1.5) : new Thickness(1.5, 1.5, 1.5, 4),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3, 9, 3),
            Margin = on ? new Thickness(0, 0, 0, 2.5) : default,
            Child = new Viewbox { Child = t, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
        };
        var b = Pressable(face, face, tag, label, on ? 2.5 : 0, 2.5);
        b.Margin = new Thickness(0, 0, 8, 8);
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>WPF :826: a rounded square in a hue with a white icon, the friend card's lead mark.</summary>
    public static Control Block(IconKind icon, Color hue, double size = 26)
    {
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Border { Background = new SolidColorBrush(hue), CornerRadius = new CornerRadius(5) });
        g.Children.Add(Icon(icon, size * 0.68, Brushes.White));
        return g;
    }

    /// <summary>WPF :826 Block(FrameworkElement, Color, double): the same rounded square around a caller's
    /// mark (the invite tile's padlock in Ink, 24 px).</summary>
    public static Control Block(Control icon, Color hue, double size = 26)
    {
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Border { Background = new SolidColorBrush(hue), CornerRadius = new CornerRadius(5) });
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(icon);
        return g;
    }

    /// <summary>WPF :843: a block, then bold print that wraps: a tile's content.</summary>
    public static Control Labelled(Control block, string text, double size = 16)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        g.Children.Add(block);
        var w = new TextBlock { Text = text, FontFamily = PrintFont, FontSize = size, FontWeight = FontWeight.Bold, Foreground = CardInkBrush,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 1) };
        Grid.SetColumn(w, 1);
        g.Children.Add(w);
        return g;
    }

    private const double Ledge = 4;

    /// <summary>WPF :862: a light face on a ledge of <paramref name="edge"/>, pressing down onto it;
    /// <paramref name="on"/> sits pressed in, white, outlined in ink. Hover whitens the face.</summary>
    public static Button PressTile(Control content, Color edge, bool on, string tag, string name, Thickness? padding = null)
    {
        var face = new Border
        {
            // WPF :868: an unpressed face wears TileEdge.
            Background = on ? Brushes.White : new SolidColorBrush(TileFace), BorderBrush = on ? InkBrush : new SolidColorBrush(TileEdge),
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(7), Padding = padding ?? new Thickness(6, 5, 7, 5),
            Margin = new Thickness(0, 0, 0, Ledge), Child = content,
        };
        var g = new Grid();
        g.Children.Add(new Border { Background = new SolidColorBrush(edge), CornerRadius = new CornerRadius(7), Margin = new Thickness(0, Ledge, 0, 0) });
        g.Children.Add(face);
        return Pressable(g, face, tag, name, on ? Ledge - 1 : 0, Ledge - 1);
    }

    // WPF PressTo (:896): the face rests at <rest>, goes down to <down> while pressed, whitens on hover.
    // Invariant: 2.5 would print as "2,5" under a decimal-comma culture and the parse would throw.
    private static Button Pressable(Control content, Border face, string tag, string name, double rest, double down)
    {
        var restBrush = face.Background;
        var b = Bare(content, tag);
        var press = new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Easing = new QuadraticEaseOut() };
        face.Transitions = new Transitions { press };
        face.RenderTransform = TransformOperations.Parse(FormattableString.Invariant($"translateY({rest}px)"));
        b.PropertyChanged += (_, e) =>
        {
            if (e.Property != Button.IsPressedProperty && e.Property != InputElement.IsPointerOverProperty) return;
            press.Duration = TimeSpan.FromMilliseconds(Amount > 0 ? GentleVisuals.RiseMs(70) : 0);
            face.RenderTransform = TransformOperations.Parse(FormattableString.Invariant($"translateY({(b.IsPressed && b.IsPointerOver ? down : rest)}px)"));
            face.Background = b.IsPointerOver && b.IsEffectivelyEnabled ? Brushes.White : restBrush;
        };
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>WPF :905: the darker inset under the tiles with a small spaced-capitals label.</summary>
    public static Border Tray(string label, Control body, string tag)
    {
        var head = Caps(label, 13, MutedBrush, FontWeight.Medium, 0.16);
        head.Margin = new Thickness(0, 0, 0, 8);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xA9, 0x93, 0xCF)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 9, 10, 10), Tag = tag,
            Child = new StackPanel { Children = { head, body } },
        };
    }

    // ---- the cards (WPF Controls/Dares/DareLook.cs:40-89, 504-631, 919-1229) ----

    public static readonly Color SlipPaper = Color.FromRgb(0xFF, 0xD3, 0xE6), SlipLine = Color.FromRgb(0xF3, 0xA9, 0xC9),
        Print = Color.FromRgb(0x4B, 0x1F, 0x45), Ink = Color.FromRgb(0x3A, 0x1D, 0x78), StampRed = Color.FromRgb(0xD2, 0x26, 0x5F),
        TileFace = Color.FromRgb(0xF7, 0xEE, 0xF8), TileEdge = Color.FromRgb(0xDC, 0xC6, 0xDD), CardInk = Color.FromRgb(0x2E, 0x18, 0x3A);
    // Immutable: plain callers (DareLookTests' palette theories, PopScale) run this initialiser on any thread, and a
    // mutable brush belongs to the thread that made it: drawn on the UI thread it threw (Linux CI, run 47828456080).
    public static readonly IBrush ChalkBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xEF, 0xE6, 0xFF));
    public static readonly IBrush MutedBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xA9, 0x93, 0xCF));
    public static readonly IBrush WarnBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xCF, 0x6B));
    public static readonly IBrush PrintBrush = new ImmutableSolidColorBrush(Print), InkBrush = new ImmutableSolidColorBrush(Ink),
        CardInkBrush = new ImmutableSolidColorBrush(CardInk), GoodOnCardBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x17, 0x80, 0x5A)),
        WarnOnCardBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xA8, 0x6A, 0x00));

    // WPF :86-89, the same OFL files (ConditioningControlPanel/Fonts/Dares).
    public static readonly FontFamily PrintFont = new("avares://CCP.Avalonia/Resources/fonts/dares#Barlow Condensed");
    public static readonly FontFamily HandFont = new("avares://CCP.Avalonia/Resources/fonts/dares#Caveat");

    /// <summary>WPF :139: a line icon, here the Fluent one (IconGlyph).</summary>
    public static Control Icon(IconKind kind, double size, IBrush fg) =>
        new IconGlyph { Kind = kind, Size = size, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    // WPF :200-212: a friend's own hue, stable by name.
    private static readonly Color[] FriendHues =
    {
        Color.FromRgb(0x1F, 0x8A, 0x8A), Color.FromRgb(0xCC, 0x3D, 0x7A), Color.FromRgb(0xE0, 0x66, 0x3A),
        Color.FromRgb(0x2F, 0x86, 0xC9), Color.FromRgb(0x8A, 0x3F, 0x8F), Color.FromRgb(0x2C, 0x8A, 0x57),
    };

    public static Color FriendColor(string? name)
    {
        int h = 0;
        foreach (var ch in name ?? "") h = unchecked(h * 31 + ch);
        return FriendHues[(h & 0x7FFFFFFF) % FriendHues.Length];
    }

    private static string Initial(string? name)
    {
        var i = ConditioningControlPanel.Controls.Friends.FriendsDrawerRules.Initials(name ?? "");
        return string.IsNullOrEmpty(i) ? "?" : i.Substring(0, 1);
    }

    /// <summary>WPF :221: a round initial disc in the friend's hue.</summary>
    private static Control InitialDisc(string? name, double size, Color hue)
    {
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new global::Avalonia.Controls.Shapes.Ellipse { Fill = new SolidColorBrush(hue) });
        g.Children.Add(Hand(Initial(name), size * 0.8, Brushes.White));
        return g;
    }

    /// <summary>WPF :474-500, read only: sentence lines on the slip's 44 px line grid, print words and fills.</summary>
    /// <remarks><paramref name="onChip"/> set = the slip: a fill opens its blank again, <paramref name="current"/> is the blank in hand.</remarks>
    public static StackPanel Sentence(System.Collections.Generic.IReadOnlyList<DareLine> lines, string? friendName, double size = 23, double lineHeight = 44,
        DareStep? current = null, Action<DareStep>? onChip = null)
    {
        var host = new StackPanel { Tag = "dares-sentence" };
        foreach (var line in lines)
        {
            var row = new WrapPanel { ItemHeight = lineHeight };
            if (line.Mark != DareMark.None) row.Children.Add(Mark(line.Mark, friendName));
            foreach (var seg in line.Segs)
                if (seg.Kind == DareSegKind.Text) AddWords(row, seg.Text, size, PrintBrush);
                else row.Children.Add(seg.Kind == DareSegKind.Chip
                    ? Fill(seg, onClick: onChip == null ? null : () => onChip(seg.Step ?? DareStep.Who), current: seg.Step == current)
                    : Blank(seg, seg.Step == current));
            host.Children.Add(row);
        }
        return host;
    }

    /// <summary>WPF :506: one line of words with a fill at its end (the debt card's "You owe ___").</summary>
    public static WrapPanel Line(string text, Control fill, double size, IBrush fg, double lineHeight)
    {
        var row = new WrapPanel { ItemHeight = lineHeight };
        AddWords(row, text, size, fg);
        row.Children.Add(fill);
        return row;
    }

    // WPF :280: words split at spaces, so a sentence wraps word by word.
    private static void AddWords(Panel row, string text, double size, IBrush fg)
    {
        var parts = text.Split(' ');
        for (int i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0)
                row.Children.Add(new TextBlock { Text = parts[i], FontFamily = PrintFont, FontWeight = FontWeight.Medium, FontSize = size,
                    Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, i < parts.Length - 1 ? size * 0.24 : 0, 0) });
    }

    /// <summary>WPF :336-388, read only: a white handwritten box, its kind's colour on the border and the icon;
    /// the friend shows a round initial; a Lockdown is ink inverted. <paramref name="small"/> = the drawer strip's size, no shadow.</summary>
    public static Control Fill(DareSeg seg, bool small = false, Action? onClick = null, bool current = false)
    {
        bool inverted = seg.Tone == DareTone.Lockdown, who = seg.Tone == DareTone.Who;
        var c = who ? FriendColor(seg.Text) : ToneColor(seg.Tone);
        IBrush line = inverted ? Brushes.White : new SolidColorBrush(c);
        double iconSize = small ? 17 : 24;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (who) sp.Children.Add(InitialDisc(seg.Text, iconSize, c));
        else
        {
            var icon = new Grid { VerticalAlignment = VerticalAlignment.Center };
            // WPF :346: Sparkles' star is filled gold under its outline.
            if (seg.Tone == DareTone.Sp) icon.Children.Add(new IconGlyph { Kind = IconKind.Star, Variant = IconVariant.Filled, Size = iconSize, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x5E)) });
            icon.Children.Add(Icon(ToneIcon(seg.Tone), iconSize, line));
            sp.Children.Add(icon);
        }
        var words = Hand(seg.Text, small ? 20 : 29, inverted ? Brushes.White : InkBrush);
        words.Margin = new Thickness(small ? 4 : 6, 0, 0, small ? 1 : 2);
        words.VerticalAlignment = VerticalAlignment.Center;
        if (small) words.TextTrimming = TextTrimming.CharacterEllipsis;
        sp.Children.Add(words);
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        if (!small) g.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)), CornerRadius = new CornerRadius(8), Margin = new Thickness(1, 2, -1, -2) });
        IBrush rest = inverted ? InkBrush : new SolidColorBrush(Color.FromRgb(0xFF, 0xFA, 0xF8));
        var face = new Border
        {
            Child = sp, Background = rest,
            // WPF :358: small sits on the drawer's dark violet, so an inverted fill keeps a lilac edge.
            BorderBrush = inverted ? (small ? new SolidColorBrush(Color.FromRgb(0x8F, 0x6F, 0xE0)) : InkBrush) : line,
            BorderThickness = new Thickness(seg.Tone == DareTone.When || small ? 1.5 : 2),
            CornerRadius = new CornerRadius(small ? 6 : 8), Padding = small ? new Thickness(4, 1, 7, 1) : new Thickness(7, 3, 10, 3),
        };
        g.Children.Add(face);
        // WPF :366-391: the blank in hand wears an ink ring; a pressable fill whitens on hover and says it can change.
        Control result = current ? new Border { Child = g, BorderBrush = InkBrush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(11), Padding = new Thickness(1) } : g;
        var tip = seg.TipKey == null ? onClick == null ? null : Loc.Get("dares_tip_change") : Loc.Get(seg.TipKey) + (onClick == null ? "" : " " + Loc.Get("dares_tip_change"));
        if (onClick != null)
        {
            var b = Bare(result, "");
            IBrush hover = inverted ? new SolidColorBrush(Color.FromRgb(0x4A, 0x2A, 0x90)) : Brushes.White;
            b.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsPointerOverProperty) face.Background = b.IsPointerOver ? hover : rest; };
            b.Click += (_, _) => onClick();
            result = b;
        }
        (result.Margin, result.VerticalAlignment, result.HorizontalAlignment, result.Tag) =
            (small ? new Thickness(0) : new Thickness(4, 0), VerticalAlignment.Center, HorizontalAlignment.Left, "dares-chip:" + seg.Step);
        if (tip != null) ToolTip.SetTip(result, tip);
        AutomationProperties.SetName(result, seg.Text);
        return result;
    }

    // WPF :399-409: a 5 px dash, 4 px gap underline in print ink.
    // Built per blank: a DrawingBrush has no immutable form, and a static one would belong to whichever thread
    // first touched DareLook.
    private static IBrush PrintDash() => new DrawingBrush
    {
        Drawing = new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(new Rect(0, 0, 9, 2)) },
                new GeometryDrawing { Brush = new SolidColorBrush(Print), Geometry = new RectangleGeometry(new Rect(0, 0, 5, 2)) },
            },
        },
        TileMode = TileMode.Tile, Stretch = Stretch.None,
        DestinationRect = new RelativeRect(0, 0, 9, 2, RelativeUnit.Absolute),
    };

    /// <summary>WPF :413: a blank not yet filled, a dashed underline with its small hint; the one in hand is solid ink.</summary>
    internal static Control Blank(DareSeg seg, bool current = false)
    {
        var b = new Border
        {
            Child = Caps(seg.Text, 14, current ? InkBrush : PrintBrush, FontWeight.Medium, 0.12), MinWidth = 92, Height = 28, Padding = new Thickness(6, 0),
            Margin = new Thickness(4, 0), BorderThickness = new Thickness(0, 0, 0, 2), Opacity = current ? 1 : 0.55, VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = current ? InkBrush : PrintDash(), Tag = "dares-blank:" + seg.Step,
        };
        AutomationProperties.SetName(b, seg.Text);
        if (current) { PopIn(b); Nudge(b); }
        return b;
    }

    /// <summary>WPF :436-449: the blank in hand glows paper-white three times and settles clear; never a Forever loop,
    /// none with motion off or Gentle visuals on.</summary>
    private static void Nudge(Border line)
    {
        if (Amount <= 0 || GentleVisuals.On) return;
        var brush = new SolidColorBrush(Color.FromArgb(0, 0xFF, 0xFF, 0xFF));
        line.Background = brush;
        _ = new Animation { Duration = TimeSpan.FromMilliseconds(550), IterationCount = new IterationCount(6), PlaybackDirection = PlaybackDirection.Alternate,
            Easing = new SineEaseInOut(), Children = { new KeyFrame { Cue = new Cue(0), Setters = { new Setter(SolidColorBrush.ColorProperty, brush.Color) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(SolidColorBrush.ColorProperty, Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)) } } } }.RunAsync(brush);
    }

    /// <summary>WPF :453: the round mark at the head of an outcome line: tick, cross, or an ink disc with an initial.</summary>
    private static Control Mark(DareMark m, string? themName)
    {
        var disc = new Grid { Width = 26, Height = 26, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        disc.Children.Add(new global::Avalonia.Controls.Shapes.Ellipse { Fill = new SolidColorBrush(m switch
            { DareMark.Yes => Color.FromRgb(0x1F, 0xA8, 0x77), DareMark.No => StampRed, _ => Ink }) });
        if (m is DareMark.Yes or DareMark.No)
            disc.Children.Add(Icon(m == DareMark.Yes ? IconKind.Checkmark : IconKind.Dismiss, 17, Brushes.White));
        else
        {
            var letter = m == DareMark.Me ? Loc.Get("dares_mark_me") : Initial(themName);
            var t = Hand(letter, letter.Length > 1 ? 15 : 20, Brushes.White);
            t.VerticalAlignment = VerticalAlignment.Center;
            disc.Children.Add(t);
        }
        AutomationProperties.SetName(disc, m == DareMark.Me ? Loc.Get("dares_mark_me") : m == DareMark.Them ? themName ?? "" : "");
        return disc;
    }

    /// <summary>WPF :690: a kind's 46 px disc with its white icon (a padlock badge when it is an ad).</summary>
    public static Control Disc(DareTone tone, bool locked = false)
    {
        var g = new Grid { Width = 46, Height = 46 };
        var disc = new Grid { Opacity = locked ? 0.55 : 1 };
        disc.Children.Add(new global::Avalonia.Controls.Shapes.Ellipse { Fill = new SolidColorBrush(ToneColor(tone)) });
        disc.Children.Add(Icon(ToneIcon(tone), 28, Brushes.White));
        g.Children.Add(disc);
        if (locked)
            g.Children.Add(new Grid { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -3, -3),
                Children = { new global::Avalonia.Controls.Shapes.Ellipse { Fill = Brushes.White, Stroke = InkBrush, StrokeThickness = 1.2 }, Icon(IconKind.LockClosed, 13, InkBrush) } });
        return g;
    }

    /// <summary>WPF :230: a friend's face for a tile, the real avatar when there is one, else the initial disc.</summary>
    public static Control Face(string name, string? url, double size) =>
        string.IsNullOrEmpty(url) ? InitialDisc(name, size, FriendColor(name)) : FriendsDrawer.Avatar(name, size, null, null, url);

    /// <summary>WPF :613: the tray's question in spaced capitals, its (?) after it.</summary>
    public static Control Ask(string text, string? helpKey)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        sp.Children.Add(Caps(text, 15, MutedBrush, FontWeight.Medium, 0.16));
        if (helpKey != null) sp.Children.Add(Help(helpKey, MutedBrush));
        return sp;
    }

    /// <summary>WPF :714-783 TileOf: a light card, <paramref name="top"/> over the word, <paramref name="accent"/> along the
    /// bottom; pressed = white with an ink ring. A shut tile is greyed and still says why; an upsell wears the Basic plate.</summary>
    public static Button Tile(Control top, string label, Color? accent, string? tip, string? shut, bool pressed, Action onClick, string tag, bool upsell = false)
    {
        top.HorizontalAlignment = HorizontalAlignment.Center;
        var w = new TextBlock { Text = label, FontFamily = PrintFont, FontSize = 16, FontWeight = FontWeight.Medium, Foreground = CardInkBrush, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 112, Margin = new Thickness(0, 4, 0, 0) };
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { top, w } };
        if (upsell && FriendsDrawer.TierPlate(1, 13) is { } plate) { plate.Margin = new Thickness(0, 4, 0, 0); plate.HorizontalAlignment = HorizontalAlignment.Center; sp.Children.Add(plate); }
        var face = new Border { Background = pressed ? Brushes.White : new SolidColorBrush(TileFace), BorderBrush = new SolidColorBrush(TileEdge), BorderThickness = new Thickness(1, 1, 1, 0),
            CornerRadius = new CornerRadius(8, 8, 3, 3), Padding = new Thickness(8, 10, 8, 8), Margin = new Thickness(0, 0, 0, 4), Child = sp };
        // WPF :753 ShadowUnder(margin 4,8,4,0; blur 10; depth 5; 0.6), as a BoxShadow layer like Choice's.
        var shadow = new Border { Background = new SolidColorBrush(TileFace), CornerRadius = new CornerRadius(8), Margin = new Thickness(4, 8, 4, 0), IsHitTestVisible = false,
            Tag = "dares-tile-shadow", BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 5, Blur = 10, Color = Color.FromArgb(0x99, 0, 0, 0) }) };
        var g = new Grid { MinWidth = 92, Children = { shadow, new Border { Background = new SolidColorBrush(accent ?? TileEdge), CornerRadius = new CornerRadius(8) }, face } };
        if (pressed) g.Children.Add(new Border { BorderBrush = InkBrush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8), IsHitTestVisible = false });
        var b = Bare(g, upsell ? tag + ":locked" : tag);
        (b.Margin, b.VerticalAlignment) = (new Thickness(0, 0, 10, 10), VerticalAlignment.Top);
        AutomationProperties.SetName(b, label);
        ToolTip.SetTip(b, shut ?? tip);
        if (shut != null) { b.IsEnabled = false; ToolTip.SetShowOnDisabled(b, true); AutomationProperties.SetHelpText(b, shut); }
        b.Click += (_, _) => onClick();
        // WPF :776-778 and HoverTilt :1123: the face whitens, the tile lifts 3 px and tips 1 deg.
        var rest = face.Background;
        var lift = new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Easing = new QuadraticEaseOut() };
        b.Transitions = new Transitions { lift };
        b.PropertyChanged += (_, e) =>
        {
            if (e.Property != InputElement.IsPointerOverProperty) return;
            var on = b.IsPointerOver && b.IsEffectivelyEnabled;
            face.Background = on ? Brushes.White : rest;
            lift.Duration = TimeSpan.FromMilliseconds(Amount > 0 ? GentleVisuals.RiseMs(120) : 0);
            b.RenderTransform = TransformOperations.Parse(on && Amount > 0 ? FormattableString.Invariant($"translateY({-3 * Amount}px) rotate({-Amount}deg)") : "translateY(0px) rotate(0deg)");
        };
        return b;
    }

    /// <summary>WPF :1104: a fill that just landed swells a little and settles.</summary>
    public static void PopIn(Control el)
    {
        var k = Amount;
        if (k <= 0) return;
        el.RenderTransformOrigin = RelativePoint.Center;
        el.RenderTransform = new ScaleTransform();
        var rise = GentleVisuals.RiseMs(120);
        var a = new Animation { Duration = TimeSpan.FromMilliseconds(rise + 260), Easing = new PopEase(k, (double)rise / (rise + 260)) };
        foreach (var (cue, s) in new[] { (0.0, 0.7), (1.0, 1 + 0.12 * k) })
            a.Children.Add(new KeyFrame { Cue = new Cue(cue), Setters = { new Setter(ScaleTransform.ScaleXProperty, s), new Setter(ScaleTransform.ScaleYProperty, s) } });
        _ = a.RunAsync(el);
    }

    /// <summary>WPF :1104-1120 PopIn: 0.7 up to 1 + 0.12k with QuadraticEase out over the rise, then down to 1 with
    /// ElasticEase out (1 oscillation, springiness 5). <paramref name="split"/> is the rise's share of the run.</summary>
    internal static double PopScale(double p, double k, double split)
    {
        double peak = 1 + 0.12 * k;
        if (p < split) { double t = p / split; return 0.7 + (peak - 0.7) * (1 - (1 - t) * (1 - t)); }
        double u = 1 - (p - split) / (1 - split);   // WPF EaseOut = 1 - EaseIn(1 - t)
        double elasticIn = (Math.Exp(5 * u) - 1) / (Math.Exp(5) - 1) * Math.Sin((Math.PI * 2 + Math.PI / 2) * u);
        return peak + (1 - peak) * (1 - elasticIn);
    }

    // Avalonia eases a whole run, not a key frame: this maps the two WPF segments onto one 0.7 -> peak run,
    // so the eased progress stays inside 0..1 (the bounce dips to about 0.98, well above 0.7).
    private sealed class PopEase(double k, double split) : Easing
    {
        public override double Ease(double progress) => (PopScale(progress, k, split) - 0.7) / (0.3 + 0.12 * k);
    }

    /// <summary>WPF :235-245: print words; one line with an ellipsis unless <paramref name="wrap"/>, no margin, centred
    /// on the row. Every caller sets the wrap and margin its WPF twin sets.</summary>
    public static TextBlock Words(string text, double size, IBrush? fg = null, string? tag = null, bool wrap = false, FontWeight? weight = null) => new()
    {
        Text = text, FontFamily = PrintFont, FontWeight = weight ?? FontWeight.Medium, FontSize = size, Foreground = fg ?? ChalkBrush,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Tag = tag,
    };

    /// <summary>WPF :248-263: handwriting (Caveat Bold) at line height 1, so Caveat's tall line gap does not
    /// stretch a fill box; tabular figures.</summary>
    public static TextBlock Hand(string text, double size, IBrush fg) => new()
    {
        Text = text, FontFamily = HandFont, FontWeight = FontWeight.Bold, FontSize = size, Foreground = fg, LineHeight = size,
        FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") },
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// <summary>WPF :267: spaced capitals that close their spacing to fit a narrow slot (DareCaps :1273-1283).</summary>
    public static TextBlock Caps(string text, double size, IBrush fg, FontWeight weight, double trackingEm) => new FitCaps(size * trackingEm)
    {
        Text = text.ToUpper(System.Globalization.CultureInfo.CurrentCulture), FontFamily = PrintFont, FontSize = size,
        FontWeight = weight, Foreground = fg, LetterSpacing = size * trackingEm, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>WPF DareCaps (:1248-1312): the tracking is the mockup's letter spacing, shrunk to fit the slot
    /// (never below zero) when the slot is narrower than the spaced word; one line, never trimmed.</summary>
    internal sealed class FitCaps(double tracking) : TextBlock
    {
        internal double Tracking { get; } = tracking;
        protected override Type StyleKeyOverride => typeof(TextBlock);

        internal static double Fit(double tracking, double plainWidth, double spacedWidth, double available)
        {
            if (double.IsInfinity(available) || spacedWidth <= available || spacedWidth <= plainWidth || tracking <= 0) return tracking;
            return Math.Max(0, tracking * (available - plainWidth) / (spacedWidth - plainWidth));
        }

        private double SpacedWidth(double spacing) => new TextLayout(Text ?? "", new Typeface(FontFamily, FontStyle, FontWeight), FontSize,
            null, letterSpacing: spacing).WidthIncludingTrailingWhitespace;

        protected override Size MeasureOverride(Size availableSize)
        {
            var want = Tracking;
            if (!double.IsInfinity(availableSize.Width) && (Text?.Length ?? 0) > 1)
            {
                var inner = availableSize.Width - Padding.Left - Padding.Right;
                want = Fit(Tracking, SpacedWidth(0), SpacedWidth(Tracking), inner);
            }
            if (!LetterSpacing.Equals(want)) SetCurrentValue(LetterSpacingProperty, want);
            return base.MeasureOverride(availableSize);
        }
    }

    /// <summary>WPF :985: the small round (?), its rule in a tooltip, pinned open on click.</summary>
    public static Button Help(string key, IBrush? fg = null)
    {
        var text = Loc.Get(key);
        var brush = fg ?? MutedBrush;
        var g = new Grid { Width = 22, Height = 22 };
        g.Children.Add(new global::Avalonia.Controls.Shapes.Ellipse { Stroke = brush, StrokeThickness = 1.5 });
        g.Children.Add(new TextBlock { Text = "?", FontFamily = PrintFont, FontSize = 15, FontWeight = FontWeight.Bold, Foreground = brush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var b = Bare(g, "dares-help:" + key);
        b.Margin = new Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(b, text);
        ToolTip.SetTip(b, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
        // WPF :1000-1002: hovering shows the plain tooltip at the pointer (ToolTipService default Mouse); a click toggles a
        // pinned copy hung under the "?" with Placement Bottom, left edges level (not Avalonia's centred Bottom).
        bool pinned = false;
        b.Click += (_, _) =>
        {
            pinned = !pinned;
            ToolTip.SetIsOpen(b, false);
            ToolTip.SetPlacement(b, pinned ? WpfPlacement.ModeFor(WpfPlacementMode.Bottom) : PlacementMode.Pointer);
            if (pinned) ToolTip.SetIsOpen(b, true);
        };
        b.PointerExited += (_, _) => { pinned = false; ToolTip.SetIsOpen(b, false); ToolTip.SetPlacement(b, PlacementMode.Pointer); };
        return b;
    }

    // WPF :311-338: no chrome, the content is the look. An empty theme keeps Fluent's hover box and press scale off.
    // Made on first use (always while building a button on the UI thread), not in the type initialiser:
    // a ControlTheme is an AvaloniaObject, and the initialiser can run on any thread.
    private static ControlTheme? _bareTheme;
    private static ControlTheme BareTheme => _bareTheme ??= new(typeof(Button));

    private static Button Bare(Control content, string tag)
    {
        var b = new Button
        {
            Content = content, Tag = tag, Theme = BareTheme, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,   // WPF :321: mouse-only, as every Dares piece is (decision 2026-12-09)
            // WPF's ContentPresenter root hit-tests its whole box; Avalonia's only where something paints.
            Template = new FuncControlTemplate<Button>((btn, _) => new Border { Background = Brushes.Transparent, Child = new ContentPresenter { Content = btn.Content } }),
        };
        b.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsEffectivelyEnabledProperty) b.Opacity = b.IsEffectivelyEnabled ? 1 : 0.45; };
        return b;
    }

    /// <summary>WPF :577: the slip's head, the title in spaced capitals over a rule, its (?) and close cross.</summary>
    public static Control SlipHead(string title, string? helpKey, Action? onClose)
    {
        var dock = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        if (helpKey != null) right.Children.Add(Help(helpKey, PrintBrush));
        if (onClose != null)
        {
            // WPF Close (:1007-1019): the cross centred in a 28 x 26 hit area, named and tipped "Close".
            var cross = Icon(IconKind.Dismiss, 18, PrintBrush);
            cross.HorizontalAlignment = HorizontalAlignment.Center;
            cross.VerticalAlignment = VerticalAlignment.Center;
            var x = Bare(new Grid { Width = 28, Height = 26, Background = Brushes.Transparent, Children = { cross } }, "dares-close");
            x.Margin = new Thickness(6, 0, -6, 0);
            AutomationProperties.SetName(x, Loc.Get("dares_close"));
            ToolTip.SetTip(x, Loc.Get("dares_close"));
            x.Click += (_, _) => onClose();
            right.Children.Add(x);
        }
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(Caps(title, 19, PrintBrush, FontWeight.Bold, 0.16));
        return new Border { Child = dock, MinHeight = 32, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(0, 0, 0, 5),
            BorderBrush = PrintBrush, BorderThickness = new Thickness(0, 0, 0, 2), Tag = "dares-head" };
    }

    /// <summary>WPF :604: a heading on the desk (the debt card), chalk spaced capitals and an optional (?).</summary>
    public static Control DeskHead(string title, string? helpKey)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14), Tag = "dares-head" };
        sp.Children.Add(Caps(title, 19, ChalkBrush, FontWeight.Bold, 0.16));
        if (helpKey != null) sp.Children.Add(Help(helpKey, ChalkBrush));
        return sp;
    }

    /// <summary>WPF :551: the pink betting slip, perforated top, ruled lines, a -0.6 deg tilt and a shadow.
    /// <paramref name="paper"/> is where a stamp lands.</summary>
    public static Control Slip(Control head, Control body, out Panel paper)
    {
        var content = new StackPanel { Margin = new Thickness(22, 26, 22, 22) };
        content.Children.Add(head);
        content.Children.Add(body);
        var p = new Grid { Tag = "dares-slip-paper" };
        p.Children.Add(new SlipPaperFace());
        // WPF :558: a faint white line along the top edge.
        p.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255)), BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false });
        p.Children.Add(content);
        // WPF :560: the scallops are holes cut out of the paper, so the desk shows through them.
        p.SizeChanged += (_, e) => p.Clip = Scallops(e.NewSize);
        paper = p;
        return new Border
        {
            Child = p, Margin = new Thickness(2, 4, 2, 8), RenderTransform = new RotateTransform(-0.6), Tag = "dares-slip",
            BoxShadow = UnderShadow,
        };
    }

    // WPF :539,570 ShadowUnder(margin 10,16,10,0; depth 12; blur 26; 0.6): the shadow sits inside the paper's
    // sides, so Spread -10 and the offset moved down to keep its top 28 px below the paper's.
    private static readonly BoxShadows UnderShadow = new(new BoxShadow { OffsetY = 18, Spread = -10, Blur = 26, Color = Color.FromArgb(0x99, 0, 0, 0) });

    /// <summary>WPF :530: the paper's rectangle minus a row of 5.3 px circles centred 1 px above its top edge.</summary>
    internal static Geometry Scallops(Size s)
    {
        var holes = new GeometryGroup();
        for (var x = 9.0; x < s.Width + 9; x += 18) holes.Children.Add(new EllipseGeometry(new Rect(x - 5.3, -6.3, 10.6, 10.6)));
        return new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(s)), holes);
    }

    /// <summary>WPF :516-528: the paper and its rules every 44 px from 70 px down.</summary>
    private sealed class SlipPaperFace : Control
    {
        private static readonly IPen Rule = new ImmutablePen(new ImmutableSolidColorBrush(SlipLine), 1);
        public override void Render(DrawingContext ctx)
        {
            var w = Bounds.Width;
            ctx.FillRectangle(new SolidColorBrush(SlipPaper), new Rect(Bounds.Size));
            for (var y = 69.5; y < Bounds.Height; y += 44) ctx.DrawLine(Rule, new Point(0, y), new Point(w, y));
        }
    }

    /// <summary>WPF :623: the light card the debt card and its consent sit on; the stamp lands on it.</summary>
    public static Panel LockCard(out StackPanel inner)
    {
        inner = new StackPanel { Margin = new Thickness(18) };
        var g = new Grid { Tag = "dares-lockcard" };
        g.Children.Add(new Border { Background = new SolidColorBrush(TileFace), CornerRadius = new CornerRadius(10), Child = inner, BoxShadow = UnderShadow });
        TextElement.SetForeground(g, CardInkBrush);
        return g;
    }

    /// <summary>WPF DareLook.Big (go, a face on its ledge; <paramref name="hot"/> = DareBig.Hot, the slip's pink Send)
    /// and Quiet (an outline, a small line under it).</summary>
    public static Button Act(string label, string? sub, bool big, Action onClick, string tag, bool onCard = false, bool hot = false)
    {
        var fg = hot ? Brushes.White : big ? new SolidColorBrush(Color.FromRgb(0x05, 0x33, 0x24)) : onCard ? CardInkBrush : ChalkBrush;
        var words = new StackPanel();
        words.Children.Add(Caps(label, big ? 24 : 19, fg, big ? FontWeight.Bold : FontWeight.Medium, big ? 0.14 : 0.1));
        if (sub != null) words.Children.Add(new TextBlock { Text = sub, FontFamily = PrintFont, FontSize = 13, Foreground = fg, Opacity = 0.75 });
        var face = big
            ? new Border { Child = words, Background = new SolidColorBrush(hot ? Color.FromRgb(0xFF, 0x4F, 0xA3) : Color.FromRgb(0x2F, 0xD3, 0x9A)), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(30, 9, 30, 10), Margin = new Thickness(0, 0, 0, 6) }
            : new Border { Child = words, BorderBrush = onCard ? new SolidColorBrush(Color.FromRgb(0xC9, 0xAF, 0xCC)) : MutedBrush,
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(8), Padding = new Thickness(20, 8), Background = Brushes.Transparent };
        Button button;
        if (big)
        {
            var g = new Grid();
            g.Children.Add(new Border { Background = new SolidColorBrush(hot ? Color.FromRgb(0xA3, 0x17, 0x5F) : Color.FromRgb(0x17, 0x80, 0x5A)), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 6, 0, 0) });
            g.Children.Add(face);
            button = Bare(g, tag);
            // WPF :940-942,1146: the face presses 4 px onto its ledge (70 ms ease-out); a Transition on the face, no per-frame effect.
            var press = new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Easing = new QuadraticEaseOut() };
            face.Transitions = new Transitions { press };
            button.PropertyChanged += (_, e) =>
            {
                if (e.Property != Button.IsPressedProperty && e.Property != InputElement.IsPointerOverProperty) return;
                press.Duration = TimeSpan.FromMilliseconds(Amount > 0 ? GentleVisuals.RiseMs(70) : 0);
                face.RenderTransform = TransformOperations.Parse(button.IsPressed && button.IsPointerOver ? "translateY(4px)" : "translateY(0px)");
            };
        }
        else
        {
            button = Bare(face, tag);
            // WPF :976-978: the outline tints on hover.
            IBrush hover = onCard ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
            button.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsPointerOverProperty) face.Background = button.IsPointerOver ? hover : Brushes.Transparent; };
        }
        button.VerticalAlignment = VerticalAlignment.Top;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 0, 12, 10);
        AutomationProperties.SetName(button, sub == null ? label : label + ", " + sub);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>WPF :1042: spaced capitals in a double frame, tilted -11 deg, thudding down from big.</summary>
    public static Border Stamp(string word, bool grey)
    {
        var c = new SolidColorBrush(grey ? Print : StampRed);
        var st = new Border
        {
            BorderBrush = c, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6), Padding = new Thickness(1.5),
            Child = new Border { BorderBrush = c, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(4),
                Padding = new Thickness(14, 0, 14, 1), Child = Caps(word, 34, c, FontWeight.Bold, 0.12) },
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 16, 14), IsHitTestVisible = false, Opacity = grey ? 0.6 : 0.86, Tag = "dares-stamp",
            RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), new RotateTransform(-11) } },
        };
        AutomationProperties.SetName(st, word);
        var k = Amount;
        if (k > 0)
        {
            var from = 1 + 1.2 * k;
            // WPF :1080: BackEase amplitude 0.45*k on the scale, the fade linear. Started on attach so it
            // runs on the host window's clock (a detached control only has the global one).
            void Land(object? _, VisualTreeAttachmentEventArgs __)
            {
                st.AttachedToVisualTree -= Land;
                Run(st, StampLandMs, new BackEaseOutAmplitude { Amplitude = 0.45 * k }, (ScaleTransform.ScaleXProperty, from, 1.0), (ScaleTransform.ScaleYProperty, from, 1.0));
                Run(st, StampLandMs, new LinearEasing(), (Visual.OpacityProperty, 0.0, st.Opacity));
            }
            st.AttachedToVisualTree += Land;
        }
        return st;
    }

    /// <summary>WPF :1089: how long the stamp takes to land (0 with motion off).</summary>
    public static int StampLandMs => Amount > 0 ? GentleVisuals.RiseMs(280) : 0;

    private static double Amount => AmbientFxCanvas.Env.Level switch { MotionLevel.Off => 0, MotionLevel.Reduced => 0.5, _ => 1 };

    /// <summary>WPF :1154: a card comes up a little and in.</summary>
    public static void CardIn(Control card)
    {
        var k = Amount;
        card.RenderTransform ??= new TranslateTransform();
        if (k <= 0) return;
        // WPF :1157: BackEase amplitude 0.35*k on the rise, the fade linear.
        var ms = GentleVisuals.RiseMs(220);
        Run(card, ms, new BackEaseOutAmplitude { Amplitude = 0.35 * k }, (TranslateTransform.YProperty, 12 * k, 0.0));
        Run(card, ms, new LinearEasing(), (Visual.OpacityProperty, 0.0, 1.0));
    }

    /// <summary>WPF :1168: the window fades, then <paramref name="then"/>.</summary>
    public static void FadeOutThen(Window w, Action then)
    {
        if (Amount <= 0) { then(); return; }
        var ms = GentleVisuals.FadeMs(160);
        Run(w, ms, new LinearEasing(), (Visual.OpacityProperty, w.Opacity, 0.0));
        DispatcherTimer.RunOnce(then, TimeSpan.FromMilliseconds(ms));
    }

    private static void Run(Animatable target, int ms, Easing easing, params (AvaloniaProperty P, double From, double To)[] props)
    {
        var a = new Animation { Duration = TimeSpan.FromMilliseconds(ms), Easing = easing, FillMode = FillMode.Forward };
        var start = new KeyFrame { Cue = new Cue(0) };
        var end = new KeyFrame { Cue = new Cue(1) };
        foreach (var (p, from, to) in props) { start.Setters.Add(new Setter(p, from)); end.Setters.Add(new Setter(p, to)); }
        a.Children.Add(start);
        a.Children.Add(end);
        _ = a.RunAsync(target);
    }

    // WPF :1197-1229: borderless, the violet desk with its top glow, sized to content, dragged by its desk.
    public static StackPanel Shell(Window w, double width, string tag)
    {
        w.Title = "CC Labs";
        w.Width = width;
        w.SizeToContent = SizeToContent.Height;
        w.WindowDecorations = WindowDecorations.None;
        w.Background = Brushes.Transparent;
        w.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        w.ShowInTaskbar = false;
        w.CanResize = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.PointerPressed += (_, e) =>
        {
            // WPF :1228-1236 OnClickable: buttons and text boxes (the slip's /bet write line) are not drag handles.
            if (e.Source is Control c && c.FindAncestorOfType<Button>(includeSelf: true) == null && c.FindAncestorOfType<TextBox>(includeSelf: true) == null
                && e.GetCurrentPoint(w).Properties.IsLeftButtonPressed)
                try { w.BeginMoveDrag(e); } catch (InvalidOperationException) { }
        };
        var body = new StackPanel();
        var desk = new RadialGradientBrush { GradientOrigin = new RelativePoint(0.3, 0, RelativeUnit.Relative), Center = new RelativePoint(0.3, 0, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(1.0, RelativeUnit.Relative), RadiusY = new RelativeScalar(1.15, RelativeUnit.Relative) };
        desk.GradientStops.Add(new GradientStop(Color.FromRgb(0x2C, 0x1A, 0x4F), 0));
        desk.GradientStops.Add(new GradientStop(Color.FromRgb(0x1A, 0x10, 0x30), 0.55));
        desk.GradientStops.Add(new GradientStop(Color.FromRgb(0x14, 0x0B, 0x26), 1));
        var card = new Border
        {
            Background = desk, BorderBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x29, 0x6B)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Margin = new Thickness(14),
            Padding = new Thickness(22, 20), Tag = tag, Child = body, RenderTransform = new TranslateTransform(),
            // WPF :1225: ShadowUnder margin 18 under a card at margin 14, so the shadow sits 4 px inside the card.
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Spread = -4, Blur = 24, Color = Color.FromArgb(0x8C, 0, 0, 0) }),
        };
        TextElement.SetFontFamily(card, PrintFont);
        TextElement.SetForeground(card, ChalkBrush);
        w.Content = card;
        CardIn(card);
        return body;
    }
}
