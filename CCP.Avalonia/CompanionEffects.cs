using System;
using System.Collections.Generic;
using System.ComponentModel;
using ConditioningControlPanel.Models;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Commands;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Companion.Brain;
using ConditioningControlPanel.Services.Launcher;

namespace ConditioningControlPanel.Avalonia
{
    /// <summary>
    /// CompanionBrain's CommandExecutor and ActivitiesProvider on this head (WPF App.xaml.cs:2767-2781).
    /// The gate is Core's AiCommandService - the same master switch + Lab entitlement, per-effect
    /// toggles, video-feature gate and 3-per-reply cap WPF runs. Only the drawing is here. Every surface
    /// refuses as "didn't fire" when it cannot show (no host/browser, X11Overlay unavailable, busy screen)
    /// - never a pretend success.
    /// </summary>
    internal static class CompanionEffects
    {
        internal static AiCommandService Commands { get; } = new();

        private static Window? Host =>
            (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        private static bool OnUi(Func<bool> f) => Dispatcher.UIThread.CheckAccess() ? f() : Dispatcher.UIThread.Invoke(f);

        /// <summary>A desktop-effect start, through MainShellWindow.StartEffect so the portal panic
        /// shortcut is bound first on native Wayland. A start deferred behind that bind is dropped if a
        /// panic or switch-off came meanwhile, and reported as requested; inline, it reports what showed.</summary>
        /// <summary>The effect-start door (MainShellWindow.StartEffect); a test holds starts here as the portal bind would.</summary>
        internal static Action<Action> StartEffect = MainShellWindow.StartEffect;

        internal static bool Start(Func<bool> show) => OnUi(() =>
        {
            var generation = AiCommandService.CancelGeneration;
            bool? shown = null;
            StartEffect(() =>
            {
                if (generation == AiCommandService.CancelGeneration && AiEffectControlGate.IsOnNow) shown = show();
                else shown = false;
            });
            return shown ?? true;
        });

        /// <summary>The AI's video surface. WPF App.AiEffects.cs:69-74: refused while a video plays, checked when the
        /// start runs, so a start held behind the Wayland portal bind is covered too.</summary>
        internal static bool PlayVideo(string? path) => Start(() => CoreEngine.Video?.IsPlaying != true
            && CoreEngine.Video?.Trigger(path == null ? null : false, path) == true);

        /// <summary>An overlay surface: refused without a host or click-through support.</summary>
        private static bool Overlay(Action<Window> show) => OnUi(() =>
            X11Overlay.IsAvailable && Host is not null && Start(() =>
            {
                if (Host is not { } host) return false;
                show(host);
                return true;
            }));

        internal static void Seed()
        {
            AiCommandService.LiveActionSink = App.AppendAiLiveAction;
            CompanionBrain.CommandExecutor = commands =>
            {
                Commands.BeginBatch();
                foreach (var command in commands) Commands.ExecuteCommand(command);
            };
            CompanionBrain.EffectScheduler = execute =>
            {
                if (Dispatcher.UIThread.CheckAccess()) execute();
                else Dispatcher.UIThread.Post(execute);
            };
            CompanionBrain.ActivitiesProvider = Activities;

            FlashImageCommand.Surface = (amount, durationMs, size) =>
                Overlay(host => FlashOverlay.TriggerOnce(host, amount, durationMs, size));
            BubbleCommand.Surface = (start, frequency) => start
                ? Overlay(host => BubbleOverlay.Start(host, frequency))
                : OnUi(() => { BubbleOverlay.Stop(); return true; });
            SubliminalCommand.Surface = (text, opacity) => Overlay(host =>
            {
                SubliminalWhisperShow.Custom(text, opacity);
            });
            BounceCommand.Surface = (on, words) => on
                ? Overlay(host => BouncingTextOverlay.Start(host, words))
                : OnUi(() => { BouncingTextOverlay.Stop(); return true; });
            MantraLockScreenCommand.Surface = (phrase, repeats) => Start(() =>
            {
                // WPF App.AiEffects.cs:54 -> LockCardService.ShowLockCard: never stacks; a card due while another card,
                // a quiz, a video or a game holds the screen waits in the shared interaction queue (#676).
                // Strict follows the user's own Lock Card switch, never forced (owner 2026-10-22).
                // WPF LockCardService.cs:216-223: with no phrase of the player's own enabled every card is
                // refused, the AI's included; checked here and again when a queued card comes up.
                if (NoLockCardPhrasesEnabled()) return false;
                return LockCardWindow.RequestCard(() =>
                {
                    if (NoLockCardPhrasesEnabled()) return;
                    LockCardWindow.ShowOnAllMonitors(phrase, repeats,
                        strictMode: CoreSettings.Current.LockCardStrict, isTest: false, voiceMode: CoreSettings.Current.LockCardVoiceMode);
                });
            });
            SpiralCommand.Surface = (on, opacity) => OnUi(() => ApplySpiral(Host, on, opacity));
            PinkCommand.Surface = (on, opacity) => OnUi(() => ApplyPink(Host, on, opacity));
            // WPF App.AiEffects.cs:69-74: a video already playing refuses (a floating run would otherwise add a random window).
            MediaCommand.VideoSurface = PlayVideo;
            MediaCommand.AudioSurface = PlayAudio;
            MediaCommand.HypnoTubeSurface = PlayHypnoTube;
            CoreAudio.StopSoundProvider = StopAudio;
            MediaCommand.ModVoiceLinesProvider = () => Dispatcher.UIThread.CheckAccess()
                ? EnabledModVoiceLines() : Dispatcher.UIThread.Invoke(EnabledModVoiceLines);
            MediaCommand.NeutralWordClipsProvider = () => SubliminalWhisper.Manifest().Values
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(name => Path.Combine(SubliminalWhisper.WordsRoot(), name)).Where(File.Exists).ToArray();
            GetBackToMeCommand.AiProvider = () => App.Ai;
            GetBackToMeCommand.SaySurface = (text, aiGenerated) =>
                Views.AvatarTube.AvatarTubeWindow.Live?.RunOnAvatar(() =>
                    Views.AvatarTube.AvatarTubeWindow.Live?.GigglePriority(text, playSound: true, aiGenerated: aiGenerated));
        }

        // WPF App.AiEffects.cs:64,128-150: start the overlay even with the engine off.
        internal static bool ApplyPink(Window? host, bool on, int? opacity) => OnUi(() =>
        {
            var stopGeneration = PinkFilterOverlay.AiStopGeneration;
            var remoteStopGeneration = RemoteCommands.OverlayStopGeneration;
            return Start(() =>
            {
                if (stopGeneration != PinkFilterOverlay.AiStopGeneration ||
                    remoteStopGeneration != RemoteCommands.OverlayStopGeneration) return false;
                var s = CoreSettings.Current;
                var (oldOpacity, oldEnabled, oldHold, wasStopped) = (s.PinkFilterOpacity, s.PinkFilterEnabled, PinkFilterOverlay.AiHold, RemoteCommands.OverlaysStopped);
                if (opacity is int o) s.PinkFilterOpacity = o;
                s.PinkFilterEnabled = on;
                if (host is not null)
                {
                    RemoteCommands.ReleaseOverlayStop();
                    PinkFilterOverlay.AiHold = true;
                    PinkFilterOverlay.Refresh(host);
                }
                if (on && !PinkFilterOverlay.IsShowing)
                {
                    (s.PinkFilterOpacity, s.PinkFilterEnabled, PinkFilterOverlay.AiHold) = (oldOpacity, oldEnabled, oldHold);
                    if (wasStopped) RemoteCommands.StopOverlays();
                    if (host is not null) PinkFilterOverlay.Refresh(host);
                    return false;
                }
                if (host is not null) SpiralOverlay.Refresh(host); // WPF OverlayService.Start / RefreshOverlays
                CoreSettings.Save();
                return true;
            });
        });

        // WPF App.AiEffects.cs:63,128-150: start the spiral overlay even with the engine off, rolling back if nothing can show.
        internal static bool ApplySpiral(Window? host, bool on, int? opacity) => OnUi(() =>
        {
            var stopGeneration = PinkFilterOverlay.AiStopGeneration;
            var remoteStopGeneration = RemoteCommands.OverlayStopGeneration;
            return Start(() =>
            {
                if (stopGeneration != PinkFilterOverlay.AiStopGeneration ||
                    remoteStopGeneration != RemoteCommands.OverlayStopGeneration) return false;
                var s = CoreSettings.Current;
                var (oldOpacity, oldEnabled, oldHold, wasStopped) = (s.SpiralOpacity, s.SpiralEnabled, PinkFilterOverlay.AiHold, RemoteCommands.OverlaysStopped);
                if (opacity is int o) s.SpiralOpacity = o;
                s.SpiralEnabled = on;
                if (host is not null)
                {
                    RemoteCommands.ReleaseOverlayStop();
                    PinkFilterOverlay.AiHold = true;
                    SpiralOverlay.Refresh(host);
                }
                if (on && (host is null || !SpiralOverlay.IsActiveOrDecoding))
                {
                    (s.SpiralOpacity, s.SpiralEnabled, PinkFilterOverlay.AiHold) = (oldOpacity, oldEnabled, oldHold);
                    if (wasStopped) RemoteCommands.StopOverlays();
                    if (host is not null) SpiralOverlay.Refresh(host);
                    return false;
                }
                if (host is not null) PinkFilterOverlay.Refresh(host); // WPF OverlayService.Start / RefreshOverlays
                CoreSettings.Save();
                return true;
            });
        });

        private static bool NoLockCardPhrasesEnabled()
        {
            if (LockCardScheduler.EnabledPhrases().Count != 0) return false;
            Serilog.Log.Warning("LockCardService: No phrases enabled");
            return true;
        }

        internal static Func<string, bool> NavigateHypnoTube = url => MainShellWindow.Current?.PlayHypnoTubeFromAi(url) == true;
        internal static Func<bool> RemoteControllerConnected = () =>
            Views.Tabs.RemoteControlTabView.Relay.IsValueCreated && Views.Tabs.RemoteControlTabView.Relay.Value.ControllerConnected;

        /// <summary>WPF App.AiEffects.cs:82-113: AI HypnoTube browser takeover. Checked when the start runs
        /// so a start deferred behind the Wayland portal bind still respects panic, gate, remote and busy guards.</summary>
        internal static bool PlayHypnoTube(string url) => Start(() =>
        {
            if (RemoteControllerConnected())
            {
                Serilog.Log.Information("MediaCommand: AI HypnoTube video skipped, a remote controller is connected");
                return false;
            }
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            // The shared interaction gate also covers a mandatory video's verdict screen and queued cards.
            if (media.ShouldDeferNewVideo || media.HoldsScreen || LockCardWindow.InteractionBusy)
            {
                Serilog.Log.Information("MediaCommand: AI HypnoTube video skipped, a video or fullscreen interaction is already active");
                return false;
            }
            return NavigateHypnoTube(url);
        });

        private static Action? _stopAudio;

        /// <summary>The single Audio-action clip, including when no engine is running (WPF KillAllAudio).</summary>
        internal static void StopAudio() => Interlocked.Exchange(ref _stopAudio, null)?.Invoke();

        /// <summary>WPF AudioService.PlaySound (:829-833) has ONE clip slot, StopSound first: the companion's Audio
        /// effect and a Deeper play-audio action (RealActionDispatcher.cs:159) stop each other, and StopSound (panic,
        /// session pause) stops whichever is playing. A clip takes the slot here; the clip it displaces stops.</summary>
        internal static void TakeSoundSlot(Action stop) => Interlocked.Exchange(ref _stopAudio, stop)?.Invoke();

        /// <summary>A finished clip leaves the slot, unless another clip has taken it since.</summary>
        internal static void LeaveSoundSlot(Action stop) => Interlocked.CompareExchange(ref _stopAudio, null, stop);

        private static IReadOnlyList<string> EnabledModVoiceLines()
        {
            return CompanionVoiceLines.GetEnabledFiles(CoreSettings.Current);
        }

        internal static Func<string, float, Action<TimeSpan>, Action, MindWipePlayer.IVoice?> PlayAudioClip =
            (path, gain, started, finished) => LibVlcAudio.Instance?.PlaySound(path, gain, started, finished);

        /// <summary>WPF AudioService.cs:855-901: track the master dial for this clip's lifetime.</summary>
        internal static async Task<bool> PlayAudio(string path)
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            OnUi(() =>
            {
                StopAudio();
                var gate = new object();
                var service = CoreSettings.Service;
                AppSettings? settings = null;
                MindWipePlayer.IVoice? clip = null;
                var done = false;
                void ApplyGain() { if (clip != null) clip.Volume = CoreAudio.SoundGain(100, settings?.MasterVolume ?? 100); }
                void Changed(object? sender, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(AppSettings.MasterVolume)) lock (gate) ApplyGain();
                }
                void Replaced()
                {
                    lock (gate)
                    {
                        if (done) return;
                        if (settings != null) settings.PropertyChanged -= Changed;
                        settings = service?.Current ?? CoreSettings.Current;
                        if (settings != null) settings.PropertyChanged += Changed;
                        ApplyGain();
                    }
                }
                void Finished()
                {
                    lock (gate)
                    {
                        done = true;
                        if (settings != null) settings.PropertyChanged -= Changed;
                        if (service != null) service.CurrentReplaced -= Replaced;
                        clip = null;
                        started.TrySetResult(false);
                    }
                }
                TakeSoundSlot(() => { lock (gate) { var playing = clip; Finished(); playing?.Dispose(); } });
                lock (gate)
                {
                    if (done) return true;
                    if (service != null) service.CurrentReplaced += Replaced;
                    Replaced();
                    try
                    {
                        var playing = PlayAudioClip(path, CoreAudio.SoundGain(100, settings?.MasterVolume ?? 100),
                            _ => { ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("sound", path, CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, false, DateTime.Now); started.TrySetResult(true); }, Finished);   // WPF AudioService.cs:863
                        if (done) playing?.Dispose(); else clip = playing;
                        if (clip == null) Finished(); else ApplyGain();
                    }
                    catch { Finished(); }
                }
                return true;
            });
            return await Task.WhenAny(started.Task, Task.Delay(10_000)) == started.Task && started.Task.Result;
        }

