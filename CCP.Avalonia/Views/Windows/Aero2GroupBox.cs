using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>
/// WPF's stock GroupBox as the Aero2 theme draws it (PresentationFramework.Aero2 GroupBox template): a
/// 6 / Auto / * / 6 by Auto / Auto / * / 6 grid, the header (padding 3,1,3,0) spanning the two Auto rows,
/// the content in row 2 with the box Padding as its margin, and a frame from row 1 down that is three nested
/// 1 px rounded borders, White (radius 4), BorderBrush (3), White (2), with the top edge cut away behind the
/// header (BorderGapMaskConverter, parameter 7: from x = 7 for the header's width, over the frame's top half).
/// Avalonia has no GroupBox; the Mod Creator Portraits panel is the one place WPF code-builds one
/// (ModCreatorWindow.Portraits.cs:79-89, 129-139). A disabled box keeps its look, as WPF's does.
/// </summary>
internal sealed class Aero2GroupBox : Grid
{
    internal readonly Border HeaderHost;
    internal readonly GroupFrame Frame;
    internal readonly TextBlock HeaderText;

    /// <summary>--render-all (RenderProof): the Mod Creator's Portraits import box as ModCreatorWindow.PortraitGroup builds
    /// it (#B0B0B0 header on the #353560 line, padding 10, 620 wide, left), its wrapped help line inside.</summary>
    internal Aero2GroupBox()
        : this(Loc.Get("mod_portraits_import_header"),
            new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = Loc.Get("mod_portraits_import_help"), Foreground = new SolidColorBrush(Color.Parse("#808080")),
                        FontSize = 12, Margin = new Thickness(0, 8, 0, 3), TextWrapping = TextWrapping.Wrap,
                    },
                },
            },
            new SolidColorBrush(Color.Parse("#B0B0B0")), new SolidColorBrush(Color.Parse("#353560")), new Thickness(10))
    {
        Margin = new Thickness(0, 4, 0, 10);
        Width = 620;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
    }

    public Aero2GroupBox(string header, Control content, IBrush foreground, IBrush borderBrush, Thickness padding)
    {
        ColumnDefinitions = new ColumnDefinitions("6,Auto,*,6");
        RowDefinitions = new RowDefinitions("Auto,Auto,*,6");

        Frame = new GroupFrame { BorderBrush = borderBrush, IsHitTestVisible = false };
        SetRow(Frame, 1);
        SetRowSpan(Frame, 3);
        SetColumnSpan(Frame, 4);
        Children.Add(Frame);

        // The header inherits the box Foreground (WPF sets it on the GroupBox) at the window's 12 px.
        HeaderText = new TextBlock { Text = header, Foreground = foreground, FontSize = 12 };
        HeaderHost = new Border { Padding = new Thickness(3, 1, 3, 0), Child = HeaderText };
        SetColumn(HeaderHost, 1);
        SetRowSpan(HeaderHost, 2);
        Children.Add(HeaderHost);
        Frame.Header = HeaderHost;

        content.Margin = padding;
        SetRow(content, 2);
        SetColumn(content, 1);
        SetColumnSpan(content, 2);
        Children.Add(content);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        Frame.InvalidateVisual();   // the gap follows the header's width
        return size;
    }

    internal sealed class GroupFrame : Control
    {
        internal Control? Header;
        internal IBrush? BorderBrush;

        /// <summary>The cut in the top edge, in the frame's own coordinates (BorderGapMaskConverter).</summary>
        internal Rect Gap => new(7, 0, Header?.Bounds.Width ?? 0, Bounds.Height / 2);

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            if (bounds.Width < 6 || bounds.Height < 6) return;
            var clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), new RectangleGeometry(Gap));
            using (context.PushGeometryClip(clip))
            {
                // Border strokes sit inside the bounds; a pen strokes on the centre line, hence the half pixels.
                context.DrawRectangle(null, new Pen(Brushes.White, 1), bounds.Deflate(0.5), 3.5, 3.5);
                if (BorderBrush != null) context.DrawRectangle(null, new Pen(BorderBrush, 1), bounds.Deflate(1.5), 2.5, 2.5);
                context.DrawRectangle(null, new Pen(Brushes.White, 1), bounds.Deflate(2.5), 1.5, 1.5);
            }
        }
    }
}
