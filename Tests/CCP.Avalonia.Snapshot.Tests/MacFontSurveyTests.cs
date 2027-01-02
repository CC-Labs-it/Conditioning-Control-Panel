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

public sealed class MacFontSurveyTests
{
    [Theory]
    [InlineData("win-layered-audio")]
    [InlineData("release-content-mod-manager-rows")]
    public Task TestExplicitTextMode(string row) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        RenderProof.Rendering = true;
        typeof(VerifiedRowSnapshotTests).GetMethod("SetUpOnce", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        var mode = Enum.Parse<TextRenderingMode>(Environment.GetEnvironmentVariable("CCP_TEST_TEXT_MODE")!);
        Window view = row == "win-layered-audio" ? new LayeredAudioWindow() : new ModManagerDialog();
        try
        {
            RenderOptions.SetTextRenderingMode(view, mode);
            view.Show();
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
            await Verify(view).UseDirectory("Snapshots").UseFileName(row);
        }
        finally { await Dispatcher.UIThread.InvokeAsync(view.Close); }
    });

    [Fact]
    public Task InspectIsolatedRows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var path = Environment.GetEnvironmentVariable("CCP_LAYOUT_REPORT");
        Assert.True(Path.IsPathFullyQualified(path!) && !File.Exists(path));
        using var log = new StreamWriter(new FileStream(path!, FileMode.CreateNew));
        RenderProof.Rendering = true;
        typeof(VerifiedRowSnapshotTests).GetMethod("SetUpOnce", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        log.WriteLine("SURVEY options " + string.Join(" ", typeof(RenderOptions).GetMethods()
            .Where(m => m.Name.StartsWith("Set") && m.GetParameters().Length == 2).Select(m =>
            {
                var t = m.GetParameters()[1].ParameterType;
                return m.Name + "=" + (t.IsEnum ? string.Join(",", Enum.GetNames(t)) : t.Name);
            })));
        foreach (var weight in new[] { FontWeight.Normal, FontWeight.SemiBold, FontWeight.Bold })
        {
            var face = new Typeface(FontManager.Current.DefaultFontFamily, FontStyle.Normal, weight);
            if (FontManager.Current.TryGetGlyphTypeface(face, out var glyph))
            {
                var metrics = (object)glyph!.Metrics;
                var name = glyph.FamilyName;
                log.WriteLine($"SURVEY font {weight} {name} " + string.Join(" ",
                    metrics.GetType().GetProperties().Where(x => x.PropertyType.IsPrimitive)
                        .Select(p => p.Name + "=" + p.GetValue(metrics))));
            }
        }
        foreach (var scalar in new[] { 0x2740, 0x1F3A7, 0x25B6 })
            if (FontManager.Current.TryMatchCharacter(scalar, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, null, null, out var type))
                log.WriteLine($"SURVEY char {scalar} {type.FontFamily.Name}");
        void Row(Window window)
        {
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.RunJobs();
                log.WriteLine($"SURVEY row {window.GetType().Name} {window.ClientSize} {window.RenderScaling}");
                int i = 0;
                foreach (var label in window.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible))
                {
                    if (i >= 200) break;
                    var size = label.FontSize;
                    var where = label.TranslatePoint(default, window);
                    var family = label.FontFamily.Name;
                    if (FontManager.Current.TryGetGlyphTypeface(new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), out var glyph))
                        family = glyph!.FamilyName;
                    log.WriteLine($"SURVEY item {i++} {family} {size} {label.FontWeight} {where} {label.Bounds.Size} {label.TextLayout.TextLines.Count}");
                }
                Assert.True(i > 0);
            }
            finally { window.Close(); }
        }
        Row(new LayeredAudioWindow());
        Row(new ModManagerDialog());
        return Task.CompletedTask;
    });
}
