// WPF AvatarTubeWindow.ChatInput.cs:48-117 and Speech.cs:839-865, 2611-2665.
using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Data;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        private DateTime _avatarLastClick = DateTime.MinValue;
        private Action _cancelMutedIndicator = static () => { };
        private readonly List<DateTime> _rapidClickTimestamps = new();
        private int _animationRefreshClickCount;

        internal void HandleAvatarClick()
        {
            PulseAvatarGlow();
            PlayClickBounce();   // #5855 (WPF ChatInput.cs:154-177)
            var now = SpeechNow;
            // WPF ChatInput.cs:51-57: refresh the legacy animated GIF every 4 clicks.
            if (++_animationRefreshClickCount >= 4)
            {
                _animationRefreshClickCount = 0;
                RefreshAvatarAnimation();
            }
            // WPF ChatInput.cs:59-69: 50 clicks inside a minute fire the collapse trigger once.
            _rapidClickTimestamps.Add(now);
            _rapidClickTimestamps.RemoveAll(t => (now - t).TotalSeconds > 60);
            if (_rapidClickTimestamps.Count >= 50)
            {
                _rapidClickTimestamps.Clear();
                // Stricter than WPF: the panic quiet window silences this trigger like every other.
                if (!ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()) TriggerCumAndCollapse();
            }
            App.Achievements?.TrackAvatarClick();
            if (_random.Next(25) == 0) PlayAvatarPopSound();   // WPF ChatInput.cs:81-85
            if ((now - _avatarLastClick).TotalMilliseconds < 300)
            {
                if (IsMuted) ShowAvatarMutedIndicator();
                else if (CoreSettings.Current.AiChatEnabled && CoreAi.IsAvailable) OpenChatInput();
                else TryAvatarActivityComment(now);
            }
            _avatarLastClick = now;
        }

        // WPF Speech.cs:2611-2630.
        private void PlayAvatarPopSound()
        {
            try
            {
                var rel = Path.Combine("bubbles", new[] { "Pop.mp3", "Pop2.mp3", "Pop3.mp3" }[_random.Next(3)]);
                var path = CoreModArt.AudioOverridePath(rel) ?? ContentLocator.Resolve(Path.Combine("Resources", "sounds", rel));
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                CoreAudio.PlayOneShot(path, (float)Math.Pow(CoreSettings.Current.MasterVolume / 100f, 1.5), "avatar-pop");
            }
            catch (Exception ex) { Log.Debug("Failed to play avatar pop sound: {Error}", ex.Message); }
        }

        // WPF Speech.cs:2635-2665.
        private void TriggerCumAndCollapse()
        {
            Log.Information("Bambi Cum and Collapse triggered (50 clicks in 1 minute)");
            try
            {
                var file = new[] { "come and coll.mp3", "come and coll (1).mp3", "come and coll (2).mp3" }[_random.Next(3)];
                var path = Path.Combine(ConditioningControlPanel.Services.Companion.CompanionVoiceLines.ResolveFolder().Absolute, file);
                if (File.Exists(path))
                {
                    var volume = CoreSettings.Current.MasterVolume <= 0 ? 0f
                        : CompanionVoiceGain.Current(CompanionVoiceGain.FullTrim);
                    CoreAudio.PlayOneShot(path, volume, "cum-and-collapse");
                }
            }
            catch (Exception ex) { Log.Debug("Failed to play Bambi Cum and Collapse audio: {Error}", ex.Message); }
            GigglePriority("BAMBI CUM AND COLLAPSE", aiGenerated: false);
        }

        // WPF ChatInput.cs:154-177. A separate host composes with the chat reply bounce.
        private BeatLoop? _clickBounceLoop;
        private ScaleTransform? _clickBounceScale;

        private void PlayClickBounce()
        {
            StopClickBounce();
            var host = this.FindControl<global::Avalonia.Controls.Grid>("ClickBounceHost");
            if (host == null) return;
            _clickBounceScale = new ScaleTransform(1, 1);
            host.RenderTransform = _clickBounceScale;
            _clickBounceLoop = new BeatLoop(host, seconds => StepClickBounce(seconds * 1000)) { OnParked = StopClickBounce };
            _clickBounceLoop.Start();
        }

        internal void StepClickBounce(double ms)
        {
            if (_clickBounceScale == null) return;
            if (ms >= 300) { StopClickBounce(); return; }
            double t = Math.Clamp(ms / 80, 0, 1);
            double value;
            if (ms <= 80) value = 1 + 0.015 * (1 - Math.Pow(1 - t, 3));
            else
            {
                t = (ms - 80) / 220;
                // WPF ElasticEase, one oscillation, springiness 7, ease out.
                double u = 1 - t;
                double easeIn = (Math.Exp(7 * u) - 1) / (Math.Exp(7) - 1) * Math.Sin((2 * Math.PI + Math.PI / 2) * u);
                value = 1 + 0.015 * easeIn;
            }
            _clickBounceScale.ScaleX = _clickBounceScale.ScaleY = value;
        }

        private void OnClickBounceEngineStopped(object? sender, EventArgs e) => RunOnAvatar(StopClickBounce);

        private void StopClickBounce()
        {
            _clickBounceLoop?.Stop();
            _clickBounceLoop = null;
            var host = this.FindControl<global::Avalonia.Controls.Grid>("ClickBounceHost");
            if (host != null) host.RenderTransform = null;
            _clickBounceScale = null;
        }

        // WPF ChatInput.cs:116-142: pulse the active image shadow, then restore it.
        private BeatLoop? _avatarGlowLoop;
        private IDisposable? _avatarGlowHold;
        private DropShadowEffect? _avatarGlow;

        private void PulseAvatarGlow()
        {
            StopAvatarGlow();
            var avatar = CurrentPortraitImage();
            if (avatar?.Effect is not DropShadowEffect original) return;
            _avatarGlow = new DropShadowEffect { Color = original.Color, BlurRadius = 20, Opacity = 0.6, OffsetX = original.OffsetX, OffsetY = original.OffsetY };
            _avatarGlowHold = avatar.SetValue(Visual.EffectProperty, _avatarGlow, BindingPriority.Animation);
            _avatarGlowLoop = new BeatLoop(avatar, seconds => StepAvatarGlow(seconds * 1000))
            {
                OnParked = StopAvatarGlow
            };
            _avatarGlowLoop.Start();
        }

        internal void StepAvatarGlow(double milliseconds)
        {
            if (_avatarGlow == null) return;
            if (milliseconds >= 400) { StopAvatarGlow(); return; }
            double amount = Math.Clamp(milliseconds <= 200 ? milliseconds / 200 : (400 - milliseconds) / 200, 0, 1);
            _avatarGlow.BlurRadius = 20 + 40 * amount;
            _avatarGlow.Opacity = 0.6 + 0.4 * amount;
        }

        private void StopAvatarGlow()
        {
            _avatarGlowLoop?.Stop();
            _avatarGlowLoop = null;
            _avatarGlowHold?.Dispose();
            _avatarGlowHold = null;
            _avatarGlow = null;
        }

        private static readonly IBrush MutedIndicatorBrush = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(180, 180, 200));

        private void ShowAvatarMutedIndicator()
        {
            if (_speechBubble.IsVisible) return;
            // WPF Speech.cs:845-849: "MUTED" and a speaker, in a soft grey run.
            _txtSpeech.Text = null;
            _txtSpeech.Inlines ??= new global::Avalonia.Controls.Documents.InlineCollection();
            _txtSpeech.Inlines.Clear();
            _txtSpeech.Inlines.Add(new global::Avalonia.Controls.Documents.Run(Loc.Get("avatar_muted_indicator")) { Foreground = MutedIndicatorBrush });
            _txtSpeech.FontSize = 15;
            _speechBubble.IsVisible = true;
            _cancelMutedIndicator();
            _cancelMutedIndicator = SpeechDelayScheduler(TimeSpan.FromSeconds(2), () => _speechBubble.IsVisible = false);
        }
    }
}
