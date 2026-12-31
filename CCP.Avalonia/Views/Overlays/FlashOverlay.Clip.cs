using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Flash;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

internal static partial class FlashOverlay
{
    private sealed class ClipState
    {
        internal readonly FlashOverlayWindow Window;
        internal readonly Bitmap Poster;
        internal readonly string Path;
        internal readonly int Width;
        internal readonly double Speed;
        internal FlashClipPlayer? Player;
        internal bool Attempted, Refused;
        internal ClipState(FlashOverlayWindow window, Bitmap poster, string path, int width, double speed)
            => (Window, Poster, Path, Width, Speed) = (window, poster, path, width, speed);
    }
    private static readonly List<ClipState> Clips = new();
    private static BeatLoop? _clipLoop;
    private static FlashOverlayWindow? _clipOwner;

    internal static void StartClip(FlashOverlayWindow window, Bitmap poster, string? path, int width, double speed)
    {
        if (string.IsNullOrEmpty(path)) return;
        var state = new ClipState(window, poster, path, width, speed);
        Clips.Add(state);
        window.Closed += (_, _) =>
        {
            Clips.Remove(state);
            state.Player?.Dispose();
            // A Deck card that flipped carries one handler per face it played: the beat moves on with the last.
            if (_clipOwner == window && !Clips.Exists(c => ReferenceEquals(c.Window, window)))
            {
                _clipLoop?.Stop(); _clipLoop = null; _clipOwner = null;
                if (Clips.Count > 0) StartClipBeat(Clips[0].Window);
            }
        };
        if (_clipLoop == null) StartClipBeat(window);
        ClipTick();
    }

    /// <summary>WPF ApplyDeckSwap (FlashService.cs:3012-3015): a Deck card's face changed, so the clip of the old face
    /// stops and is let go (its file stays the clip set's to release). The window keeps the beat while it lives.</summary>
    internal static void StopClip(FlashOverlayWindow window)
    {
        for (var i = Clips.Count - 1; i >= 0; i--)
        {
            var state = Clips[i];
            if (!ReferenceEquals(state.Window, window)) continue;
            Clips.RemoveAt(i);
            state.Player?.Dispose();
            state.Player = null;
        }
    }

    /// <summary>A decoded poster carries its online clip until a window takes it (WPF LoadedImageData.ClipPath).</summary>
    internal static void TagClip(Bitmap poster, string clipPath) => ClipPaths.AddOrUpdate(poster, new ClipPathRecord(clipPath));

    /// <summary>Test seam: the clip this window plays or waits to play, if any.</summary>
    internal static string? ClipPathOf(FlashOverlayWindow window) => Clips.Find(c => ReferenceEquals(c.Window, window))?.Path;

    private static void StartClipBeat(FlashOverlayWindow owner)
    {
        _clipOwner = owner;
        var first = true; // Start invokes the callback synchronously, even during CloseAll.
        // A staged flash window is never shown (its picture rides StageWindow), and overlay windows are
        // ShowActivated=false, so bind the beat to the visible host with pauseWhenInactive: false.
        _clipLoop = new BeatLoop((global::Avalonia.Visual?)owner.StageWindow ?? owner,
            _ => { if (first) first = false; else ClipTick(); },
            TimeSpan.FromMilliseconds(50), pauseWhenInactive: false);
        _clipLoop.Start();
    }

    private static readonly List<ClipState> ClipScratch = new();
    private static void TryStartClip(ClipState s) { s.Player = FlashClipPlayer.TryStart(s.Path, s.Width, s.Speed, s.Window.SetPicture, () => s.Window.SetPicture(s.Poster), out var atCap, flash: true); (s.Attempted, s.Refused) = FlashClipUpgrade.AfterTry(s.Player != null, atCap); }

    internal static void ClipTick()
    {
        ClipScratch.Clear();
        for (var i = 0; i < Clips.Count; i++) ClipScratch.Add(Clips[i]);
        for (var i = 0; i < ClipScratch.Count; i++)
        {
            var state = ClipScratch[i];
            bool showing = !state.Window.IsFadingOut && state.Window.Exit == null && state.Window.Shatter == null;
            if (state.Player is { } player)
            {
                player.Evictable = FlashClipUpgrade.Evictable(showing);
                if (player.IsDisposed)
                {
                    state.Window.SetPicture(state.Poster);
                    if (FlashClipUpgrade.Reclaim(true, true, showing))
                    { state.Player = null; state.Attempted = false; state.Refused = true; }
                }
            }
            if (FlashClipUpgrade.ShouldTryStart(true, true, showing, state.Player != null,
                    state.Attempted, state.Refused, FlashClipPlayer.CanStartFlash))
                TryStartClip(state);
        }
        ClipScratch.Clear();
    }
}
