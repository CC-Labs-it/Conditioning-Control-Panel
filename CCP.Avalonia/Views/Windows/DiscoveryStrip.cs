using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using static ConditioningControlPanel.Avalonia.Views.Windows.ExploreArt;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

internal static class DiscoveryStrip
{
    internal static IconGlyph Symbol(IconKind kind, int size, string ink, bool filled = false) => new()
    {
        Kind = kind, Variant = filled ? IconVariant.Filled : IconVariant.Regular,
        Size = size, Foreground = Ink(ink), VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center
    };

    internal static Button ActionButton(string key, IconKind kind, Action act, bool main = false, bool onlyIcon = false)
    {
        var label = T(key);
        var button = Button(label, act, main);
        var icon = Symbol(kind, 18, main ? "#FFFFFF" : "#FFDE96", key == "liked");
        if (onlyIcon)
        {
            button.Content = icon;
            button.Padding = new Thickness(10,8);
        }
        else
        {
            var text = Text(label,13);
            text.Margin = new Thickness(6,0,0,0);
            button.Content = Row("Auto,Auto", icon,text);
        }
        ToolTip.SetTip(button,label);
        return button;
    }

    private static (IconKind Kind,string Caption) Message(Discovery item)
    {
        var field = item.Key switch
        {
            "rate" or "sub" => "label_per_min",
            "flash" => "setting_per_hour",
            "speed" or "bounce" => "setting_speed",
            "size" => "setting_size",
            "sound" => "setting_volume",
            "pink" or "spiral" => "setting_opacity",
            "wipe" => "setting_frequency",
            "drain" => "setting_intensity",
            "ramp" => "setting_duration",
            _ => null
        };
        if (field != null) return (IconKind.Options, T("slide").Replace("{0}",Loc.Get(field)));
        if (item.Key == "pop") return (IconKind.ArrowUpRight,Loc.Get("label_ramp_preview"));
        var glyph = item.Key switch
        {
            "save" or "second" => IconKind.Save,
            "scheduler" => IconKind.Clock,
            "meet" => IconKind.Bot,
            "style" or "look" => IconKind.Color,
            "progress" or "quests" => IconKind.Trophy,
            "media" => IconKind.Image,
            "monitor" => IconKind.Desktop,
            "library" or "folders" => IconKind.FolderOpen,
            "session" or "create" => IconKind.Play,
            "favorite" or "finale" => IconKind.Heart,
            _ when item.Page == "play" => IconKind.Games,
            _ => IconKind.Sparkle
        };
        return (glyph,item.Title);
    }

    internal static Control Reward(int amount, bool earned = false)
    {
        if (amount <= 0) return new Border { IsVisible = false };
        var ink = earned ? "#472205" : "#FFDE7E";
        var value = Text($"+{amount}",14,ink);
        value.Margin = new Thickness(4,0,0,0);
        var chip = new Border
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,6,0),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(9,4),
            Background = Ink(earned ? "#FFDA6A" : "#502F20"),
            Child = Row("Auto,Auto",Symbol(IconKind.Star,16,ink,true),value)
        };
        var label = Loc.Get("year_one_card_sparkles").Replace("{0}",amount.ToString());
        AutomationProperties.SetName(chip,label);
        ToolTip.SetTip(chip,label);
        return chip;
    }

    internal static Control Guide(Discovery item, int count, string? completed, int reward, bool celebrate, params Control[] actions)
    {
        bool done = completed != null;
        string accent = done ? "#81FFE0" : "#FFDA6A";
        var face = new Grid { Width=74, Height=60, Margin=new Thickness(0,-5,0,-5) };
        face.Children.Add(new Border
        {
            Width=55, Height=55, CornerRadius=new CornerRadius(28),
            Background=Ink(done ? "#328E86" : "#BD3A88"), BorderBrush=Ink(accent),
            BorderThickness=new Thickness(2), BoxShadow=BoxShadows.Parse("0 0 12 1 #99FA5EB2")
        });
        face.Children.Add(new DiscoveryEmi(58,celebrate));
        var twinkle = Symbol(IconKind.Sparkle,18,accent,true);
        twinkle.HorizontalAlignment=HorizontalAlignment.Right;
        twinkle.VerticalAlignment=VerticalAlignment.Top;
        face.Children.Add(twinkle);

        var (kind,caption) = Message(item);
        var words = Text(completed ?? caption,17);
        words.Margin = new Thickness(9,0,10,0);
        var message = Row("Auto,Auto,*",face,Symbol(done ? IconKind.CheckmarkCircle : kind,24,accent,done),words);
        var detail = item.Key=="pop" ? T("pop_right") : item.Title;
        AutomationProperties.SetName(message,completed ?? detail);
        ToolTip.SetTip(message,detail);
        if (!done) DiscoveryMotion.Greet(message,1.35);

        var controls = new StackPanel { Orientation=Orientation.Horizontal, Spacing=7, VerticalAlignment=VerticalAlignment.Center };
        foreach (var action in actions) controls.Children.Add(action);
        var progress = Text($"{count}/30",14,accent);
        progress.Margin = new Thickness(5,0,0,0);
        var score = new Border
        {
            Background = Ink("#660D0721"), CornerRadius = new CornerRadius(18),
            VerticalAlignment = VerticalAlignment.Center, Margin=new Thickness(5,0,12,0), Padding=new Thickness(11,7),
            Child=Row("Auto,Auto",Symbol(IconKind.BookOpen,16,accent),progress)
        };
        var backing = new Border
        {
            BorderBrush=Ink(accent), BorderThickness=new Thickness(1.7), CornerRadius=new CornerRadius(28),
            Background=new LinearGradientBrush
            {
                StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),
                EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse(done ? "#235D65" : "#803165"),0),
                    new GradientStop(Color.Parse("#43245F"),.41),new GradientStop(Color.Parse("#211931"),1) }
            },
            BoxShadow=BoxShadows.Parse("0 0 12 0 #77FF62B6"), IsHitTestVisible=false
        };
        var contents = Row("*,Auto,Auto,Auto",message,Reward(reward,done),score,controls);
        contents.Margin = new Thickness(4,7,14,7);
        return new Grid
        {
            MaxWidth=880, Margin=new Thickness(8,5,8,4),
            Children = { backing, contents }
        };
    }
}
