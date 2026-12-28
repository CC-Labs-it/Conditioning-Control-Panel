using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>One composition for the profile, fitting room and local image export.
/// This view never looks up an account, reads a Discord URL or changes what is equipped.</summary>
public sealed class ProfilePlate : UserControl
{
    private const double W = 1200, H = 400;
    internal const string AnonymousMark = "ccp.";
    private static readonly Dictionary<string, Bitmap?> Art = new(StringComparer.Ordinal);
    private readonly Canvas _surface = new() { Width = W, Height = H, ClipToBounds = true };
    internal AdornedAvatar? Portrait { get; private set; }
    public event Action<string>? PartClicked;

    public ProfilePlate()
    {
        Content = new Viewbox { Child = _surface, Stretch = Stretch.Uniform };
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    internal static string? ThemeFor(string? banner) => banner switch
    {
        "bambi_arcade" => "arcade",
        "drone_control" => "control",
        "lock_vault" => "vault",
        _ => null
    };

    internal static Color AccentFor(ProfileCosmetics c) => Color.Parse(c.Accent ?? (ThemeFor(c.BannerId) switch
    {
        "control" => "#48F3EE", "vault" => "#FFD18D", "arcade" => "#FF8DC9",
        _ => c.BannerId == null ? "#B7C7E4" : "#F49AD1"
    }));

    internal static IBrush NeutralGround() => new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops =
        {
            new GradientStop(Color.Parse("#273A54"), 0), new GradientStop(Color.Parse("#111828"), .49),
            new GradientStop(Color.Parse("#445E85"), 1)
        }
    };

    internal static Bitmap? StudioImage(string id)
    {
        if (id is not ("arcade" or "vault" or "control" or "arcade-ring" or "vault-ring" or "control-ring")) return null;
        if (Art.TryGetValue(id, out var cached)) return cached;
        try
        {
            using var stream = ShippedAsset.TryOpen($"Resources/cosmetics/studio/{id}.png");
            return Art[id] = stream == null ? null : Bitmap.DecodeToWidth(stream, id.EndsWith("-ring", StringComparison.Ordinal) ? 640 : 1800);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Unable to load studio art {Id}", id);
            return Art[id] = null;
        }
    }

    private static IBrush Ink(string hex) => Brush.Parse(hex);

    private void Place(Control child, double x, double y, double width, double height, string? part = null)
    {
        Canvas.SetLeft(child, x);
        Canvas.SetTop(child, y);
        child.Width = width;
        child.Height = height;
        child.IsHitTestVisible = part != null && PartClicked != null;
        if (child.IsHitTestVisible)
        {
            child.Cursor = new Cursor(StandardCursorType.Hand);
            child.Tapped += (_, e) => { PartClicked?.Invoke(part!); e.Handled = true; };
        }
        _surface.Children.Add(child);
    }

