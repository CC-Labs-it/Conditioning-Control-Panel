using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs;

public partial class ProfileCustomizeDialog
{
    private readonly string _name, _level;
    private readonly ProfileStudioDraft _history;
    private readonly Dictionary<string, (Button Tab, Control Panel, string Label)> _sections = new();
    private readonly Dictionary<string, Button> _previews = new();
    private string _section = "frame", _preview = "profile";
    private bool _shelfUnavailable;
    internal Func<bool>? StillCurrent { get; init; }

    private void StartStudio()
    {
        try { _history.Load(MainShellWindow.SanitizeOwnWardrobe); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Unable to load saved profile looks");
            _shelfUnavailable = true;
        }

        AddSection("banner", IconKind.Image, BannerHost, "profile_customize_banner");
        AddSection("avatar", IconKind.Person, AvatarSection, "profile_customize_avatar");
        AddSection("frame", IconKind.Circle, FrameSection, "label_frames");
        AddSection("pins", IconKind.Star, PinSection, "profile_customize_pins");
        AddSection("title", IconKind.TextFont, TitleSection, "profile_customize_title_section");
        AddSection("wardrobe", IconKind.Sparkle, WardrobeSection, "profile_customize_wardrobe");
        AddSection("looks", IconKind.Bookmark, LooksSection, "profile_studio_looks");

        foreach (var (id, label) in new[] { ("profile", "tab_profile"), ("mini", "profile_studio_mini"), ("share", "profile_studio_share") })
        {
            var tab = new Button
            {
                Content = new TextBlock { Text = Loc.Get(label) },
                Background = Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 3),
                CornerRadius = new CornerRadius(0), Padding = new Thickness(13, 6), FontSize = 15
            };
            tab.Click += (_, _) => SetPreview(id);
            _previews.Add(id, tab);
            PreviewTabs.Children.Add(tab);
        }

