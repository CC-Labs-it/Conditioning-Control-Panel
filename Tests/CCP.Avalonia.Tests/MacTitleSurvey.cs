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

using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;

namespace CCP.Avalonia.Tests;

public sealed class MacTitleSurvey
{
    [Fact]
    public void ShowHeaderAtMinimumWidth() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        string root = Environment.GetEnvironmentVariable("CCP_TRAFFIC")!;
        Assert.True(Path.IsPathFullyQualified(root));
        var old = LocalizationManager.Instance.CurrentLanguage;
        var shell = new MainShellWindow();
        try
        {
            shell.Width = shell.MinWidth;
            shell.Height = shell.MinHeight;
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var bar = shell.FindControl<Border>("TitleBarBorder")!;
            string[] windows = { "BtnClose", "BtnMinimize", "BtnMaximize" };
            string[] indicators = { "TakeoverActivePill", "MicActivePill", "WebcamActivePill" };
            using var log = new StreamWriter(Path.Combine(root, "header.txt"));
            foreach (string lang in new[] { "en", "de", "zh-CN" })
            {
                LocalizationManager.Instance.SetLanguage(lang);
                Dispatcher.UIThread.RunJobs();
                // Layout samples only. No actions, grants, or device access.
                foreach (var name in indicators) shell.FindControl<Border>(name)!.IsVisible = true;
                shell.UpdateLayout();
                var controls = windows.Concat(new[]{"TxtTitleBarVersion"}).Concat(indicators)
                    .Append("BtnTitleBarBugReport").Select(n => shell.FindControl<Control>(n)!).ToArray();
                var areas = controls.Select(c => new Rect(c.Bounds.Size)
                    .TransformToAABB(c.TransformToVisual(bar)!.Value)).ToArray();
                log.WriteLine("HEADER " + lang + " " + bar.Bounds.Size + " " +
                    string.Join(" ", areas.Select(a => FormattableString.Invariant($"{a.X:F1}/{a.Width:F1}"))));
                var w = (int)Math.Ceiling(bar.Bounds.Width);
                var h = (int)Math.Ceiling(bar.Bounds.Height);
                using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(w,h));
                bmp.Render(bar);
                using var output = new FileStream(Path.Combine(root,"header-" + lang + ".png"), FileMode.CreateNew);
                bmp.Save(output);
                Assert.All(areas.Take(3), r => Assert.True(r.Width >= 22 && r.Height >= 22));
                Assert.All(areas, r => Assert.True(r.X >= 0 && r.Right <= bar.Bounds.Width + .01));
                var sorted = areas.OrderBy(r => r.X).ToArray();
                for (int i = 1; i < sorted.Length; i++)
                    Assert.True(sorted[i - 1].Right <= sorted[i].X + .01);
            }
        }
        finally { shell.Close(); LocalizationManager.Instance.SetLanguage(old); }
    });
}
