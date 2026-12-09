using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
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
    private Border? _portraitImportGroup, _portraitAuthorGroup;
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

    private Border PortraitGroup(string headerKey, string helpKey, StackPanel body)
    {
        body.Children.Insert(0, CreateSubHeader(Loc.Get(headerKey)));
        body.Children.Insert(1, CreateFieldLabel(Loc.Get(helpKey)));
        ((TextBlock)body.Children[1]).TextWrapping = TextWrapping.Wrap;
        return new Border { Child = body, BorderBrush = Brush.Parse("#353560"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10), Margin = new Thickness(0, 4, 0, 10), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
    }

    // WPF Portraits.cs:63-190.
    private void BuildPortraitsSection()
    {
        var stack = new StackPanel();
        CreateSectionPanel("portraits").Child = stack;
        stack.Children.Add(CreateSectionHeader(Loc.Get("mod_portraits_title")));
        stack.Children.Add(CreateSectionDescription(Loc.Get("mod_portraits_help")));

        var importStack = new StackPanel();
        var importBtn = new Button { Content = Loc.Get("mod_portraits_import"), Margin = new Thickness(0, 6) };
        importBtn.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Get("mod_portraits_import"),
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } },
            });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) ImportPortraitManifest(path);
        };
        importStack.Children.Add(importBtn);
        _portraitImportSummary = new TextBlock { Foreground = Brush.Parse("#909090"), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        importStack.Children.Add(_portraitImportSummary);
        _portraitValidationPanel = new StackPanel();
        importStack.Children.Add(new ScrollViewer { Content = _portraitValidationPanel, MaxHeight = 150 });
        stack.Children.Add(_portraitImportGroup = PortraitGroup("mod_portraits_import_header", "mod_portraits_import_help", importStack));

        var authorStack = new StackPanel();
        var addBtn = new Button { Content = Loc.Get("mod_portraits_add_skin"), Margin = new Thickness(0, 6) };
        addBtn.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.Get("mod_portraits_picker"), AllowMultiple = false });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) AddPortraitSkin(path);
        };
        authorStack.Children.Add(addBtn);
        _portraitSkinsPanel = new StackPanel();
        authorStack.Children.Add(_portraitSkinsPanel);
        var combos = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (key, isIdle) in new[] { ("mod_portraits_idle", true), ("mod_portraits_default", false) })
        {
            var combo = new ComboBox { Width = 180 };
            if (isIdle) _portraitIdleCombo = combo; else _portraitDefaultCombo = combo;
            combos.Children.Add(new StackPanel { Children = { CreateFieldLabel(Loc.Get(key)), combo } });
        }
        authorStack.Children.Add(combos);
        stack.Children.Add(_portraitAuthorGroup = PortraitGroup("mod_portraits_author_header", "mod_portraits_author_help", authorStack));

        var clear = new Button { Content = Loc.Get("mod_portraits_clear") };
        clear.Click += (_, _) => ClearPortraitsSection();
        stack.Children.Add(clear);
        UpdatePortraitModeUi();
    }

    // WPF Portraits.cs:193-199: each mode disables the other; empty enables both.
    private void UpdatePortraitModeUi()
    {
        if (_portraitImportGroup != null) _portraitImportGroup.IsEnabled = _portraitSkins.Count == 0;
        if (_portraitAuthorGroup != null) _portraitAuthorGroup.IsEnabled = _portraitManifestJson == null;
    }

    private void PortraitNotice(string titleKey, string text)
    {
        _txtStatus.Text = text;
        if (IsVisible) _ = MessageDialog.ShowAsync(this, Loc.Get(titleKey), text, MessageIcon.Warning);   // WPF ModCreatorWindow.Portraits.cs:218-320, all OK + Warning
    }

    // WPF Portraits.cs:202-233.
    private bool ImportPortraitManifest(string file)
    {
        try
        {
            if (AcceptPortraitManifest(File.ReadAllText(file), Path.GetDirectoryName(file) ?? "")) return true;
            PortraitNotice("mod_portraits_import_failed", Loc.Get("mod_portraits_import_empty"));
            return false;
        }
        catch (Exception ex)
        {
            PortraitNotice("mod_portraits_import_failed", Loc.GetF("mod_portraits_import_bad", ex.Message));
            return false;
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
        _portraitValidationPanel.Children.Add(new TextBlock { Text = Loc.GetF("mod_portraits_found", found), Foreground = Brush.Parse("#7ED87E"), FontSize = 12 });
        foreach (var warning in warnings)
            _portraitValidationPanel.Children.Add(new TextBlock { Text = warning, Foreground = Brush.Parse("#FFB347"), FontSize = 11, TextWrapping = TextWrapping.Wrap });
    }

    // WPF Portraits.cs:297-334.
    private bool AddPortraitSkin(string sourceDir)
    {
        var dirName = Path.GetFileName(sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string? problem = null;
        List<string> pngs = new();
        if (string.IsNullOrEmpty(dirName)) problem = Loc.Get("mod_portraits_drive_root");
        else if (_portraitSkins.Any(s => string.Equals(s.DirName, dirName, StringComparison.OrdinalIgnoreCase))) problem = Loc.GetF("mod_portraits_duplicate", dirName);
        else if ((pngs = Directory.GetFiles(sourceDir).Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName).OfType<string>().OrderBy(f => f, StringComparer.Ordinal).ToList()).Count == 0)
            problem = Loc.Get("mod_portraits_no_png");
        if (problem != null) { PortraitNotice("mod_portraits_add_skin", problem); return false; }

        var entry = new PortraitSkinEntry { SourceDir = sourceDir, DirName = dirName, PngFiles = pngs };
        AddPortraitSkinRow(entry);
        _portraitSkins.Add(entry);
        RefreshPortraitEmotionCombos();
        UpdatePortraitModeUi();
        return true;
    }

    // WPF Portraits.cs:337-438: id, editable title, remove, 64px thumbnails with emotion captions.
    private void AddPortraitSkinRow(PortraitSkinEntry entry)
    {
        if (_portraitSkinsPanel == null) return;
        var rowStack = new StackPanel();
        entry.Row = new Border { Child = rowStack, Background = Brush.Parse("#20203A"), BorderBrush = Brush.Parse("#353560"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(new TextBlock { Text = entry.DirName, Foreground = Brush.Parse("#FF69B4"), FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        entry.TitleBox = CreateDarkTextBox();
        entry.TitleBox.Text = entry.DirName;
        entry.TitleBox.Width = 220;
        ToolTip.SetTip(entry.TitleBox, Loc.Get("mod_portraits_title_tip"));
        header.Children.Add(entry.TitleBox);
        var remove = new Button { Content = Loc.Get("mod_barks_remove") };
        remove.Click += (_, _) =>
        {
            _portraitSkins.Remove(entry);
            _portraitSkinsPanel?.Children.Remove(entry.Row);
            RefreshPortraitEmotionCombos();
            UpdatePortraitModeUi();
        };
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

    // WPF Portraits.cs:441-462.
    private void RefreshPortraitEmotionCombos()
    {
        if (_portraitIdleCombo == null || _portraitDefaultCombo == null) return;
        var emotions = _portraitSkins.SelectMany(s => s.PngFiles).Select(PortraitEmotionFromFile).Distinct().OrderBy(e => e, StringComparer.Ordinal).ToList();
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
