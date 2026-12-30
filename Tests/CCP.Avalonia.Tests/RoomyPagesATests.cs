using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Seven more Studio pages in the look of <see cref="FlashRoomyPageTests"/> (owner 2026-12-24): Spiral, Pink Filter,
/// Bubble Pop, Bubble Count, Lock Card, Bouncing Text and Visuals. CCP_ROWS_DUMP=dir also writes each in the real shell.
/// </summary>
public sealed class RoomyPagesATests
{
    /// <summary>What each page had before the new look: its named parts (art plates apart), the row names written in
    /// its markup, its sections, the dials a running session owns, its preview scene and its rack key.</summary>
    private sealed record Before(Func<UserControl> Make, string Rack, string Scene, int Labels, string Sections, string Owned, string Names);

    private static readonly Dictionary<string, Before> Pages = new()
    {
        ["Spiral"] = new(() => new SpiralFeatureControl(), "spiral", "spiral", 4, "spiral.basics spiral.extras", "ChkEnable SliderOpacity",
            "BtnCornerGifs BtnOpenLoom BtnOpenSpiralFolder BtnRefreshSpirals BtnSelectGif ChkEnable ChkRandomize ChkSessionCornerGif CmbMonitor SideArt SliderOpacity SpiralEmptyState SpiralLibraryPanel SuperBoxMain TxtOpacity"),
        ["PinkFilter"] = new(() => new PinkFilterFeatureControl(), "pinkfilter", "pinkfilter", 4, "pinkfilter.basics pinkfilter.look pinkfilter.extras", "ChkEnable SliderOpacity",
            "BtnChooseColor BtnResetColor ChkEnable ChkUnderEffects CmbMonitor ColorSwatch SideArt SliderOpacity SuperBoxMain TxtComfortClip TxtOpacity"),
        ["BubblePop"] = new(() => new BubblePopFeatureControl(), "bubbles", "bubbles", 18, "bubblepop.basics bubblepop.sound bubblepop.looks bubblepop.extras bubblepop.gaze", "ChkEnable CmbMotion SliderFreq SliderSpeed",
            "BubbleLookRow ChkBrainDrainBubble ChkBubbleGazePop ChkClassicPop ChkEnable ChkSolidMode ChkTriggers ChkTypeCascade ChkTypeFlash ChkTypeGlitch ChkTypePink ChkTypeSpiral ChkTypeSubliminal ChkTypeVideo CmbMotion MotionRow RowGetBubblesV2 SideArt SliderFreq SliderSize SliderSpeed SliderTriggerChance SliderVolume SuperBody SuperBoxMain TriggerOptionsPanel TxtAmbientXpBudget TxtBubbleGazeHint TxtFreq TxtSize TxtSpeed TxtTriggerChance TxtTriggerEggHint TxtVolume V2Box"),
        ["BubbleCount"] = new(() => new BubbleCountFeatureControl(), "bubblecount", "bubblecount", 4, "", "ChkEnable CmbDifficulty SliderFreq",
            "BtnTest ChkEnable ChkPauseEffects ChkStrict CmbDifficulty SideArt SliderFreq TxtFreq"),
        ["LockCard"] = new(() => new LockCardFeatureControl(), "lockcard", "lockcard", 10, "lockcard.basics lockcard.rules", "ChkEnable ChkRandomRepeats ChkTargetLength SliderFreq SliderRepeats SliderRepeatsMin SliderTargetLength SliderTargetVariance",
            "BtnColorSettings BtnManagePhrases BtnTest ChkEnable ChkRandomRepeats ChkResetOnTypo ChkStrict ChkTargetLength ChkVoiceMode FoldMore RowRandomRepeats RowRepeats RowRepeatsMin RowTargetLength RowTargetVariance SideArt SliderFreq SliderRepeats SliderRepeatsMin SliderTargetLength SliderTargetVariance TxtFreq TxtRepeats TxtRepeatsMin TxtTargetLength TxtTargetVariance TxtVoiceHint"),
        ["BouncingText"] = new(() => new BouncingTextFeatureControl(), "bouncingtext", "bouncingtext", 14, "bouncingtext.basics bouncingtext.look bouncingtext.extras bouncingtext.effects", "ChkEnable SliderSize SliderSpeed",
            "BtnChooseColor BtnEditPhrases BtnResetColor ChkAlwaysOnTop ChkEnable ChkFxBreathing ChkFxCornerBurst ChkFxSpin ChkFxSquash ChkFxVelocityTilt ChkFxWobble ChkOutline ChkSecondText CmbColorMode CmbFont ColorSwatch PanelFixedColor SideArt SliderOpacity SliderSize SliderSpeed SuperBoxMain TxtOpacity TxtSize TxtSpeed"),
        ["Visuals"] = new(() => new VisualsFeatureControl(), "visuals", "flash", 6, "visuals.basics visuals.sound", "SliderDuration SliderOpacity SliderSize",
            "ChkAudio SideArt SliderDuration SliderFade SliderGifSpeed SliderOpacity SliderSize TxtDuration TxtFade TxtGifSpeed TxtOpacity TxtSize"),
    };

