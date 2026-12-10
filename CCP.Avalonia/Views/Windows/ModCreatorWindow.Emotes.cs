using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Mods;
using ConditioningControlPanel.Avalonia.Views.Dialogs;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class ModCreatorWindow
{
    // WPF ModCreatorWindow.Emotes.cs:55-264, 487-570. The validation itself is Core EmoteSetValidation
    // (WPF :265-469); this file is WPF's UI layer: the section, the rows and the issue lines.
    private readonly List<EmoteRow> _emoteRows = new();
    private StackPanel? _emoteRowsPanel;
    private bool _revertingEmoteSet;
    private sealed class EmoteRow
    {
        public Border Frame = new();
        public ComboBox Set = new();
        public TextBlock Folder = new(), Stats = new(), Issues = new();
        public string? Path;
        public bool Valid;
        public int Previous;
    }

    // WPF Emotes.cs:55-97.
    private void BuildEmotesSection()
    {
        var stack = new StackPanel();
        CreateSectionPanel("emotes").Child = stack;
        stack.Children.Add(CreateSectionHeader(Loc.Get("mod_emote_title")));
        stack.Children.Add(CreateSectionDescription(Loc.Get("mod_emote_help")));
        _emoteRowsPanel = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(_emoteRowsPanel);
        var add = new Button
        {
            Content = Loc.Get("mod_emote_add"),
            Theme = (ControlTheme)this.FindResource("SecondaryButton")!,
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        add.Click += async (_, _) =>
        {
            var number = Enumerable.Range(1, 7).FirstOrDefault(n => _emoteRows.All(r => r.Set.SelectedIndex + 1 != n));
            if (number == 0) await EmoteNotice(Loc.Get("mod_emote_all_used"));
            else AddEmoteRow(number, null);
        };
        stack.Children.Add(add);
    }

    // WPF Emotes.cs:89-91, 235-237: an OK + Warning box captioned "Animated Emotes"; the status bar is untouched.
    private Task EmoteNotice(string text) =>
        IsVisible ? MessageDialog.ShowAsync(this, Loc.Get("mod_emote_title"), text, MessageIcon.Warning) : Task.CompletedTask;

    // WPF Emotes.cs:110-225.
    private void AddEmoteRow(int number, string? folder)
    {
        if (_emoteRowsPanel == null) return;
        var row = new EmoteRow { Previous = number };
        var body = new StackPanel();
        row.Frame = new Border { Child = body, Background = Brush.Parse("#252542"), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8), Margin = new Thickness(0, 0, 0, 6) };

        // Top line: [Set N combo] [Import folder…] [folder name, the star column] [remove].
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        row.Set.ItemsSource = Enumerable.Range(1, 7).Select(n => Loc.GetF("mod_emote_set", n)).ToArray();
        row.Set.SelectedIndex = number - 1;
        row.Set.Width = 70;
        row.Set.VerticalAlignment = VerticalAlignment.Center;
        row.Set.Margin = new Thickness(0, 0, 8, 0);
        ToolTip.SetTip(row.Set, "Which avatar set number this emote set animates (matches the Avatars section sets).");
        row.Set.SelectionChanged += async (_, _) =>
        {
            if (_revertingEmoteSet) return;
            var selected = row.Set.SelectedIndex + 1;
            if (_emoteRows.Any(r => r != row && r.Set.SelectedIndex + 1 == selected))
            {
                // WPF Emotes.cs:233-241: the box first, then the pick goes back.
                await EmoteNotice(Loc.GetF("mod_emote_taken", selected));
                _revertingEmoteSet = true;
                row.Set.SelectedIndex = row.Previous - 1;
                _revertingEmoteSet = false;
            }
            else row.Previous = selected;
        };
        Grid.SetColumn(row.Set, 0);
        top.Children.Add(row.Set);

        var import = new Button
        {
            Content = Loc.Get("mod_emote_import"),
            Theme = (ControlTheme)this.FindResource("SecondaryButton")!,
            Padding = new Thickness(10, 3, 10, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        import.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.Get("mod_emote_picker"), AllowMultiple = false });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) SetEmoteFolder(row, path);
        };
        Grid.SetColumn(import, 1);
        top.Children.Add(import);

        row.Folder.Text = Loc.Get("mod_emote_empty");
        row.Folder.Foreground = Brush.Parse("#909090");
        row.Folder.FontSize = 12;
        row.Folder.VerticalAlignment = VerticalAlignment.Center;
        row.Folder.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(row.Folder, 2);
        top.Children.Add(row.Folder);

        // WPF Emotes.cs:173-186: an unstyled 24x24 "✕" (stock Aero2 template), the glyph a Dismiss icon (2026-10-10).
        const string removeTip = "Remove this emote set";
        var remove = new Button
        {
            Theme = Aero2ButtonTheme,
            Content = new IconGlyph { Kind = IconKind.Dismiss, Size = 10 },
            Width = 24, Height = 24,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(255, 100, 100)),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 10,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(remove, removeTip);
        AutomationProperties.SetName(remove, removeTip);
        remove.Click += (_, _) => { _emoteRowsPanel?.Children.Remove(row.Frame); _emoteRows.Remove(row); };
        Grid.SetColumn(remove, 3);
        top.Children.Add(remove);
        body.Children.Add(top);

        // Stats line (WPF :198-205), hidden until a folder is set.
        row.Stats.Foreground = Brush.Parse("#606080");
        row.Stats.FontSize = 11;
        row.Stats.Margin = new Thickness(0, 5, 0, 0);
        row.Stats.IsVisible = false;
        body.Children.Add(row.Stats);

        // Issue lines (WPF :208-215): red errors, orange warnings.
        row.Issues.FontSize = 11;
        row.Issues.TextWrapping = TextWrapping.Wrap;
        row.Issues.Margin = new Thickness(0, 4, 0, 0);
        row.Issues.IsVisible = false;
        body.Children.Add(row.Issues);

        _emoteRows.Add(row);
        _emoteRowsPanel.Children.Add(row.Frame);
        if (!string.IsNullOrEmpty(folder)) SetEmoteFolder(row, folder);
    }

    // WPF Emotes.cs:265-380 ValidateEmoteRow.
    private void SetEmoteFolder(EmoteRow row, string? folder)
    {
        row.Path = folder;
        var validation = EmoteSetValidation.Inspect(folder);
        row.Valid = validation.IsValid && !string.IsNullOrEmpty(folder);
        row.Folder.Text = string.IsNullOrEmpty(folder)
            ? Loc.Get("mod_emote_empty")
            : System.IO.Path.GetFileName(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        ToolTip.SetTip(row.Folder, folder);
        row.Stats.Text = Loc.GetF("mod_emote_stats", validation.GifCount, FormatEmoteSize(validation.TotalBytes));
        row.Stats.IsVisible = !string.IsNullOrEmpty(folder);

        // WPF :354-379: one line per issue, "✗ " errors in red then "⚠ " warnings in orange (the marks are
        // icons, 2026-10-10), and a SemiBold red closing line when the set has errors.
        var red = new SolidColorBrush(Color.FromRgb(255, 100, 100));
        var orange = new SolidColorBrush(Color.FromRgb(255, 165, 0));
        var inlines = new InlineCollection();
        void Line(IconKind kind, IconVariant variant, IBrush brush, string text)
        {
            if (inlines.Count > 0) inlines.Add(new LineBreak());
            inlines.Add(new InlineUIContainer(new IconGlyph { Kind = kind, Variant = variant, Size = 11, Foreground = brush }) { BaselineAlignment = BaselineAlignment.Center });
            inlines.Add(new Run(" " + text) { Foreground = brush });
        }
        foreach (var e in validation.Errors) Line(IconKind.Dismiss, IconVariant.Regular, red, Loc.GetF(e.Key, e.Arg ?? ""));
        foreach (var w in validation.Warnings) Line(IconKind.Warning, IconVariant.Filled, orange, Loc.GetF(w.Key, w.Arg ?? ""));
        var any = inlines.Count > 0;
        if (validation.Errors.Count > 0)
        {
            inlines.Add(new LineBreak());
            inlines.Add(new Run(Loc.Get("mod_emote_invalid")) { Foreground = red, FontWeight = FontWeight.SemiBold });
        }
        row.Issues.Inlines = inlines;
        row.Issues.IsVisible = any;
    }

    // WPF ModCreatorWindow.Emotes.cs:471-477 (one copy, in Core).
    private static string FormatEmoteSize(long bytes) => EmoteSetValidation.FormatSize(bytes);

    private bool WriteEmotesTo(string resourcesDir)
    {
        var complete = true;
        foreach (var row in _emoteRows.Where(r => r.Valid && r.Path != null))
        {
            var dest = System.IO.Path.Combine(resourcesDir, "emotes", $"set{row.Set.SelectedIndex + 1}");
            try
            {
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                CopyEmoteFolder(row.Path!, dest);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Could not copy emote set {Folder}", row.Path);
                complete = false;
            }
        }
        return complete;
    }

    private static void CopyEmoteFolder(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(src))
        {
            var name = System.IO.Path.GetFileName(file);
            if (name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) || name.Equals("emotes.json", StringComparison.OrdinalIgnoreCase) || name.Equals("clip_timing.json", StringComparison.OrdinalIgnoreCase))
                File.Copy(file, System.IO.Path.Combine(dest, name), true);
        }
        foreach (var dir in Directory.EnumerateDirectories(src)) CopyEmoteFolder(dir, System.IO.Path.Combine(dest, System.IO.Path.GetFileName(dir)));
        if (!Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest);
    }

    private void LoadEmotesFrom(string resourcesDir)
    {
        ClearEmotesSection();
        var root = System.IO.Path.Combine(resourcesDir, "emotes");
        if (!Directory.Exists(root)) return;
        try
        {
            var sets = Directory.EnumerateDirectories(root, "set*").Select(d => (Dir: d, Name: System.IO.Path.GetFileName(d)))
                .Select(x => (x.Dir, Num: int.TryParse(x.Name.AsSpan(3), out var n) ? n : 0))
                .Where(x => x.Num >= 1 && x.Num <= 7 && File.Exists(System.IO.Path.Combine(x.Dir, "emotes.json")))
                .OrderBy(x => x.Num).ToList();
            foreach (var set in sets) AddEmoteRow(set.Num, set.Dir);
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Could not scan emote sets {Folder}", root); }
    }

    private void ClearEmotesSection()
    {
        _emoteRows.Clear();
        _emoteRowsPanel?.Children.Clear();
    }
}
