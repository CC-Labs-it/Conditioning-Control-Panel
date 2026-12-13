using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>A test clock stepped by hand (P08).</summary>
internal sealed class SteppedTime : TimeProvider
{
    private long _now = TimeSpan.FromSeconds(10).Ticks;
    public override long GetTimestamp() => _now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Advance(TimeSpan by) => _now += by.Ticks;
}

/// <summary>A frame source stepped by the test.</summary>
internal sealed class FakeFrames : IFrameSource
{
    private readonly List<Action<TimeSpan>> _subs = new();
    public int Count => _subs.Count;
    public void Subscribe(Action<TimeSpan> onFrame) { if (!_subs.Contains(onFrame)) _subs.Add(onFrame); }
    public void Unsubscribe(Action<TimeSpan> onFrame) => _subs.Remove(onFrame);
    public void Frame(TimeSpan t) { foreach (var s in _subs.ToArray()) s(t); }

    /// <summary>Deliver <paramref name="seconds"/> of frames at <paramref name="hz"/>, starting at <paramref name="startMs"/>.</summary>
    public void Run(double hz, double seconds, double startMs = 1000)
    {
        int n = (int)Math.Round(hz * seconds);
        for (int i = 0; i < n; i++) Frame(TimeSpan.FromMilliseconds(startMs + i * 1000.0 / hz));
    }
}

/// <summary>From trunk TransformTweenTests (c18c2d8bb). Animation.RunAsync on a Transform object
/// throws (TransformAnimator casts to Visual), which is why the OG spin and the vault breath were
/// inert; they now run on BeatLoop.</summary>
public sealed class AnimationOnTransformTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public Task AnimationRunAsyncOnATransformStillThrows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var anim = new Animation { Duration = TimeSpan.FromMilliseconds(100) };
        anim.Children.Add(new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RotateTransform.AngleProperty, 10.0) } });
        // If Avalonia ever learns this, a Transform loop could go back to an Animation.
        Assert.ThrowsAny<InvalidCastException>(() => { _ = anim.RunAsync(new RotateTransform()); });
        return Task.CompletedTask;
    });

    /// <summary>The second spelling of the trap (preview bug 32): keyframes that set <c>RenderTransform</c> itself to a
    /// <c>TransformOperations</c> value. Avalonia has no animator for that property, so the task faults ("No animator
    /// registered for the property RenderTransform") and, discarded with <c>_ =</c>, lands in the crash log while the
    /// control never moves. The winter gift present threw this on every wiggle in both testers' logs.</summary>
    [Fact]
    public Task KeyframesOnRenderTransformStillFault() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var anim = new Animation { Duration = TimeSpan.FromMilliseconds(100) };
        anim.Children.Add(new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.RenderTransformProperty, global::Avalonia.Media.Transformation.TransformOperations.Parse("rotate(10deg)")) } });
        // If Avalonia ever learns this, the scan below can relax.
        await Assert.ThrowsAnyAsync<Exception>(() => anim.RunAsync(new global::Avalonia.Controls.Border()));
    });

    private static readonly Regex CsComments = new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline);
    private static readonly Regex RenderTransformKeyframe = new(@"new\s+Setter\s*\(\s*(Visual\s*\.\s*)?RenderTransformProperty\b");

    /// <summary>The two Assets tab animations the round 3 review named (preview bug 49): the official note's landing, which
    /// was the one known file and now lands on a BeatLoop, and the Media Log pulse, which animates Opacity only.</summary>
    private static readonly string[] AssetsTabAnimations =
    {
        "Views/Tabs/AssetsTabView.OfficialNoteLanding.cs",
        "Views/Tabs/AssetsTabView.axaml.cs",
    };

    /// <summary>No keyframe animation in the Avalonia head sets RenderTransform (preview bugs 32 and 49), with no file
    /// excused. The behaviour pin above shows Avalonia refuses it; before this scan nothing read the source for that
    /// spelling, which is how WinterGiftButton and the official note's landing shipped with it.</summary>
    [Fact]
    public void NoKeyframeSetsRenderTransform()
    {
        var head = Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "CCP.Avalonia");
        var sep = Path.DirectorySeparatorChar;
        var scanned = Directory.EnumerateFiles(head, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .ToDictionary(f => Path.GetRelativePath(head, f).Replace('\\', '/'), f => CsComments.Replace(File.ReadAllText(f), ""));
        foreach (var file in AssetsTabAnimations)
            Assert.True(scanned.ContainsKey(file), "The scan no longer reads " + file);
        var hits = scanned.Where(kv => RenderTransformKeyframe.IsMatch(kv.Value)).Select(kv => kv.Key).ToList();
        Assert.True(hits.Count == 0, "Keyframes on RenderTransform fault at run time; drive the transform from a BeatLoop: " + string.Join(", ", hits));
        Assert.Matches(RenderTransformKeyframe, "Setters = { new Setter(RenderTransformProperty, TransformOperations.Parse(\"rotate(9deg)\")) },");
        Assert.Matches(RenderTransformKeyframe, "new Setter(Visual.RenderTransformProperty, ops)");
        Assert.DoesNotMatch(RenderTransformKeyframe, "new TransformOperationsTransition { Property = Visual.RenderTransformProperty }");
    }

    /// <summary>The Media Log pulse (AssetsTabView.axaml.cs PulseMediaLogIfUnseen) runs Animation.RunAsync on the button
    /// itself with Opacity keyframes only, which Avalonia does animate: unlike the landing above, its task runs and does
    /// not fault (checked for preview bug 49).</summary>
    [Fact]
    public Task MediaLogPulseRunsOnTheButtonWithoutFault() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var pulse = ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView.MediaLogPulseAnimation();
        Assert.All(pulse.Children.SelectMany(k => k.Setters).OfType<Setter>(), s => Assert.Equal(Visual.OpacityProperty, s.Property));
        var button = new global::Avalonia.Controls.Button();
        var window = new global::Avalonia.Controls.Window { Content = button };
        using var stop = new System.Threading.CancellationTokenSource();
        try
        {
            window.Show();
            var run = pulse.RunAsync(button, stop.Token);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(run.IsFaulted, run.Exception?.ToString());
        }
        finally
        {
            stop.Cancel();
            window.Close();
        }
        return Task.CompletedTask;
    });
}
