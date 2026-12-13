using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using IFrameSource = ConditioningControlPanel.Avalonia.Controls.Fx.IFrameSource;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Services.Possession;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// ccp-bugs 1877: retitle covers the title bar text and finds it by name, so the director cannot keep the
/// text haunts (typo, rewrite, glyph rot) off it. Whatever overlaps there, the session end gives back the
/// real title, never the haunted line.
/// </summary>
public class PossessionTextOverlapTests
{
    // "Pause" is in the rewrite pools, so all three text haunts have something to change.
    private const string Original = "Pause";

    private sealed class Frames : IFrameSource
    {
        private readonly List<Action<TimeSpan>> _callbacks = new();
        public void Subscribe(Action<TimeSpan> callback) => _callbacks.Add(callback);
        public void Unsubscribe(Action<TimeSpan> callback) => _callbacks.Remove(callback);
        public void At(double ms) { foreach (var callback in _callbacks.ToArray()) callback(TimeSpan.FromMilliseconds(ms)); }
    }

    private sealed class Host(Window window) : IAvaloniaPossessionHost
    {
        public Window? PossessionWindow => window;
        public Canvas? GhostLayer => null;
        public IFrameSource PossessionFrames => throw new NotSupportedException();
        public PossessionRuntime PossessionEffectRuntime => throw new NotSupportedException();
        public Point PointerPosition => default;
        public PossessionPointer PossessionPointer { get; } = new();
        public Rect? BoundsOnGhostLayer(Control element) => null;
        public IReadOnlyList<PossessionTarget> Targets => Array.Empty<PossessionTarget>();
        public bool IsUsable => true;
    }

    private sealed class Attribution : IPossessionAttribution
    {
        public Task ChargeAsync(object target, CancellationToken ct, int durationMs = 400) => Task.CompletedTask;
        public IDisposable Possess(object target) => new CancellationTokenSource();
        public void EdgePulse(double strength) { }
        public bool AnyPossessed => false;
        public void ReleaseAll() { }
    }

    private sealed record Room(TextBlock Title, Frames Frames, PossessionRuntime Runtime, HeadEffect Haunt,
        RetitleEffect Retitle, PossessionContext Context, string Original = PossessionTextOverlapTests.Original)
    {
        public bool StartHaunt() => Runtime.TryApply(Haunt, new(Title, PossessionRole.Label, "title"), directed: true);

        public void StartRetitle()
        {
            Assert.True(Retitle.CanApply(Context, null));
            Retitle.ApplyAsync(Context, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotEqual(Original, Title.Text);
            Assert.NotEqual(Original, Context.Host is IAvaloniaPossessionHost { PossessionWindow: { } w } ? w.Title : null);
        }

        public void EndRetitle() => Retitle.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
        public void EndHaunt() => Runtime.Return(Haunt, TimeSpan.Zero).GetAwaiter().GetResult();
    }

    private static void InRoom(string hauntId, Action<Room> body, string original = Original) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();

        var title = new TextBlock { Name = "TxtTitleBarVersion", Text = original, Width = 200, Height = 30 };
        var window = new Window { Width = 400, Height = 300, Title = original, Content = title };
        var scope = new NameScope();
        NameScope.SetNameScope(window, scope);
        scope.Register(title.Name!, title);
        var frames = new Frames();
        var runtime = new PossessionRuntime(frames, rng: new Random(7));
        var retitle = new RetitleEffect();
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            body(new Room(title, frames, runtime, PossessionRuntime.CreateAll().Single(e => e.Id == hauntId), retitle,
                new PossessionContext
                {
                    Host = new Host(window), Attribution = new Attribution(), Rung = PossessionRung.Collapse,
                    Intensity = PossessionIntensity.FullDoki, Photosafe = false, Rng = new Random(1),
                    ElapsedFraction = .7, Remaining = TimeSpan.FromMinutes(5), Name = (_, _) => { }
                }, original));
            Assert.Equal(original, window.Title);
        }
        finally
        {
            runtime.UndoAll();
            retitle.UndoAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>The tester's order: the line is already up when the second haunt picks the same text.</summary>
    [Theory]
    [InlineData("glyphrot")]
    [InlineData("typo")]
    [InlineData("rewrite")]
    public void AHauntPickedWhileTheLineIsUpLeavesTheRealTitle(string hauntId) => InRoom(hauntId, room =>
    {
        room.StartRetitle();
        var line = room.Title.Text;
        bool took = room.StartHaunt();
        room.Frames.At(0); room.Frames.At(60); room.Frames.At(120);
        Assert.Equal(line, room.Title.Text);

        room.EndHaunt();
        room.EndRetitle();
        Assert.Equal(Original, room.Title.Text);
        Assert.False(took);
    });

    /// <summary>The other order: a haunt is halfway through the title when the line lands on top of it.</summary>
    [Theory]
    [InlineData("glyphrot", true)]
    [InlineData("glyphrot", false)]
    [InlineData("typo", true)]
    [InlineData("typo", false)]
    [InlineData("rewrite", true)]
    [InlineData("rewrite", false)]
    public void AHauntCoveredHalfwayLeavesTheRealTitle(string hauntId, bool hauntEndsFirst) => InRoom(hauntId, room =>
    {
        Assert.True(room.StartHaunt());
        room.Frames.At(0); room.Frames.At(60);
        Assert.NotEqual(Original, room.Title.Text);

        room.StartRetitle();
        var line = room.Title.Text;
        room.Frames.At(120);
        Assert.Equal(line, room.Title.Text);

        if (hauntEndsFirst) { room.EndHaunt(); room.EndRetitle(); }
        else { room.EndRetitle(); room.EndHaunt(); }
        Assert.Equal(Original, room.Title.Text);
    });

    /// <summary>A title the app itself changed under both haunts is newer than our copy and stays.</summary>
    [Fact]
    public void ANewerTitleWrittenUnderBothHauntsWins() => InRoom("glyphrot", room =>
    {
        Assert.True(room.StartHaunt());
        room.Frames.At(0); room.Frames.At(60);
        room.StartRetitle();
        room.Title.Text = "New title";
        room.Frames.At(120);
        room.EndRetitle();
        room.EndHaunt();
        Assert.Equal("New title", room.Title.Text);
    });

    /// <summary>The PREVIEW marker (owner's call): it is part of the title bar text, so a Lockdown retitle and a text haunt
    /// on the same label both end with the marker back, in the title bar and in the window title.</summary>
    [Theory]
    [InlineData("glyphrot", true)]
    [InlineData("glyphrot", false)]
    [InlineData("typo", true)]
    [InlineData("typo", false)]
    public void ThePreviewMarkerComesBackAfterARetitleAndAHaunt(string hauntId, bool hauntEndsFirst)
    {
        var preview = global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.ShellTitle("7.4.8", preview: true);
        Assert.Equal("Conditioning Control Panel v7.4.8 PREVIEW", preview);
        Assert.Equal("Conditioning Control Panel v7.4.8", global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.ShellTitle("7.4.8", preview: false));
        InRoom(hauntId, room =>
        {
            Assert.True(room.StartHaunt());
            room.Frames.At(0); room.Frames.At(60);
            room.StartRetitle();
            Assert.DoesNotContain("PREVIEW", room.Title.Text);   // the haunt's line covers the whole label
            room.Frames.At(120);
            if (hauntEndsFirst) { room.EndHaunt(); room.EndRetitle(); }
            else { room.EndRetitle(); room.EndHaunt(); }
            Assert.Equal(preview, room.Title.Text);
        }, preview);
    }
}