        StudioPlate.PartClicked += SelectSection;
        BtnUndo.Click += (_, _) => StepHistory(false);
        BtnRedo.Click += (_, _) => StepHistory(true);
        BtnStore.Click += (_, _) =>
        {
            _history.Store(_draft);
            RecordDraft();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.Z or Key.Y)
            {
                StepHistory(e.Key == Key.Y);
                e.Handled = true;
            }
        };
        SizeChanged += (_, e) => Scenes.Height = Math.Clamp(e.NewSize.Height * 0.225, 85, 165);
        RecordDraft();
    }

    private void AddSection(string key, IconKind kind, Control panel, string loc)
    {
        var label = Loc.Get(loc);
        var button = new Button
        {
            BorderThickness = new Thickness(0), Padding = new Thickness(0), Height = 38,
            HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(9),
            Content = new IconGlyph { Kind = kind, Size = 24 }
        };
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        button.Click += (_, _) => SelectSection(key);
        _sections.Add(key, (button, panel, label));
        SectionTabs.Children.Add(button);
    }

    internal void SelectSection(string id)
    {
        if (!_sections.ContainsKey(id)) return;
        _section = id;
        ItemScroll.Offset = default;
        PaintTabs();
        if (id == "looks") ShowShelf();
    }

    internal void SetPreview(string id)
    {
        if (!_previews.ContainsKey(id)) return;
        _preview = id;
        PaintTabs();
        ShowPreview();
    }

    private Color AccentColor => Color.Parse(_draft.Accent ?? (ProfilePlate.ThemeFor(_draft.BannerId) switch
    {
        "control" => "#60FBFF", "vault" => "#FFCF79", _ => "#FF88C4"
    }));

    private void PaintTabs()
    {
        var accent = new SolidColorBrush(AccentColor);
        foreach (var (id, (tab, panel, label)) in _sections)
        {
            var active = id == _section;
            panel.IsVisible = active;
            if (active) SectionTitle.Text = label;
            tab.Background = active ? accent : Brushes.Transparent;
            ((IconGlyph)tab.Content!).Foreground = active ? Brushes.Black : Brushes.White;
        }
        foreach (var (id, tab) in _previews)
        {
            tab.BorderBrush = id == _preview ? accent : Brushes.Transparent;
            tab.Foreground = id == _preview ? Brushes.White : Muted;
        }
    }

    private void ShowPreview()
    {
        var sharing = _preview == "share";
        var mini = _preview == "mini";
        StudioPlate.MaxWidth = mini ? 360 : double.PositiveInfinity;
        StudioPlate.HorizontalAlignment = mini ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        var photo = sharing || _draft.AvatarId != null ? null : _editorAvatar;
        if (sharing) StudioPlate.Compose(_draft, ProfilePlate.AnonymousMark, "", null, false, true, export: new global::Avalonia.PixelSize(1200, 630));
        else StudioPlate.ShowLook(_draft, _name, _level, photo, mini);
        StudioNotice.Text = _shelfUnavailable ? Loc.Get("profile_studio_error")
            : sharing ? Loc.Get("profile_studio_anonymous") + " • " + Loc.Get("plate_local")
            : _editorAvatar != null && _draft.AvatarId != null && !sharing ? Loc.Get("profile_studio_photo") : "";
    }

    private void RecordDraft()
    {
        if (_history.Record(_draft)) RenderDraft();
    }

    private void StepHistory(bool forward)
    {
        if (forward ? !_history.CanRedo : !_history.CanUndo) return;
        _draft = _history.Move(forward);
        RenderDraft();
    }

    private void RenderDraft()
    {
        BtnUndo.IsEnabled = _history.CanUndo;
        BtnRedo.IsEnabled = _history.CanRedo;
        var color = AccentColor;
        var accent = new SolidColorBrush(color);
        StudioHeading.GlowColor = color;
        BtnSave.Background = accent;
        Background = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(0.75, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromRgb((byte)(color.R / 7), (byte)(color.G / 8), (byte)(color.B / 6)), 0),
                new GradientStop(Color.Parse("#050B16"), 1) }
        };
        PaintTabs();
        ShowPreview();
        SelectTitle(_draft.TitleId ?? NoneKey);
        RefreshWardrobeVisuals();
        RefreshPinVisuals();
        Paint(_avatarTiles, _draft.AvatarId);
        Paint(_frameTiles, _draft.FrameId);
        Paint(_bannerTiles, _draft.BannerId);
        Paint(_accentTiles, _draft.Accent);
        if (_frameTiles[NoneKey].Child is Grid stage && stage.Children.OfType<Image>().FirstOrDefault() is { } ring)
            ring.Source = ProfilePlate.ThemeFor(_draft.BannerId) is { } theme ? ProfilePlate.StudioImage(theme + "-ring") : null;
        ShowScenes(accent);
        if (_section == "looks") ShowShelf();

        void Paint(Dictionary<string, Border> tiles, string? selected)
        {
            foreach (var (key, tile) in tiles)
                tile.BorderBrush = key == (selected ?? NoneKey) ? accent : IdleBorder;
        }
    }

    private static IBrush? SceneBrush(string key)
    {
        if (ProfilePlate.ThemeFor(key) is { } theme && ProfilePlate.StudioImage(theme) is { } scene)
            return new ImageBrush(scene) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right };
        if (ModArt.Banner(key, 800, AlignmentY.Top) is not { } art) return null;
        if (art is ImageBrush image) image.AlignmentX = AlignmentX.Right;
        return art;
    }

    private void ShowScenes(IBrush accent)
    {
        var group = CosmeticsPool.FindBanner(_draft.BannerId ?? "bambi_arcade")?.Group;
        var scenes = CosmeticsPool.Banners.Where(b => b.Group == group && _bannerTiles.ContainsKey(b.Id))
            .OrderBy(b => b.Id == "drone_bay" ? 0 : b.Id == "drone_control" ? 1 : 2).Take(3).ToArray();
        Scenes.Children.Clear();
        for (int i = 0; i < scenes.Length; i++)
        {
            var scene = scenes[i];
            var active = scene.Id == (_draft.BannerId ?? "bambi_arcade");
            var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            content.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(active ? 3 : 1.5),
                BorderBrush = active ? accent : IdleBorder, Background = SceneBrush(scene.Id)
            });
            if (active)
                content.Children.Add(new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = accent, Margin = new Thickness(9),
                    VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
                    Child = new IconGlyph { Kind = IconKind.Checkmark, Size = 18, Foreground = Brushes.Black }
                });
            var caption = new TextBlock { Text = scene.Name, FontWeight = FontWeight.SemiBold, FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
            Grid.SetRow(caption, 1);
            content.Children.Add(caption);
            var button = new Button
            {
                Content = content, Padding = new Thickness(0), Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            AutomationProperties.SetName(button, scene.Name);
            button.Click += (_, _) => { SelectBanner(scene.Id); RecordDraft(); };
            Grid.SetColumn(button, i);
            Scenes.Children.Add(button);
        }
    }

    private void ShowShelf()
    {
        BtnStore.IsEnabled = !_shelfUnavailable && _history.CanStore(_draft);
        SavedLooks.Children.Clear();
        for (int i = 0; i < _history.Shelf.Length; i++)
            AddLook(SavedLooks, _history.Shelf[i], i);

        Presets.Children.Clear();
        foreach (var (scene, avatar, accent) in new[]
        {
            ("bambi_arcade", "avatar_bambi_3", "#FF69B4"),
            ("drone_control", "avatar_drone_3", "#5EC8F2"),
            ("lock_vault", "avatar_circe_1", "#FFD700")
        })
        {
            if (!_bannerTiles.ContainsKey(scene) || !_avatarTiles.ContainsKey(avatar)) continue;
            var preset = new ProfileCosmetics
            {
                BannerId = scene, AvatarId = avatar, Accent = accent, TitleId = _draft.TitleId,
                PinnedAchievements = _draft.PinnedAchievements.ToList()
            };
            if (scene == "bambi_arcade" && WardrobeCatalog.Find("bambi_plush_bunny") is { } bunny
                && WardrobeCatalog.IsUnlockedForCurrentUser(bunny) && WardrobeCatalog.HasArtFile(bunny.Id))
                preset.Charms.Add(bunny.Id);
            AddLook(Presets, preset);
        }
    }

    private void AddLook(StackPanel host, ProfileCosmetics look, int slot = -1)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var card = new ProfilePlate { IsHitTestVisible = false };
        card.ShowLook(look, _name, _level);
        var apply = new Button
        {
            Content = card, Height = slot >= 0 ? 85 : 96, Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        var label = CosmeticsPool.FindBanner(look.BannerId)?.Name ?? Loc.Get("tab_profile");
        AutomationProperties.SetName(apply, label);
        ToolTip.SetTip(apply, label);
        apply.Click += (_, _) =>
        {
            _draft = look.Clone();
            RecordDraft();
        };
        row.Children.Add(apply);
        if (slot >= 0)
        {
            var remove = new Button
            {
                Content = new IconGlyph { Kind = IconKind.Dismiss, Size = 16, Foreground = Brushes.White },
                Padding = new Thickness(7), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
            };
            ToolTip.SetTip(remove, Loc.Get("btn_delete"));
            AutomationProperties.SetName(remove, Loc.Get("btn_delete") + " " + label);
            remove.Click += (_, _) =>
            {
                _history.Remove(slot);
                RecordDraft();
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
        }
        host.Children.Add(row);
    }

    private void SaveStudio()
    {
        if (StillCurrent?.Invoke() == false)
        {
            StudioNotice.Text = Loc.Get("profile_studio_changed");
            return;
        }
        try { _history.Save(); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Unable to save profile looks");
            StudioNotice.Text = Loc.Get("profile_studio_error");
            return;
        }
        Close(true);
    }
}
