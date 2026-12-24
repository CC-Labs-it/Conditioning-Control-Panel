using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

internal static class ExploreArt
{
    internal static string T(string key) => Loc.Get("explore_" + key);
    internal static readonly string[] Colors = ["#80E7EF", "#FF99CC", "#C1A5FF", "#8FE8B7", "#FFDA81"];
    internal static IBrush Ink(string hex) => Brush.Parse(hex);
    internal static readonly Lazy<Bitmap> Sticker = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/emi/guide.png"));
        return Bitmap.DecodeToWidth(stream, 260);
    });

    internal static Image Emi(int size) => new() { Source = Sticker.Value, Width = size, Height = size, Stretch = Stretch.Uniform };
    private static readonly IconKind[] Badges = [IconKind.Rocket, IconKind.Heart, IconKind.Sparkle, IconKind.Globe, IconKind.Trophy];

    internal static Control Award(int chapter)
    {
        var golden = chapter == 5;
        var accent = Ink(golden ? "#FFDB72" : Colors[chapter]);
        var size = golden ? 74 : 26;
        var disc = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = Ink(golden ? "#624028" : "#161426"), BorderBrush = accent,
            BorderThickness = new Thickness(golden ? 2 : 1)
        };
        if (!golden)
        {
            disc.Child = new IconGlyph { Kind = Badges[chapter], Size = 16, Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return disc;
        }
        var prize = new Grid { Width = 88, Height = 76 };
        prize.Children.Add(disc);
        prize.Children.Add(new DiscoveryEmi(64));
        foreach (var side in new[] { HorizontalAlignment.Left, HorizontalAlignment.Right })
            prize.Children.Add(new IconGlyph { Kind=IconKind.Star, Variant=IconVariant.Filled,
                Foreground=accent, Size=18, HorizontalAlignment=side, VerticalAlignment=VerticalAlignment.Center });
        return prize;
    }

    internal static TextBlock Text(string text, double size, string color = "#FFF9FF", bool bold = true) => new()
    {
        Text = text, FontSize = size, Foreground = Ink(color), TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal
    };

    internal static Button Button(string label, Action click, bool main = false)
    {
        var b = new Button
        {
            Content = label, FontSize = 13, FontWeight = FontWeight.SemiBold,
            Theme = Application.Current?.FindResource(main ? "PinkButton" : "SecondaryButton") as ControlTheme,
            Padding = new Thickness(12, 7), VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    internal static Grid Row(string columns, params Control[] children)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        for (int i=0; i<children.Length; i++) { Grid.SetColumn(children[i], i); g.Children.Add(children[i]); }
        return g;
    }

    internal static Control Card(string title, string body, params Control[] actions) => Card(title,body,0,actions);

    internal static Control Card(string title, string body, int reward, params Control[] actions)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new Thickness(8,0) };
        words.Children.Add(Text(title, 12, "#FFD37A"));
        words.Children.Add(Text(body, 14));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in actions) buttons.Children.Add(b);
        return new Border
        {
            BorderBrush = Ink("#785A91"), Background = Ink("#271D3A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(9,6,10,6),
            Child = Row("Auto,*,Auto,Auto", new DiscoveryEmi(46), words, DiscoveryStrip.Reward(reward), buttons)
        };
    }
}

// Lives in its own owned window so the browser's native surface never covers the book.
internal sealed class DiscoveryWindow : Window
{
    private readonly DiscoveryBook _book;
    private readonly DiscoveryPlan _plan;
    private readonly int _pick;
    private readonly bool _hidden;
    private int _chapter;
    internal int? Selected { get; private set; }
    internal bool ToggleHome { get; private set; }

    internal DiscoveryWindow() : this(DiscoveryBook.Load(""),
        new(false,false,true,true,false,true,false,false,false,false), 0, false) { }

    internal DiscoveryWindow(DiscoveryBook book, DiscoveryPlan plan, int pick, bool hidden)
    {
        _book = book;
        _plan = plan;
        _pick = pick;
        _chapter = pick < 0 ? 4 : pick / 6;
        _hidden = hidden;
        Title = ExploreArt.T("book");
        Width = 650;
        Height = 615;
        MinWidth = 480;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = ExploreArt.Ink("#171526");
        PaintBook();
    }

