using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Video;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// WPF VideoService.Controls.cs + Windows/VideoControlsOverlay.cs (5a3e335ff, 74dcf0445, 51287db40,
    /// e3bba7adf): the mute and close buttons in the top-right corner of every mandatory video window,
    /// shown once the clip is playing. WPF needed a separate owned window (LibVLC is a child HWND);
    /// here the clip is an Image, so the buttons sit inside each screen's window and go with it.
    ///   * CLOSE is the non-strict Esc dismiss minus the grace pause (<see cref="MandatoryVideoScheduler.End"/>).
    ///     Hidden under any lock (<see cref="MandatoryVideoControls.ShowClose"/>), taken down when a
    ///     Lockdown starts mid-video, and refused again on the press.
    ///   * MUTE silences this video run only (player volume 0, never the system mixer). Cleared when
    ///     the run ends, kept across an attention-check replay and the output heal.
    /// A Chaos run (<see cref="Chaos.ChaosRunHost.IsActive"/>) hides both, as WPF LockedChaosRun;
    /// a running Down the Rabbit Hole descent does too (<see cref="LockedRun"/>).
    /// </summary>
    internal sealed partial class MandatoryVideoOverlay
    {
        private volatile bool _userMuted, _externalMuted;
        private bool _revealAudioHeld, _volumeHeld;
        private bool _mutedAtClose;
        private object? _lockWatchOwner;

        internal bool UserMuted => _userMuted;
        internal bool ExternalMuted => _externalMuted;

        /// <summary>WPF VideoService.SetExternalMute (:1657): DtRH's in-page mute holds every video silent. UI thread;
        /// the host releases it on teardown.</summary>
        internal void SetExternalMute(bool on)
        {
            if (_externalMuted == on) return;
            _externalMuted = on;
            Log.Information("VideoService external mute: {On}", on);
            UpdateVolume();
        }

        /// <summary>The volume last handed to the player (LibVLC's own getter is -1 without an audio output).</summary>
        internal int PlayerVolume { get; private set; }

        private static bool LockdownActive => LockdownService.Current?.IsActive == true;
        /// <summary>WPF VideoService.Controls.cs:40-41 LockedChaosRun: a Chaos run or a DtRH descent.</summary>
        internal static bool LockedRun => Chaos.ChaosRunHost.IsActive || Games.GameWindow.IsDtrhRunning;
        private bool CloseAllowed => MandatoryVideoControls.ShowClose(_strict, LockdownActive, LockedRun);
        private bool ControlsAllowed => MandatoryVideoControls.ShowMute(_strict, LockdownActive, LockedRun);

        internal int EffectivePlayerVolume => (_userMuted || _externalMuted || (_revealAudioHeld && !Floating)) ? 0 :
            MandatoryVideoScheduler.EffectiveVolume(CoreSettings.Current.MasterVolume, CoreSettings.Current.VideoVolume);

        internal void HoldRevealAudio(bool held)
        {
            _revealAudioHeld = held;
            if (Floating) ApplyAudioFocus();
            UpdateVolume();
        }

        private readonly VlcVolumePump _sessionVolume = new();
        private VlcVolumePump.Player? _volumePlayer;

        /// <param name="written">Runs on the volume worker after every write to this player, a failed one included.</param>
        private void ApplyVolume(LibVLCSharp.Shared.MediaPlayer p, Action? written = null)
        {
            PlayerVolume = EffectivePlayerVolume;
            // PlayerVolume stays the linear 0-100 level; LibVLC's own scale is cubic, so it gets the same mapping as
            // every other sound on this head (preview bug 3: the raw product played about 12 to 24 dB too quiet).
            if (_volumePlayer == null)
            {
                Action<int> write = value => p.Volume = LibVlcAudio.VlcVolumeFromPercent(value);
                _volumePlayer = _sessionVolume.Add(value => { try { write(value); } finally { written?.Invoke(); } }, PlayerVolume);
            }
            else _sessionVolume.Push(PlayerVolume);
        }

        private void ReleaseVolumeHold()
        {
            if (!_volumeHeld) return;
            _volumeHeld = false;
            if (Floating) ApplyAudioFocus();
            else
            {
                try { _playback?.SetAudioOff(false); }
                catch (Exception ex) { Log.Debug("VideoService: audio release failed - {Error}", ex.Message); }
            }
        }

        /// <summary>WPF ShowVideoControls: after the picture fade completes, on every screen. UI thread.</summary>
        private void ShowVideoControls()
        {
            if (!Scheduler.IsPlaying || _closing || !ControlsAllowed) return;
            WatchForLocks();
            var close = CloseAllowed;
            foreach (var x in _surfaces)
            {
                x.Buttons.Close.IsVisible = close;
                x.Buttons.SetMuted(_userMuted);
                x.Buttons.Row.IsVisible = true;
                if (_browser != null) LiftControls(x);
            }
        }

        /// <summary>WPF ToggleUserMute: a press during a teardown does nothing.</summary>
        internal void ToggleUserMute()
        {
            if (!Scheduler.IsPlaying || _closing) return;
            _userMuted = !_userMuted;
            Log.Information("VideoService: mute button - video {State}", _userMuted ? "muted" : "unmuted");
            UpdateVolume();
            foreach (var x in AllSurfaces) x.Buttons.SetMuted(_userMuted);   // WPF :80: every window's button, joined ones too
        }

        /// <summary>WPF CloseVideoFromButton: the non-strict Esc dismiss, refused (and hidden) under a lock.</summary>
        internal void CloseFromButton()
        {
            if (!Scheduler.IsPlaying || _closing) return;
            if (!CloseAllowed)
            {
                Log.Information("VideoService: close button refused - the video is locked");
                Platform.VideoDiag.Log("PANIC", "close button refused - the video is locked");
                HideCloseButtons();
                return;
            }
            Log.Information("VideoService: close button - dismissing the video (the Esc door)");
            Platform.VideoDiag.Log("PANIC", "close button - dismissing the video via Cleanup (the Esc door)");
            EndPrimary("close button");
        }

        private void HideCloseButtons()
        {
            foreach (var x in AllSurfaces) x.Buttons.Close.IsVisible = false;   // WPF VideoService.Controls.cs:84-87: every window
        }

        /// <summary>WPF WatchForLocks: a Lockdown that starts mid-video takes the X down. Subscribed once
        /// per Lockdown service, lazily (the service may come up after this overlay).</summary>
        private void WatchForLocks()
        {
            var lockdown = LockdownService.Current;
            if (lockdown == null || ReferenceEquals(_lockWatchOwner, lockdown)) return;
            _lockWatchOwner = lockdown;
            lockdown.LockdownActivated += () => Dispatcher.UIThread.Post(() => { HideCloseButtons(); DisableCreditLinksOnLock(); });
        }

        /// <summary>WPF VideoControlsOverlay: two 24 DIP black rounds with a light ring and a white glyph,
        /// 0.6 at rest, opaque on hover. Never focusable, so the window keeps its keys (the Esc door).</summary>
        internal sealed class VideoButtons
        {
            // WPF VideoControlsOverlay.cs:34-37: the app's own 12 DIP drawings, not a font icon (audit d4).
            internal const string SpeakerData = "M0.5,4.5 L3,4.5 L6.5,1 L6.5,11 L3,7.5 L0.5,7.5 Z";
            internal const string WavesData = "M8.6,4 Q9.8,6 8.6,8 M10.2,2.4 Q12.6,6 10.2,9.6";
            internal const string MutedData = "M8.4,4 L11.6,8 M11.6,4 L8.4,8";
            internal const string CloseData = "M2,2 L10,10 M10,2 L2,10";

            public readonly StackPanel Row;
            public readonly Button Mute, Close;
            /// <summary>The stroke beside the speaker: sound waves, or a cross while muted (WPF _muteMark).</summary>
            public readonly Path MuteMark;
            /// <summary>True while the mute button shows the muted cross.</summary>
            public bool ShowsMuted { get; private set; }

            public VideoButtons(Action onMute, Action onClose)
            {
                MuteMark = Glyph(WavesData, fill: false);
                Mute = Round(new Grid { Width = 12, Height = 12, IsHitTestVisible = false, Children = { Glyph(SpeakerData, fill: true), MuteMark } }, onMute);
                Close = Round(Glyph(CloseData, fill: false), onClose);
                Close.Margin = new Thickness(MandatoryVideoControls.GapDip, 0, 0, 0);
                ToolTip.SetTip(Close, Loc.Get("video_btn_close"));
                AutomationProperties.SetName(Close, Loc.Get("video_btn_close"));
                SetMuted(false);
                Row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, MandatoryVideoControls.MarginDip, MandatoryVideoControls.MarginDip, 0),
                    IsVisible = false,
                    Children = { Mute, Close },
                };
            }

            public void SetMuted(bool muted)
            {
                ShowsMuted = muted;
                MuteMark.Data = Geometry.Parse(muted ? MutedData : WavesData);
                var tip = Loc.Get(muted ? "video_btn_unmute" : "video_btn_mute");
                ToolTip.SetTip(Mute, tip);
                AutomationProperties.SetName(Mute, tip);
            }

            /// <summary>WPF VideoControlsOverlay.Glyph (:238-253): 12x12, no stretch, white fill or a 1.6 round-capped stroke.</summary>
            private static Path Glyph(string data, bool fill)
            {
                var p = new Path
                {
                    Data = Geometry.Parse(data),
                    Width = 12,
                    Height = 12,
                    Stretch = Stretch.None,
                    StrokeThickness = 1.6,
                    StrokeLineCap = PenLineCap.Round,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (fill) p.Fill = Brushes.White; else p.Stroke = Brushes.White;
                return p;
            }

            private static Button Round(Control glyph, Action onClick)
            {
                var size = MandatoryVideoControls.ButtonDip;
                var b = new Button
                {
                    Width = size,
                    Height = size,
                    Focusable = false,
                    Opacity = MandatoryVideoControls.RestOpacity,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    // The glyph lives in the template only: a Control has one parent (no Content).
                    Template = new FuncControlTemplate<Button>((_, _) => new Border
                    {
                        CornerRadius = new CornerRadius(size / 2),
                        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0, 0, 0)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1),
                        Child = glyph,
                    }),
                };
                b.PropertyChanged += (_, e) =>
                {
                    if (e.Property == InputElement.IsPointerOverProperty)
                        b.Opacity = b.IsPointerOver ? 1.0 : MandatoryVideoControls.RestOpacity;
                };
                b.Click += (_, e) =>
                {
                    e.Handled = true;
                    try { onClick(); }
                    catch (Exception ex) { Log.Debug("VideoControls: button handler threw - {Error}", ex.Message); }
                };
                return b;
            }
        }
    }
}
