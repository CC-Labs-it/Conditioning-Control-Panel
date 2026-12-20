using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Controls.Preview;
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
    private readonly Border _glow;
    internal DiscoveryMotion Pulse { get; }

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
        _glow = DiscoveryMotion.Glow(Frame.CornerRadius);
        Children.Add(_glow);
        if (preview)
        {
            _prompt = new PreviewPrompt();
            DiscoveryMotion.Greet(_prompt, 3.2);
            Children.Add(_prompt);
        }
        layer.Children.Add(this);
        Pulse = new DiscoveryMotion(target,_glow);
        target.LayoutUpdated += Locate;
        target.DetachedFromVisualTree += Detached;
        Locate(null, EventArgs.Empty);
    }

    // Draw the label with its plate in one pass so they clip together even while scrolling.
    private sealed class PreviewPrompt : Control
    {
        private readonly IBrush _ground = Ink("#2A123B"), _gold = Ink("#FFDC63");
        private readonly FormattedText _action;

        internal PreviewPrompt()
        {
            AutomationProperties.SetName(this, T("pop_here"));
            _action = new FormattedText(T("pop_here"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 17, _ground);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 500;
            _action.MaxTextWidth = Math.Max(1,width-120);
            return new Size(120+_action.Width,Math.Max(65,20+_action.Height));
        }

        public override void Render(DrawingContext dc)
        {
            double h = Bounds.Height, w = Bounds.Width;
            if (h < 2 || w < 2) return;
            dc.DrawRectangle(_ground,null,new Rect(3,8,w-5,h-8),26,26);
            dc.DrawRectangle(_gold,new Pen(_ground,2.5),new Rect(2,3,w-4,h-9),25,25);
            double mid = h/2-1;
            dc.DrawEllipse(Ink("#FA63B8"),new Pen(_ground,2.5),new Point(31,mid),29,29);
            var emi = Sticker.Value;
            double scale = 54/Math.Max(emi.Size.Width,emi.Size.Height);
            var size = new Size(emi.Size.Width*scale,emi.Size.Height*scale);
            dc.DrawImage(emi,new Rect(31-size.Width/2,mid-size.Height/2,size.Width,size.Height));
            dc.DrawText(_action,new Point(68,mid-2-_action.Height/2));
            var tip = new Point(w-27,mid+6);
            dc.DrawEllipse(_ground,null,new Point(tip.X,mid-1),16,16);
            var pen = new Pen(Brushes.White,2.8);
            dc.DrawLine(pen,tip,tip-new Vector(0,16));
            dc.DrawLine(pen,tip,tip-new Vector(7,7));
            dc.DrawLine(pen,tip,tip-new Vector(-7,7));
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

        Position(Frame);
        Position(_glow);
        void Position(Border ring)
        {
            SetLeft(ring, box.X);
            SetTop(ring, box.Y);
            ring.Width = box.Width;
            ring.Height = box.Height;
        }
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
        Pulse.Dispose();
        _target.LayoutUpdated -= Locate;
        _target.DetachedFromVisualTree -= Detached;
        _layer.Children.Remove(this);
    }
}
