// PORTED from ConditioningControlPanel/MainWindow/MainWindow.StartStop.cs: BtnStart_Click (:35),
// BtnStartMenu_Click, MenuStartNormal_Click, StartEngine (:294), StopEngine (:444) and
// UpdateStartButton (:944), for the features Core drives (CoreEngine). The session half of
// BtnStart_Click (stop-session dialog) is ConfirmStopSession (MainShellWindow.SessionRun.cs).
// Remaining lifecycle gaps are listed in docs/avalonia-r72-start-stop-recut.md.
// MenuJumpRightIn_Click / RandomizeAndStart (:132) are ported.

using System;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Localization;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using WpfPlacement = ConditioningControlPanel.Avalonia.Controls.WpfPlacement;
using WpfPlacementMode = ConditioningControlPanel.Avalonia.Controls.WpfPlacementMode;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        // Bumped by every Stop, so a Start still waiting on the portal bind (up to 30 s) is dropped
        // if the user stopped or panicked meanwhile.
        private static int _engineGen;
        // The generation of a user engine or session start, or a remote session start, waiting on the
        // portal: the dose keeper never starts over it (its own start would bump _engineGen and drop it).
        private static int? _pendingUserEngineGen;
        private System.DateTime? _emiEngineStartedUtc;
        internal System.Action<string, object> EmiMoment = (name, context) => EmiDesk.EmiDeskService.Instance.Fire(name, context);
        internal System.Func<System.DateTime> EmiNow = () => System.DateTime.UtcNow;

        internal void EmiEngineStarted(bool systemInitiated)
        {
            _emiEngineStartedUtc = EmiNow();
            EmiMoment("engineStarted", new { systemInitiated });
        }

        internal void EmiEngineStopped()
        {
            var start = _emiEngineStartedUtc;
            _emiEngineStartedUtc = null;
            int minutes = start == null ? 0 : System.Math.Max(0, (int)(EmiNow() - start.Value).TotalMinutes);
            EmiMoment("engineStopped", new { minutes });
        }

        // WPF MainWindow.xaml.cs:146 / MainWindow.StartStop.cs:607.
        internal event EventHandler? EngineStopped;

        private void BtnStartMenu_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            // WPF MainWindow.StartStop.cs:150-155: the click hangs the menu under the button (Placement Bottom, left
            // edges level) and the placement stays for a later right-click, as on WPF; until then it opens at the pointer.
            if (sender is Button b && b.ContextMenu is { } menu) { WpfPlacement.Apply(menu, WpfPlacementMode.Bottom); menu.Open(b); }
        }

        private async void BtnStart_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            FlashStartIgnition(); // WPF MainWindow.StartStop.cs:40
            if (RemoteControllerConnected) return;   // WPF StartStop.cs:43: a controller drives
            // Row B157: a stop that did not finish keeps the button on Stop. Row C53: its press runs the stop ONCE more
            // and clears the mark, so the next press starts; the refusals below apply only to a running engine.
            if (TryFinishIncompleteStop()) return;
            var stopOffered = CoreEngine.IsRunning;
            if (stopOffered && RefuseStopUnderLockdown()) return;
            // WPF MainWindow.StartStop.cs:58: a running session asks first; declining keeps everything on.
            // Row C57: the plain running flag, so a paused session is resumed by the press below, never ended here.
            if (CoreEngine.IsRunning && App.Sessions?.IsRunning == true)
            {
                Serilog.Log.Information("Start button: asking to stop the running session");
                await ConfirmStopSession("dialog_stop_session_title", "dialog_stop_session_body",
                    "btn_stop_session_yes", "btn_stop_session_no");
                if (!App.Sessions.IsRunning)
                {
                    // WPF StartStop.cs:101-111: a stop by hand inside the window holds the scheduler off.
                    Scheduler.NoteManualStop(CoreSettings.Current, SchedulerNow());
                    StopEngine();
                }
                return;
            }
            if (stopOffered)
            {
                Serilog.Log.Information("Start button: stopping the engine");
                Scheduler.NoteManualStop(CoreSettings.Current, SchedulerNow());
                App.Achievements?.TrackPanicPressed();
                StopEngine();
            }
            else
            {
                // WPF StartStop.cs:110-111: only this START press (and a session started with the engine off,
                // which goes through it) clears the manual-stop memory; Start normally, Jump right in and
                // Resume do not.
                Scheduler.NoteManualStart();
                StartEngineFromUser();
            }
        }

        /// <summary>Row C53: a press made while the engine is not running and the last stop did not finish runs the stop
        /// once more, then clears the mark whatever the result and repaints, so the next press starts. No refusal, no
        /// escape attempt and no manual-stop note: nothing is running. False when there is nothing to finish.</summary>
        internal bool TryFinishIncompleteStop()
        {
            if (CoreEngine.IsRunning || !CoreEngine.StopIncomplete) return false;
            Serilog.Log.Information("Engine: the stop that did not finish runs once more");
            // Row C64: the engine's stop only (the generation bumped as StopEngine does), never the session's pause or
            // StopEngine's Dare interrupt: after the scheduler's window end the session runs on, and a pause here would
            // be counted against its XP with no question, under a Lockdown too.
            _engineGen++;
            _pendingUserEngineGen = null;
            _engineStopKeepsSession = true;
            try { CoreEngine.Stop(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Engine: the repeated stop failed"); }
            finally
            {
                _engineStopKeepsSession = false;
                CoreEngine.ClearStopIncomplete();
                // Row C64: the surfaces that paint from the mark repaint after it is cleared (the stop's own event
                // repainted them while it was still set).
                try { UpdateStartButton(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Engine: repainting the Start button failed"); }
                try { LauncherWindow.Instance?.RefreshStatus(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Engine: repainting the launcher failed"); }
                try { Tube?.UpdateQuickMenuState(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Engine: repainting the tube's menu failed"); }
            }
            return true;
        }

        /// <summary>WPF StartEngineFromUser: only the user's own START ends the post-panic quiet early
        /// (Core PanicAftermath); the scheduler, programs, a remote or the Lockdown keeper never do.</summary>
        internal void StartEngineFromUser()
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            StartEngine(systemInitiated: false, resumeSession: true);
        }

        private void MenuJumpRightIn_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e) => RandomizeAndStart();

        /// <summary>WPF StartStop.cs:142 "Jump right in": a fun, non-overwhelming mix with random
        /// pacing, then Start. Refused whole mid-session (it used to re-roll a prescribed mix).
        /// Setters clamp, so the ranges are always safe.</summary>
        internal void RandomizeAndStart(System.Random? rng = null)
        {
            if (RefuseActionIfSessionLocked("jump-right-in")) return;
            rng ??= new System.Random();
            var s = CoreSettings.Current;
            s.FlashEnabled = true;
            s.FlashFrequency = rng.Next(20, 81);
            s.SimultaneousImages = rng.Next(2, 9);
            s.SubliminalEnabled = true;
            s.SubliminalFrequency = rng.Next(3, 13);
            s.SpiralEnabled = rng.Next(2) == 0;
            s.PinkFilterEnabled = rng.Next(2) == 0;
            CoreSettings.Save();
            if (!CoreEngine.IsRunning) StartEngineFromUser();
        }

        private void MenuStartNormal_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (!CoreEngine.IsRunning) StartEngineFromUser();
        }

        /// <summary>WPF StartEngine, through the portal wrapper so the panic key is bound first.</summary>
        internal void StartEngine(bool systemInitiated = true, bool resumeSession = false, bool lockdownDose = false)
        {
            var gen = ++_engineGen;
            if (!systemInitiated) _pendingUserEngineGen = gen;
            StartEffect(() =>
            {
                if (!systemInitiated && _pendingUserEngineGen == gen) _pendingUserEngineGen = null;
                if (gen != _engineGen || CoreEngine.IsRunning)
                {
                    if (lockdownDose && (gen == _engineGen || gen == _doseEngineGeneration)) _dosePicked = null;
                    return;
                }
                // The dose keeper re-checks at the moment the portal lets it start (MainShellWindow.LockdownDose.cs).
                if (lockdownDose && !CanStartLockdownDoseEngine()) { _dosePicked = null; return; }
                if (lockdownDose) _doseEngineStarted = true;
                // WPF StartStop.cs:345-350: no notice for audio-only or system starts.
                if (!systemInitiated && !CoreSettings.Current.AudioOnlySession) WarnIfFlashLibraryEmpty();
                if (!systemInitiated) App.Achievements?.CheckRelapse();
                // WPF StartEngineFromUser: a resume is not a new run; the parked session comes back after the start.
                var resuming = resumeSession && App.Sessions is { IsRunning: true, IsPaused: true };
                if (!systemInitiated) Platform.DareHead.Resume();
                try { CoreEngine.Start(resumingSession: resuming, systemInitiated: systemInitiated); }   // WPF StartStop.cs:341
                catch { Platform.DareHead.Interrupt(); throw; }
                StartEngineRamp();
                if (resuming) App.Sessions?.ResumeAfterEngineStart();
                // WPF StartStop.cs:416-422; refuses unless enabled + consent + entitled. A panic stop holds
                // Takeover off until the user restarts it (StopAutonomyForPanic), so an engine start never lifts it.
                if (!AutonomyStoppedForPanic) Autonomy.Start();
                PinkRushHost.Start();              // WPF StartEngine :309 App.SkillTree?.Start()
                PinkFilterOverlay.Refresh(this);   // WPF App.Overlay.Start()
                Platform.OverlayZOrder.Start();
                SpiralOverlay.Refresh(this);
                CornerGifOverlay.Refresh(this);
                EmiEngineStarted(systemInitiated); // WPF StartStop.cs:420-421
                BrainDrainOverlay.Start(this);
                StartConditioningTimeTracker();    // WPF StartEngine :423
                UpdateStartButton();
                if (!systemInitiated) _ = MaybePromptMandatoryVideoEnhancement(this, () => CoreEngine.IsRunning,   // WPF StartStop.cs:443
                    () => Platform.WebcamTracker.Instance.IsRunning, () => Named<Tabs.SettingsTabView>("SettingsTab")?.BtnWebcamTracking_Click(null, new()));
                if (resuming) { SetPauseButton(false); OnSessionTick(); }   // the parked run is live again: repaint Pause and the labels
                if (lockdownDose) BarkLockdownDose(engineStarted: true);
            });
        }

        /// <summary>WPF MainWindow.StartStop.cs:365-367: Audio Only forces the existing layered bed.</summary>
        internal void OnEngineStarted()
        {
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SyncShowRunning();   // WPF App.IsEngineRunning setter: the panel stands down
            global::ConditioningControlPanel.Services.Super.SuperStageHost.Sync();
            global::ConditioningControlPanel.Services.Season.WinterSeason.RaiseChanged();
            Possession.PossessionAvaloniaHead.Warden?.ResumeForEngineStart();
            var settings = CoreSettings.Current;
            Services.EngineCrashSentinel.Mark(
                $"started {System.DateTime.Now:yyyy-MM-dd HH:mm:ss} | flash {settings.FlashFrequency}/min x{settings.SimultaneousImages}" +
                $" | bubbles {(settings.BubblesEnabled ? "on" : "off")} | video {(settings.MandatoryVideosEnabled ? "on" : "off")}" +
                $" | subliminal {(settings.SubliminalEnabled ? "on" : "off")}");
            if (CoreSettings.Current.AudioOnlySession) Platform.LayeredAudio.Instance?.Start(ignoreMasterToggle: true);
            // WPF StartStop.cs:322-324: the collage wallpaper is an ambient desktop effect for any session (audio-only
            // included), so it starts here, where every engine start lands (user, session, scheduler, remote). It does
            // nothing unless Studio > Wallpaper is on.
            try { Platform.WallpaperHead.Service?.StartCollage(); }
            catch (System.Exception ex) { Serilog.Log.Warning("[Wallpaper] start with the engine failed: {E}", ex.Message); }
        }

        /// <summary>WPF StopEngine. Saved flags are left alone; <see cref="OnEngineStopped"/> clears the screen.
        /// A running session is paused first, not ended (panic, tray Stop): WPF MainWindow.xaml.cs:1726.</summary>
        internal static void StopEngine(bool onlyIfRunning = false)
        {
            _engineGen++;
            _pendingUserEngineGen = null;
            if (onlyIfRunning && !CoreEngine.IsRunning) return;
            // Row C55: each of the three in its own try, so the engine's stop always runs.
            try { Platform.DareHead.Interrupt(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Engine stop: the Dare's interrupt failed"); }
            try { App.Sessions?.Pause(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Engine stop: the session's pause failed"); }
            CoreEngine.Stop();
        }

        /// <summary>The Dare's interrupt of <see cref="StopEngineKeepingSession"/>; a field so a test can stand in one
        /// that throws (row C65). No product code assigns it.</summary>
        internal static Action KeepingSessionDareInterrupt = Platform.DareHead.Interrupt;

        // Set while the scheduler's window-end stop runs, so OnEngineStopped leaves the session alone.
        private static bool _engineStopKeepsSession;

        /// <summary>WPF SchedulerTimer_Tick (StartStop.cs:871-881): the window's end calls StopEngine, and
        /// StopEngineCore (:470-633) never touches the session engine. The effects stop, the session keeps
        /// counting, completes on its own clock and pays its XP; no pause is charged and nothing is barked.</summary>
        internal static void StopEngineKeepingSession()
        {
            _engineGen++;
            _pendingUserEngineGen = null;
            // Row C65: the interrupt in its own try, so the window's end always stops the engine.
            try { KeepingSessionDareInterrupt(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Engine stop (window end): the Dare's interrupt failed"); }
            _engineStopKeepsSession = true;
            try { CoreEngine.Stop(); }
            finally { _engineStopKeepsSession = false; }
        }

        /// <summary><see cref="CoreEngine.StoppedHook"/>: the head half of StopEngineCore.</summary>
        internal void OnEngineStopped()
        {
            // Row B157: every step on its own, so one that throws never skips the steps after it (the playlist, the
            // layered audio, the unduck, the cards). A step that threw marks the stop incomplete and the Start button
            // is repainted after the last step, so it keeps offering Stop.
            var trace = Platform.StopTrace.Begin("engine stop");
            var failed = false;
            void Step(string name, Action step)
            {
                try { step(); }
                // Row C56: marked at once, so every later step and the stopped event's subscribers see it.
                catch (Exception ex) { failed = true; CoreEngine.MarkStopIncomplete(); Serilog.Log.Warning(ex, "[Shell] engine stop: the {Step} step failed", name); }
                finally { trace.Mark(name); }
            }
            try
            {
                Step("overlay z-order", Platform.OverlayZOrder.Stop);
                Step("dare", Platform.DareHead.Interrupt);
                Step("ambient fx", () => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SyncShowRunning());
                Step("super stage", global::ConditioningControlPanel.Services.Super.SuperStageHost.Stop);
                Step("winter", global::ConditioningControlPanel.Services.Season.WinterSeason.RaiseChanged);
                Step("video enhance nudge", () => StopVideoEnhanceNudgeForPanic(this));
                // Direct Core stops (a remote panic) also freeze the session clock. A session's own Stop
                // has already cleared IsRunning by the time it stops the engine, so this is a no-op there.
                // The scheduler's window-end stop is the one stop that leaves the session running (WPF :871-881).
                Step("session pause", () => { if (!_engineStopKeepsSession) App.Sessions?.Pause(); });
                Step("deeper editor errors", CloseDeeperEditorErrors);
                Step("browser discovery", () => { if (Named<Views.Tabs.SettingsTabView>("SettingsTab") is { } settingsTab) { settingsTab.StopBrowserDiscovery(suppressCompletion: true); settingsTab.StopBrowserEnhancement(); } });
                // WPF StartStop.cs:577-580 ExitBrowserFullscreenForTeardown (#952): a topmost fullscreen browser
                // left up by a session's end hides the completion dialog behind it (#4423).
                Step("browser fullscreen", ExitBrowserPopoutFullscreen);
                Step("crash sentinel", Services.EngineCrashSentinel.Clear);
                Step("emi", EmiEngineStopped); // WPF StartStop.cs:570-579
                Step("programs row", Platform.ProgramEngineBridge.RaiseSessionChanged);   // any session end repaints the Programs row
                // WPF StartStop.cs:480-482: Stop stops everything (owner, 7.1.8): the audio player with a playlist
                // goes quiet with the engine. The list stays. StartEngine never touches the player.
                Step("audio playlist", App.StopAudioPlaylist);
                // WPF StartStop.cs:479-483: the collage stops and the user's wallpaper comes back, unless "Run with CCP" keeps
                // it up while CCP is open. Panic never relies on this (PanicSurfaces "wallpaper").
                Step("wallpaper", () => { if (!WallpaperHost.ShouldBeUp(CoreSettings.Current, engineRunning: false)) Platform.WallpaperHead.Service?.StopCollage(); });
                // WPF StartStop.cs:485: hand back anything a Takeover pulse borrowed before the overlays go;
                // also retires the pulse timers so an old one cannot end the next run's bubbles.
                Step("takeover pulses", CancelAutonomyPulses);
                // WPF StartStop.cs:548-555: Takeover the user did not switch on for itself stops with the engine.
                Step("takeover", () => { if (!AutonomyScheduler.CanStart(CoreSettings.Current)) Autonomy.Stop(); });
                Step("screen shake", Deeper.ScreenShake.Stop);
                // WPF MainWindow.StartStop.cs:533-547: preserve only the standalone bed, release ducking.
                Step("layered audio", () => { if (!CoreSettings.Current.AudioLayersEnabled) Platform.LayeredAudio.Instance?.Stop(); });
                Step("unduck", () => Platform.LibVlcAudio.Instance?.ForceUnduck());
                Step("pink rush", PinkRushHost.Stop);                   // WPF StartStop.cs:505 App.SkillTree?.Stop()
                Step("conditioning time", StopConditioningTimeTracker);         // WPF StartStop.cs:540
                Step("desktop overlays", () => App.StopDesktopOverlays(final: false));
                // WPF StartStop.cs:547-553: the engine is stopping, so nothing queued may fire afterwards. Reset the
                // shared interaction queue BEFORE the cards close, or a lock card's completion would start a waiting one.
                Step("lock card queue", LockCardWindow.ForceResetQueue);
                Step("pop quiz windows", () => PopQuizHost.Instance.CloseAll());   // WPF StartStop.cs:521
                Step("lock cards", LockCardWindow.ForceCloseAll);
                Step("quiz windows", QuizWindow.ForceCloseAll);
                Step("descent fuse", DescentFuseWindow.ForceCloseAll);
                Step("enhancement fullscreen", Deeper.EnhancementPlayerWindow.ForceExitFullscreenAll);
                Step("pink filter", () => PinkFilterOverlay.Refresh(this));
                Step("start button", () => UpdateStartButton());
                Step("engine ramp", StopEngineRamp);
                Step("audio settings", Views.Controls.AppSettings.AudioSettingsBinder.RaiseChanged); // WPF restores session settings before StopEngine
                Step("engine stopped event", () => EngineStopped?.Invoke(this, EventArgs.Empty));
                // A paused session keeps its labels, lock and pause button (WPF StopEngine leaves them).
                if (App.Sessions?.IsRunning == true) { Step("session labels", () => { SetPauseButton(App.Sessions.IsPaused); OnSessionTick(); }); return; }
                // WPF OnSessionStopped: the session button and the dials come back on every exit path.
                Step("session button", () => NamedIfCreated<Tabs.PresetsTabView>("PresetsTab")?.SetSessionButtonLabel(null));
                Step("pause button", () => { if (Named<Button>("BtnPauseSession") is { } pause) pause.IsVisible = false; });
                Step("session feature lock", () => RefreshSessionFeatureLock());
                Step("memory trim", () => Platform.MemoryTrim.Trim("engine-stop", compactLoh: true));
            }
            finally
            {
                trace.Finish();
                if (failed)
                {
                    CoreEngine.MarkStopIncomplete();
                    try { UpdateStartButton(); }
                    catch (Exception ex) { Serilog.Log.Warning(ex, "[Shell] engine stop: repainting the Start button failed"); }
                }
            }
        }

        /// <summary>WPF UpdateStartButton (StartStop.cs:1002-1050): red ■ Stop while running, solid PinkBrush ▶ Start
        /// otherwise (ApplyStartHeroState then lays the idle charge over it).</summary>
        internal void UpdateStartButton(bool force = false)
        {
            if (!force && RemoteControllerConnected) return;   // WPF :941 keeps the remote label
            var running = CoreEngine.RunningOrStopIncomplete;   // row B157: a stop that did not finish keeps "Stop"
            if (Named<Button>("BtnStart") is { } b)
            {
                if (running) b.Bind(BackgroundProperty, new Binding { Source = new SolidColorBrush(Color.FromRgb(255, 107, 107)) });
                else b.Bind(BackgroundProperty, b.GetResourceObservable("PinkBrush"));   // WPF :1028 FindResource("PinkBrush")
            }
            // A running session shows the same "■ Stop" (WPF writes the session name and clock into the XAML label
            // this content has already replaced, Presets.cs:1898 vs StartStop.cs:1010, so they never show there);
            // OnSessionTick only lays the session's red under it.
            PaintStartContent(running ? "■" : "▶", 20, new global::Avalonia.Thickness(0, 0, 10, 0), running ? "label_stop" : "label_start", 18, 60);
            RefreshBarStatus();
            if (App.Sessions?.IsRunning == true) OnSessionTick();
            // Cosmetic, and also reached from OnEngineStopped (panic, stop): a throw here must not skip the
            // pause-button / session-label / RefreshSessionFeatureLock steps that follow it there.
            try { ApplyStartHeroState(); }
            catch (System.Exception ex) { Serilog.Log.Debug(ex, "[Shell] start hero state"); }
            try { _guide?.EngineChanged(); }
            catch (System.Exception ex) { Serilog.Log.Debug(ex, "[Shell] tutorial hint"); }
        }

        /// <summary>The Start button's icon and label as WPF builds them each time (StartStop.cs:1010-1019, 1029-1038,
        /// 1060-1066): Start and Stop hold the label at Width 60 and FontSize 18 behind a 20-wide icon with a 10 gap;
        /// the remote label is FontSize 14 at its natural width behind a 24-wide icon with an 8 gap.</summary>
        internal void PaintStartContent(string glyph, double iconWidth, global::Avalonia.Thickness iconMargin, string labelKey, double labelSize, double labelWidth)
        {
            if (Named<TextBlock>("TxtStartIcon") is { } icon)
            {
                icon.Text = glyph;
                icon.Width = iconWidth;
                icon.Margin = iconMargin;
            }
            if (Named<TextBlock>("TxtStartLabel") is not { } label) return;
            label.Bind(TextBlock.TextProperty, (Binding)new StrExtension(labelKey).ProvideValue(null!));
            label.FontSize = labelSize;
            label.Width = labelWidth;
        }
    }
}
