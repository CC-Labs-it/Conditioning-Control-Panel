using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk
{
    /// <summary>
    /// The one owner of whether EMI is out: summon, dismiss, toggle, and the mute prompt.
    ///
    /// <para>PORTED (the summon/dismiss half only) from
    /// <c>ConditioningControlPanel/Services/EmiDesk/EmiDeskService.cs</c>: Toggle :236, Summon :263,
    /// Dismiss :420, EnsureWindow :607, MaybeAskAboutMuting :1541, AvatarMuted :80. The dock chip,
    /// the hover x and the settings switch all route here, so none of them owns her twice.</para>
    ///
    /// <para>ponytail: not here yet, each a named WPF member: other offers and the nudge machine.
    /// Not ported because WPF never reaches
    /// them: the knock (<c>TryKnock</c>; its only caller <c>MainWindow.QueueEmiKnock</c> has no call
    /// site) and the tube hand-off (<c>SetTubeEmiVisible</c> has no caller; the <c>TubeDeskVisibility</c>
    /// rule itself is in CCP.Core). The system-wide chord
    /// (<c>ApplyHotkey</c>) is here, grabbed through Platform/X11SummonChord.</para>
    /// </summary>
    internal sealed partial class EmiDeskService
    {
        public static EmiDeskService Instance { get; } = new();

        // WPF IntakeHostService.Launch and DisposeAll: count the use, fire the opening line (spoken only while
        // she is out), then the intakeRunning hold, which the line engine arms even while she is away.
        internal void BeginIntake()
        {
            EmiState.NoteUsage("intake");
            Fire("intakeOpened");
            Fire("intakeRunning");
        }

        internal void EndIntake() => LineEngine.ReleaseHold("intakeRunning");

        private EmiDeskWindow? _window;
        private long _summonGen;
        private bool _muteAccepted;
        private bool _mutePromptShownThisSession;
        private string? _pendingMuteMoment;
        internal Func<bool> TakeoverTalking = () => MainShellWindow.Current?.Autonomy.IsEnabled == true;
        internal Func<bool> RemoteTalking = () => Views.Tabs.RemoteControlTabView.Relay.IsValueCreated && Views.Tabs.RemoteControlTabView.Relay.Value.ControllerConnected;

        /// <summary>True while she is on screen (including her intro and outro).</summary>
        public bool IsOut { get; private set; }

        /// <summary>The widget window, or null before her first summon.</summary>
        public EmiDeskWindow? Window => _window;

        /// <summary>Raised whenever <see cref="IsOut"/> changes. The dock chip listens.</summary>
        public event EventHandler<bool>? OutChanged;

        /// <summary>Setting on AND the user agreed - a mute the user never chose is not a mute.</summary>
        public bool AvatarMuted => IsOut && CoreSettings.Current.EmiDeskMuteAvatar && _muteAccepted;

        private bool WindowOnScreen => _window?.IsVisible == true;

        /// <summary>Summon her if she is away, send her away if she is out. A widget ON SCREEN wins over the flag.</summary>
        public void Toggle(string? why = null)
        {
            if (IsOut || WindowOnScreen) Dismiss();
            else _ = Summon(why);
        }

        /// <summary>Bring her out. No-op when she is out or the feature is off.</summary>
        public async Task Summon(string? why = null)
        {
            try
            {
                if (!CoreSettings.Current.EmiDeskEnabled)
                {
                    Log.Debug("[EmiDesk] summon ignored: EmiDeskEnabled is off");
                    return;
                }
                if (!Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(() => _ = Summon(why));
                    return;
                }
                if (IsOut) return;

                var win = EnsureWindow();
                if (win == null) return;

                IsOut = true;
                long gen = ++_summonGen;

                // THE MODAL RE-ENTRY TRAP (WPF :295): the chip and the x still work while the
                // prompt is up, so a summon overtaken during it must not finish.
                await MaybeAskAboutMuting();
                if (_summonGen != gen || !IsOut)
                {
                    Log.Information("[EmiDesk] summon abandoned: she was sent away while the mute prompt was up");
                    return;
                }

                win.StartDeskEquipment();
                win.RestorePlacement();
                win.Show();
                win.RunSummon();
                bool first = !EmiState.Current.FirstBootSeen;
                int summons = EmiState.NoteSummon();
                ScheduleGreeting(why);
                // WPF EmiDeskService.cs:870: offer the book from the second summon.
                try
                {
                    if (summons >= 2 && EmiState.Current.CodexOpens <= 0 && !LineEngine.EverSpent("bookOffer"))
                        EmiBookOffer.Schedule("newuser");
                }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] book route failed"); }
                RaiseOutChanged();
                Log.Information("[EmiDesk] summoned ({Why}), firstBoot={First}, summon #{N}", why ?? "user", first, summons);
                // WPF EmiDeskService.cs:374-411: backSoon, weekend, and bedtimeBroken summon beats.
                try
                {
                    if (_lastDismissUtc != DateTime.MinValue)
                    {
                        var gone = UtcNow() - _lastDismissUtc;
                        if (gone.TotalMinutes <= 5)
                            Fire("backSoon", new { minutes = Math.Max(0, (int)gone.TotalMinutes) });
                    }
                }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] backSoon probe failed"); }
                try
                {
                    var today = ClockLocal().DayOfWeek;
                    if (today is DayOfWeek.Saturday or DayOfWeek.Sunday)
                        Fire("weekend", null);
                }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] weekend probe failed"); }
                try
                {
                    if (EmiLineEngine.BedtimeSet)
                    {
                        _bedtimeSkips++;
                        Fire("bedtimeBroken", new { n = _bedtimeSkips });
                    }
                    else _bedtimeSkips = 0;
                }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] bedtimeBroken probe failed"); }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[EmiDesk] Summon failed");
            }
        }

        /// <summary>Send her away. Safe to call when she is not out.</summary>
        public void Dismiss()
        {
            try
            {
                if (!Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(Dismiss);
                    return;
                }
                // Invalidate a summon parked behind the mute prompt before anything else.
                _summonGen++;
                CancelGreeting();
                _pendingMuteMoment = null;
                EmiMutePromptWindow.Cancel();
                _window?.StopDeskEquipment();
                // WPF EmiDeskService.cs:422: sending her away ends the welcome show she is presenting.
                if (_window?.PresentationActive == true) _window.StopPresentation();

                if (_window == null) return;
                if (!IsOut && !WindowOnScreen) return;
                if (!IsOut)
                {
                    Log.Warning("[EmiDesk] dismissing a desynced widget: visible while IsOut was false");
                    IsOut = true;
                }

                // WPF EmiDeskService.cs:455-456: silent dismissed moment and timestamp for backSoon.
                Fire("dismissed", new { minutes = MinutesOut() });
                _lastDismissUtc = UtcNow();

                _window.RunDismiss(() =>
                {
                    IsOut = false;
                    RaiseOutChanged();
                    Log.Information("[EmiDesk] dismissed");
                });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[EmiDesk] Dismiss failed");
                IsOut = false;
                RaiseOutChanged();
            }
        }

        /// <summary>WPF :598 BeginPresentation: the welcome show borrows the real widget, bypassing the desk
        /// preference and the mute prompt without changing either; she stays out afterwards, as on WPF.</summary>
        internal EmiDeskWindow? BeginPresentation()
        {
            var window = EnsureWindow();
            if (window == null) return null;
            CancelGreeting();
            window.StartDeskEquipment();
            _summonGen++;   // a summon parked behind the mute prompt must not finish over the show
            if (!IsOut) window.RestorePlacement();
            IsOut = true; RaiseOutChanged();
            return window;
        }

        private EmiDeskWindow? EnsureWindow()
        {
            try
            {
                if (_window != null) return _window;
                var win = new EmiDeskWindow();
                win.Closed += (_, _) =>
                {
                    if (!ReferenceEquals(_window, win)) return;
                    _window = null;
                    CancelGreeting();
                    IsOut = false;
                    RaiseOutChanged();
                };
                // WPF closed her in App.OnExit. Here a hidden window would keep an
                // OnLastWindowClose lifetime alive, so she goes with the main window.
                HookShell((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow, win);
                _window = win;
                return win;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[EmiDesk] could not build the widget window");
                _window = null;
                return null;
            }
        }

        internal static void HookShell(Window? main, EmiDeskWindow win)
        {
            if (main != null) main.Closed += (_, _) => win.ShutDown();
        }

        /// <summary>
        /// Ask, at most once per session, whether the avatar should sit out while she is here.
        /// Dismissing the dialog keeps the avatar. WPF EmiDeskService.cs:1633 also checks live talkers.
        /// </summary>
        private async Task MaybeAskAboutMuting()
        {
            try
            {
                var s = CoreSettings.Current;
                if (!s.EmiDeskMuteAvatar) { _muteAccepted = false; return; }
                if (s.EmiDeskMuteDontAsk) { _muteAccepted = true; return; }
                if (_mutePromptShownThisSession) return;
                if (!TakeoverTalking() && !EmiMuteRule.SettingsTalk(s) && !RemoteTalking()) { _muteAccepted = false; return; }

                _mutePromptShownThisSession = true;
                long gen = _summonGen;
                var choice = await AskMute();
                if (gen != _summonGen || !IsOut) return;
                _muteAccepted = choice != EmiMuteChoice.Keep;
                if (choice == EmiMuteChoice.DontAsk)
                {
                    s.EmiDeskMuteDontAsk = true;
                    App.Settings?.Save();
                }
                _pendingMuteMoment = _muteAccepted ? "avatarMuted" : "avatarKept";
                Log.Information("[EmiDesk] mute prompt answered: {Choice}", choice);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[EmiDesk] mute prompt failed, keeping the avatar");
                _muteAccepted = false;
            }
        }

        // ---------------------------------------------------------------- hotkey (WPF :1633)

        /// <summary>True while the summon chord is grabbed (WPF HotkeyArmed).</summary>
        public bool HotkeyArmed { get; private set; }
        internal bool HotkeyPending { get; private set; }
        internal event Action? HotkeyStateChanged;
        private int _portalGeneration;

        private IDisposable? _winHotkey;
        internal Func<bool> UsesPortal = () => MainShellWindow.Current is { } shell && MainShellWindow.ChatUsesPortal(shell);
        internal Func<ChordMods, string, Action, Action<bool>, IDisposable?> RegisterPortalChord = (mods, key, pressed, stateChanged) =>
        {
            var portal = new Platform.PortalEmiHotkey(pressed, stateChanged);
            _ = portal.BindAsync(mods, key, ConditioningControlPanel.Localization.Loc.Get("label_emi_desk_hotkey"));
            return portal;
        };
        private int _hotkeyGeneration;
        internal void QueueHotkey()
        {
            int generation = System.Threading.Volatile.Read(ref _hotkeyGeneration);
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == System.Threading.Volatile.Read(ref _hotkeyGeneration)) Toggle("hotkey");
            });
        }
        internal void CancelQueuedHotkey() => System.Threading.Interlocked.Increment(ref _hotkeyGeneration);
        internal Func<bool> IsWindows = OperatingSystem.IsWindows;
        internal Func<ChordMods, string, Action, IDisposable?> RegisterWindowsChord = (mods, key, pressed) =>
            MainShellWindow.Current is { } shell ? Platform.Win32QuickRecalHotkey.RegisterEmi(shell, mods, key, pressed) : null;

        /// <summary>The OS grab. Seams so tests never touch the X server.</summary>
        internal Func<ChordMods, string, Action, bool> RegisterChord = Platform.X11SummonChord.Arm;
        internal Action UnregisterChord = Platform.X11SummonChord.Disarm;

        /// <summary>
        /// Arm (or disarm) the system-wide summon chord, WPF <c>ApplyHotkey</c> one for one: off, an
        /// unparseable chord, or a base key shared with the panic/pause hook all disarm with a log
        /// line; a combo another client holds leaves it unarmed. The dock chip keeps working either way.
        /// Called at startup (App, after the panic key) and whenever the settings section changes it.
        /// </summary>
        public void ApplyHotkey()
        {
            try
            {
                var s = CoreSettings.Current;
                if (!s.EmiDeskEnabled)
                {
                    Disarm();
                    Log.Information("[EmiDesk] summon hotkey not armed: EMI Desk is off");
                    return;
                }
                var chord = string.IsNullOrWhiteSpace(s.EmiDeskHotkey) ? EmiDeskChord.DefaultHotkey : s.EmiDeskHotkey;
                if (EmiDeskChord.Parse(chord) is not { } parsed
                    || !Enum.TryParse<global::Avalonia.Input.Key>(parsed.Key, ignoreCase: true, out _))
                {
                    Disarm();
                    Log.Warning("[EmiDesk] summon hotkey NOT armed: {Chord} is not a valid chord. Use the dock chip in the nav rail.", chord);
                    return;
                }
                // The panic/pause listener is modifier-blind and does not consume the press, so a
                // chord on the same base key would summon EMI and stop everything in one keystroke.
                if (ConditioningControlPanel.Services.Safety.PanicPolicy.FindHookClash(parsed.Key,
                        ConditioningControlPanel.Services.Safety.PanicPolicy.HookBoundBaseKeys(s)) is { } clash)
                {
                    Disarm();
                    Log.Warning("[EmiDesk] summon hotkey {Chord} NOT armed: it shares its base key with the {Binding} binding ({BoundKey}).",
                        chord, clash.Name, clash.Key);
                    return;
                }
                // Native callbacks arrive off the UI thread.
                Disarm();
                if (IsWindows())
                {
                    _winHotkey?.Dispose();
                    _winHotkey = RegisterWindowsChord(parsed.Mods, parsed.Key, QueueHotkey);
                    HotkeyArmed = _winHotkey != null;
                }
                else if (UsesPortal())
                {
                    int generation = _portalGeneration;
                    HotkeyPending = true;
                    _winHotkey = RegisterPortalChord(parsed.Mods, parsed.Key, QueueHotkey, bound =>
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (generation != _portalGeneration) return;
                            HotkeyPending = false;
                            HotkeyArmed = bound;
                            HotkeyStateChanged?.Invoke();
                        }));
                    if (_winHotkey == null) HotkeyPending = false;
                }
                else
                    HotkeyArmed = RegisterChord(parsed.Mods, parsed.Key, QueueHotkey);
                HotkeyStateChanged?.Invoke();
                if (HotkeyPending) return;
                if (HotkeyArmed) Log.Information("[EmiDesk] summon hotkey armed: {Chord}", chord);
                else Log.Warning("[EmiDesk] summon hotkey {Chord} could not be grabbed: another client holds it. " +
                                 "The dock chip in the nav rail still summons her.", chord);
            }
            catch (Exception ex)
            {
                Disarm();
                Log.Warning(ex, "[EmiDesk] ApplyHotkey failed");
            }
        }

        private void Disarm()
        {
            CancelQueuedHotkey();
            _portalGeneration++;
            HotkeyPending = false;
            _winHotkey?.Dispose();
            _winHotkey = null;
            UnregisterChord();
            HotkeyArmed = false;
            HotkeyStateChanged?.Invoke();
        }

        /// <summary>
        /// QA ONLY, WPF EmiDeskService.cs:1392: wipe the onboarding latches and nudge counts. WPF then
        /// re-arms its nudge machine; this head has none yet, so the reset is the whole replay here.
        /// </summary>
        public void ResetOnboarding()
        {
            EmiState.ResetOnboarding();
            Log.Information("[EmiDesk] onboarding replayed (QA)");
        }

        /// <summary>The mute question. A seam only so a test can hold the prompt open.</summary>
        internal Func<Task<EmiMuteChoice>> AskMute = EmiMutePromptWindow.Ask;

        /// <summary>Test seam: forget this session's prompt, as a fresh launch would.</summary>
        internal void ResetMutePrompt() { _mutePromptShownThisSession = false; _muteAccepted = false; }

        private void RaiseOutChanged()
        {
            try { OutChanged?.Invoke(this, IsOut); }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] OutChanged handler threw"); }
        }
    }
}
