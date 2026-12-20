using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Localization;
using static ConditioningControlPanel.Avalonia.Views.Windows.ExploreArt;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// Stay inside the rack's viewport. The desktop preview itself can be several screens tall.
internal sealed class DiscoveryHint : Canvas, IDisposable
{
    private readonly AdornerLayer _layer;
    private readonly ScrollViewer _host;
    private readonly Control _target;
    internal Border Frame { get; }
    private readonly Border? _prompt;

    internal static DiscoveryHint? Attach(Control target)
    {
        if (target.FindAncestorOfType<ScrollViewer>() is not { } host ||
            AdornerLayer.GetAdornerLayer(host) is not { } layer) return null;
        return new DiscoveryHint(layer, host, target);
    }

    private DiscoveryHint(AdornerLayer layer, ScrollViewer host, Control target)
    {
        _layer = layer;
        _host = host;
        _target = target;
        IsHitTestVisible = false;
        ClipToBounds = true;
        bool preview = target is EffectPreview;
        Frame = new Border
        {
            BorderBrush = Ink("#FFD573"),
            BorderThickness = new Thickness(preview ? 3 : 2),
            CornerRadius = new CornerRadius(preview ? 14 : 9),
            BoxShadow = BoxShadows.Parse("0 0 0 1 #AA371D44, 0 0 10 1 #80FFBE58")
        };
        Children.Add(Frame);
        if (preview)
        {
            _prompt = Prompt();
            Children.Add(_prompt);
        }
        AdornerLayer.SetAdornedElement(this, host);
        layer.Children.Add(this);
        target.LayoutUpdated += Locate;
        target.DetachedFromVisualTree += Detached;
        Locate(null, EventArgs.Empty);
    }

    private static Border Prompt()
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7,0,12,0) };
        words.Children.Add(Text(Loc.Get("label_ramp_preview"), 12, "#FFDA81"));
        words.Children.Add(Text(T("pop_here"), 15));
        var arrow = new Border
        {
            Width = 27, Height = 27, CornerRadius = new CornerRadius(14), Background = Ink("#FFD573"),
            Child = new IconGlyph { Kind = IconKind.ArrowDown, Size = 18, Foreground = Ink("#291830"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        return new Border
        {
            Background = Ink("#FA21182F"), BorderBrush = Ink("#FFD573"), BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(15), Padding = new Thickness(8,5,11,5),
            BoxShadow = BoxShadows.Parse("0 3 10 0 #70000000"),
            Child = Row("Auto,*,Auto", Emi(38), words, arrow)
        };
    }

    private void Locate(object? sender, EventArgs e)
    {
        if (!_target.IsEffectivelyVisible || _target.TransformToVisual(_host) is not { } transform)
        {
            IsVisible = false;
            return;
        }

        Rect box = new Rect(_target.Bounds.Size).TransformToAABB(transform);
        Rect viewport = new(_host.Bounds.Size);
        if (_target is EffectPreview preview)
        {
            box = preview.RasterBand.TransformToAABB(transform).Intersect(viewport);
            IsVisible = preview.PageWideEnough && box.Width > 30 && box.Height > 30;
            if (!IsVisible) return;
            box = box.Deflate(4);
        }
        else
        {
            IsVisible = box.Width > 0 && box.Height > 0 && viewport.Intersects(box);
            if (!IsVisible) return;
            box = box.Inflate(3);
        }

        SetLeft(Frame, box.X);
        SetTop(Frame, box.Y);
        Frame.Width = box.Width;
        Frame.Height = box.Height;
        if (_prompt == null) return;
        _prompt.IsVisible = box.Width >= 210 && box.Height >= 140;
        if (!_prompt.IsVisible) return;
        _prompt.MaxWidth = box.Width - 20;
        SetLeft(_prompt, box.Center.X - _prompt.DesiredSize.Width / 2);
        SetTop(_prompt, box.Y + 12);
    }

    private void Detached(object? sender, VisualTreeAttachmentEventArgs e) => Dispose();

    public void Dispose()
    {
        _target.LayoutUpdated -= Locate;
        _target.DetachedFromVisualTree -= Detached;
        _layer.Children.Remove(this);
    }
}