    private static Viewbox Label(string text, string font, double size, IBrush color, bool italic = false)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, FontFamily = new FontFamily(font),
            FontWeight = italic ? FontWeight.Medium : FontWeight.Bold,
            FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            Foreground = color, TextAlignment = TextAlignment.Center
        };
        return new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = label };
    }

    internal static (double Left, double Top, double Diameter) PortraitBox(ProfileCosmetics c)
    {
        var theme = ThemeFor(c.BannerId);
        var diameter = c.FrameId != null || theme == null || StudioImage(theme + "-ring") == null
            ? 238d : theme == "vault" ? 231d : 254d;
        return (204 - diameter / 2, 192 - diameter / 2, diameter);
    }

    internal static IImageBrushSource? PortraitFor(ProfileCosmetics c, IImageBrushSource? photo)
    {
        if (photo != null) return photo;
        if (ModArt.AvatarPreset(c.AvatarId) is { } picture) return picture;
        return ThemeFor(c.BannerId) switch
        {
            "control" => ModArt.AvatarPreset("avatar_drone_3"),
            "vault" => ModArt.AvatarPreset("avatar_circe_1"),
            "arcade" => ModArt.AvatarPreset("avatar_bambi_3"),
            _ => null
        };
    }

    public void ShowLook(ProfileCosmetics cosmetics, string name, string level, IImageBrushSource? photo = null,
        bool compact = false) => Compose(cosmetics, name, level, photo, compact, true);

    internal void Compose(ProfileCosmetics c, string name, string level, IImageBrushSource? photo,
        bool compact, bool includeCharms, string? milestone = null, PixelSize? export = null)
    {
        Portrait?.StopPulse();
        Portrait = null;
        _surface.Children.Clear();
        var vertical = export is { } px && px.Height >= px.Width;
        var width = vertical ? 680 : W;
        var height = export is { } size ? width * size.Height / size.Width : H;
        var inset = vertical ? (height - 660) * .43 : (height - H) / 2;
        _surface.Width = width;
        _surface.Height = height;
        var theme = ThemeFor(c.BannerId);
        var scene = theme == null ? null : StudioImage(theme);
        var accent = new SolidColorBrush(AccentFor(c));
        var face = theme switch
        {
            "control" => AppFonts.UiSansBlack,
            "vault" => OperatingSystem.IsWindows() ? "Georgia" : "DejaVu Serif",
            _ => AppFonts.Fredoka
        };
        var ground = new Border
        {
            Background = scene != null ? new ImageBrush(scene) { Stretch = vertical ? Stretch.UniformToFill : Stretch.Fill, AlignmentX = AlignmentX.Right }
                : c.BannerId == null ? NeutralGround() : ModArt.Banner(c.BannerId, 1500, AlignmentY.Top) ?? Ink("#221531"),
            CornerRadius = new CornerRadius(scene == null ? 28 : 0),
            BorderBrush = accent, BorderThickness = new Thickness(scene == null ? 4 : 0)
        };
        Place(ground, 0, 0, width, vertical ? height * .63 : height, "banner");
        if (c.BannerId == null)
        {
            var orbit = new Canvas { ClipToBounds = true };
            foreach (var orbitSize in new[] { 146, 230, 334, 466, 624 })
            {
                var curve = new global::Avalonia.Controls.Shapes.Ellipse
                {
                    Width = orbitSize, Height = orbitSize, StrokeThickness = 2,
                    Stroke = accent, Opacity = orbitSize == 334 ? .46 : .17
                };
                Canvas.SetLeft(curve, width * .872 - orbitSize / 2);
                Canvas.SetTop(curve, height * .37 - orbitSize / 2);
                orbit.Children.Add(curve);
            }
            Place(orbit, 0, 0, width, vertical ? height * .63 : height);
        }
        if (vertical)
        {
            var color = Color.Parse(theme switch { "control" => "#061721", "vault" => "#210911", null when c.BannerId == null => "#111828", _ => "#260E23" });
            Place(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), .14),
                        new GradientStop(color, .57), new GradientStop(Color.Parse("#0B0912"), 1) }
                },
                BorderBrush = accent, BorderThickness = new Thickness(4)
            }, 0, 0, width, height);
        }
        else if (scene == null)
        {
            var shade = new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#B00F0D1D"), 0), new GradientStop(Color.Parse("#990F0D1D"), .53),
                    new GradientStop(Colors.Transparent, .78) }
            };
            Place(new Border { Background = shade, CornerRadius = new CornerRadius(26) }, 4, 4, width - 8, height - 8);
        }

        // A chosen frame always supersedes the collection trim. Keep the same
        // portrait center even with a non-circular shop cutout.
        var ring = c.FrameId == null && theme != null ? StudioImage(theme + "-ring") : null;
        var (left, top, diameter) = PortraitBox(c);
        var dx = vertical ? width / 2 - 204 : 0;
        left += dx;
        top += inset;
        var picture = PortraitFor(c, photo);

        var portrait = new AdornedAvatar
        {
            AvatarSize = diameter, AvatarImage = picture, RingBrush = accent, RingThickness = 4,
            FrameId = c.FrameId, DecorationId = c.AvatarDeco, DecorationTransform = c.DecoTransform
        };
        Portrait = portrait;
        portrait.PresenceDot.IsVisible = false;
        Place(portrait, left, top, diameter, diameter, "avatar");
        if (picture == null && !string.IsNullOrWhiteSpace(name))
            Place(Label(StringInfo.GetNextTextElement(name), face, 96, accent), left, top, diameter, diameter);
        if (ring != null)
            Place(new Image { Source = ring, Stretch = Stretch.Fill }, 19 + dx, 12 + inset, 370, 370);
        if (!string.IsNullOrWhiteSpace(level))
        {
            var stamp = new Border
            {
                Background = Ink(theme == "vault" ? "#701227" : theme == "control" || c.BannerId == null ? "#0C2632" : "#56213B"),
                CornerRadius = new CornerRadius(theme == "control" ? 8 : 32),
                BorderBrush = Ink(theme == "control" || c.BannerId == null ? "#B7DDF2" : "#FFCE71"), BorderThickness = new Thickness(4),
                Child = Label(level, AppFonts.UiSansBlack, 34, Ink("#FFF3D7")), Padding = new Thickness(5, 0)
            };
            // The Year One frame wears its gold "1" at the lower right, where the level goes: there the level sits at the
            // bottom of the ring, between the medal and a charm on the left (tester, 2026-12-28).
            var (stampX, stampY) = c.FrameId == FrameCore.ProfileFrames.YearOne ? (162.5, 306d) : (267d, 261d);
            Place(stamp, stampX + dx, stampY + inset, 83, 60, "frame");
        }
        var title = c.TitleId != null && Achievement.All.TryGetValue(c.TitleId, out var item)
            ? CoreMods.MakeModAware(item.TitleName) : "";
        bool hasPins = !compact && c.PinnedAchievements.Count > 0;
        var textY = inset + (vertical ? 367 : (hasPins ? 64 : 119) + (title.Length == 0 ? 23 : 0));
        if (milestone != null && !vertical) textY -= 13;
        var tx = vertical ? 40 : 369;
        var tw = vertical ? width - 80 : 373;
        Place(Label(name, face, compact ? 94 : 80, Ink(theme == "vault" ? "#FFE7BB" : "#FFF8F2")),
            tx, textY, tw, 100, "title");
        if (title.Length > 0)
            Place(Label(title, theme == "control" ? AppFonts.UiSans : face, 36, accent, theme == "vault"),
                tx, textY + 100, tw, 52, "title");
        if (hasPins)
        {
            var pins = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var id in c.PinnedAchievements)
            {
                if (!Achievement.All.TryGetValue(id, out var a)) continue;
                if (ModArt.FirstOf(new[] { $"achievements/{a.ImageName}" }, 160) is not { } icon) continue;
                var img = new Border
                {
                    Width = 79, Height = 79, CornerRadius = new CornerRadius(18),
                    Background = new ImageBrush(ProfileBadge.For(icon, accent.Color)) { Stretch = Stretch.UniformToFill },
                    BorderThickness = new Thickness(1.7), BorderBrush = accent
                };
                ToolTip.SetTip(img, CoreMods.MakeModAware(a.TitleName));
                pins.Children.Add(img);
            }
            Place(new Grid { Children = { pins } }, tx, inset + (vertical ? 522 : milestone == null ? 236 : 217), tw, 82, "pins");
        }
        if (milestone != null)
            Place(Label(milestone, AppFonts.UiSans, 27, Ink("#FFF3D7")), tx, inset + (vertical ? 611 : 306), tw, 40);
        if (export != null && name != AnonymousMark && (!vertical || height >= 800))
            Place(Label(AnonymousMark, AppFonts.Fredoka, 33, Ink("#FFF3D7")), 0,
                vertical ? height - 69 : height - 99, width, 54);
        if (includeCharms && !compact) AddCharms(c, vertical, inset);
    }

    internal static (double X, double Y) Anchor(string? banner, string? id, int index) =>
        ThemeFor(banner) == "arcade" && id == "bambi_plush_bunny"
            ? (.77, .623) : WardrobeCatalog.DefaultCharmAnchors[index];

    private void AddCharms(ProfileCosmetics c, bool vertical, double inset)
    {
        for (int i = 0; i < Math.Min(c.Charms.Count, ProfileCosmetics.MaxCharms); ++i)
        {
            var id = c.Charms[i];
            if (ModArt.Wardrobe(id) is not { } art) continue;
            var t = c.CharmTransforms?.GetValueOrDefault(id);
            var anchor = Anchor(c.BannerId, id, i);
            var (x, y, size) = WardrobeStageGeometry.CharmRect(W, H, t?.X ?? anchor.X, t?.Y ?? anchor.Y, t?.Scale ?? .8);
            if (vertical)
            {
                var center = t?.X ?? (i == 0 ? .82 : .18);
                x = Math.Clamp(center * _surface.Width - size / 2, 0, Math.Max(0, _surface.Width - size));
                y = (t?.Y ?? (i == 0 ? .55 : .32)) * (_surface.Height * .58) - size / 2;
            }
            else y += inset;
            var image = new Image { Source = art, RenderTransformOrigin = RelativePoint.Center };
            if (t != null) image.RenderTransform = new TransformGroup
            {
                Children = { new ScaleTransform(t.Flip ? -1 : 1, 1), new RotateTransform(t.Rotation) }
            };
            Place(image, x, y, size, size, "wardrobe");
        }
    }
}
