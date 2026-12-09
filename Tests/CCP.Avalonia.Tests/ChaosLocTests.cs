using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosLocTests
{
    [Fact]
    public void SlotPicker_FollowsLanguageChanges() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var picker = new ChaosSlotPickerWindow();
        try
        {
            picker.Show();
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Down the Rabbit Hole", picker.Title);   // WPF ChaosSlotPickerWindow.xaml:6, untranslated
            Assert.Equal(Loc.Get("launcher_game_dtrh_title"),
                picker.FindControl<Grid>("HeaderBar")!.GetLogicalDescendants().OfType<IconLabel>().Single().Label.Text);
            var btnClose = picker.FindControl<Button>("BtnClose")!;
            Assert.Equal(Loc.Get("btn_cancel"), ToolTip.GetTip(btnClose));
            Assert.Equal(Loc.Get("btn_cancel"), AutomationProperties.GetName(btnClose));
            Assert.Equal(Loc.Get("btn_spiral_open_folder"),
                Assert.IsType<TextBlock>(picker.FindControl<Button>("BtnOpenFolder")!.Content).Text);
            Assert.Equal(Loc.Get("btn_cancel"),
                Assert.IsType<TextBlock>(picker.FindControl<Button>("BtnCancel")!.Content).Text);
        }
        finally { picker.Close(); loc.SetLanguage(previous); }
    });

    [Fact]
    public void Overlay_FollowsLanguageChanges() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var prevSeenSkip = ChaosMeta.State.SeenSkipDebut;
        ChaosMeta.State.SeenSkipDebut = true;
        var overlay = ChaosOverlayWindow.ForRun();
        try
        {
            overlay.Show();
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Down the Rabbit Hole", overlay.Title);   // WPF ChaosOverlayWindow.xaml:4, untranslated

            overlay.ShowBoonDraft(1, new List<ChaosBoon>
            {
                new("loc_test_curse", "Curse", "Test", ChaosRarity.Common, true, 1.0, _ => { }),
            }, _ => { });
            Assert.Equal(Loc.Get("chaos_thought_fallback"),
                overlay.FindControl<StackPanel>("BoonCardHost")!.GetLogicalDescendants().OfType<IconLabel>().Single().Label.Text);

            loc.SetLanguage("zh-CN");
            Dispatcher.UIThread.RunJobs();
            overlay.ShowResults(new ChaosRunState(new ChaosRunConfig()), 100, 1.0, 100, 50, 10);
            Assert.Contains(Loc.Get("label_xp"), Texts(overlay.FindControl<StackPanel>("ResultsBody")!));
        }
        finally { overlay.Close(); ChaosMeta.State.SeenSkipDebut = prevSeenSkip; loc.SetLanguage(previous); }
    });

    [Fact]
    public void Hud_FollowsLanguageChanges() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        ChaosHudWindow? hud = null;
        try
        {
            loc.SetLanguage("de");
            hud = new ChaosHudWindow(new ChaosRunState(new ChaosRunConfig()));
            hud.Show();
            Dispatcher.UIThread.RunJobs();
            var streakLbl = hud.FindControl<TextBlock>("TxtStreakLbl")!;
            var continueLbl = hud.FindControl<Grid>("PauseChoiceRow")!.GetLogicalDescendants().OfType<IconLabel>().First();
            Assert.Equal(Loc.Get("label_streak"), streakLbl.Text);
            Assert.Equal(Loc.Get("recap_btn_continue"), continueLbl.Label.Text);
            Assert.Equal(Loc.Get("leash_fig_streak_label"), TipTitle(hud.FindControl<StackPanel>("StreakBlock")!));
            Assert.Equal(Loc.Get("leash_fig_streak_label"), TipTitle(hud.FindControl<Grid>("RowStreak")!));

            loc.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("label_streak"), streakLbl.Text);
            Assert.Equal(Loc.Get("recap_btn_continue"), continueLbl.Label.Text);
        }
        finally { hud?.Close(); loc.SetLanguage(previous); }
    });

    [Fact]
    public void Hub_FollowsLanguageChanges() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var prevRendering = RenderProof.Rendering;
        var state = ChaosMeta.State;
        var prevToyPockets = state.ToyPockets;
        var prevAccPockets = state.AccessoryPockets;
        var prevEquipped = new HashSet<string>(state.ActiveLifetimeBoons);
        var prevLevels = new Dictionary<string, int>(state.LifetimeBoonLevels);
        var vibe = ChaosLifetimeBoons.ById("vibe_popping")!;
        ChaosHubWindow? hub = null;
        try
        {
            RenderProof.Rendering = true;
            state.ToyPockets = 1;
            state.AccessoryPockets = 1;
            state.ActiveLifetimeBoons.Clear();
            state.LifetimeBoonLevels[vibe.Id] = 1;
            loc.SetLanguage("de");
            hub = new ChaosHubWindow();
            hub.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(Loc.Get("chaos_intro_title"), Texts(hub.FindControl<Grid>("TitleBar")!));
            Assert.Contains(Loc.GetF("chaos_capstone_prefix", vibe.CapstoneDesc), Texts(hub.FindControl<StackPanel>("BoonHostSkills")!));
            Assert.Contains(Loc.Get("label_rank"), Texts(hub.FindControl<Grid>("DollhouseView")!));
            Assert.Contains(Loc.Get("label_rank"), Texts(hub.FindControl<Grid>("MenuView")!));
            Assert.Equal(Loc.Get("tab_settings"), hub.FindControl<ToggleButton>("TabRun")!.Content);
            Assert.Equal(Loc.Get("shop_sheet_tab_accessories"), hub.FindControl<TextBlock>("HdrAccessories")!.Text);
            var runTexts = Texts(hub.FindControl<ScrollViewer>("PanelRun")!);
            Assert.Contains(Loc.Get("setting_difficulty"), runTexts);
            Assert.Contains(Loc.Get("setting_bubble_motion"), runTexts);
            Assert.Equal(Loc.Get("chaster_preset_gentle"), Tagged<ToggleButton>(hub.FindControl<StackPanel>("GrpDifficulty")!, "Easy").Content);
            Assert.Equal(Loc.Get("launcher_media_src_mixed"), Tagged<ToggleButton>(hub.FindControl<StackPanel>("GrpMotion")!, "Mixed").Content);
            Assert.Equal(Loc.Get("bubble_motion_rain"), Tagged<ToggleButton>(hub.FindControl<StackPanel>("GrpMotion")!, "RainDown").Content);
            var pool = hub.FindControl<WrapPanel>("GrpPool")!;
            Assert.Equal(Loc.Get("label_pink_filter_2"), Tagged<ToggleButton>(pool, "pink").Content);
            Assert.Equal(Loc.Get("label_spiral"), Tagged<ToggleButton>(pool, "spiral").Content);
            var testing = hub.FindControl<StackPanel>("TestingBody")!;
            Assert.Equal(Loc.Get("btn_density_balanced"), Tagged<Button>(testing, "Balanced").Content);
            Assert.Equal(Loc.Get("haptics_temperament_tease"), Tagged<Button>(testing, "Tease").Content);
            Assert.Equal(Loc.Get("tooltip_randomize"), testing.GetLogicalDescendants().OfType<IconLabel>().Single().Label.Text);
            Assert.Contains(Loc.Get("launcher_stat_time"), Texts(hub.FindControl<Grid>("StatsGrid")!));
            Assert.Equal(Loc.Get("btn_fullscreen"), hub.FindControl<CheckBox>("OptFullscreen")!.Content);
            var howToClose = hub.FindControl<Button>("HowToClose")!;
            Assert.Equal(Loc.Get("titlebar_close_tip"), ToolTip.GetTip(howToClose));
            Assert.Equal(Loc.Get("btn_close"), AutomationProperties.GetName(howToClose));
            Assert.Equal(Loc.Get("titlebar_minimize_tip"), ToolTip.GetTip(hub.FindControl<Button>("BtnMin")!));
            var closeWin = hub.FindControl<Button>("BtnCloseWin")!;
            Assert.Equal(Loc.Get("titlebar_close_tip"), ToolTip.GetTip(closeWin));
            Assert.Equal(Loc.Get("titlebar_close_tip"), AutomationProperties.GetName(closeWin));

            typeof(ChaosHubWindow).GetMethod("BuildLoadoutTiles", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hub, null);
            var pocketTips = hub.FindControl<StackPanel>("PocketSlotsHost")!.GetLogicalDescendants()
                .OfType<Control>().Select(TipText).Where(s => s is not null).ToList();
            Assert.Contains(pocketTips, t => t!.StartsWith(Loc.Get("chaos_sidebar_empty_toy")));
            Assert.Contains(pocketTips, t => t!.StartsWith(Loc.Get("chaos_sidebar_empty_accessory")));

            loc.SetLanguage("zh-CN");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("label_allow_flash"), Tagged<ToggleButton>(pool, "flash").Content);
            Assert.Equal(Loc.Get("label_allow_subliminal"), Tagged<ToggleButton>(pool, "subliminal").Content);
            Assert.Equal(Loc.Get("label_allow_video"), Tagged<ToggleButton>(pool, "video").Content);
            Assert.Contains(Loc.Get("label_remote_emotes"), Texts(hub.FindControl<Grid>("StatsGrid")!));
        }
        finally
        {
            hub?.Close();
            state.ToyPockets = prevToyPockets;
            state.AccessoryPockets = prevAccPockets;
            state.ActiveLifetimeBoons.Clear();
            foreach (var id in prevEquipped) state.ActiveLifetimeBoons.Add(id);
            state.LifetimeBoonLevels.Clear();
            foreach (var kv in prevLevels) state.LifetimeBoonLevels[kv.Key] = kv.Value;
            RenderProof.Rendering = prevRendering;
            loc.SetLanguage(previous);
        }
    });

    [Fact]
    public void Intro_UsesLocalizedCopy() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        ChaosIntroWindow? intro = null;
        try
        {
            loc.SetLanguage("de");
            intro = new ChaosIntroWindow();
            intro.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("chaos_intro_title"), intro.Title);
            var all = intro.GetVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Text ?? string.Concat(t.Inlines!.OfType<Run>().Select(r => r.Text))).ToList();
            Assert.Contains(Loc.Get("chaos_intro_title"), all);
            Assert.Contains(Loc.Get("chaos_intro_subtitle"), all);
            Assert.Contains(Loc.Get("chaos_intro_verb_left_click"), all);
            Assert.Contains(Loc.Get("chaos_intro_rule1_head") + Loc.Get("chaos_intro_rule1_body"), all);
            Assert.Contains(Loc.Get("chaos_intro_verb_hold"), all);
            Assert.Contains(Loc.Get("chaos_intro_rule2_head") + Loc.Get("chaos_intro_rule2_body"), all);
            Assert.Contains(Loc.Get("chaos_intro_verb_right_click"), all);
            Assert.Contains(Loc.Get("chaos_intro_rule3_head") + Loc.Get("chaos_intro_rule3_body"), all);
            Assert.Contains(Loc.Get("chaos_intro_rule4_head") + Loc.Get("chaos_intro_rule4_body"), all);
            Assert.Contains(Loc.Get("chaos_intro_btn_enter"), all);
        }
        finally { intro?.Close(); loc.SetLanguage(previous); }
    });

    [Fact]
    public void UnlockCard_UsesLocalizedContinueHint() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        ChaosUnlockCardOverlay? card = null;
        try
        {
            loc.SetLanguage("de");
            card = new ChaosUnlockCardOverlay();
            Assert.Contains(Loc.Get("chaos_unlock_click_continue"), Texts(card));
        }
        finally { card?.Close(); loc.SetLanguage(previous); }
    });

    [Fact]
    public void ToyButton_And_Sidebar_UseLocalizedCapstonePrefix() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var prevRendering = RenderProof.Rendering;
        var state = ChaosMeta.State;
        var prevEquipped = new HashSet<string>(state.ActiveLifetimeBoons);
        var prevLevels = new Dictionary<string, int>(state.LifetimeBoonLevels);
        var boon = ChaosLifetimeBoons.InCategory(ChaosBoonCategory.Skill).First(b => !string.IsNullOrEmpty(b.CapstoneDesc));
        ChaosToyButtonWindow? toyWin = null;
        ChaosHubWindow? hub = null;
        try
        {
            RenderProof.Rendering = true;
            loc.SetLanguage("de");
            var expected = Loc.GetF("chaos_capstone_prefix", boon.CapstoneDesc);

            toyWin = new ChaosToyButtonWindow(new ChaosToyState
            {
                Id = boon.Id, Name = boon.Name, Glyph = boon.Glyph, Desc = boon.Desc,
                CapstoneDesc = boon.CapstoneDesc, KeyLabel = "Q",
            }, 0);
            var tip = toyWin.GetLogicalDescendants().OfType<Control>().Select(ToolTip.GetTip).OfType<ToolTip>().Single();
            Assert.Contains(expected, Texts((Control)tip.Content!));

            state.LifetimeBoonLevels[boon.Id] = boon.MaxLevel;
            state.ActiveLifetimeBoons.Add(boon.Id);
            hub = new ChaosHubWindow();
            ChaosRunHost.ShowLoadoutSidebar(hub);
            Assert.Equal(expected, ChaosRunHost.PreState!.ActiveSidebarToys.Single(b => b.Id == boon.Id).Extra);
        }
        finally
        {
            ChaosRunHost.CloseLoadoutSidebar();
            hub?.Close();
            toyWin?.Close();
            state.ActiveLifetimeBoons.Clear();
            foreach (var id in prevEquipped) state.ActiveLifetimeBoons.Add(id);
            state.LifetimeBoonLevels.Clear();
            foreach (var kv in prevLevels) state.LifetimeBoonLevels[kv.Key] = kv.Value;
            RenderProof.Rendering = prevRendering;
            loc.SetLanguage(previous);
        }
    });

    // The hub's hover cards are ChaosTips cards (WPF ChaosTips.Attach): their lines joined, or a plain string tip.
    private static string? TipText(Control c) => ToolTip.GetTip(c) is ToolTip { Content: StackPanel sp }
        ? string.Join("\n", sp.Children.OfType<TextBlock>().Select(t => t.Text)) : ToolTip.GetTip(c) as string;

    private static string? TipTitle(Control target) =>
        (ToolTip.GetTip(target) as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text;

    private static List<string?> Texts(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

    private static T Tagged<T>(Control root, string tag) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().First(c => c.Tag as string == tag);
}
