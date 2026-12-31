using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Emblems;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane R5 (parity push 2026-12-09): every gold box's option rows read as their WPF 7.4.5 twins, the
/// Readable Rows look (RowLabel + emblem, RowValue in the gold hue, unit under the number, off = grey),
/// in the same order as the WPF XAML. With CCP_TEST_EVIDENCE_DIR set each box is drawn lit to a PNG.
/// </summary>
public sealed class SuperRowsLookTests
{
    private static readonly (string Name, SuperEffect Effect, Func<SuperOptionRows> Make, string[] Keys)[] Boxes =
    {
        ("Deck", SuperEffect.FlickerDeck, SuperPageRows.Deck,
            new[] { "super_deck_fewest", "super_deck_most", "super_deck_reach" }),
        ("Steam", SuperEffect.Creep, SuperPageRows.Steam,
            new[] { "super_steam_words", "super_steam_creep", "super_steam_reach", "super_steam_size", "super_steam_return", "super_steam_drift" }),
        ("Whirlpool", SuperEffect.Vortex, SuperPageRows.Whirlpool,
            new[] { "super_pool_size", "super_pool_smallest", "super_pool_centred", "super_pool_restless", "super_pool_spiral", "super_pool_every",
                    "super_moving_pops", "super_pool_drags", "super_pool_drags_fog", "super_pool_drags_pictures", "super_pool_drags_bubbles", "super_pool_drags_words" }),
        ("Afterglow", SuperEffect.Afterglow, SuperPageRows.Afterglow,
            new[] { "super_afterglow_also_base", "super_afterglow_words", "super_afterglow_hold", "super_afterglow_ghost" }),
        ("Scrawl", SuperEffect.Scrawl, SuperPageRows.Scrawl,
            new[] { "super_scrawl_life", "super_scrawl_cap", "super_scrawl_size", "super_scrawl_slam", "super_moving_pops" }),
        ("LightsDown", SuperEffect.LightsDown, SuperPageRows.LightsDown,
            new[] { "super_lights_darkness", "super_lights_dim_speed", "super_lights_return_speed", "super_lights_follow" }),
        ("Undertow", SuperEffect.Undertow, SuperPageRows.Undertow,
            new[] { "super_undertow_size", "super_undertow_shrink", "super_undertow_widen" }),
    };

