using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>
/// Portraits panel: authors sounds/companion_audio/avatar_manifest.json plus its portrait folders.
/// Import mode keeps a hand-written manifest; simple-author mode builds one from PNG folders.
/// WPF ModCreatorWindow.Portraits.cs:31-597. Nothing here keeps running (no timers, audio or windows).
/// </summary>
public partial class ModCreatorWindow
{
    // Import mode: the source JSON and its folder (skin dirs resolve against it).
    private string? _portraitManifestJson, _portraitBaseDir;
    private readonly List<PortraitSkinEntry> _portraitSkins = new();
    private Aero2GroupBox? _portraitImportGroup, _portraitAuthorGroup;
    private TextBlock? _portraitImportSummary;
    private StackPanel? _portraitValidationPanel, _portraitSkinsPanel;
    private ComboBox? _portraitIdleCombo, _portraitDefaultCombo;

    private sealed class PortraitSkinEntry
    {
        public string SourceDir = "", DirName = "";
        public TextBox TitleBox = new();
        public List<string> PngFiles = new();
        public Border Row = new();
    }

    // WPF Portraits.cs:59-60.
    private static string PortraitEmotionFromFile(string fileName) => Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();

    // WPF Portraits.cs:79-89, 129-139: a stock GroupBox, header #B0B0B0 on the #353560 frame line. Its help label is
    // wider than 620 unwrapped, so on WPF both boxes are always 620 wide; the label wraps here, so the width is set.
    private static Aero2GroupBox PortraitGroup(string header, StackPanel body) =>
        new(header, body, Brush.Parse("#B0B0B0"), Brush.Parse("#353560"), new Thickness(10))
        {
            Margin = new Thickness(0, 4, 0, 10),
            MaxWidth = 620,
            Width = 620,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

    // WPF Portraits.cs:97-104, 147-154, 179-185: SecondaryButton, padding 10,5, left aligned.
    private Button PortraitButton(string text, Thickness margin) => new()
    {
        Content = text,
        Theme = (ControlTheme)this.FindResource("SecondaryButton")!,
        Padding = new Thickness(10, 5, 10, 5),
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = margin,
    };

    // WPF Portraits.cs:63-190.
    private void BuildPortraitsSection()
    {
        var stack = new StackPanel();
        CreateSectionPanel("portraits").Child = stack;
        stack.Children.Add(CreateSectionHeader(Loc.Get("mod_portraits_title")));
        stack.Children.Add(CreateSectionDescription(Loc.Get("mod_portraits_help")));

        // ── Mode A: import an existing manifest ─────────────
        var importStack = new StackPanel();
        stack.Children.Add(_portraitImportGroup = PortraitGroup(Loc.Get("mod_portraits_import_header"), importStack));
        importStack.Children.Add(PortraitHelpLabel(Loc.Get("mod_portraits_import_help")));
        var importBtn = PortraitButton(Loc.Get("mod_portraits_import"), new Thickness(0, 6, 0, 6));
        importBtn.Click += async (_, _) =>
        {
            // WPF Portraits.cs:204-209: the manifest filter first, then any JSON, with the file name filled in.
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import avatar manifest",
                AllowMultiple = false,
                SuggestedFileName = CompanionContentResolver.AvatarManifestFileName,
                FileTypeFilter = PortraitManifestFilters,
            });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path) && ImportPortraitManifest(path) is { } problem)
                await PortraitNotice(Loc.Get("mod_portraits_import_failed"), problem);
        };
        importStack.Children.Add(importBtn);

        _portraitImportSummary = new TextBlock
        {
            Foreground = Brush.Parse("#909090"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
            IsVisible = false,
        };
        importStack.Children.Add(_portraitImportSummary);
        _portraitValidationPanel = new StackPanel();
        importStack.Children.Add(new ScrollViewer
        {
            Content = _portraitValidationPanel,
            MaxHeight = 150,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });

        // ── Mode B: simple author from PNG folders ──────────
        var authorStack = new StackPanel();
        stack.Children.Add(_portraitAuthorGroup = PortraitGroup(Loc.Get("mod_portraits_author_header"), authorStack));
        authorStack.Children.Add(PortraitHelpLabel(Loc.Get("mod_portraits_author_help")));
        var addBtn = PortraitButton(Loc.Get("mod_portraits_add_skin"), new Thickness(0, 6, 0, 6));
        addBtn.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.Get("mod_portraits_picker"), AllowMultiple = false });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path) && AddPortraitSkin(path) is { } problem)
                await PortraitNotice("Add skin", problem);
        };
        authorStack.Children.Add(addBtn);
        _portraitSkinsPanel = new StackPanel();
        authorStack.Children.Add(_portraitSkinsPanel);

        // Idle / default emotion pickers (manifest "idleEmotion" / "defaultEmotion"), WPF :162-176.
        var comboRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _portraitIdleCombo = new ComboBox { Width = 180 };
        comboRow.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 16, 0), Children = { CreateFieldLabel(Loc.Get("mod_portraits_idle")), _portraitIdleCombo } });
        _portraitDefaultCombo = new ComboBox { Width = 180 };
        comboRow.Children.Add(new StackPanel { Children = { CreateFieldLabel(Loc.Get("mod_portraits_default")), _portraitDefaultCombo } });
        authorStack.Children.Add(comboRow);

        // ── Clear (resets both modes) ────────────────────────
        var clear = PortraitButton(Loc.Get("mod_portraits_clear"), new Thickness(0));
        clear.Click += (_, _) => ClearPortraitsSection();
        stack.Children.Add(clear);
        UpdatePortraitModeUi();
    }

    // WPF :206-207 "Avatar manifest (avatar_manifest.json)|avatar_manifest.json|JSON files (*.json)|*.json".
    internal static readonly FilePickerFileType[] PortraitManifestFilters =
    {
        new("Avatar manifest (avatar_manifest.json)") { Patterns = new[] { CompanionContentResolver.AvatarManifestFileName } },
        new("JSON files (*.json)") { Patterns = new[] { "*.json" } },
    };

    // WPF CreateFieldLabel (#808080 12 px). WPF leaves the two long help lines unwrapped, so they clip at the
    // group's 620 px (WPF defect, audit e11); here they wrap.
    private static TextBlock PortraitHelpLabel(string text)
    {
        var label = CreateFieldLabel(text);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    // WPF Portraits.cs:193-199: each mode disables the other; empty enables both.
    private void UpdatePortraitModeUi()
    {
        if (_portraitImportGroup != null) _portraitImportGroup.IsEnabled = _portraitSkins.Count == 0;
        if (_portraitAuthorGroup != null) _portraitAuthorGroup.IsEnabled = _portraitManifestJson == null;
    }

    // WPF Portraits.cs:218-320: every refusal is an OK + Warning box; the status bar is untouched.
    private Task PortraitNotice(string title, string text) =>
        IsVisible ? MessageDialog.ShowAsync(this, title, text, MessageIcon.Warning) : Task.CompletedTask;

    // WPF Portraits.cs:202-233. Null when the manifest was taken, else the text WPF's box shows.
    private string? ImportPortraitManifest(string file)
    {
        try
        {
            return AcceptPortraitManifest(File.ReadAllText(file), Path.GetDirectoryName(file) ?? "")
                ? null
                : Loc.Get("mod_portraits_import_empty");
        }
        catch (Exception ex)
        {
            return Loc.GetF("mod_portraits_import_bad", ex.Message);
        }
    }

    // Shared by import and load. Keys match case-insensitively as in #5188; the typed parse gates like WPF Portraits.cs:215,553.
    private bool AcceptPortraitManifest(string json, string baseDir)
    {
        var root = JObject.Parse(json);
        if (root.GetValue("skins", StringComparison.OrdinalIgnoreCase) is not JArray { Count: > 0 }
            || root.GetValue("emotions", StringComparison.OrdinalIgnoreCase) is not JObject { HasValues: true }) return false;
        var manifest = root.ToObject<AvatarPortraitManifest>()!;
        _portraitManifestJson = json;
        _portraitBaseDir = baseDir;
        ShowPortraitValidation(manifest, baseDir);
        UpdatePortraitModeUi();
        return true;
    }

    // WPF Portraits.cs:240-294: same path math as the runtime; missing files are warnings.
    private void ShowPortraitValidation(AvatarPortraitManifest manifest, string baseDir)
    {
        if (_portraitImportSummary == null || _portraitValidationPanel == null) return;
        _portraitValidationPanel.Children.Clear();
        var found = 0;
        var warnings = new List<string>();
        foreach (var skin in manifest.Skins)
        {
            var skinDir = Path.Combine(baseDir, skin.Dir.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(skinDir)) { warnings.Add(Loc.GetF("mod_portraits_skin_missing", skin.Id, skin.Dir)); continue; }
            foreach (var (emotionName, emotion) in manifest.Emotions)
                foreach (var portrait in emotion.Portraits.Where(p => !string.IsNullOrEmpty(p.File)))
                {
                    if (File.Exists(Path.Combine(skinDir, portrait.File))) found++;
                    else warnings.Add(Loc.GetF("mod_portraits_file_missing", skin.Id, emotionName, portrait.File));
                }
        }
        var name = string.IsNullOrEmpty(manifest.Character) ? Loc.Get("mod_portraits_unnamed") : manifest.Character;
        _portraitImportSummary.Text = Loc.GetF("mod_portraits_summary", name, manifest.Skins.Count, manifest.Emotions.Count, manifest.Lines.Count, baseDir);
        _portraitImportSummary.IsVisible = true;

        // WPF :273-279 "✓ N portrait file(s) found" green 12 px, margin 0,2; :283-293 one "⚠ " line per warning,
        // orange 11 px, wrapped, margin 0,1. The two marks are Fluent icons (decision 2026-10-10).
        _portraitValidationPanel.Children.Add(PortraitValidationLine(IconKind.Checkmark, IconVariant.Regular, "#7ED87E", 12,
            Loc.GetF("mod_portraits_found", found), new Thickness(0, 2, 0, 2), wrap: false));
        foreach (var warning in warnings)
            _portraitValidationPanel.Children.Add(PortraitValidationLine(IconKind.Warning, IconVariant.Filled, "#FFB347", 11,
                warning, new Thickness(0, 1, 0, 1), wrap: true));
    }

    private static TextBlock PortraitValidationLine(IconKind mark, IconVariant variant, string colour, double size, string text, Thickness margin, bool wrap)
    {
        var brush = Brush.Parse(colour);
        var line = new TextBlock { Foreground = brush, FontSize = size, Margin = margin, Tag = text };
        if (wrap) line.TextWrapping = TextWrapping.Wrap;
        line.Inlines = new InlineCollection
        {
            new InlineUIContainer(new IconGlyph { Kind = mark, Variant = variant, Size = size, Foreground = brush }) { BaselineAlignment = BaselineAlignment.Center },
            new Run(" " + text),
        };
        return line;
    }

    // WPF Portraits.cs:297-334. Null when the skin was added, else the text WPF's "Add skin" box shows.
    private string? AddPortraitSkin(string sourceDir)
    {
        var dirName = Path.GetFileName(sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(dirName)) return Loc.Get("mod_portraits_drive_root");
        if (_portraitSkins.Any(s => string.Equals(s.DirName, dirName, StringComparison.OrdinalIgnoreCase))) return Loc.GetF("mod_portraits_duplicate", dirName);
        // WPF :317 Directory.GetFiles(dir, "*.png").OrderBy(f => f): the default (culture) order. The extension is
        // matched without case here so a Linux folder of .PNG files reads as Windows reads it.
        var pngs = Directory.GetFiles(sourceDir).Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f).Select(Path.GetFileName).OfType<string>().ToList();
        if (pngs.Count == 0) return Loc.Get("mod_portraits_no_png");

        var entry = new PortraitSkinEntry { SourceDir = sourceDir, DirName = dirName, PngFiles = pngs };
        AddPortraitSkinRow(entry);
        _portraitSkins.Add(entry);
        RefreshPortraitEmotionCombos();
        UpdatePortraitModeUi();
        return null;
    }

    // WPF Portraits.cs:337-438: id, editable title, remove at the far right, 64px thumbnails with emotion captions.
    private void AddPortraitSkinRow(PortraitSkinEntry entry)
    {
        if (_portraitSkinsPanel == null) return;
        var rowStack = new StackPanel();
        entry.Row = new Border { Child = rowStack, Background = Brush.Parse("#20203A"), BorderBrush = Brush.Parse("#353560"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6) };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var idText = new TextBlock { Text = entry.DirName, Foreground = Brush.Parse("#FF69B4"), FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        header.Children.Add(idText);

        // WPF :372-381: DarkTextBox 12 px, padding 6,3, as wide as its text up to 220.
        entry.TitleBox = new TextBox
        {
            Theme = DarkTextBoxTheme,
            Text = entry.DirName,
            FontSize = 12,
            Padding = new Thickness(6, 3, 6, 3),
            MaxWidth = 220,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        ToolTip.SetTip(entry.TitleBox, Loc.Get("mod_portraits_title_tip"));
        Grid.SetColumn(entry.TitleBox, 1);
        header.Children.Add(entry.TitleBox);

        // WPF :385-395: an unstyled "×" (stock Aero2 template), #FF6B6B 16 px, transparent, padding 6,0. The glyph is a
        // Dismiss icon (2026-10-10); WPF gives it no tooltip, so only the automation name says what it does.
        var remove = new Button
        {
            Theme = Aero2ButtonTheme,
            Content = new IconGlyph { Kind = IconKind.Dismiss, Size = 16 },
            Foreground = Brush.Parse("#FF6B6B"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 16,
            Cursor = new Cursor(StandardCursorType.Hand),
            Padding = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(remove, Loc.Get("mod_barks_remove"));
        remove.Click += (_, _) =>
        {
            _portraitSkins.Remove(entry);
            _portraitSkinsPanel?.Children.Remove(entry.Row);
            RefreshPortraitEmotionCombos();
            UpdatePortraitModeUi();
        };
        Grid.SetColumn(remove, 2);
        header.Children.Add(remove);
        rowStack.Children.Add(header);

        var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var fileName in entry.PngFiles)
        {
            var img = new Image { Height = 64, Stretch = Stretch.Uniform };
            try { using var s = File.OpenRead(Path.Combine(entry.SourceDir, fileName)); img.Source = Bitmap.DecodeToWidth(s, 64); }
            catch (Exception ex) { Serilog.Log.Debug("[ModCreator] portrait thumbnail skipped: {Error}", ex.GetType().Name); } // swallow: caption only
            var caption = new TextBlock { Text = PortraitEmotionFromFile(fileName), Foreground = Brush.Parse("#909090"), FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
            ToolTip.SetTip(caption, fileName);
            wrap.Children.Add(new StackPanel { Width = 72, Margin = new Thickness(2), Children = { img, caption } });
        }
        rowStack.Children.Add(wrap);
        _portraitSkinsPanel.Children.Add(entry.Row);
    }

    // WPF Portraits.cs:441-462 (OrderBy with the default comparer, as WPF).
    private void RefreshPortraitEmotionCombos()
    {
        if (_portraitIdleCombo == null || _portraitDefaultCombo == null) return;
        var emotions = _portraitSkins.SelectMany(s => s.PngFiles).Select(PortraitEmotionFromFile).Distinct().OrderBy(e => e).ToList();
        foreach (var combo in new[] { _portraitIdleCombo, _portraitDefaultCombo })
        {
            var previous = combo.SelectedItem as string;
            combo.ItemsSource = emotions;
            if (previous != null && emotions.Contains(previous)) combo.SelectedItem = previous;
            else if (emotions.Contains("neutral")) combo.SelectedItem = "neutral";
            else if (emotions.Count > 0) combo.SelectedIndex = 0;
        }
    }

    // WPF Portraits.cs:466-505.
    private AvatarPortraitManifest BuildAuthoredPortraitManifest()
    {
        var modName = GetTextBoxValue(_txtModName);
        var manifest = new AvatarPortraitManifest
        {
            Character = string.IsNullOrEmpty(modName) ? "custom" : modName,
            Version = "1",
            Director = new AvatarDirector { CrossfadeFrames = 4, RotatePerEmotion = true, IdleReturnMs = 4000 },
        };
        foreach (var entry in _portraitSkins)
        {
            var title = (entry.TitleBox.Text ?? "").Trim();
            manifest.Skins.Add(new AvatarSkin { Id = entry.DirName, Dir = "portraits/" + entry.DirName, Title = title.Length == 0 ? entry.DirName : title });
            foreach (var fileName in entry.PngFiles)
                manifest.Emotions.TryAdd(PortraitEmotionFromFile(fileName), new AvatarEmotion { Portraits = { new AvatarPortrait { File = fileName } } });
        }
        var fallback = manifest.Emotions.ContainsKey("neutral") ? "neutral" : manifest.Emotions.Keys.FirstOrDefault() ?? "neutral";
        manifest.IdleEmotion = _portraitIdleCombo?.SelectedItem as string ?? fallback;
        manifest.DefaultEmotion = _portraitDefaultCombo?.SelectedItem as string ?? fallback;
        return manifest;
    }

    // WPF Portraits.cs:508-543. Import mode writes the source JSON unchanged (#5188) so fields
    // the editor cannot represent survive; skin folders outside the manifest folder are skipped.
    private void WritePortraitsTo(string resourcesDir)
    {
        if (_portraitManifestJson == null && _portraitSkins.Count == 0) return;
        var target = Path.Combine(resourcesDir, "sounds", "companion_audio");
        Directory.CreateDirectory(target);
        var manifestPath = Path.Combine(target, CompanionContentResolver.AvatarManifestFileName);
        if (_portraitManifestJson == null || _portraitBaseDir == null)
        {
            File.WriteAllText(manifestPath, JsonConvert.SerializeObject(BuildAuthoredPortraitManifest(), Formatting.Indented));
            foreach (var entry in _portraitSkins.Where(e => Directory.Exists(e.SourceDir)))
                CopyPortraitDirectory(entry.SourceDir, Path.Combine(target, "portraits", entry.DirName));
            return;
        }
        File.WriteAllText(manifestPath, _portraitManifestJson);
        foreach (var skin in (JArray)JObject.Parse(_portraitManifestJson).GetValue("skins", StringComparison.OrdinalIgnoreCase)!)
        {
            var relative = (string?)(skin as JObject)?.GetValue("dir", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) continue;
            var source = Path.GetFullPath(Path.Combine(_portraitBaseDir, relative));
            var destination = Path.GetFullPath(Path.Combine(target, relative));
            if (!IsPortraitPathWithin(source, _portraitBaseDir) || !IsPortraitPathWithin(destination, target)) continue;
            if (Directory.Exists(source)) CopyPortraitDirectory(source, destination);
        }
    }

    // WPF Portraits.cs:545-568: a loaded mod's manifest round-trips through import mode.
    private void LoadPortraitsFrom(string resourcesDir)
    {
        ClearPortraitsSection();
        var dir = Path.Combine(resourcesDir, "sounds", "companion_audio");
        var path = Path.Combine(dir, CompanionContentResolver.AvatarManifestFileName);
        if (!File.Exists(path)) return;
        try { AcceptPortraitManifest(File.ReadAllText(path), dir); }
        // WPF 7.4.1 ModCreatorWindow.Portraits.cs:564 catches every failure here, so an
        // unreadable or malformed manifest skips the portraits and never fails the mod load.
        catch (Exception ex) { Serilog.Log.Warning("[ModCreator] portrait manifest load failed: {Error}", ex.GetType().Name); }
    }

    private static bool IsPortraitPathWithin(string path, string baseDir)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));
        return path.Equals(root, StringComparison.Ordinal)
            || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // WPF Portraits.cs:570-587.
    private void ClearPortraitsSection()
    {
        _portraitManifestJson = null;
        _portraitBaseDir = null;
        _portraitSkins.Clear();
        if (_portraitImportSummary != null) { _portraitImportSummary.Text = ""; _portraitImportSummary.IsVisible = false; }
        _portraitValidationPanel?.Children.Clear();
        _portraitSkinsPanel?.Children.Clear();
        if (_portraitIdleCombo != null) _portraitIdleCombo.ItemsSource = null;
        if (_portraitDefaultCombo != null) _portraitDefaultCombo.ItemsSource = null;
        UpdatePortraitModeUi();
    }

    private static void CopyPortraitDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(source))
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0) CopyPortraitDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