        /// <summary>WPF CompanionActivities.Current: the launcher games this head can open, then the pages.</summary>
        internal static IReadOnlyList<CompanionActivity> Activities()
        {
            var result = new List<CompanionActivity>();
            foreach (var card in LauncherWindow.VisibleCards)
            {
                var dest = LauncherWindow.Destinations[card.Id];
                // WPF CompanionActivities.cs:15-18: the entry's own Available (T&C only with its tree on disk) and
                // Locked (a probe that throws reads as locked); every card here is revealed (null probe on WPF).
                result.Add(new("game." + card.Id, Loc.Get(card.TitleKey), Loc.Get(card.BlurbKey),
                    () => CompanionPages.CanOfferGame(LauncherWindow.Available(card), LockedNow(dest.Locked), true,
                        card.RequiresAccount && !CoreAccount.IsLoggedIn, CoreSettings.Current.AudioOnlySession),
                    () => OnUi(() =>
                    {
                        // A game opens its host through the launcher's Play (leash gate first), not the panel.
                        if (Views.Games.GameWindow.Games.ContainsKey(card.Id))
                            return MainShellWindow.Current is { } shell && LauncherWindow.LaunchGame(shell, card.Id);
                        if (LauncherWindow.Instance is { } launcher) { launcher.OpenPanel(dest.Open); return true; }
                        if (MainShellWindow.Current is not { } panel) return false;
                        panel.ShowFromTray();
                        dest.Open(panel);
                        return true;
                    })));
            }
            result.AddRange(CompanionPages.Current(() => MainShellWindow.Current != null,
                entry => OnUi(() =>
                {
                    if (MainShellWindow.Current is not { } shell) return false;
                    SettingsPaletteWindow.Navigate(shell, entry);
                    return true;
                })));
            return result;
        }

        /// <summary>WPF LauncherEntry.Locked: a lock probe that throws reads as locked, never as free.</summary>
        private static bool LockedNow(Func<bool> probe)
        {
            try { return probe(); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[Companion] lock probe threw"); return true; }
        }
    }
}
