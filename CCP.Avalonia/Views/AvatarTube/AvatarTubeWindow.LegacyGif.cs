// WPF AvatarTubeWindow.Avatar.cs:274-386, 444-455, 673-684 and Windowing.cs:1291-1381, 1520.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Serilog;
using FxEnv = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private bool _useAnimatedAvatar;
    private RainClipPlayer? _legacyGifPlayer;
    private int _legacyGifGeneration;
    private Task _legacyGifLoadTask = Task.CompletedTask;

    internal bool IsLegacyGifActive => _useAnimatedAvatar;
    internal RainClipPlayer? LegacyGifPlayer => _legacyGifPlayer;
    internal Task LegacyGifLoadTask => _legacyGifLoadTask;

    // WPF Avatar.cs:274-289: mod override first, then shipped Resources/animated{set}_1.gif.
    internal bool HasAnimatedAvatar(int setNumber) => ResolveLegacyGifUri(setNumber) != null;

    private static Uri? ResolveLegacyGifUri(int setNumber)
    {
        try
        {
            var name = $"animated{setNumber}_1.gif";
            if (CoreModArt.OverridePath(name) is { Length: > 0 } path && File.Exists(path)) return new Uri(path, UriKind.Absolute);
            return Helpers.ShippedAsset.ResolveUri(name);
        }
        catch { return null; }
    }

    private void WatchLegacyGifVisibility()
    {
        if (OperatingSystem.IsLinux()) FxEnv.MotionGateChanged += SyncLegacyGifPause;
        PropertyChanged += OnLegacyGifVisibilityPropertyChanged;
        if (_parentWindow != null) _parentWindow.PropertyChanged += OnLegacyGifVisibilityPropertyChanged;
    }

    private void OnLegacyGifVisibilityPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) SyncLegacyGifPause();
    }

    // WPF Windowing.cs:1291-1381: pause hidden or attached-parent minimized; detached stays animated (#744).
    private bool ShouldAnimateLegacyGif() =>
        IsVisible && WindowState != WindowState.Minimized
        && (!_isAttached || _parentWindow is null || (!FxEnv.SoftwareIdle && _parentWindow.IsVisible && _parentWindow.WindowState != WindowState.Minimized));

    private void SyncLegacyGifPause() { if (_useAnimatedAvatar) { if (ShouldAnimateLegacyGif()) ResumeAvatarGif(); else PauseAvatarGif(); } }
    private void PauseAvatarGif() { if (_useAnimatedAvatar) _legacyGifPlayer?.Pause(); }
    private void ResumeAvatarGif() { if (_useAnimatedAvatar) _legacyGifPlayer?.Resume(); }

    // WPF Avatar.cs:295-331: loop animated{set}_1.gif forever; fall back to static poses on failure.
    private Task LoadLegacyGifAsync(int setNumber)
    {
        if (_avatarSetsClosed || IsPortraitMode || ResolveLegacyGifUri(setNumber) is not { } uri) return Task.CompletedTask;
        int gen = ++_legacyGifGeneration;
        _legacyGifPlayer?.Dispose();
        _useAnimatedAvatar = true; _poseTimer.Stop();
        var image = this.FindControl<Image>("ImgAvatarAnimated")!;
        var player = _legacyGifPlayer = new RainClipPlayer(image) { Loop = true };
        if (!ShouldAnimateLegacyGif()) player.Pause();
        return _legacyGifLoadTask = FinishLegacyGifLoadAsync(player, image, uri, setNumber, gen);
    }

    private async Task FinishLegacyGifLoadAsync(RainClipPlayer player, Image image, Uri uri, int setNumber, int gen)
    {
        try { await player.Load(uri); }
        catch (Exception ex) { Log.Warning("Failed to load animated avatar {Set}: {Error}", setNumber, ex.Message); }
        if (gen != _legacyGifGeneration || _avatarSetsClosed || !ReferenceEquals(player, _legacyGifPlayer)) { player.Dispose(); return; }
        if (!player.IsReady) { Log.Warning("Failed to load animated avatar {Set}: not decodable", setNumber); FallbackFromLegacyGif(); return; }
        _poseTimer.Stop(); _imgAvatar.IsVisible = false;
        image.Transitions = null; image.Tag = null; image.Opacity = 1; image.IsVisible = true;
        ApplyTubeLayoutOffsets(); SyncLegacyGifPause();
        Log.Information("Loaded animated avatar: animated{Set}_1.gif", setNumber);
    }

    private void FallbackFromLegacyGif() { StopLegacyGif(); ShowCurrentPose(); if (!_avatarSetsClosed && !IsPortraitMode && _avatarPoses.Count(p => p != null) > 1) _poseTimer.Start(); }

    // WPF Avatar.cs:336-356: clear and reload the looping GIF every 4 clicks.
    internal void RefreshAvatarAnimation()
    {
        if (!_useAnimatedAvatar || _avatarSetsClosed) return;
        if (ResolveLegacyGifUri(_currentAvatarSet) == null) { FallbackFromLegacyGif(); return; }
        _ = LoadLegacyGifAsync(_currentAvatarSet);
        Log.Debug("Refreshed avatar animation");
    }

    private void StopLegacyGif()
    {
        ++_legacyGifGeneration;
        if (!_useAnimatedAvatar && _legacyGifPlayer == null) return;
        _useAnimatedAvatar = false;
        _legacyGifPlayer?.Dispose(); _legacyGifPlayer = null;
        if (this.FindControl<Image>("ImgAvatarAnimated") is { } animated) { animated.IsVisible = false; animated.Source = null; }
        _imgAvatar.IsVisible = true;
    }

    private void ReleaseLegacyGif()
    {
        if (OperatingSystem.IsLinux()) FxEnv.MotionGateChanged -= SyncLegacyGifPause;
        PropertyChanged -= OnLegacyGifVisibilityPropertyChanged;
        if (_parentWindow != null) _parentWindow.PropertyChanged -= OnLegacyGifVisibilityPropertyChanged;
        StopLegacyGif();
    }
}
