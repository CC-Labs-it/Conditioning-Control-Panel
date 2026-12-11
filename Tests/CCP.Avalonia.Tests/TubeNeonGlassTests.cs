using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Port of WPF 7.4.7 <c>TubeNeonGlassTests</c> (TUBE GLASS: NEON, 2026-12-02): the original tube art comes back as a
/// free look on the Companion tab, next to Midnight Glass. Nothing changes for anyone who does not pick it, the pick is
/// saved, the art ships loose under Resources/ for this head, and only one glass is worn at a time. It is an art pick
/// for the drawn (Classic) tube: her 3D tube does not yield to it (it does to Midnight, Tube3dWantedRule).
/// </summary>
public sealed class TubeNeonGlassTests
{
    [Fact]
    public void The_pick_defaults_off_and_is_saved()
    {
        var s = new AppSettings();
        Assert.False(s.TubeNeonGlass);
        s.TubeNeonGlass = true;
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<AppSettings>(Newtonsoft.Json.JsonConvert.SerializeObject(s))!;
        Assert.True(back.TubeNeonGlass);
    }

    [Theory]
    [InlineData(false, false, null)]          // the default: the standard pane, unchanged
    [InlineData(false, true, "_neon")]
    [InlineData(true, false, "_midnight")]
    [InlineData(true, true, "_midnight")]     // hand-edited file with both: the bought one wins
    public void The_glass_is_chosen_from_the_two_picks(bool midnight, bool neon, string? expected)
        => Assert.Equal(expected, AvatarTubeWindow.TubeGlassSuffix(midnight, neon));

    [Fact]
    public void Neon_is_free_and_still_yields_to_a_mods_tube()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "AvatarTube", "AvatarTubeWindow.axaml.cs"));
        int at = src.IndexOf("internal static bool NeonGlassWanted()", StringComparison.Ordinal);
        Assert.True(at > 0);
        var body = src.Substring(at, src.IndexOf("catch { return false; }", at, StringComparison.Ordinal) - at);
        Assert.Contains("HasOverride(\"tube.png\")", body);
        Assert.Contains("HasOverride(\"tube2.png\")", body);
        Assert.DoesNotContain("WalletOwnsSku", body);
    }

    [Theory]
    [InlineData("tube_neon.png")]
    [InlineData("tube2_neon.png")]
    public void The_art_ships_loose_under_resources(string name)
    {
        var root = RepoRoot();
        var file = Path.Combine(root, "Assets", name);
        Assert.True(File.Exists(file), name + " is missing");
        var head = new byte[24];
        using (var f = File.OpenRead(file)) Assert.Equal(24, f.Read(head, 0, 24));
        Assert.Equal(0x89, head[0]);
        Assert.Equal((byte)'P', head[1]);
        int w = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];
        int h = (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23];
        Assert.Equal(2048, w);
        Assert.Equal(2048, h);
        // The Avalonia head ships every Assets/*.png loose under Resources/ (Helpers.ShippedAsset), so the build output
        // beside this test carries it too.
        var csproj = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "CCP.Avalonia.csproj"));
        Assert.Contains("<Content Include=\"..\\Assets\\*.png\"", csproj);
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", name)), name + " is not in the build output");
    }

    [Fact]
    public void Every_language_has_the_row_text()
    {
        foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages"), "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var key in new[] { "tube_neon_setting", "tube_neon_setting_hint" })
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out var v), $"{Path.GetFileName(f)} lacks {key}");
                Assert.False(string.IsNullOrWhiteSpace(v.GetString()));
            }
        }
    }

    [Fact]
    public void Only_one_glass_at_a_time_on_the_companion_tab_and_the_tube_asks_for_the_neon_panes() => Run((cell, tube) =>
    {
        var meta = Path.Combine(CorePaths.UserData, "arcademy_meta.json");
        var backup = File.Exists(meta) ? File.ReadAllText(meta) : null;
        var previous = CoreModArt.OverridePathProvider;
        var requested = new System.Collections.Concurrent.ConcurrentQueue<string>();   // other art loads ask from their own threads
        var neon = cell.FindControl<CheckBox>("ChkTubeNeonGlass")!;
        var midnight = cell.FindControl<CheckBox>("ChkTubeMidnightGlass")!;
        try
        {
            // The default: off, always enabled (free), nothing changes for anyone who does not pick it.
            CoreSettings.Current.TubeNeonGlass = false;
            cell.SyncFromSettings();
            Assert.True(neon.IsEnabled);
            Assert.False(neon.IsChecked);
            Assert.False(AvatarTubeWindow.NeonGlassWanted());

            // Midnight owned and on; neon on switches midnight off, and back.
            Directory.CreateDirectory(CorePaths.UserData);
            File.WriteAllText(meta, "{\"wallet\":{\"inv\":{\"tube_midnight\":{\"n\":1}}}}");
            CoreSettings.Current.TubeMidnightGlass = true;
            cell.SyncFromSettings();
            Assert.True(midnight.IsChecked);

            neon.IsChecked = true;
            Assert.True(CoreSettings.Current.TubeNeonGlass);
            Assert.False(CoreSettings.Current.TubeMidnightGlass);
            Assert.False(midnight.IsChecked);
            Assert.True(AvatarTubeWindow.NeonGlassWanted());

            CoreModArt.OverridePathProvider = p => { requested.Enqueue(p); return null; };
            tube.SetTubeStyle(false);
            tube.SetTubeStyle(true);
            Dispatcher.UIThread.RunJobs();
            var asked = requested.ToArray();
            Assert.Contains("tube_neon.png", asked);
            Assert.Contains("tube2_neon.png", asked);
            Assert.DoesNotContain(asked, r => r.Contains("_midnight", StringComparison.Ordinal));

            midnight.IsChecked = true;
            Assert.True(CoreSettings.Current.TubeMidnightGlass);
            Assert.False(CoreSettings.Current.TubeNeonGlass);
            Assert.False(neon.IsChecked);

            // A mod that draws its own tube still wins.
            CoreSettings.Current.TubeNeonGlass = true;
            CoreModArt.OverridePathProvider = p => p == "tube2.png" ? "/mod/tube2.png" : null;
            Assert.False(AvatarTubeWindow.NeonGlassWanted());
        }
        finally
        {
            CoreModArt.OverridePathProvider = previous;
            CoreSettings.Current.TubeNeonGlass = false;
            CoreSettings.Current.TubeMidnightGlass = false;
            if (backup != null) File.WriteAllText(meta, backup); else File.Delete(meta);
        }
    });

    private static void Run(Action<WorkshopBehaviorCell, AvatarTubeWindow> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        (s.Welcomed, s.HasAcceptedAgeVerification, s.WhatMovedCardShown, s.AvatarEnabled) = (true, true, 1, true);
        s.MotionLevel = MotionLevel.Off;
        var shell = new MainShellWindow();
        try
        {
            shell.Show(); shell.ShowTab("companion");
            Dispatcher.UIThread.RunJobs();
            shell.RevealCompanionWorkshopCell(CompanionRoomAnchors.WorkshopBehaviorCell);
            Dispatcher.UIThread.RunJobs();
            var cell = shell.Named<AiPage>("CompanionAiTab")!.GetLogicalDescendants().OfType<WorkshopBehaviorCell>().Single();
            body(cell, shell.Tube!);
        }
        finally
        {
            shell.RequestExit();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = old;
        }
    });

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