    private static void WithLitRows(Action<SettingsService> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var loc = LocalizationManager.Instance;
        var language = loc.CurrentLanguage;
        var provider = CoreSettings.ServiceProvider;
        var hasPremium = CoreEntitlement.HasPremiumProvider;
        var trying = SuperAccess.TryingProvider;
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        var service = new SettingsService();
        try
        {
            loc.SetLanguage("en");
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => true;
            SuperAccess.TryingProvider = () => null;
            body(service);
        }
        finally
        {
            SuperAccess.TryingProvider = trying;
            CoreEntitlement.HasPremiumProvider = hasPremium;
            CoreSettings.ServiceProvider = provider;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            service.SealForReset();
            loc.SetLanguage(language);
        }
    });

    /// <summary>The rows' keys in tree order (each row or chip carries its key in Tag).</summary>
    private static string[] Keys(Control rows) =>
        rows.GetLogicalDescendants().OfType<Grid>().Select(g => g.Tag).OfType<string>().ToArray();

    [Fact]
    public void EveryBoxReadsAsItsWpfRowsInWpfOrder() => WithLitRows(_ =>
    {
        foreach (var (name, effect, make, keys) in Boxes)
        {
            var rows = make();
            Assert.Equal(effect, rows.Kind);
            Assert.Equal(SuperOptionRows.GoldHue, RowHue.GetHue(rows));
            rows.Refresh();
            Assert.Equal(keys, Keys(rows));

            foreach (var key in keys)
            {
                var look = SuperRowLooks.For(key);
                Assert.True(look.HasValue, $"{name}: {key} has no emblem");
                var row = rows.GetLogicalDescendants().OfType<Grid>().First(g => (string?)g.Tag == key);
                var label = row.Children.OfType<RowLabel>().Single();
                Assert.Equal(look!.Value.Emblem, label.Emblem);
                Assert.Equal(look.Value.Subject, label.Subject);
                Assert.Equal(Loc.Get(key), label.Text);
                Assert.False(string.IsNullOrWhiteSpace(label.ShownText));
                Assert.Equal(SuperOptionRows.GoldHue, label.EffectiveHue);
                if (row.Children.OfType<Slider>().Any())
                {
                    var value = row.Children.OfType<RowValue>().Single();
                    Assert.False(string.IsNullOrEmpty(value.Text));
                    Assert.Equal(SuperOptionRows.GoldHue, value.EffectiveHue);
                    Assert.Equal(look.Value.UnitKey is { } u ? Loc.Get(u) : string.Empty, value.Unit ?? string.Empty);
                    Assert.Equal("RowLabel", row.ColumnDefinitions[0].SharedSizeGroup);
                }
                // No pre-7.4 hand-styled label or number is left in a row.
                Assert.Empty(row.Children.OfType<TextBlock>());
                if (row.Parent is not global::Avalonia.Controls.Primitives.UniformGrid)   // a chip sits in the drags grid, as WPF
                    Assert.True(row.MinHeight >= RowFonts.RowMinHeight, $"{name}: {key} is not an OptionRow");
            }
        }
    });

    [Fact]
    public void SwitchLabelsGoGreyWhenOffAndCountEmblemsReadTheirSlider() => WithLitRows(service =>
    {
        service.Current.LightsDownFollow = false;
        service.Current.ScrawlStampCap = 30;
        service.Current.WhirlpoolNewEvery = 60;
        var lights = SuperPageRows.LightsDown();
        var scrawl = SuperPageRows.Scrawl();
        var pool = SuperPageRows.Whirlpool();
        lights.Refresh(); scrawl.Refresh(); pool.Refresh();

        RowLabel LabelOf(Control rows, string key) =>
            rows.GetLogicalDescendants().OfType<Grid>().First(g => (string?)g.Tag == key).Children.OfType<RowLabel>().Single();

        var follow = LabelOf(lights, "super_lights_follow");
        Assert.False(follow.IsOn);
        var box = lights.GetLogicalDescendants().OfType<CheckBox>().Single();
        Assert.False(box.IsChecked);
        service.Current.LightsDownFollow = true;
        lights.Refresh();
        Assert.True(follow.IsOn);

        Assert.Equal(30, LabelOf(scrawl, "super_scrawl_cap").Value);
        Assert.Equal(Loc.Get("row_unit_at_most"),
            scrawl.GetLogicalDescendants().OfType<Grid>().First(g => (string?)g.Tag == "super_scrawl_cap").Children.OfType<RowValue>().Single().Unit);
        // "New spiral every" 60 s at the slider's top = least often: the stopwatch reads 0.
        Assert.Equal(0, LabelOf(pool, "super_pool_every").Value, 3);
        foreach (var chip in new[] { "super_pool_drags_fog", "super_pool_drags_pictures", "super_pool_drags_bubbles", "super_pool_drags_words" })
            Assert.True(LabelOf(pool, chip).IsOn);
        Assert.Equal(EmblemSubject.Bubble, LabelOf(pool, "super_pool_drags_bubbles").Subject);
    });

    /// <summary>WPF FlashFeatureControl.xaml:509 (no IsSnapToTickEnabled) + FlashFeatureControl.Deck.cs:92-100: the Deck
    /// reach thumb drags smoothly while the stored and shown value snaps to 5; the thumb only goes back to the stored
    /// value on the next load. The same holds for every WPF Super slider written without a snap (Steam, Whirlpool size,
    /// smallest and every, Lights Down, Undertow). The arrow keys keep their 5 step here (keyboard reach).</summary>
    [Fact]
    public void SmoothSlidersDragFreelyAndStoreTheSnappedValue() => WithLitRows(service =>
    {
        var deck = SuperPageRows.Deck();
        deck.Refresh();
        Slider SliderOf(Control rows, string key) =>
            rows.GetLogicalDescendants().OfType<Grid>().First(g => (string?)g.Tag == key).Children.OfType<Slider>().Single();
        RowValue ValueOf(Control rows, string key) =>
            rows.GetLogicalDescendants().OfType<Grid>().First(g => (string?)g.Tag == key).Children.OfType<RowValue>().Single();
        var reach = SliderOf(deck, "super_deck_reach");
        Assert.False(reach.IsSnapToTickEnabled);
        Assert.True(SliderOf(deck, "super_deck_fewest").IsSnapToTickEnabled);   // WPF :485 snaps
        reach.Value = 103.4;
        Assert.Equal(103.4, reach.Value, 3);                     // the thumb stays under the pointer
        Assert.Equal(105, service.Current.DeckBreakReach);       // stored snapped (DeckOptions.SnapReach)
        Assert.Equal("105%", ValueOf(deck, "super_deck_reach").Text);
        reach.RaiseEvent(new global::Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.Right,
        });
        Assert.Equal(108.4, reach.Value, 3);                     // one arrow press = 5
        Assert.Equal(110, service.Current.DeckBreakReach);
        deck.Refresh();                                          // a reload sets the thumb to the stored value
        Assert.Equal(110, reach.Value, 3);

        foreach (var (make, keys) in new (Func<SuperOptionRows>, string[])[]
        {
            (SuperPageRows.Steam, new[] { "super_steam_reach", "super_steam_size", "super_steam_return", "super_steam_drift" }),
            (SuperPageRows.Whirlpool, new[] { "super_pool_size", "super_pool_smallest", "super_pool_every" }),
            (SuperPageRows.LightsDown, new[] { "super_lights_darkness", "super_lights_dim_speed", "super_lights_return_speed" }),
            (SuperPageRows.Undertow, new[] { "super_undertow_size", "super_undertow_shrink", "super_undertow_widen" }),
        })
        {
            var rows = make();
            foreach (var key in keys) Assert.False(SliderOf(rows, key).IsSnapToTickEnabled, key);
        }
        var afterglow = SuperPageRows.Afterglow();
        Assert.True(SliderOf(afterglow, "super_afterglow_words").IsSnapToTickEnabled);   // WPF snaps these
    });

    [Fact]
    public void FrothRowsWearTheirWpfEmblems() => WithLitRows(_ =>
    {
        var page = new ConditioningControlPanel.Avalonia.Views.Features.BubblePopFeatureControl();
        var rows = SuperBodyRows.Of(Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>()));
        rows.Refresh();
        Assert.Equal(new[] { "super_froth_size", "super_froth_reach", "super_froth_push" }, Keys(rows));
        var emblems = rows.GetLogicalDescendants().OfType<RowLabel>().Select(l => l.Emblem).ToArray();
        Assert.Equal(new EmblemKind?[] { EmblemKind.Big, EmblemKind.Reacts, EmblemKind.Click }, emblems);
    });

    /// <summary>Each box drawn lit in its gold frame, on a page-like column that tints sliders (CCP_TEST_EVIDENCE_DIR only).</summary>
    [Fact]
    public void EveryBoxRendersLit() => WithLitRows(_ =>
    {
        string? evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
        foreach (var (name, effect, make, _) in Boxes.Append(("Froth", SuperEffect.InnerBloom, (Func<SuperOptionRows>)FrothRows, Array.Empty<string>())))
        {
            SuperAccess.Set(effect, true);
            var rows = make();
            var box = new SuperBox { Kind = effect, Body = rows };
            var column = new StackPanel { Margin = new Thickness(16), Children = { box } };
            Grid.SetIsSharedSizeScope(column, true);
            RowHue.SetTintSliders(column, true);
            var host = new Border { Child = column };
            if (Application.Current!.TryFindResource("BackgroundBrush", out var bg) && bg is IBrush b) host.Background = b;
            else host.Background = new SolidColorBrush(Color.Parse("#1A1A2E"));
            var window = new Window { Width = 720, Height = 1100, Content = host };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                if (!SuperBox.HostedOnThisHead.Contains(effect)) rows.IsVisible = true;   // drawn for the eye check only (Undertow stays folded on this head)
                if (rows.Children.OfType<ConditioningControlPanel.Avalonia.Views.Features.MoreFold>().SingleOrDefault() is { } fold) fold.IsOpen = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(rows.IsVisible, name);
                foreach (var label in rows.GetLogicalDescendants().OfType<RowLabel>().Where(l => l.IsEffectivelyVisible))
                    Assert.True(label.Bounds.Width > 40, $"{name}: a label drew {label.Bounds.Width} px wide");
                if (evidence is { Length: > 0 })
                {
                    Directory.CreateDirectory(evidence);
                    column.Measure(new Size(720, double.PositiveInfinity));
                    window.Height = Math.Max(200, Math.Ceiling(column.DesiredSize.Height) + 32);
                    Dispatcher.UIThread.RunJobs();
                    Dispatcher.UIThread.RunJobs();
                    using var frame = window.CaptureRenderedFrame();
                    frame?.Save(Path.Combine(evidence, $"Super-{name}.png"));
                }
            }
            finally { window.Close(); SuperAccess.Set(effect, false); }
        }
    });

    /// <summary>The Froth rows as the BubblePop page builds them.</summary>
    private static SuperOptionRows FrothRows()
    {
        var page = new ConditioningControlPanel.Avalonia.Views.Features.BubblePopFeatureControl();
        var box = page.GetLogicalDescendants().OfType<SuperBox>().Single();
        var rows = SuperBodyRows.Of(box);
        ((global::Avalonia.Controls.Panel)box.Body!).Children.Remove(rows);
        return rows;
    }
}
