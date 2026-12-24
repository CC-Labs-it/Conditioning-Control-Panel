using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The two leaks found on 24 December 2026 on the Studio pages (34 GB after two hours): a drop-down's closed box drawn
/// from a VisualBrush makes a new GPU texture on every frame, and so does every animated line, wave or curve.</summary>
public sealed class GpuLeakGuardTests
{
    [Fact]
    public Task A_drop_down_with_a_control_as_its_choice_draws_its_closed_box_once() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var combo = new ComboBox();
        foreach (var word in new[] { "Fade", "Burst" }) combo.Items.Add(new ComboBoxItem { Content = new TextBlock { Text = word } });
        var window = new Window { Content = combo, Width = 300, Height = 120 };
        try
        {
            window.Show();
            foreach (var i in new[] { 0, 1, 0 })
            {
                combo.SelectedIndex = i;
                Dispatcher.UIThread.RunJobs();
                var box = Assert.IsType<Rectangle>(combo.SelectionBoxItem);
                Assert.IsType<VisualBrush>(box.Fill);
                Assert.IsType<BitmapCache>(box.CacheMode);
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    private static string Here([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;

    /// <summary>A drawing that animates by itself must also clear up behind itself.</summary>
    [Fact]
    public void Every_custom_drawing_sweeps_the_used_up_textures()
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(Here(), "..", "..", "CCP.Avalonia"));
        var lease = new Regex(@"\.Lease\(\)");
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar) && !f.Contains(System.IO.Path.DirectorySeparatorChar + "bin" + System.IO.Path.DirectorySeparatorChar))
            .Select(f => (Name: System.IO.Path.GetFileName(f), Text: File.ReadAllText(f))).Where(f => lease.IsMatch(f.Text)).ToArray();
        Assert.True(files.Length >= 20, $"only {files.Length} drawings found: the scan reads the wrong folder");
        // SoftwareRender only asks which adapter draws.
        Assert.Empty(files.Where(f => f.Name != "SoftwareRender.cs" && lease.Matches(f.Text).Count > Regex.Matches(f.Text, @"GpuSweep\.Tick\(|void Tick\(GRContext").Count).Select(f => f.Name));
    }

    [Fact]
    public void The_sweep_clears_by_age_so_a_finished_shape_that_still_has_an_owner_goes_too()
    {
        var text = File.ReadAllText(System.IO.Path.Combine(Here(), "..", "..", "CCP.Avalonia", "Platform", "GpuSweep.cs"));
        Assert.Contains("PurgeUnusedResources(UnusedMs)", text);
        Assert.DoesNotContain("PurgeUnlockedResources", text);
    }

    [Fact]
    public Task The_sweep_pixel_stops_with_its_window() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var pixel = new GpuSweepPixel();
        var window = new Window { Content = pixel, Width = 100, Height = 60 };
        window.Show();
        Assert.True(pixel.IsBeating);
        window.Close();
        Assert.False(pixel.IsBeating);
        return Task.CompletedTask;
    });

    [Fact]
    public void Software_drawing_has_nothing_to_sweep() => GpuSweep.Tick(null);
}
