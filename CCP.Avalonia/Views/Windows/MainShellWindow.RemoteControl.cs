// PARTIALLY PORTED from ConditioningControlPanel/MainWindow/MainWindow.RemoteControl.cs.
// The client is Core RemoteRelay; the tab (Views/Tabs/RemoteControlTabView.axaml.cs) owns toggle, waiver,
// QR, status, command log and the emote picker. This partial is the SHELL half: the full-window
// "someone is controlling you" overlay (fade in/out, session code + PIN, idle subtitle, session info card,
// big emote picker, End Session), the 2 s command toast, the controller-joined notice and the Start
// button lock while a controller drives.
// WPF's MinimizeToTrayForRemote (MainWindow.RemoteControl.cs:1537) has no caller there, so it has no twin here.

using System;
using System.Linq;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>WPF MainWindow.RemoteControl.cs:1407-1425: end the run, then stop the engine.
        /// Invalidate a start waiting on the Linux portal too, so it cannot undo the stop.</summary>
        internal static void StopSessionFromRemote()
        {
            _engineGen++;
            // WPF SessionEngine.cs:384 and MainWindow.StartStop.cs:547 force all ducks off on stop.
            if (App.Sessions?.IsRunning == true || CoreEngine.IsRunning)
            {
                try { Platform.LibVlcAudio.Instance?.ForceUnduck(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Remote stop: force unduck failed"); }
            }
            if (App.Sessions is { IsRunning: true } runner) runner.Stop(completed: false);
            if (CoreEngine.IsRunning) StopEngine();
        }

        /// <summary>The Play door's Available Subjects entry. One ShowTab, as in WPF. The roster
        /// on that page is still filled by App.AvailableSubjects, so this opens an empty tab.</summary>
        private void BtnAvailableSubjects_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
            => ShowTab("availablesubjects");

        internal static Action<Window> RemoteJoinAttention = Platform.RemoteJoinAttention.Flash;
        /// <summary>Clock for the toast hold and the fade-out collapse; tests step it.</summary>
        internal static TimeProvider RemoteOverlayTime = TimeProvider.System;
        internal static readonly TimeSpan RemoteToastHold = TimeSpan.FromSeconds(2), RemoteOverlayFadeOut = TimeSpan.FromMilliseconds(200);
        private DispatcherTimer? _remoteOverlayTimer;
        private System.Threading.CancellationTokenSource? _remoteMoreLifetime, _remoteMoreConfirmation;
        private long? _remoteToastShownAt, _remoteOverlayHidingAt;

        private static bool RemoteControllerConnected => RemoteControlTabView.Relay.IsValueCreated && RemoteControlTabView.Relay.Value.ControllerConnected;

        internal static MainShellWindow? RemoteCommandOwner;
        private ConditioningControlPanel.Models.Session? _remoteStartedSession;
        private SessionRunner? _remoteStartedRunner;
        private int _remoteStartedRun;
        private void ClearRemoteStartedSession()
        {
            if (_remoteStartedRunner != null) _remoteStartedRunner.Stopped -= OnRemoteStartedSessionStopped;
            _remoteStartedRunner = null;
            _remoteStartedSession = null;
        }
        private void OnRemoteStartedSessionStopped(ConditioningControlPanel.Models.Session session, bool completed)
        {
            if (ReferenceEquals(_remoteStartedSession, session) && _remoteStartedRunner?.RunNumber == _remoteStartedRun)
                ClearRemoteStartedSession();
        }
        internal bool IsSessionRemoteStarted => _remoteStartedSession != null
            && App.Sessions is { IsRunning: true } runner && runner.RunNumber == _remoteStartedRun
            && ReferenceEquals(runner.CurrentSession, _remoteStartedSession);

        // WPF RemoteControlService.cs:1524-1584 and MainWindow.RemoteControl.cs:1293.
        internal string? StartSessionFromRemote(Newtonsoft.Json.Linq.JObject? parameters, Func<bool> stillCurrent, bool leashed)
        {
            if (LocalPanicHoldsSession) return "panic";
            if (App.Sessions == null) return RemoteCommands.NotOnThisBuild;
            var id = parameters?["session_id"]?.ToString();
            var relay = RemoteControlTabView.Relay.Value;
            var session = string.IsNullOrEmpty(id) ? null : relay.SessionsProvider?.Invoke().FirstOrDefault(x => x.Id == id && x.IsAvailable);
            var s = CoreSettings.Current;
            session ??= new ConditioningControlPanel.Models.Session
            {
                Id = "remote_session", Name = "Remote Session", Icon = "🎮", DurationMinutes = 30,
                Difficulty = ConditioningControlPanel.Models.SessionDifficulty.Medium, BonusXP = 200,
                Settings = new ConditioningControlPanel.Models.SessionSettings
                {
                    FlashEnabled = s.FlashEnabled, FlashPerHour = s.FlashFrequency, FlashOpacity = s.FlashOpacity,
                    FlashImages = s.SimultaneousImages, FlashClickable = s.FlashClickable, FlashAudioEnabled = s.FlashAudioEnabled,
                    SubliminalEnabled = s.SubliminalEnabled, SubliminalPerMin = s.SubliminalFrequency,
                    SubliminalOpacity = s.SubliminalOpacity, SubliminalFrames = s.SubliminalDuration,
                    MandatoryVideosEnabled = s.MandatoryVideosEnabled, BubblesEnabled = s.BubblesEnabled
                }
            };
            var asksStrict = ConditioningControlPanel.Services.Leash.LeashRemoteRule.AsksStrictLock(parameters);
            var verdict = ConditioningControlPanel.Services.Leash.LeashRemoteRule.Screen("start_session", asksStrict, leashed);
            StartSession(session, remote: true, stillCurrent);
            // Escape integrity (docs/avalonia-decisions.html, 2026-09-30): no controller may switch Strict Lock on during Lockdown.
            var lockdown = ConditioningControlPanel.Services.LockdownService.Current?.IsActive == true;
            if (asksStrict && lockdown) Serilog.Log.Information("Remote start_session: strict_lock dropped during Lockdown");
            // Only a Full-tier session may switch Strict Lock on (docs/avalonia-decisions.html, 2026-11-28; stricter than WPF).
            var full = relay.Tier == "full";
            if (asksStrict && !lockdown && !full) Serilog.Log.Information("Remote start_session: strict_lock dropped on tier {Tier}", relay.Tier);
            if (asksStrict && !lockdown && full && verdict != ConditioningControlPanel.Services.Leash.LeashRemoteVerdict.StripStrict)
            {
                ConditioningControlPanel.Services.Remote.RemoteWearer.NoteWrite(ConditioningControlPanel.Services.Remote.RemoteHeld.StrictLock, 1);
                s.StrictLockEnabled = true;
                CoreSettings.Save();
            }
            return null;
        }

        /// <summary>WPF wires these in ChkRemoteControlEnabled_Changed; the relay here is one per process, so
        /// the shell listens from startup and lets go on close.</summary>
        private void InitializeRemoteControlOverlay()
        {
            RemoteCommandOwner = this;
            Action refreshOverlays = () =>
            {
                Overlays.PinkFilterOverlay.Refresh(this);
                Overlays.SpiralOverlay.Refresh(this);
            };
            RemoteCommands.RefreshOverlays = refreshOverlays;
            Action stopSession = StopSessionFromRemote;   // the one remote session stop (trigger_panic calls it too)
            RemoteCommands.StopSession = stopSession;
            Func<bool> isRemoteSession = () => IsSessionRemoteStarted;
            RemoteCommands.IsSessionRemoteStarted = isRemoteSession;
            var wallpaper = Platform.WallpaperHead.Service;
            RemoteCommands.Wallpaper = wallpaper;
            Func<string, string?> playHypnotube = PlayHypnotubeFromRemote;
            Action stopBrowserVideo = StopBrowserVideoFromRemote;
            (RemoteCommands.PlayHypnotube, RemoteCommands.StopBrowserVideo) = (playHypnotube, stopBrowserVideo);
            var r = RemoteControlTabView.Relay.Value;
            r.SessionsProvider = () => ConditioningControlPanel.Models.Session.GetAllSessions()
                .Concat(Named<Tabs.PresetsTabView>("PresetsTab")?.RemoteSessionManager?.CustomSessions ?? Enumerable.Empty<ConditioningControlPanel.Models.Session>());
            r.SessionRunnerProvider = () => App.Sessions;
            string? ResumeRemoteSession(Func<bool> stillCurrent)
            {
                if (LocalPanicHoldsSession) return "panic";
                ResumeSessionFromRemote(stillCurrent);
                return null;
            }
            r.ResumeSession = ResumeRemoteSession;
            r.StartSession = StartSessionFromRemote;
            EventHandler connected = (_, _) =>
            {
                var joined = r.ControllerConnected;
                var stopGeneration = RemoteCommands.OverlayStopGeneration;
                bool restore = r.IsActive && !r.ControllerConnected && CoreSettings.Current.StopEffectsOnRemoteDisconnect;
                Dispatcher.UIThread.Post(() =>
                {
                    // A queued join cannot undo a pause, stop or panic that happened afterward.
                    if (joined && r.IsActive && r.ControllerConnected && stopGeneration == RemoteCommands.OverlayStopGeneration)
                        RemoteCommands.EnsureOverlayRunning();
                    OnRemoteControllerChanged();
                    if (restore) ShowFromTray();
                });
            };
            EventHandler idle = (_, _) => Dispatcher.UIThread.Post(OnRemoteControllerIdleChanged);
            EventHandler ended = (_, _) => Dispatcher.UIThread.Post(OnRemoteSessionEnded);
            EventHandler<string> command = (_, a) => Dispatcher.UIThread.Post(() => OnRemoteCommandReceived(a));
            r.ControllerConnectedChanged += connected;
            r.ControllerIdleChanged += idle;
            r.SessionEnded += ended;
            r.CommandReceived += command;
            Closed += (_, _) =>
            {
                _remoteControlClosed = true;
                ClearRemoteStartedSession();
                r.SessionsProvider = null;
                r.SessionRunnerProvider = null;
                if (r.ResumeSession == ResumeRemoteSession) r.ResumeSession = null;
                if (r.StartSession == StartSessionFromRemote) r.StartSession = null;
                if (RemoteCommands.IsSessionRemoteStarted == isRemoteSession) RemoteCommands.IsSessionRemoteStarted = null;
                r.ControllerConnectedChanged -= connected;
                r.ControllerIdleChanged -= idle;
                r.SessionEnded -= ended;
                r.CommandReceived -= command;
                if (ReferenceEquals(RemoteCommandOwner, this))
                {
                    RemoteCommandOwner = null;
                    if (ReferenceEquals(RemoteCommands.Wallpaper, wallpaper)) RemoteCommands.Wallpaper = null;
                }
                _remoteOverlayTimer?.Stop();
                CancelRemoteMoreConfirmation();
                if (RemoteCommands.RefreshOverlays == refreshOverlays) RemoteCommands.RefreshOverlays = null;
                if (RemoteCommands.StopSession == stopSession) RemoteCommands.StopSession = null;
                if (RemoteCommands.PlayHypnotube == playHypnotube) (RemoteCommands.PlayHypnotube, RemoteCommands.StopBrowserVideo) = (null, null);
                DisposeRemoteHud();   // WPF OnClosing: an unowned visible window would hold the app open
            };
            // WPF fades the overlay in 300 ms and the toast in 200 ms (out: 200 / 300 ms).
            if (Named<Border>("RemoteControlOverlay") is { } o)
                o.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(300) } };
            if (Named<Border>("RemoteCommandNotification") is { } n)
                n.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(250) } };
            // WPF RemoteControlService.Screen.cs:168-217: the live preview's head-only reads.
            Action<ConditioningControlPanel.Services.Remote.RemoteScreenInputs> fill = i =>
            {
                i.BrainDrain = Platform.BrainDrainPlayer.Instance?.IsRunning == true;
                i.Duck = Platform.LibVlcAudio.Instance?.IsDucked == true;
                if (i.VideoKind == null && _remoteBrowserVideoActive) i.VideoKind = "web";
                if (LockCardWindow.RemoteSnapshot is { } card)
                {
                    i.LockText = card.Text;
                    i.LockPos = card.Pos;
                    i.LockTypos = card.Typos;
                    i.LockDone = card.Done;
                }
                i.IdleSeconds = Platform.DesktopIdle.LastSeconds();   // WPF RemoteControlService.Screen.cs:304
            };
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.HeadFill = fill;
            Closed += (_, _) => { if (ConditioningControlPanel.Services.Remote.RemoteScreenFeed.HeadFill == fill) ConditioningControlPanel.Services.Remote.RemoteScreenFeed.HeadFill = null; };
        }

        /// <summary>WPF OnRemoteControllerChanged (:784).</summary>
        internal void OnRemoteControllerChanged()
        {
            if (_remoteControlClosed) return;   // a posted change after close must not open a new pill
            var connected = RemoteControllerConnected;
            UpdateStartButtonForRemoteControl(connected);
            if (connected) { ShowRemoteControlOverlay(); NotifyRemoteControllerJoined(); EnsureRemoteHud(); }
            else
            {
                HideRemoteControlOverlay();
                RemoteHudPill?.Refresh();   // WPF: the pill hides itself when nobody holds the remote
                // WPF RemoteControlService.cs:1189: opt-in disconnect stops an idle overlay service.
                if (CoreSettings.Current.StopEffectsOnRemoteDisconnect && !CoreEngine.IsRunning)
                {
                    Overlays.SpiralOverlay.Stop(); Overlays.PinkFilterOverlay.Stop();
                }
            }
        }

        /// <summary>WPF MainWindow.RemoteHud.cs: the subject's More / Easy / Stop pill.</summary>
        internal RemoteHudWindow? RemoteHudPill { get; private set; }
        private bool _remoteControlClosed;

        private void EnsureRemoteHud()
        {
            try
            {
                RemoteHudPill ??= new RemoteHudWindow(() => RemoteControlTabView.Relay.Value, StopFromRemoteHud, () => this);
                RemoteHudPill.Refresh();
            }
            catch (Exception ex) { Serilog.Log.Warning("RemoteHud: could not show: {E}", ex.Message); }
        }

        private void DisposeRemoteHud()
        {
            var hud = RemoteHudPill;
            RemoteHudPill = null;
            hud?.Dispose();
        }

        /// <summary>WPF StopFromRemoteHud: the local half is exactly what the panic key would do now (Core
        /// VoicePanicReach), so Lockdown or panic off refuses it and a leash alone gets the leash-only stop. True when
        /// the full panic ran; RemoteRelay.SendSignalAsync applies the same rule to its forced stop.</summary>
        internal bool StopFromRemoteHud()
        {
            var full = VoicePanicReach.PanicKeyRuns(LockdownActive, CoreSettings.Current.PanicKeyEnabled);
            HandlePanicKeyPress(DateTime.Now, fromStopButton: true);
            return full;
        }

        /// <summary>WPF OnRemoteControllerIdleChanged (:818): orange "may be idle", else the grey default.</summary>
        internal void OnRemoteControllerIdleChanged()
        {
            if (Named<TextBlock>("TxtRemoteOverlaySubtitle") is not { } t) return;
            var idle = RemoteControlTabView.Relay.Value.ControllerIdle;
            t.Bind(TextBlock.TextProperty, new Binding($"[{(idle ? "label_controller_may_be_idle" : "label_someone_else_is_controlling_your_app")}]")
            { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
            t.Foreground = new SolidColorBrush(idle ? Color.FromRgb(0xFF, 0xA5, 0x00) : Color.FromRgb(0xA0, 0xA0, 0xA0));
        }

        /// <summary>WPF OnRemoteSessionEnded (:832), shell half; the tab unticks itself.</summary>
        internal void OnRemoteSessionEnded()
        {
            DisposeRemoteHud();   // WPF OnRemoteSessionEnded
            // WPF RemoteControlService.cs:1045: session cleanup leaves the wearer's engine running.
            if (!CoreEngine.IsRunning) { Overlays.SpiralOverlay.Stop(); Overlays.PinkFilterOverlay.Stop(); }
            HideRemoteControlOverlay();
            UpdateStartButtonForRemoteControl(false);
            Platform.FriendsHead.Service?.LeaveActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Remote);   // WPF RemoteControlService.cs:410
            ShowFromTray();
        }

        /// <summary>WPF OnRemoteCommandReceived (:1091): quiet verbs make no toast.</summary>
        internal void OnRemoteCommandReceived(string action)
        {
            RemoteHudPill?.NoteAction(action);
            if (action == "trigger_panic") ShowFromTray();
            if (RemoteCommands.Quiet.Contains(action)) return;
            ShowCommandNotification(action);
        }

        /// <summary>WPF ShowRemoteControlOverlay (:891).</summary>
        private void ShowRemoteControlOverlay()
        {
            var r = RemoteControlTabView.Relay.Value;
            CancelRemoteMoreConfirmation();
            // Native web view airspace, WPF :904; not while the controller's own video plays (a reconnect mid-video keeps it).
            if (!_remoteOverlayBrowserRevealed && LeashBrowser is { } browser) browser.IsVisible = false;
            var text = string.IsNullOrEmpty(r.SessionCode) ? "" : $"Session: {string.Join(" ", r.SessionCode.ToCharArray())}";
            if (!string.IsNullOrEmpty(r.ConnectPin)) text += $"  PIN: {r.ConnectPin}";
            if (Named<TextBlock>("TxtOverlaySessionCode") is { } code) code.Text = text;
            // The big picker: the first three slots above End Session, the last two below (WPF LoadSettings).
            var presets = CoreSettings.Current.RemoteEmotePresets;
            if (Named<ItemsControl>("LstEmotePresetsBigTop") is { } top) top.ItemsSource = presets.Take(3).ToList();
            if (Named<ItemsControl>("LstEmotePresetsBigBottom") is { } bottom) bottom.ItemsSource = presets.Skip(3).ToList();
            if (Named<Border>("RemoteControlOverlay") is { } o) { o.IsVisible = true; o.Opacity = 1; }
            _remoteOverlayHidingAt = null;
            _remoteOverlayTimer ??= new DispatcherTimer(RemoteOverlaySlowTick, DispatcherPriority.Background, (_, _) => RemoteOverlayTick());
            _remoteOverlayTimer.Start();
            RemoteOverlayTick();
        }

        // WPF :946: a controller video has lifted the blindfold; Show must not put it back underneath.
        private bool _remoteOverlayBrowserRevealed;

        /// <summary>WPF RevealBrowserForRemoteVideo (:951): the controller's video wins over the overlay card (never
        /// over a leash gate or a tour: RestoreBrowser keeps those); when it stops and the controller is still here,
        /// the card gets the browser's space back.</summary>
        private void RevealBrowserForRemoteVideo(bool reveal)
        {
            _remoteOverlayBrowserRevealed = reveal;
            if (reveal) RestoreBrowser();
            else if (Named<Border>("RemoteControlOverlay")?.IsVisible == true && LeashBrowser is { } browser) browser.IsVisible = false;
        }

        /// <summary>WPF's 1 s session-info cadence; 100 ms only while a toast or fade-out is pending (P07).</summary>
        internal static readonly TimeSpan RemoteOverlaySlowTick = TimeSpan.FromSeconds(1), RemoteOverlayFastTick = TimeSpan.FromMilliseconds(100);
        internal TimeSpan? RemoteOverlayInterval => _remoteOverlayTimer?.Interval;

        private void SetRemoteOverlayCadence()
        {
            if (_remoteOverlayTimer is not { } timer) return;
            var want = _remoteToastShownAt != null || _remoteOverlayHidingAt != null ? RemoteOverlayFastTick : RemoteOverlaySlowTick;
            if (timer.Interval != want) timer.Interval = want;
        }

        /// <summary>WPF HideRemoteControlOverlay (:915): fade 200 ms, then collapse; the toast stops too.</summary>
        internal void HideRemoteControlOverlay()
        {
            CancelRemoteMoreConfirmation();
            if (Named<Border>("RemoteControlOverlay") is not { IsVisible: true } o) return;
            o.Opacity = 0;
            _remoteToastShownAt = null;
            _remoteOverlayHidingAt = RemoteOverlayTime.GetTimestamp();
            SetRemoteOverlayCadence();
        }

        /// <summary>The overlay's one timer (runs only while the overlay is up): WPF's 1 s session info
        /// refresh (:1057), the 2 s toast hold (:1240) and the fade-out collapse.</summary>
        internal void RemoteOverlayTick()
        {
            if (_remoteOverlayHidingAt is { } h && RemoteOverlayTime.GetElapsedTime(h) >= RemoteOverlayFadeOut)
            {
                _remoteOverlayHidingAt = null;
                _remoteOverlayTimer?.Stop();
                if (Named<Border>("RemoteControlOverlay") is { } o) o.IsVisible = false;
                // WPF MainWindow.Leash.cs:185-201: the gate owns the browser until it goes; a tour that is
                // still up keeps it hidden too (#4384). One rule: RestoreBrowser (MainShellWindow.BrowserCover.cs).
                _remoteOverlayBrowserRevealed = false;
                RestoreBrowser();
                if (Named<Border>("RemoteCommandNotification") is { } n0) n0.Opacity = 0;
                return;
            }
            if (_remoteToastShownAt is { } t && RemoteOverlayTime.GetElapsedTime(t) >= RemoteToastHold)
            {
                _remoteToastShownAt = null;
                if (Named<Border>("RemoteCommandNotification") is { } n) n.Opacity = 0;
            }
            SetRemoteOverlayCadence();
            UpdateRemoteSessionInfo();
        }

        /// <summary>WPF UpdateRemoteSessionInfo (:1057): the idle card, or name / mm:ss of mm:ss (+ PAUSED) / phase.</summary>
        private void UpdateRemoteSessionInfo()
        {
            var running = App.Sessions is { IsRunning: true, CurrentSession: not null };
            if (Named<Control>("RemoteSessionIdle") is { } idle) idle.IsVisible = !running;
            if (Named<Control>("RemoteSessionActive") is { } active) active.IsVisible = running;
            if (!running) return;
            var s = App.Sessions!;
            var session = s.CurrentSession!;
            if (Named<TextBlock>("TxtRemoteSessionName") is { } name) name.Text = $"{session.Icon} {session.GetModeAwareName()}";
            var total = TimeSpan.FromMinutes(session.DurationMinutes);
            if (Named<TextBlock>("TxtRemoteSessionTime") is { } time) time.Text = $"{s.Elapsed:mm\\:ss} / {total:mm\\:ss}{(s.IsPaused ? $"  ⏸ {Loc.Get("label_paused")}" : "")}";
            var i = s.CurrentPhaseIndex;
            if (Named<TextBlock>("TxtRemoteSessionPhase") is { } phase)
                phase.Text = session.Phases != null && i >= 0 && i < session.Phases.Count ? session.GetModeAwarePhaseName(session.Phases[i]) : "";
        }

        /// <summary>WPF ShowCommandNotification (:1231): the label for 2 s.</summary>
        private void ShowCommandNotification(string action)
        {
            if (Named<TextBlock>("TxtRemoteCommand") is { } t)
                t.Text = RemoteCommands.LabelKeys.TryGetValue(action, out var k) ? Loc.Get(k) : action.Replace("_", " ");
            if (Named<Border>("RemoteCommandNotification") is { } n) n.Opacity = 1;
            _remoteToastShownAt = RemoteOverlayTime.GetTimestamp();
            SetRemoteOverlayCadence();
        }

        /// <summary>WPF NotifyRemoteControllerJoined (:1481): the tray balloon (here the OS notification).</summary>
        private void NotifyRemoteControllerJoined()
        {
            try { Platform.OsNotifications.Show(Loc.Get("title_remote_controller_joined"), Loc.Get("msg_remote_controller_joined")); }
            catch (Exception ex) { Serilog.Log.Debug("Remote controller notice failed: {Error}", ex.Message); }
            if (WindowState == WindowState.Minimized || !IsVisible)
                try { RemoteJoinAttention(this); }
                catch (Exception ex) { Serilog.Log.Debug("Remote controller attention failed: {Error}", ex.Message); }
        }

        /// <summary>WPF UpdateStartButtonForRemoteControl (StartStop.cs:992): disabled, green, 🎮 REMOTE CONNECTED.</summary>
        internal void UpdateStartButtonForRemoteControl(bool connected)
        {
            if (Named<Button>("BtnStart") is not { } b) return;
            b.IsEnabled = !connected;
            if (!connected) { UpdateStartButton(force: true); return; }
            b.Bind(BackgroundProperty, new Binding { Source = new SolidColorBrush(Color.FromRgb(0x00, 0xFF, 0x88)) });
            if (Named<TextBlock>("TxtStartIcon") is { } icon) icon.Text = "\U0001F3AE";
            Named<TextBlock>("TxtStartLabel")?.Bind(TextBlock.TextProperty,
                (Binding)new Localization.StrExtension("label_remote_connected").ProvideValue(null!));
            ApplyStartHeroState();
        }

        /// <summary>WPF BtnEndRemoteSession_Click (:1255): stop the relay; the tab unticks on SessionEnded.</summary>
        private async void BtnEndRemoteSession_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            await RemoteControlTabView.Relay.Value.StopAsync();
            HideRemoteControlOverlay();
            UpdateStartButtonForRemoteControl(false);
        }

        private void CancelRemoteMoreConfirmation()
        {
            _remoteMoreLifetime?.Cancel();
            _remoteMoreLifetime?.Dispose();
            _remoteMoreLifetime = null;
            _remoteMoreConfirmation?.Cancel();
            _remoteMoreConfirmation?.Dispose();
            _remoteMoreConfirmation = null;
            if (Named<TextBlock>("TxtRemoteMoreStatus") is { } status) status.Text = "";
        }

        private System.Threading.CancellationToken RestartRemoteMoreConfirmation()
        {
            _remoteMoreConfirmation?.Cancel();
            _remoteMoreConfirmation?.Dispose();
            _remoteMoreConfirmation = new System.Threading.CancellationTokenSource();
            return _remoteMoreConfirmation.Token;
        }

        // The overlay covers the remote tab while connected; More remains available here.
        private async void BtnRemoteMoreOverlay_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (!RemoteControllerConnected || Named<TextBlock>("TxtRemoteMoreStatus") is not { } status) return;
            _remoteMoreLifetime ??= new System.Threading.CancellationTokenSource();
            await RemoteControlTabView.SendMoreAndReportAsync(status, _remoteMoreLifetime.Token, RestartRemoteMoreConfirmation);
        }

        private async void BtnEmotePresetBig_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (sender is Button { Tag: Models.EmotePreset p } && !string.IsNullOrWhiteSpace(p.Text))
                await RemoteControlTabView.SendEmoteAndReportAsync(p.Text, p.Icon ?? "", "preset", Named<TextBlock>("TxtEmoteStatusBig"));
        }

        private async void BtnEmoteCustomSendBig_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e) => await SendBigCustomEmote();

        private async void TxtEmoteCustomBig_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SendBigCustomEmote();
        }

        private System.Threading.Tasks.Task SendBigCustomEmote() =>
            Named<TextBox>("TxtEmoteCustomBig") is { } box && Named<TextBlock>("TxtEmoteStatusBig") is { } status
                ? RemoteControlTabView.SendCustomEmoteAsync(box, status) : System.Threading.Tasks.Task.CompletedTask;
    }
}
