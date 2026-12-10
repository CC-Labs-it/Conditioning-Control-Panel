using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane y48 placeholder sweep. WPF draws every hint as an opaque TextBlock (or text in the box) in the
/// brush its page names, hovered, focused or idle; Fluent's TextBox template draws PART_Placeholder at
/// 0.5 set on the part and swaps its colour on hover and focus. Controls.PlaceholderLook draws the part
/// at full strength in the box's PlaceholderForeground; each box names WPF's brush.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class PlaceholderLookTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static TextBlock Part(TextBox box) =>
        box.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");

    private static Color Drawn(TextBlock part) => ((ISolidColorBrush)part.Foreground!).Color;

    private static Color Resource(Control scope, string key)
    {
        Assert.True(scope.TryFindResource(key, scope.ActualThemeVariant, out var brush));
        return ((ISolidColorBrush)brush!).Color;
    }

    private static void Settle(Window w)
    {
        for (var i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    [Fact]
    public void APlaceholderIsFullStrengthInItsOwnBrushHoveredFocusedOrIdle() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var box = new TextBox { PlaceholderText = "hint", PlaceholderForeground = new SolidColorBrush(Color.Parse("#6C6590")) };
        var other = new TextBox();
        var host = new Window { Width = 400, Height = 200, Content = new StackPanel { Children = { box, other } } };
        try
        {
            host.Show();
            Settle(host);
            var part = Part(box);
            Assert.Equal(1d, part.Opacity);
            Assert.Equal(Color.Parse("#6C6590"), Drawn(part));
            ((IPseudoClasses)box.Classes).Set(":pointerover", true);
            Settle(host);
            Assert.Equal(1d, part.Opacity);
            Assert.Equal(Color.Parse("#6C6590"), Drawn(part));
            ((IPseudoClasses)box.Classes).Set(":pointerover", false);
            box.Focus();
            Settle(host);
            Assert.True(box.IsFocused);
            Assert.True(part.IsVisible);   // WPF overlays stay up while the box is focused and empty
            Assert.Equal(1d, part.Opacity);
            Assert.Equal(Color.Parse("#6C6590"), Drawn(part));
            box.PlaceholderForeground = new SolidColorBrush(Colors.Red);   // the box's brush stays the source
            Settle(host);
            Assert.Equal(Colors.Red, Drawn(part));
        }
        finally { host.Close(); }
    });

    /// <summary>The page boxes, each in its WPF twin's brush and at its x from the box's left edge:
    /// DeeperTabView.xaml:679-682 TextMutedBrush at Margin 12; DiscordTabView.xaml:1124 #6C6590 at the
    /// VisualBrush TextBlock's Margin 2; PresetsTabView.xaml:933-936 TextDimBrush at Margin 10;
    /// LeaderboardTabView.xaml:811-826 TextDimBrush at 0 (no margin, the box has no padding). The typed
    /// text keeps this head's x (21, 4, 15, 0): only the hint moves.</summary>
    [Fact]
    public void PageSearchBoxesDrawWpfsHintBrushAtWpfsX() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        LocalizationManager.Instance.SetLanguage("en");
        var oldOffline = global::ConditioningControlPanel.CoreSettings.Current.OfflineMode;
        global::ConditioningControlPanel.CoreSettings.Current.OfflineMode = true;
        try
        {
            foreach (var (view, name, expected, hintX, textX, still) in new (Func<Control> view, string name, Func<Control, Color> expected, double hintX, double textX, string still)[]
            {
                (() => new DeeperTabView(), "TxtDeeperSearch", c => Resource(c, "TextMutedBrush"), 12, 21, "Deeper-search-placeholder.png"),
                (() => new DiscordTabView(), "TxtProfileSearch", _ => Color.Parse("#6C6590"), 2, 4, "Profile-search-placeholder.png"),
                (() => new PresetsTabView(), "TxtRackSearch", c => Resource(c, "TextDimBrush"), 10, 15, "Presets-rack-search-placeholder.png"),
                (() => new LeaderboardTabView(), "TxtLeaderboardSearch", c => Resource(c, "TextDimBrush"), 0, 0, "Leaderboard-search-placeholder-y48.png"),
            })
            {
                var tab = view();
                var host = new Window { Width = 1100, Height = 820, Content = tab };
                try
                {
                    host.Show();
                    Settle(host);
                    var box = tab.FindControl<TextBox>(name)!;
                    box.ApplyTemplate();
                    Settle(host);
                    var hint = global::ConditioningControlPanel.Avalonia.Controls.PlaceholderLook.DrawnHint(box)!;
                    Assert.Equal(1d, hint.Opacity);
                    Assert.True(hint.IsVisible);
                    Assert.Equal(Loc.Get(KeyOf(box)), hint.Text);
                    Assert.Equal(expected(tab), Drawn(hint));
                    Assert.Equal(hintX, hint.TranslatePoint(new Point(0, 0), box)!.Value.X, 3);
                    var typed = box.GetVisualDescendants().OfType<global::Avalonia.Controls.Presenters.TextPresenter>().Single();
                    Assert.Equal(textX, typed.TranslatePoint(new Point(0, 0), box)!.Value.X, 3);
                    // Same line as the typed text.
                    Assert.Equal(typed.TranslatePoint(new Point(0, 0), box)!.Value.Y, hint.TranslatePoint(new Point(0, 0), box)!.Value.Y, 3);
                    Save(host, still);
                }
                finally { host.Close(); }
            }
        }
        finally { global::ConditioningControlPanel.CoreSettings.Current.OfflineMode = oldOffline; }
    });

    private static string KeyOf(TextBox box) => box.Name switch
    {
        "TxtDeeperSearch" => "deeper_hub_search_placeholder",
        "TxtProfileSearch" => "label_search_by_display_name",
        "TxtRackSearch" => "rack_search_watermark",
        _ => "lb_search_placeholder",
    };

    /// <summary>WPF lays the Showcase's empty-pin row out wider than its card below about 1190 px of content
    /// and its layout clip cuts it at the card's inner edge (DiscordTabView.xaml:1005-1030); the row clips
    /// to its own bounds here, so the hint never runs on under the Community card.</summary>
    [Fact]
    public void ShowcaseHintIsCutAtTheCardsInnerEdge() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        LocalizationManager.Instance.SetLanguage("en");
        var tab = new DiscordTabView();
        var host = new Window { Width = 1100, Height = 820, Content = tab };
        try
        {
            host.Show();
            tab.FindControl<Grid>("ProfileCardWrapper")!.IsVisible = true;
            Settle(host);
            var row = tab.FindControl<StackPanel>("ProfilePinnedPlaceholders")!;
            var card = tab.FindControl<Border>("ProfileShelfShowcase")!;
            Assert.True(row.IsVisible);
            Assert.True(row.ClipToBounds);
            var hint = row.Children.OfType<TextBlock>().Single();
            var rowRight = row.TranslatePoint(new Point(row.Bounds.Width, 0), host)!.Value.X;
            var cardInner = card.TranslatePoint(new Point(card.Bounds.Width - card.Padding.Right - card.BorderThickness.Right, 0), host)!.Value.X;
            var hintRight = hint.TranslatePoint(new Point(hint.Bounds.Width, 0), host)!.Value.X;
            Assert.Equal(cardInner, rowRight, 1);   // the clip edge is the card's inner edge
            Assert.True(hintRight > rowRight, $"the hint must overflow at 1100 px for this to be the cut case ({hintRight} vs {rowRight})");
            Save(host, "Profile-showcase-hint-cut-1100.png");
        }
        finally { host.Close(); }
    });

    /// <summary>WPF ModCreatorWindow.Barks.cs:183, 194, 261 and 362: the Barks hints read WPF's text.</summary>
    [Fact]
    public void BarksHintsReadAsWpf()
    {
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            Assert.Equal("e.g. my_custom_bark", Loc.Get("mod_barks_id_example"));
            Assert.Equal("e.g. ChaosRunStarted", Loc.Get("mod_barks_trigger_example"));
            Assert.Equal("Line text...", Loc.Get("mod_barks_line_example"));
            Assert.Equal("base rule id", Loc.Get("mod_barks_base_id_hint"));
            var source = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Windows", "ModCreatorWindow.Barks.cs"));
            // The four boxes are Mod Creator dark boxes carrying WPF's hint (audit e5 part A).
            foreach (var key in new[] { "mod_barks_id_example", "mod_barks_trigger_example", "mod_barks_line_example", "mod_barks_base_id_hint" })
                Assert.Contains($"CreateDarkTextBox(Loc.Get(\"{key}\"))", source);
        }
        finally { LocalizationManager.Instance.SetLanguage(language); }
    }

    /// <summary>WPF ModCreatorWindow.xaml.cs:484-512: a field's hint is #606080, full strength, gone while
    /// the field is focused; the text browser search (TextList.cs:145-148, 194) keeps its #9A9AB8 hint.</summary>
    [Fact]
    public void ModCreatorHintsAreWpfsAndClearOnFocus() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        LocalizationManager.Instance.SetLanguage("en");
        var window = new ModCreatorWindow();
        try
        {
            window.Show();
            Settle(window);
            var tags = (TextBox)typeof(ModCreatorWindow).GetField("_txtTags", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            tags.ApplyTemplate();
            Settle(window);
            var part = Part(tags);
            Assert.Equal("e.g. feminization, soft, voice", part.Text);
            Assert.True(part.IsVisible);
            Assert.Equal(1d, part.Opacity);
            Assert.Equal(Color.Parse("#606080"), Drawn(part));
            Save(window, "ModCreator-hint-idle.png");
            tags.Focus();
            Settle(window);
            Assert.True(tags.IsFocused);
            Assert.Equal(0d, part.Opacity);   // TextBox writes the part's IsVisible itself: the hint goes by opacity
            Save(window, "ModCreator-hint-focused.png");
            PlaceholderLookHide(tags, false);
            Assert.Equal(1d, part.Opacity);   // the hint strength follows the flag live
            PlaceholderLookHide(tags, true);

            // The text browser's search keeps its own brush and its hint while focused.
            var search = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBox>()
                .Single(b => b.PlaceholderText == Loc.Get("mod_text_search"));
            Assert.Equal(Color.Parse("#9A9AB8"), ((ISolidColorBrush)search.PlaceholderForeground!).Color);
            Assert.False(global::ConditioningControlPanel.Avalonia.Controls.PlaceholderLook.GetHideWhileFocused(search));
            Assert.Equal(10d, global::ConditioningControlPanel.Avalonia.Controls.PlaceholderLook.GetLeft(search));   // WPF TextList.cs:148 Margin 10
            Assert.True(global::ConditioningControlPanel.Avalonia.Controls.PlaceholderLook.GetHideWhileFocused(tags));
            Assert.Equal("Search (skill, quest, Pink...)", Loc.Get("mod_text_search"));
        }
        finally { window.Close(); }
    });

    /// <summary>WPF Controls/Leash/LeashHolderCard.cs:692: the HT id box carries its hint as a tooltip and
    /// draws no placeholder.</summary>
    [Fact]
    public void LeashHtBoxHintIsATooltipNotAPlaceholder()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Controls", "Leash", "LeashHolderCard.cs"));
        Assert.DoesNotContain("PlaceholderText = Loc.Get(\"leash_video_ht_hint\")", source);
        Assert.Contains("ToolTip.SetTip(box, Loc.Get(\"leash_video_ht_hint\"))", source);
    }

    /// <summary>WPF ModCreatorWindow.Mantras.cs:216, 241 and 285: the mantra examples read as WPF's.</summary>
    [Fact]
    public void MantraExamplesReadAsWpf()
    {
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            Assert.Equal("Say it for me, sweetie: good girls obey", Loc.Get("mod_mantra_prompt_example"));
            Assert.Equal("Mmm, good girl~", Loc.Get("mod_mantra_response_example"));
            Assert.Equal("Louder, sweetie. Again.", Loc.Get("mod_mantra_retry_example"));
            Assert.Equal("Too shy? Say it for me.", Loc.Get("mod_mantra_timeout_example"));
        }
        finally { LocalizationManager.Instance.SetLanguage(language); }
    }

    private static void PlaceholderLookHide(TextBox box, bool hide) =>
        global::ConditioningControlPanel.Avalonia.Controls.PlaceholderLook.SetHideWhileFocused(box, hide);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
