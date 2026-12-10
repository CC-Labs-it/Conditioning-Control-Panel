using System;
using System.Globalization;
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
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane z28: hub row parts against WPF ChaosHubWindow 7.4.5, built WITHOUT the hub window
/// (constructing ChaosHubWindow starts its menu music, so these tests only call its static builders).</summary>
public sealed class ChaosHubRowPartsTests
{
    private static void EnsurePlatform()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void WithSave(ChaosMetaState state, Action body)
    {
        var settings = CoreSettings.Current;
        var oldSlot = settings.ChaosActiveSlot;
        try
        {
            for (int s = 1; s <= 3; s++) ChaosMetaStore.Delete(s);
            ChaosMetaStore.Save(state, 1);
            settings.ChaosActiveSlot = 1;
            ChaosMeta.Init();
            body();
        }
        finally
        {
            for (int s = 1; s <= 3; s++) ChaosMetaStore.Delete(s);
            settings.ChaosActiveSlot = oldSlot;
            ChaosMeta.Init();
        }
    }

    // WPF ChaosHubWindow.xaml.cs:728-731: the rank-held toy keeps its hover while disabled.
    [Fact]
    public void A_rank_held_boon_button_names_its_gate_on_hover_while_disabled() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsurePlatform();
        WithSave(new ChaosMetaState { RunsCompleted = 0 }, () =>
        {
            var held = ChaosHubWindow.RankHeldButton("Devoted", "toy_x", (_, _) => { });
            Assert.False(held.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(held));
            Assert.Equal(ChaosRanks.RankLockedTip + "\n" + ChaosRanks.RankSpecifics(ChaosRank.Devoted, 0), ToolTip.GetTip(held));
            Assert.Contains(held.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Devoted");
            Assert.Equal("toy_x", held.Tag);
        });
    });

    // WPF ChaosHubWindow.xaml.cs:210: MenuSparks.Text = Sparks.ToString(), no group separator.
    [Fact]
    public void Menu_chips_print_the_plain_number()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.Equal("12345", ChaosHubWindow.MenuChipNumber(12345));
            Assert.Equal("0", ChaosHubWindow.MenuChipNumber(0));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    // WPF ChaosHubWindow.Bench.cs:131-160 (sale row) and :167-190 (hazy row).
    [Fact]
    public void Bench_rows_wear_wpfs_rim_and_hazy_card() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsurePlatform();
        WithSave(new ChaosMetaState { RunsCompleted = 50, Gold = 3000 }, () =>
        {
            string? bought = null;
            var item = ChaosBench.Items.Single(i => i.Id == BenchIds.ToyPocket1);
            var row = ChaosHubWindow.BenchRow(item, id => bought = id);
            Assert.Equal(new Thickness(1), row.BorderThickness);
            Assert.Equal(Color.FromArgb(45, 0xE8, 0xB4, 0x43), Assert.IsAssignableFrom<ISolidColorBrush>(row.BorderBrush).Color);
            var buy = row.GetLogicalDescendants().OfType<Button>().Single();
            Assert.Equal(12, buy.FontSize);
            buy.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(BenchIds.ToyPocket1, bought);

            var hazy = ChaosHubWindow.HazyRow("a name", "a tip");
            Assert.Equal(0.55, hazy.Opacity);
            Assert.Equal(new Thickness(1), hazy.BorderThickness);
            Assert.Equal(Color.FromRgb(0x1E, 0x1B, 0x38), Assert.IsAssignableFrom<ISolidColorBrush>(hazy.Background).Color);

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                var stack = new StackPanel { Margin = new Thickness(16), Width = 420 };
                foreach (var it in ChaosBench.Items) stack.Children.Add(ChaosHubWindow.BenchRow(it, _ => { }));
                foreach (var name in ChaosBench.ReservedRows) stack.Children.Add(ChaosHubWindow.HazyRow(name, "tip"));
                stack.Children.Add(ChaosHubWindow.RankHeldButton("Devoted", "toy_x", (_, _) => { }));
                var window = new Window { Width = 460, Height = 720, Background = new SolidColorBrush(Color.FromRgb(0x14, 0x11, 0x26)), Content = stack };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    Directory.CreateDirectory(dir);
                    using var frame = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
                    frame?.Save(Path.Combine(dir, "z28-bench-rows.png"));
                }
                finally { window.Close(); }
            }
        });
    });
}
