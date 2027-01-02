using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using Xunit;
using static VerifyXunit.Verifier;

namespace CCP.Avalonia.Snapshot.Tests;

public sealed class MacInkSurvey
{
    [Fact]
    public Task LocalizeDifferences() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var path = Environment.GetEnvironmentVariable("CCP_LAYOUT_REPORT");
        Assert.True(Path.IsPathFullyQualified(path!) && !File.Exists(path));
        using var log = new StreamWriter(new FileStream(path!, FileMode.CreateNew));
        RenderProof.Rendering = true;
        typeof(VerifiedRowSnapshotTests).GetMethod("SetUpOnce", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        void Row(Window view, string name)
        {
            try
            {
                view.Show();
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.RunJobs();
                var root = Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,
                    "Tests", "CCP.Avalonia.Snapshot.Tests", "Snapshots", name);
                using var baseline = SkiaSharp.SKBitmap.Decode(root + ".verified.png");
                using var actual = SkiaSharp.SKBitmap.Decode(root + ".received.png");
                Assert.NotNull(baseline);
                Assert.NotNull(actual);
                Assert.Equal(baseline.Width, actual.Width);
                Assert.Equal(baseline.Height, actual.Height);
                var regions = view.GetVisualDescendants().OfType<TextBlock>()
                    .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0)
                    .Select(b => new Rect(b.TranslatePoint(default, view)!.Value, b.Bounds.Size)).ToArray();
                var scaleX = actual.Width / view.ClientSize.Width;
                var scaleY = actual.Height / view.ClientSize.Height;
                Assert.Equal(scaleX, scaleY, 2);
                var area = new int[2];
                var changed = new int[2];
                var strong = new int[2];
                var error = new long[2];
                int alpha = 0;
                for (int y = 0; y < actual.Height; y++)
                for (int x = 0; x < actual.Width; x++)
                {
                    var p = new Point((x + 0.5) / scaleX, (y + 0.5) / scaleY);
                    int inside = 0;
                    foreach (var r in regions) if (r.Contains(p)) { inside = 1; break; }
                    area[inside]++;
                    var a = baseline.GetPixel(x, y);
                    var b = actual.GetPixel(x, y);
                    var d = Math.Max(Math.Abs(a.Red-b.Red), Math.Max(Math.Abs(a.Green-b.Green), Math.Abs(a.Blue-b.Blue)));
                    if (a.Alpha != b.Alpha) alpha++;
                    if (d != 0) changed[inside]++;
                    if (d > 12) strong[inside]++;
                    error[inside] += d;
                }
                log.WriteLine($"INK {name} {actual.Width}x{actual.Height} labels={regions.Length} alpha={alpha}");
                for (int zone = 0; zone < 2; zone++)
                    log.WriteLine($"INK inside={zone} area={area[zone]} changed={changed[zone]} over12={strong[zone]} total={error[zone]}");
            }
            finally { view.Close(); }
        }
        Row(new LayeredAudioWindow(), "win-layered-audio");
        Row(new ModManagerDialog(), "release-content-mod-manager-rows");
        return Task.CompletedTask;
    });
}