    private void PaintBook()
    {
        var color = ExploreArt.Colors[_chapter];
        var heading = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(ExploreArt.Text(_book.Count == 30 ? ExploreArt.T("trophy") : ExploreArt.T("book"), 26));
        heading.Children.Add(ExploreArt.Text(_book.Count == 30 ? ExploreArt.T("ready") : ExploreArt.T("title"), 14, "#C6BDD9"));
        var sticker = _book.Count == 30 ? ExploreArt.Award(5) : new DiscoveryEmi(76);
        var hero = ExploreArt.Row("90,*,Auto", sticker, heading, ExploreArt.Text($"{_book.Count} / 30", 20, "#FFD986"));
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*") };
        for (int i=0; i<5; i++)
        {
            int chapter = i;
            var count = Enumerable.Range(i*6,6).Count(_book.IsComplete);
            var name = ExploreArt.T("c"+(i+1));
            var b = ExploreArt.Button(name, () => { _chapter = chapter; PaintBook(); });
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Padding = new Thickness(3,8);
            b.Margin = new Thickness(2,0);
            b.BorderThickness = new Thickness(1.5);
            b.BorderBrush = ExploreArt.Ink(i==_chapter ? color : "#4D405F");
            b.Background = ExploreArt.Ink(i==_chapter ? "#3C3059" : "#231E34");
            var tab = new StackPanel { Spacing = 5 };
            var score = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment=HorizontalAlignment.Center };
            var star = IconGlyph.Of(IconKind.Star, IconVariant.Regular);
            star.Foreground = ExploreArt.Ink(ExploreArt.Colors[i]);
            star.Width = 18;
            score.Children.Add(count==6 ? ExploreArt.Award(i) : star);
            score.Children.Add(ExploreArt.Text($"{count}/6",14));
            tab.Children.Add(score);
            var label=ExploreArt.Text(name,12);
            label.TextAlignment=TextAlignment.Center;
            label.MaxWidth=104;
            tab.Children.Add(label);
            b.VerticalAlignment=VerticalAlignment.Stretch;
            b.Content = tab;
            ToolTip.SetTip(b,name);
            Grid.SetColumn(b,i);
            tabs.Children.Add(b);
        }

        string title = ExploreArt.T("c"+(_chapter+1));
        var list = new StackPanel { Spacing = 7 };
        list.Children.Add(ExploreArt.Text($"{_chapter+1}   {title}",20,color));
        for (int j=_chapter*6; j<_chapter*6+6; j++)
        {
            int slot=j;
            bool done=_book.IsComplete(j), today=j==_pick;
            var item = _plan.At(j);
            var go = ExploreArt.Button(ExploreArt.T(done ? "replay" : "show"), () => { Selected = slot; Close(); }, today);
            go.IsEnabled = _plan.Available(slot);
            if (!go.IsEnabled) ToolTip.SetTip(go, ExploreArt.T("paused"));
            AutomationProperties.SetName(go, $"{go.Content}  {item.Title}");
            Control badge = done ? DiscoveryStrip.Symbol(IconKind.Checkmark,18,"#81F6C0")
                : ExploreArt.Text((j+1).ToString("00"),16,today ? color : "#ACA4CB");
            var text = ExploreArt.Text(item.Title,15,done ? "#D5CCE3" : "#FFF9FF");
            text.Margin = new Thickness(0,0,8,0);
            list.Children.Add(new Border
            {
                Padding = new Thickness(14,7), Background = ExploreArt.Ink(today ? "#342A49" : "#211D33"),
                BorderThickness = new Thickness(1), BorderBrush = ExploreArt.Ink(today ? color : "#3C354E"),
                CornerRadius = new CornerRadius(12), Child = ExploreArt.Row("38,*,Auto,Auto",badge,text,
                    DiscoveryStrip.Reward(DiscoveryRewards.Pending(_plan.StartSlot(j))),go)
            });
        }
        var toggle = ExploreArt.Button(ExploreArt.T(_hidden ? "restore" : "hide"), () => { ToggleHome=true; Close(); });
        var close = ExploreArt.Button(Loc.Get("btn_close"),Close);
        var body = new Grid { Margin = new Thickness(22,12,22,18), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        var main = new ScrollViewer { Content=list, Margin=new Thickness(0,14,0,12) };
        var footer = ExploreArt.Row("Auto,*,Auto", toggle, new Border(), close);
        tabs.Margin = new Thickness(0,8,0,0);
        Grid.SetRow(tabs,1); Grid.SetRow(main,2); Grid.SetRow(footer,3);
        body.Children.Add(hero); body.Children.Add(tabs); body.Children.Add(main); body.Children.Add(footer);
        Content = body;
    }
}