    public static TheoryData<string> Names() => new(Pages.Keys);

    private static void Boot()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        _ = CorePaths.UserData;
    }

    private static UserControl Show(string name, double width, double height, out Window window, string language = "en")
    {
        Boot();
        LocalizationManager.Instance.SetLanguage(language);
        var page = Pages[name].Make();
        window = new Window { Width = width, Height = height, Content = page };
        window.Show();
        HeadlessFrame.Publish(window);
        return page;
    }

    private static Rect In(Visual part, Visual page) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(page)!.Value);

    private static bool Own(Control c) => c.FindLogicalAncestorOfType<SuperOptionRows>() == null && c.FindLogicalAncestorOfType<FogTwoToneBlock>() == null;

    /// <summary>Every section and fold open, every row that waits for a switch shown.</summary>
    private static void Reveal(UserControl page, Window window)
    {
        foreach (var s in page.GetLogicalDescendants().OfType<OptionSection>()) s.IsOpen = true;
        foreach (var f in page.GetLogicalDescendants().OfType<MoreFold>()) f.IsOpen = true;
        foreach (var row in page.GetLogicalDescendants().OfType<RowCell>().Where(Own)) row.IsVisible = true;
        foreach (var hidden in new[] { "TriggerOptionsPanel", "ChkBrainDrainBubble", "PanelFixedColor", "TxtBubbleGazeHint" })
            if (page.FindControl<Control>(hidden) is { } c) c.IsVisible = true;
        for (int i = 0; i < 40; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(window); }
    }

    [Theory, MemberData(nameof(Names))]
    public Task The_preview_stays_while_every_option_scrolls(string name) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(name, 1178, 532, out var window);
        try
        {
            Reveal(page, window);
            var card = page.FindControl<Border>("SideArt")!;
            var preview = Assert.IsType<EffectPreview>(card.Child);
            Assert.True(preview.WholeDesktop);
            Assert.Equal(Pages[name].Scene, preview.Scene);
            Assert.Equal(global::Avalonia.Media.Color.Parse("#06050D"), Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(card.Background).Color);
            var scroll = page.FindControl<ScrollViewer>("OptionsScroll")!;
            var before = In(card, page);
            Assert.True(before.Width > 480 && before.Bottom is > 528 and <= 533, before.ToString());
            Assert.InRange(before.Width / before.Height, 1, 16 / 9d + .01);
            Assert.True(In((Control)page.GetVisualDescendants().First(v => v is FeatureButton or FeatureTitle), page).Bottom < before.Top);

            // Nothing sits outside the part that scrolls, and its end can be reached.
            foreach (var part in Pages[name].Names.Split(' ').Except(["ChkEnable", "SideArt"]))
                Assert.True(scroll.IsLogicalAncestorOf(page.FindControl<Control>(part)!), $"{part} does not scroll with the options");
            window.Height = 330;
            HeadlessFrame.Publish(window);
            before = In(card, page);
            bool fits = name == "BubbleCount";   // four options, no need to scroll
            Assert.True(fits || scroll.Extent.Height > scroll.Viewport.Height + 20, $"{scroll.Extent} in {scroll.Viewport}");
            scroll.Offset = new Vector(0, 99999);
            HeadlessFrame.Publish(window);
            Assert.True(fits || scroll.Offset.Y > 20);
            Assert.Equal(before, In(card, page));
            var last = page.GetVisualDescendants().OfType<Control>().Where(c => c is Slider or CheckBox or ComboBox or Button && c.IsEffectivelyVisible && scroll.IsVisualAncestorOf(c)).Max(c => In(c, page).Bottom);
            Assert.InRange(last, 0, In(scroll, page).Bottom + 1);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    public static TheoryData<string, string> NamesByLanguage()
    {
        var all = new TheoryData<string, string>();
        foreach (var page in Pages.Keys) foreach (var lang in new[] { "en", "de", "ru" }) all.Add(page, lang);
        return all;
    }

    [Theory, MemberData(nameof(NamesByLanguage))]
    public Task No_name_or_control_leaves_its_cell(string name, string language) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(name, 1178, 532, out var window, language);
        try
        {
            Reveal(page, window);
            var room = In(page.FindControl<ScrollViewer>("OptionsScroll")!, page);
            var cells = page.GetVisualDescendants().OfType<RowCell>().Where(c => c.IsEffectivelyVisible).ToList();
            Assert.True(cells.Count >= Math.Min(4, Pages[name].Labels), $"{cells.Count} cells");
            foreach (var cell in cells)
            {
                var label = cell.Children.OfType<RowLabel>().Single();
                var control = cell.Children.Single(c => c is not RowLabel and not RowValue);
                Rect text = In(label.TextPart, page), at = In(control, page), box = In(cell, page);
                Assert.True(at.Right <= box.Right + 1 && text.Right <= box.Right + 1, $"{label.ShownText} runs out of its cell: {text} {at} in {box}");
                Assert.True(text.Intersect(at) is { Width: < 1 } or { Height: < 6 }, $"{label.ShownText} runs into its control: {text} {at}");
                var lines = label.TextPart.TextLayout.TextLines;
                string shown = label.TextPart.Text ?? "";
                Assert.True(lines.Count <= 2, $"{shown} stands on {lines.Count} lines");
                foreach (var line in lines.Skip(1))
                    Assert.False(char.IsLetter(shown[line.FirstTextSourceIndex - 1]), $"{shown} breaks inside a word");
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(control)), $"{label.ShownText} has no spoken name");
                Assert.True(cell.Children.OfType<RowValue>().All(v => In(v, page).Right <= box.Right + 1 && In(v, page).Left >= text.Right - 1), $"{label.ShownText} meets its number");
            }
            // What is not a row keeps inside the column too.
            foreach (var part in Pages[name].Names.Split(' ').Except(["ChkEnable", "SideArt"]).Select(n => page.FindControl<Control>(n)!).Where(c => c.IsEffectivelyVisible))
                Assert.True(In(part, page) is var at && at.Left >= room.Left - 1 && at.Right <= room.Right - 11, $"{part.Name} leaves the options: {In(part, page)} in {room}");
            foreach (var button in page.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("Btn") == true && b.IsEffectivelyVisible))
                foreach (var word in button.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0))
                    Assert.True(In(word, page).Right <= In(button, page).Right + 1 && word.DesiredSize.Width <= word.Bounds.Width + word.Margin.Left + word.Margin.Right + 1, $"{button.Name} cuts {word.Text}");
        }
        finally { window.Close(); LocalizationManager.Instance.SetLanguage("en"); }
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Names))]
    public Task Sliders_are_short_and_thick_and_switches_stand_beside_their_names(string name) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(name, 1178, 532, out var window);
        try
        {
            Reveal(page, window);
            foreach (var slider in page.GetVisualDescendants().OfType<Slider>().Where(s => s.IsEffectivelyVisible))
            {
                Assert.InRange(In(slider, page).Width, 150, RowCell.SliderWidth * RoomyRows.Bigger + 1);
                Assert.InRange(In(slider.GetVisualDescendants().OfType<Border>().First(b => b.Name == "TrackGroove"), page).Height, 10, 12);
            }
            foreach (var cell in page.GetVisualDescendants().OfType<RowCell>().Where(c => c.IsEffectivelyVisible))
                if (cell.Children.OfType<CheckBox>().SingleOrDefault() is { } box)
                    Assert.InRange(In(box, page).Left - In(cell.Children.OfType<RowLabel>().Single(), page).Right, 0, 31);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Names))]
    public Task Nothing_is_lost_and_the_lock_banner_sits_on_top(string name) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var was = Pages[name];
        var page = Show(name, 1178, 532, out var window);
        try
        {
            foreach (var part in was.Names.Split(' ')) Assert.True(page.FindControl<Control>(part) != null, $"{part} is gone");
            Assert.Equal(was.Labels, page.GetLogicalDescendants().OfType<RowLabel>().Count(Own));
            Assert.Equal(was.Sections, string.Join(' ', page.GetLogicalDescendants().OfType<OptionSection>().Select(s => s.Key)));
            // The V2 switch and its star have no name and are held too (SuperRowsSessionLockTests).
            Assert.Equal(was.Owned, string.Join(' ', SessionLock.FindOwnedControls(page).Where(c => Own(c) && !(c.Name == null && c.FindLogicalAncestorOfType<SuperBox>() != null)).Select(c => c.Name).Order(StringComparer.Ordinal)));

            // The big button says its name and its pitch; Visuals has nothing to switch.
            var face = page.GetVisualDescendants().OfType<Control>().Single(c => c is FeatureButton or FeatureTitle);
            Assert.Equal(name == "Visuals", face is FeatureTitle);
            if (face is FeatureButton on)
            {
                Assert.Same(page.FindControl<CheckBox>("ChkEnable"), on);
                Assert.Equal(was.Rack, on.Feature);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(on)));
                Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(on) as string));
            }

            var root = Assert.IsType<RoomyPage>(page.Content);
            var banner = new Border { Height = 30 };
            root.Children.Insert(0, banner);
            HeadlessFrame.Publish(window);
            Assert.Equal(new Rect(0, 0, 1178, 30), In(banner, page));
            Assert.Equal(30, In(page.FindControl<ScrollViewer>("OptionsScroll")!, page).Top, 1);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Names))]
    public Task A_narrow_page_drops_the_preview_then_the_second_column(string name) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(name, 900, 600, out var window);
        try
        {
            Reveal(page, window);
            foreach (var (width, preview, columns) in new[] { (900, true, 1), (701, true, 1), (699, false, 2), (520, false, 1), (1178, true, 2) })
            {
                window.Width = width;
                HeadlessFrame.Publish(window);
                HeadlessFrame.Publish(window);
                Assert.Equal(preview, In(page.FindControl<Border>("SideArt")!, page).Width > 200);
                var scroll = page.FindControl<ScrollViewer>("OptionsScroll")!;
                var face = In((Control)page.GetVisualDescendants().First(v => v is FeatureButton or FeatureTitle), page);
                Assert.True(face.Right <= width && face.Width > 200);
                Assert.True(preview || In(scroll, page).Top > face.Bottom, "the title card is under the options");
                var some = page.GetVisualDescendants().OfType<RowColumns>().First(p => p.IsEffectivelyVisible && p.Children.Count(c => c.IsVisible && !RowColumns.GetWide(c)) > 1);
                Assert.Equal(columns, some.Children.Where(c => c.IsVisible && !RowColumns.GetWide(c)).Select(c => Math.Round(In(c, page).Left)).Distinct().Count());
                foreach (var part in Pages[name].Names.Split(' ').Except(["ChkEnable", "SideArt"]).Select(n => page.FindControl<Control>(n)!).Where(c => c.IsEffectivelyVisible))
                    Assert.True(In(part, page).Right <= In(scroll, page).Right - 11, $"{part.Name} leaves the options at {width}: {In(part, page)} in {In(scroll, page)}");
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Emis_hints_still_find_their_controls() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            HeadlessFrame.Publish(shell);
            foreach (var (key, module, name) in new[]
            {
                ("rate", "bubbles", "SliderFreq"), ("size", "bubbles", "SliderSize"), ("speed", "bubbles", "SliderSpeed"), ("sound", "bubbles", "SliderVolume"),
                ("triggers", "bubbles", "ChkTriggers"), ("bounce", "bouncingtext", "SliderSpeed"), ("pink", "pinkfilter", "SliderOpacity"), ("spiral", "spiral", "SliderOpacity"),
            })
            {
                shell.OpenStudioModule(module);
                HeadlessFrame.Publish(shell);
                Control? aimed = null;
                using var watch = shell.FocusDiscovery(key, _ => { }, aim: (target, _, _) => aimed = target);
                Assert.NotNull(watch);
                for (int i = 0; i < 80 && aimed == null; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(shell); }
                Assert.Equal(name, aimed?.Name);
                HeadlessFrame.Publish(shell);
                var scroll = aimed!.FindAncestorOfType<ScrollViewer>()!;
                Assert.Equal("OptionsScroll", scroll.Name);
                var at = In(aimed!, scroll);
                Assert.True(at.Top >= -1 && at.Bottom <= scroll.Bounds.Height + 1, $"{key} is scrolled out of view: {at}");
            }
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Pages_in_the_shell() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return Task.CompletedTask;
        Boot();
        Directory.CreateDirectory(dir);
        var only = Environment.GetEnvironmentVariable("CCP_ROWS_ONLY")?.Split(',');
        var gate = EffectPreview.GateOverride;
        StreetClock.CalmForTests = true;
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        LocalizationManager.Instance.SetLanguage("en");
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            foreach (var (name, was) in Pages.Where(p => only == null || only.Contains(p.Key)))
            {
                void Shot(string shot, double w, double h, double scale, bool end = false, double? y = null)
                {
                    shell.Width = w; shell.Height = h;
                    HeadlessFrame.Publish(shell);
                    shell.OpenStudioModule(was.Rack);
                    HeadlessFrame.Publish(shell);
                    var page = shell.StudioRack!.HostedFeaturePanels.Single(p => p.GetType().Name == name + "FeatureControl");
                    page.FindControl<ScrollViewer>("OptionsScroll")!.Offset = new Vector(0, y ?? (end ? 99999 : 0));
                    HeadlessFrame.Publish(shell);
                    HeadlessFrame.Publish(shell);
                    var preview = page.GetVisualDescendants().OfType<EffectPreview>().Single();
                    for (int i = 0; i < 70; i++) preview.SceneInstance?.Tick(1 / 30d);
                    preview.Repaint();
                    HeadlessFrame.Publish(shell);
                    using var bmp = new RenderTargetBitmap(new PixelSize((int)(w * scale), (int)(h * scale)), new Vector(96 * scale, 96 * scale));
                    bmp.Render(shell);
                    bmp.Save(Path.Combine(dir, $"{name}-{shot}.png"), PngBitmapEncoderOptions.Default);
                }
                Shot("1280-top", 1280, 800, 1.5);
                Shot("1280-bottom", 1280, 800, 1.5, end: true);
                Shot("min-top", 1131, 620, 1.5);
                Shot("min-bottom", 1131, 620, 1.5, end: true);
                Shot("max-top", 2464, 1486, 1);
                Shot("max-bottom", 2464, 1486, 1, end: true);
                LocalizationManager.Instance.SetLanguage("de");
                Shot("de-top", 1280, 800, 1.5);
                Shot("de-bottom", 1280, 800, 1.5, end: true);
                LocalizationManager.Instance.SetLanguage("en");
                Reveal(shell.StudioRack!.HostedFeaturePanels.Single(p => p.GetType().Name == name + "FeatureControl"), shell);
                // Everything open, the whole length in one picture.
                foreach (var lang in new[] { "en", "de" })
                {
                    LocalizationManager.Instance.SetLanguage(lang);
                    Shot("open", 1280, 800, 1);
                    var rows = shell.StudioRack!.HostedFeaturePanels.Single(p => p.GetType().Name == name + "FeatureControl").GetVisualDescendants().OfType<RoomyRows>().First();
                    ((StackPanel)rows.Child!).Background = global::Avalonia.Media.Brush.Parse("#14122A");
                    HeadlessFrame.Publish(shell);
                    using var all = new RenderTargetBitmap(new PixelSize((int)rows.Bounds.Width, (int)rows.Bounds.Height), new Vector(96, 96));
                    all.Render(rows);
                    all.Save(Path.Combine(dir, $"{name}-open-{lang}.png"), PngBitmapEncoderOptions.Default);
                }
                LocalizationManager.Instance.SetLanguage("en");
            }
        }
        finally
        {
            EffectPreview.GateOverride = gate;
            StreetClock.CalmForTests = null;
            shell.Close();
            LocalizationManager.Instance.SetLanguage("en");
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Visuals_duration_audio_note_tracks_FlashAudioEnabled_live() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var prevProvider = CoreSettings.ServiceProvider;
        var prevLang = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        service.Current.FlashAudioEnabled = false;
        var page = new VisualsFeatureControl();
        var window = new Window { Width = 1178, Height = 532, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var note = page.FindControl<TextBlock>("TxtDurationAudioNote")!;
            var chk = page.FindControl<CheckBox>("ChkAudio")!;
            Assert.False(note.IsVisible);
            Assert.Equal(Loc.Get("visuals_duration_audio_note"), note.Text);

            // User toggle shows and hides the note live.
            chk.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(note.IsVisible);
            Assert.True(service.Current.FlashAudioEnabled);

            // External setting change and CurrentReplaced update the note.
            service.Current.FlashAudioEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(note.IsVisible);

            var replacement = new AppSettings { FlashAudioEnabled = true };
            service.RestoreFrom(replacement);
            Dispatcher.UIThread.RunJobs();
            Assert.True(note.IsVisible);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = prevProvider;
            LocalizationManager.Instance.SetLanguage(prevLang);
            service.SealForReset();
        }
        return Task.CompletedTask;
    });
}
