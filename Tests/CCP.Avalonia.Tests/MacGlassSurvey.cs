using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Localization;

namespace CCP.Avalonia.Tests;

public sealed class MacGlassSurvey
{
    [Fact]
    public Task InspectBroadcast() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
        string root = Environment.GetEnvironmentVariable("CCP_TRAFFIC")!;
        Assert.True(Path.IsPathFullyQualified(root));
        using var report = new StreamWriter(Path.Combine(root, "shop.txt"));
        var old = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            foreach (var lang in new[] { "en", "ja", "ko", "zh-CN" })
            {
                LocalizationManager.Instance.SetLanguage(lang);
                foreach (int width in new[] { 60, 152 })
                {
                    var h = width * 137.0 / 152;
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Width = width * 3, Height = Math.Ceiling(h) };
                    for (int item = 0; item < 3; item++)
                    {
                        var canvas = new Canvas { Width = width, Height = h };
                        _ = new ShopPainter(canvas, item);
                        row.Children.Add(canvas);
                    }
                    row.Measure(new Size(width * 3, Math.Ceiling(h)));
                    row.Arrange(new Rect(0, 0, width * 3, Math.Ceiling(h)));
                    foreach (var c in row.Children.Cast<Canvas>())
                    {
                        var lines = c.Children.OfType<TextBlock>().ToArray();
                        var gaps = lines.Zip(lines.Skip(1), (a,b) => Canvas.GetTop(b) - Canvas.GetTop(a) - a.Bounds.Height);
                        var gap = gaps.Append(h - Canvas.GetTop(lines[^1]) - lines[^1].Bounds.Height).Min();
                        report.WriteLine(FormattableString.Invariant($"GLASS {lang} {width} {gap:F3} ") +
                            string.Join(" ", lines.Select(t => FormattableString.Invariant($"{Canvas.GetTop(t):F3}/{t.Bounds.Height:F3}"))));
                    }
                    if (lang != "zh-CN") continue;
                    int scale = width == 60 ? 4 : 2;
                    using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
                        new PixelSize(width * 3 * scale, (int)Math.Ceiling(h) * scale), new Vector(96 * scale, 96 * scale));
                    bmp.Render(row);
                    using var output = new FileStream(Path.Combine(root, "glass-" + width + ".png"), FileMode.CreateNew);
                    bmp.Save(output);
                }
            }

            foreach (var type in new[] { typeof(LibVLCSharp.Shared.LibVLC), typeof(global::Avalonia.Platform.AppleWKWebViewEnvironmentRequestedEventArgs) })
                foreach (var method in type.GetMethods().Where(m => m.DeclaringType == type && (m.Name.Contains("Audio") || type.Name.StartsWith("Apple"))))
                    report.WriteLine("SURVEY " + type.Name + " " + method);
        }
        finally { LocalizationManager.Instance.SetLanguage(old); }
        return Task.CompletedTask;
    });
}
