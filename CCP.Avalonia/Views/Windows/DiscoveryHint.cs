using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Localization;
using static ConditioningControlPanel.Avalonia.Views.Windows.ExploreArt;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// Stay inside the rack's viewport. The desktop preview itself can be several screens tall.
internal sealed class DiscoveryHint : Canvas, IDisposable
{
    private readonly Grid _layer;
    private readonly ScrollViewer _host;
    private readonly Control _target;
    internal Border Frame { get; }
    private readonly PreviewPrompt? _prompt;

    internal static DiscoveryHint? Attach(Control target, ScrollViewer host)
    {
        if (host.Parent is not Grid layer) return null;
        return new DiscoveryHint(layer, host, target);
    }

    private DiscoveryHint(Grid layer, ScrollViewer host, Control target)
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
            _prompt = new PreviewPrompt();
            Children.Add(_prompt);
        }
        layer.Children.Add(this);
        target.LayoutUpdated += Locate;
        target.DetachedFromVisualTree += Detached;
        Locate(null, EventArgs.Empty);
    }

    // Draw the label with its plate in one pass so they clip together even while scrolling.
    private sealed class PreviewPrompt : Control
    {
        private readonly IBrush _ground = Ink("#FA21182F"), _gold = Ink("#FFD573");
        private readonly FormattedText _title, _action;
        private static FormattedText Line(string text, double size, IBrush ink) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, ink);

        internal PreviewPrompt()
        {
            AutomationProperties.SetName(this, T("pop_here"));
            _title = Line(Loc.Get("label_ramp_preview"),12,_gold);
            _action = Line(T("pop_here"),15,Brushes.White);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 500;
            _title.MaxTextWidth = _action.MaxTextWidth = Math.Max(1,width-106);
            return new Size(106+Math.Max(_title.Width,_action.Width),Math.Max(56,18+_title.Height+_action.Height));
        }

        public override void Render(DrawingContext dc)
        {
            double h = Bounds.Height, w = Bounds.Width;
            if (h < 2 || w < 2) return;
            dc.DrawRectangle(_ground,new Pen(_gold,2),new Rect(1,1,w-2,h-2),14,14);
            var emi = Sticker.Value;
            double scale = 40/Math.Max(emi.Size.Width,emi.Size.Height);
            var size = new Size(emi.Size.Width*scale,emi.Size.Height*scale);
            dc.DrawImage(emi,new Rect(29-size.Width/2,(h-size.Height)/2,size.Width,size.Height));
            double y = (h-_title.Height-_action.Height)/2;
            dc.DrawText(_title,new Point(56,y));
            dc.DrawText(_action,new Point(56,y+_title.Height));
            var tip = new Point(w-25,h/2+6);
            dc.DrawEllipse(_gold,null,new Point(tip.X,h/2),13,13);
            var pen = new Pen(_ground,2.2);
            dc.DrawLine(pen,tip,tip-new Vector(0,13));
            dc.DrawLine(pen,tip,tip-new Vector(6,6));
            dc.DrawLine(pen,tip,tip-new Vector(-6,6));
        }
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
