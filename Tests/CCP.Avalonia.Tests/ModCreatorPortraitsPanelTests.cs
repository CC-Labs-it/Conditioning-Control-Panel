using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF ModCreatorWindow.Portraits.cs:63-587 ported to CCP.Avalonia/Views/Windows/ModCreatorWindow.Portraits.cs.
public sealed class ModCreatorPortraitsPanelTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Run(Action<ModCreatorWindow, string> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("fonts:Inter#Inter"), FontStyle.Normal, FontWeight.Bold), out _))
            FontManager.Current.AddFontCollection(new global::Avalonia.Fonts.Inter.InterFontCollection());
        var previous = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var dir = Path.Combine(Path.GetTempPath(), "ccp-portraits-panel-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var window = new ModCreatorWindow();
        try { body(window, dir); }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); LocalizationManager.Instance.SetLanguage(previous); Directory.Delete(dir, true); }
    });

    private static object? Call(ModCreatorWindow w, string name, params object[] args) => typeof(ModCreatorWindow).GetMethod(name, Flags)!.Invoke(w, args);
    private static T Get<T>(ModCreatorWindow w, string name) => (T)typeof(ModCreatorWindow).GetField(name, Flags)!.GetValue(w)!;
    // A validation line is icon + Run inlines (lane z24); read its runs when it has no plain Text.
    private static string Texts(Control root) => string.Join("\n", root.GetLogicalDescendants().OfType<TextBlock>()
        .Select(t => t.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : t.Text));
    private static void Click(ModCreatorWindow w, string key) => w.GetLogicalDescendants().OfType<Button>()
        .First(b => Equals(b.Content, Loc.Get(key))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static string Skin(string root, string name, params string[] pngs)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        foreach (var p in pngs) File.WriteAllBytes(Path.Combine(dir, p), Convert.FromBase64String(Png));
        return dir;
    }

    [Fact]
    public void ImportRejectsEmptyManifestAndShowsSummaryFoundCountAndWarnings() => Run((w, root) =>
    {
        var empty = Path.Combine(root, "empty.json");
        File.WriteAllText(empty, "{\"skins\":[],\"emotions\":{}}");
        // WPF Portraits.cs:218-232: the refusal is a box (its text returned here), never a status bar line.
        Assert.Equal(Loc.Get("mod_portraits_import_empty"), Call(w, "ImportPortraitManifest", empty));
        Assert.Null(Get<object?>(w, "_portraitManifestJson"));
        File.WriteAllText(empty, "{");
        Assert.StartsWith(Loc.GetF("mod_portraits_import_bad", "").TrimEnd(), (string)Call(w, "ImportPortraitManifest", empty)!);

        Skin(root, "base", "happy.png");
        var file = Path.Combine(root, "avatar_manifest.json");
        File.WriteAllText(file, "{\"character\":\"Rin\",\"skins\":[{\"id\":\"base\",\"dir\":\"base\"},{\"id\":\"gone\",\"dir\":\"gone\"}],\"emotions\":{\"happy\":{\"portraits\":[{\"file\":\"happy.png\"},{\"file\":\"lost.png\"}]}},\"lines\":{\"a\":{\"emotion\":\"happy\"}},\"extra\":1}");
        Assert.Null(Call(w, "ImportPortraitManifest", file));
        var summary = Get<TextBlock>(w, "_portraitImportSummary");
        Assert.True(summary.IsVisible);
        Assert.Equal(Loc.GetF("mod_portraits_summary", "Rin", 2, 1, 1, root), summary.Text);
        var validation = Texts(Get<StackPanel>(w, "_portraitValidationPanel"));
        Assert.Contains(Loc.GetF("mod_portraits_found", 1), validation);
        Assert.Contains(Loc.GetF("mod_portraits_file_missing", "base", "happy", "lost.png"), validation);
        Assert.Contains(Loc.GetF("mod_portraits_skin_missing", "gone", "gone"), validation);
        Assert.False(Get<Control>(w, "_portraitAuthorGroup").IsEnabled);
        Assert.True(Get<Control>(w, "_portraitImportGroup").IsEnabled);
        // Import mode exports the source JSON unchanged, so fields the editor cannot show survive.
        var output = Path.Combine(root, "out");
        Call(w, "WritePortraitsTo", output);
        Assert.Equal(File.ReadAllText(file), File.ReadAllText(Path.Combine(output, "sounds", "companion_audio", "avatar_manifest.json")));
        Assert.True(File.Exists(Path.Combine(output, "sounds", "companion_audio", "base", "happy.png")));

        Click(w, "mod_portraits_clear");
        Assert.False(summary.IsVisible);
        Assert.Empty(Get<StackPanel>(w, "_portraitValidationPanel").Children);
        Assert.True(Get<Control>(w, "_portraitAuthorGroup").IsEnabled);
    });

    [Fact]
    public void SimpleAuthorChecksFoldersShowsThumbnailsAndExportsGeneratedManifest() => Run((w, root) =>
    {
        Assert.Equal(Loc.Get("mod_portraits_drive_root"), Call(w, "AddPortraitSkin", Path.GetPathRoot(root)!));
        Assert.Equal(Loc.Get("mod_portraits_no_png"), Call(w, "AddPortraitSkin", Skin(root, "nopng")));
        var a = Skin(root, "outfit", "neutral.png", "Happy.png");
        Assert.Null(Call(w, "AddPortraitSkin", a));
        Assert.Equal(Loc.GetF("mod_portraits_duplicate", "OUTFIT"), Call(w, "AddPortraitSkin", Skin(Path.Combine(root, "x"), "OUTFIT", "neutral.png")));
        Assert.Null(Call(w, "AddPortraitSkin", Skin(root, "beach", "sad.png")));

        var skins = Get<StackPanel>(w, "_portraitSkinsPanel");
        Assert.Equal(2, skins.Children.Count);
        var first = (Control)skins.Children[0];
        Assert.All(first.GetLogicalDescendants().OfType<Image>(), i => { Assert.Equal(64, i.Height); Assert.NotNull(i.Source); });
        Assert.Contains("happy", Texts(first));
        Assert.False(Get<Control>(w, "_portraitImportGroup").IsEnabled);
        var idle = Get<ComboBox>(w, "_portraitIdleCombo");
        Assert.Equal(new[] { "happy", "neutral", "sad" }, idle.ItemsSource!.Cast<string>());
        Assert.Equal("neutral", idle.SelectedItem);
        Assert.Equal("neutral", Get<ComboBox>(w, "_portraitDefaultCombo").SelectedItem);
        idle.SelectedItem = "sad";
        first.GetLogicalDescendants().OfType<TextBox>().First().Text = "Main look";

        var second = (Control)skins.Children[1];
        second.GetLogicalDescendants().OfType<Button>().First(b => Equals(global::Avalonia.Automation.AutomationProperties.GetName(b), Loc.Get("mod_barks_remove"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(skins.Children);
        Assert.Equal(new[] { "happy", "neutral" }, idle.ItemsSource!.Cast<string>());

        var output = Path.Combine(root, "out");
        Call(w, "WritePortraitsTo", output);
        var companion = Path.Combine(output, "sounds", "companion_audio");
        var json = JObject.Parse(File.ReadAllText(Path.Combine(companion, "avatar_manifest.json")));
        Assert.Equal("Main look", (string?)json["skins"]![0]!["title"]);
        Assert.Equal("portraits/outfit", (string?)json["skins"]![0]!["dir"]);
        Assert.Equal("Happy.png", (string?)json["emotions"]!["happy"]!["portraits"]![0]!["file"]);
        Assert.Equal("neutral", (string?)json["idleEmotion"]);
        Assert.True(File.Exists(Path.Combine(companion, "portraits", "outfit", "neutral.png")));

        Call(w, "ClearSideFileState");
        Assert.Empty(skins.Children);
        Assert.True(Get<Control>(w, "_portraitImportGroup").IsEnabled);
        Call(w, "LoadSideFilesFrom", output);
        Assert.True(Get<TextBlock>(w, "_portraitImportSummary").IsVisible);
        Assert.Contains(Loc.GetF("mod_portraits_found", 2), Texts(Get<StackPanel>(w, "_portraitValidationPanel")));
        Assert.False(Get<Control>(w, "_portraitAuthorGroup").IsEnabled);
    });

    [Fact]
    public void SidebarOpensThePortraitsPanelNotTheDeferredNote() => Run((w, _) =>
    {
        var panel = Get<System.Collections.Generic.Dictionary<string, Border>>(w, "_sectionPanels")["portraits"];
        var text = Texts(panel);
        Assert.Contains(Loc.Get("mod_portraits_import_header"), text);
        Assert.Contains(Loc.Get("mod_portraits_author_header"), text);
        Assert.DoesNotContain("later layer", text);
    });
}
