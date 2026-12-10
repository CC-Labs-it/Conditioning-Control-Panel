// Arcademy heartbeat foundation. WPF ArcademyHostService.cs:575-585,619-634,5935-5980.
// WPF ArcademyHostService.cs:176-209, 510-532, 5914-5928.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Arcademy;
using ConditioningControlPanel.Services.Video;
using Avalonia.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ConditioningControlPanel.Services.Fyp;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        // The door, the launcher card and the EMI ring open only once a class can be banked
        // (WPF OnClassEnded, ArcademyHostService.cs:3735; GameWindow.ArcademyResults.cs).
        internal static bool ArcademyExposed => true;
        internal static Game ArcademySpec => new("arcademy", "launcher_game_arcademy_title", "arcademy/index.html", ArcademyGate);

        /// <summary>WPF ArcademyHostService.IsActive: an Arcademy window is open.</summary>
        internal static bool IsArcademyOpen() { lock (Open) return Open.Any(w => w.Spec.Id.Equals("arcademy", StringComparison.OrdinalIgnoreCase)); }

        static partial void RegisterArcademy(Dictionary<string, Game> games)
        {
            if (ArcademyExposed) games["arcademy"] = ArcademySpec;
        }

        internal static bool ArcademyGate()
        {
            if (!TierGate.DemandLab(Loc.Get("launcher_game_arcademy_title"))) return false;
            if (!CoreSettings.Current.AudioOnlySession) return true;
            // WPF ArcademyHostService.cs:204,494-504: a toast, not a modal, and the streak is safe.
            App.Notifications.Show(Loc.Get("arcademy_audio_only_refused"), Helpers.NotificationType.Info, TimeSpan.FromSeconds(7));
            return false;
        }

        private ArcademyMetaStore? _arcademyMeta;
        // WPF ChaosWebViewHost.Post holds frames until ready; the first snapshot lands before the page listens.
        private (string? Self, JObject? Snapshot)? _arcademyPendingPresence;
        private AppSettings? _arcademySettings;
        private SettingsService? _arcademySettingsService;
        private MandatoryVideoScheduler? _arcademyVideo;
        private DateTime _arcademyProgress;
        // Starts false: WPF SeedNativeState (ArcademyHostService.cs:544-568) posts nothing when idle.
        private bool _arcademyInit, _arcademyPanicSuspended, _arcademyLastSuspended, _arcademyWriting;
        private string? _arcademyLastSuspendReason;
        private DateTime _arcademyPanicTime;

        // WPF ArcademyHostService.cs:440-491: one press suspends, a second closes.
        internal static bool HandleArcademyPanic(DateTime now)
        {
            GameWindow? w;
            lock (Open) w = Open.FirstOrDefault(x => x.Spec.Id == "arcademy");
            if (w == null) return false;
            _arcademyPanicEpoch++;   // a recovery queued before this press never relaunches (RecoverArcademy)
            // WPF MainWindow.xaml.cs:1729 closes the counter before the game handoff.
            var counter = OpenCounterWindow();
            if (ConditioningControlPanel.Services.Safety.PanicPolicy.CounterClosesBeforeHandOff(counter != null, true))
                counter!.CloseFor(ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.ClosePanic);
            // Safety review, kept stricter than WPF (owner call "SAFETY RULES VS SHIPPED CODE"; AGENTS.md hard rule 6):
            // a booting page cannot receive the suspend, so panic closes it; rung 2 closes at once, not through end-run.
            if (!w.IsReady) { w.Close(); return true; }
            if (w._arcademyPanicSuspended && now - w._arcademyPanicTime <= TimeSpan.FromSeconds(2))
            {
                w.Close();
                return true;
            }
            w._arcademyPanicSuspended = true;
            w._arcademyPanicTime = now;
            w.ArcademyCancelLink(tellPage: true);   // WPF ArcademyHostService.cs:4516-4525
            w.ArcademyCancelNet();                  // stricter than WPF: panic also cancels the open network asks
            w.Post(new { type = "suspend", on = true, reason = "panic" });
            return true;
        }

        private void ArcademyResume(JObject message)
        {
            if (((string?)message["reason"] ?? "panic").Trim() != "panic" || !_arcademyPanicSuspended
                || CoreSettings.Current.AudioOnlySession || CoreEngine.Video?.IsPlaying == true || ArcademyBrowserBusy()) return;
            _arcademyPanicSuspended = false; _arcademyLastSuspended = false;
            _arcademyPanicTime = DateTime.MinValue;
            Post(new { type = "suspend", on = false, reason = "panic" });
        }

        /// <summary>WPF _devDoor (:159): set by the --arcademy dev door for the next window, carried by its recovery relaunch.</summary>
        internal static bool ArcademyNextLaunchDev;
        private bool _arcademyDevDoor;

        /// <summary>WPF App.xaml.cs:4219-4234: `--arcademy` opens the Arcademy through the ordinary gates; the dev door
        /// (init.devDoor) only in a Debug build or with a debugger attached.</summary>
        internal static bool LaunchArcademyFromArgs(string[]? args, Func<string, GameWindow?>? launch = null)
        {
            if (args == null || !args.Contains("--arcademy")) return false;
#if DEBUG
            bool dev = true;
#else
            bool dev = System.Diagnostics.Debugger.IsAttached;
            if (!dev) Log.Information("--arcademy: dev door ignored in a Release build without a debugger; opening the Arcademy normally");
#endif
            ArcademyNextLaunchDev = dev;
            try { (launch ?? (id => Launch(id)))("arcademy"); }
            finally { ArcademyNextLaunchDev = false; }
            return true;
        }

        private void WireArcademy()
        {
            _arcademyDevDoor = ArcademyNextLaunchDev;
            ArcademyNextLaunchDev = false;
            _arcademyEmiOpenedUtc = DateTime.UtcNow;   // WPF Launch :199, beside the arcademyOpened fire (GameWindow.cs)
            // The page announces ready during module evaluation. The Linux carrier must exist first.
            Web.InjectCarrier = true;
            // WPF ArcademyHostService.cs:308,318: own profile, the shell's audio bed starts without a click.
            // Linux adapters have no autoplay-policy switch, so the grant is projected only on Windows.
            Web.WindowsBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            Web.WindowsUserDataFolder = System.IO.Path.Combine(CorePaths.UserData, "browser_data_avalonia_arcademy");
            // WPF ArcademyHostService.cs:321,5964 OnProcessFailed -> Recover("process-failed:<kind>"): every kind, before or
            // after ready. A subscriber also arms the web host's failure watch (WebHost.AttachFailureWatch).
            Web.BrowserProcessFailed += () => RecoverArcademy("process-failed");
            _arcademyMeta = new ArcademyMetaStore(Post);
            void Changed() => Dispatcher.UIThread.Post(() => { if (!_closing && _arcademyMeta != null) Post(_arcademyMeta.SnapshotMessage()); });
            ArcademySyncService.Attach(_arcademyMeta, Changed);
            ArcademyWalletSyncService.Attach(_arcademyMeta, Changed);
            // WPF ArcademyHostService.cs:262,4361: emitter gated on rung and sign-in, snapshot on online only.
            ArcademyPresenceService.Attach((self, snapshot) => Dispatcher.UIThread.Post(() =>
            {
                if (_closing) return;
                if (!IsReady) { _arcademyPendingPresence = (self, snapshot ?? _arcademyPendingPresence?.Snapshot); return; }
                Post(new { type = "presence", self, snapshot });
            }));
            _arcademySettingsService = CoreSettings.Service;
            if (_arcademySettingsService != null) _arcademySettingsService.CurrentReplaced += ArcademySettingsReplaced;
            BindArcademySettings();
            _arcademyVideo = CoreEngine.Video;
            if (_arcademyVideo != null)
            {
                _arcademyVideo.VideoStarted += ArcademyVideoChanged;
                _arcademyVideo.VideoEnded += ArcademyVideoEnded;
            }
        }

        private void BindArcademySettings()
        {
            if (_arcademySettings != null) _arcademySettings.PropertyChanged -= ArcademySettingChanged;
            _arcademySettings = CoreSettings.Current;
            _arcademySettings.PropertyChanged += ArcademySettingChanged;
        }

        private void ArcademySettingsReplaced() => Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;
            BindArcademySettings();
            ArcademyPushSuspension();
            foreach (var name in new[] { nameof(AppSettings.ArcademyMasterIntensity), nameof(AppSettings.ArcademyCapFlashRate),
                nameof(AppSettings.ArcademyCapFlashOpacity), nameof(AppSettings.ArcademyCapSubDensity), nameof(AppSettings.ArcademyCapDuckDepth),
                nameof(AppSettings.ArcademyCapBubbleRate), nameof(AppSettings.ArcademyCapBinauralDepth), nameof(AppSettings.ArcademyCapBgIntensity),
                nameof(AppSettings.ArcademyAudioMute), nameof(AppSettings.ArcademyHideTutorial), nameof(AppSettings.ArcademyAudioLevels),
                nameof(AppSettings.ChaosEffectIntensity), nameof(AppSettings.MasterVolume), nameof(AppSettings.RemoteMediaRatio),
                nameof(AppSettings.MediaSource), nameof(AppSettings.OfflineMode), nameof(AppSettings.MotionLevel),
                nameof(AppSettings.ProtectBrowserVideoPlayback), nameof(AppSettings.ArcademyPresenceShare) })
                ArcademySettingChanged(_arcademySettings, new PropertyChangedEventArgs(name));
            ArcademyPushLibrary();   // WPF RepushProjectedSettings :5793: a restored instance can carry another library
        });

        /// <summary>WPF PushLibrary (:5414): the whole library, replaced, never patched.</summary>
        private void ArcademyPushLibrary()
        {
            if (_closing) return;
            try { Post(new { type = "library", subLibrary = FypRules.BuildLibraryPayload(CoreSettings.Current) }); }
            catch (Exception ex) { Log.Debug("[Arcademy] library push: {E}", ex.Message); }
        }

        private void ArcademyVideoChanged() => Dispatcher.UIThread.Post(ArcademyPushSuspension);

        // WPF OnVideoEnded (:5699-5712): the un-freeze goes with the keyboard back in the page; a panic suspend still stands.
        private void ArcademyVideoEnded() => Dispatcher.UIThread.Post(() =>
        {
            ArcademyPushSuspension();
            if (!_closing && IsReady && !_arcademyPanicSuspended) Web.FocusPage();
        });
        internal void ArcademyPushSuspension()
        {
            if (_closing || !IsReady) return;
            bool video = CoreEngine.Video?.IsPlaying == true || ArcademyBrowserBusy();
            bool audio = CoreSettings.Current.AudioOnlySession;
            if (!video && !audio && _arcademyPanicSuspended) return;
            bool on = video || audio;
            string reason = video ? "video" : "audio-only";
            if (_arcademyLastSuspended == on && (!on || _arcademyLastSuspendReason == reason)) return;
            _arcademyLastSuspended = on; _arcademyLastSuspendReason = reason;
            Post(new { type = "suspend", on, reason });
        }

        private static bool ArcademyBrowserBusy() => CoreSettings.Current.ProtectBrowserVideoPlayback
            && ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView.InterruptingBrowserMediaBusy;

        private void ArcademySettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            // WPF ArcademyHostService.cs:5857: the card follows the rung from every surface, the page's own write included.
            if (e.PropertyName == nameof(AppSettings.ArcademyPresenceShare))
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsReady || _closing) return;
                    ArcademyPushProfile();
                    if (string.Equals(CoreSettings.Current.ArcademyPresenceShare?.Trim(), "discord", StringComparison.OrdinalIgnoreCase))
                        ArcademyKickAvatar();   // WPF :5858-5860
                });
            // WPF :5841-5846: the library is a list, pushed on its own message from every surface.
            if (e.PropertyName is nameof(AppSettings.RemoteSubLibrary) or nameof(AppSettings.FypOnlineCustomSubs))
            {
                Dispatcher.UIThread.Post(() => { if (IsReady) ArcademyPushLibrary(); });
                return;
            }
            if (_arcademyWriting) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_closing || !IsReady) return;
                if (e.PropertyName == nameof(AppSettings.AudioOnlySession)) { ArcademyPushSuspension(); return; }
                var projection = ArcademyProjectedSetting(CoreSettings.Current, e.PropertyName);
                if (projection.key != null) Post(new { type = "setting", projection.key, projection.value });
            });
        }

        // WPF ArcademyHostService.cs:5873-5895.
        private static (string? key, object? value) ArcademyProjectedSetting(AppSettings s, string? prop) => prop switch
        {
            nameof(AppSettings.ArcademyMasterIntensity) => ("masterIntensity", s.ArcademyMasterIntensity),
            nameof(AppSettings.ArcademyCapFlashRate) => ("caps.flashRate", s.ArcademyCapFlashRate),
            nameof(AppSettings.ArcademyCapFlashOpacity) => ("caps.flashOpacity", s.ArcademyCapFlashOpacity),
            nameof(AppSettings.ArcademyCapSubDensity) => ("caps.subDensity", s.ArcademyCapSubDensity),
            nameof(AppSettings.ArcademyCapDuckDepth) => ("caps.duckDepth", s.ArcademyCapDuckDepth),
            nameof(AppSettings.ArcademyCapBubbleRate) => ("caps.bubbleRate", s.ArcademyCapBubbleRate),
            nameof(AppSettings.ArcademyCapBinauralDepth) => ("caps.binauralDepth", s.ArcademyCapBinauralDepth),
            nameof(AppSettings.ArcademyCapBgIntensity) => ("caps.bgIntensity", s.ArcademyCapBgIntensity),
            nameof(AppSettings.ArcademyAudioMute) => ("audioMute", s.ArcademyAudioMute),
            nameof(AppSettings.ArcademyHideTutorial) => ("hideTutorial", s.ArcademyHideTutorial),
            nameof(AppSettings.ArcademyAudioLevels) => ("audioLevels", ArcademyAudioLevels(s)),
            nameof(AppSettings.ChaosEffectIntensity) => ("effectIntensity", s.ChaosEffectIntensity),
            nameof(AppSettings.MasterVolume) => ("masterVolume", Math.Clamp(s.MasterVolume / 100.0, 0, 1)),
            nameof(AppSettings.RemoteMediaRatio) => ("remoteMediaRatio", Math.Clamp(s.RemoteMediaRatio / 100.0, 0, 1)),
            nameof(AppSettings.MediaSource) => ("remoteMediaEnabled", s.MediaSource != "local" && s.HasRemoteMediaConsent),
            nameof(AppSettings.OfflineMode) => ("offlineMode", s.OfflineMode),
            nameof(AppSettings.MotionLevel) => ("motionLevel", ArcademyMotion()),
            nameof(AppSettings.ProtectBrowserVideoPlayback) => ("protectBrowserVideo", s.ProtectBrowserVideoPlayback),
            nameof(AppSettings.ArcademyPresenceShare) => ("presenceShare", ArcademyPresenceRung(s)),
            _ => (null, null),
        };

        private static int ArcademyMotion() => ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level switch
        { MotionLevel.Off => 0, MotionLevel.Reduced => 1, _ => 2 };

        private object ArcademyInit()
        {
            var s = CoreSettings.Current;
            JObject Parse(string? json) { try { return JObject.Parse(json ?? "{}"); } catch { return new JObject(); } }
            // WPF :712-715: ONE shuffled draw feeds both projections, so triggers[i] and words[i] are the same phrase.
            var phrases = ArcademyWords(s.SubliminalPool);
            return new {
                type = "init", protocol = 1,
                economy = ArcademyInitEconomy(),
                modId = CoreMods.ActiveModId, lexicon = ArcademyLexicon(), palette = ArcademyModPalette(),
                words = phrases,
                triggers = ArcademyInitTriggers(phrases, s.SubAudioAudible),   // WPF :764
                houseTriggers = ArcademyHouseTriggers(s.SubAudioAudible),     // WPF :771
                platform = new { isTouch = false, hasHaptics = ArcademyHasHaptics(), host = "desktop" },   // WPF :723 SafeHasHaptics
                masterIntensity = s.ArcademyMasterIntensity, effectIntensity = s.ChaosEffectIntensity,
                caps = new { flashRate = s.ArcademyCapFlashRate, flashOpacity = s.ArcademyCapFlashOpacity,
                    subDensity = s.ArcademyCapSubDensity, duckDepth = s.ArcademyCapDuckDepth,
                    bubbleRate = s.ArcademyCapBubbleRate, binauralDepth = s.ArcademyCapBinauralDepth, bgIntensity = s.ArcademyCapBgIntensity },
                audioLevels = ArcademyAudioLevels(s), audioMute = s.ArcademyAudioMute, sfxSamples = ArcademySfxSamples(),
                autoplayOk = OperatingSystem.IsWindows() && Web.WindowsBrowserArguments != null,
                masterVolume = Math.Clamp(s.MasterVolume / 100.0, 0, 1), audioOnlySession = false,   // WPF :752: the gate refuses an audio-only day; one starting later is a suspend
                audioAudible = s.SubAudioAudible, offlineMode = s.OfflineMode, remoteMediaEnabled = s.MediaSource != "local" && s.HasRemoteMediaConsent,
                remoteMediaRatio = Math.Clamp(s.RemoteMediaRatio / 100.0, 0, 1),
                protectBrowserVideo = s.ProtectBrowserVideoPlayback, presenceShare = ArcademyPresenceRung(s),
                motionLevel = ArcademyMotion(), reducedMotion = ArcademyMotion() != 2,
                // WPF :758: the room lit down under any tier below Quality (this head's live tier, WPF PerformanceProfile.CurrentTier).
                performanceMode = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier != PerformanceTier.Quality,
                overrideCalendar = ArcademyOverrideCalendar(),   // WPF :776
                utcDateSeed = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                localDate = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                settings = ArcademySettingsBag(Parse(s.ArcademySettingsJson)), keybinds = ArcademyJsonObject(s.ArcademyKeybindsJson),   // WPF :779 ParseJsonObject: null when empty or invalid
                hideTutorial = s.ArcademyHideTutorial, meta = _arcademyMeta?.Snapshot() ?? new JObject(),
                panicKey = s.PanicKey, panicKeyEnabled = s.PanicKeyEnabled, profile = ArcademyProfile(s),
                subject = ArcademySubject(s),   // WPF :797, the annex terminal's subject file
                devDoor = _arcademyDevDoor,     // WPF :794, true only behind the --arcademy dev door
            };
        }

        /// <summary>WPF BuildEconomy (:818-863): wrapped, so a throw costs the shelf its stock, never init.</summary>
        private object ArcademyInitEconomy()
        {
            try
            {
                var payday = ArcademyWalletSyncService.ServerPayday ?? ArcademyEconomy.PickPayday(
                    DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), _arcademyMeta?.EnrolledGameKeys());
                var (extra, honors) = _arcademyMeta?.LeverUnlocks() ?? (false, false);
                return new { catalog = ArcademyEconomy.CatalogJson(), payday = new { gameKey = payday.GameKey, mult = payday.Mult },
                    leverUnlocks = new { extra, honors }, settingUnlocks = new[] { new { key = "de_board_size", value = "5x5",
                        sku = ArcademyEconomy.SkuDeepEndWideBoard, owned = _arcademyMeta?.WalletOwns(ArcademyEconomy.SkuDeepEndWideBoard) == true } } };
            }
            catch (Exception ex)
            {
                Log.Debug("[Arcademy] economy: {E}", ex.Message);
                return new { catalog = new JArray(), payday = new { gameKey = (string?)null, mult = 1 },
                    leverUnlocks = new { extra = false, honors = false }, settingUnlocks = new JArray() };
            }
        }

        /// <summary>WPF SafeHasHaptics (:6092): a connected toy, and false on any throw.</summary>
        private static bool ArcademyHasHaptics()
        {
            try { return CoreHaptics.Service?.IsConnected == true; }
            catch { return false; }
        }

        /// <summary>WPF BuildAudioLevels (:1175): the five groups, each finite and under its ceiling, else its default.</summary>
        internal static object ArcademyAudioLevels(AppSettings s)
        {
            var levels = s.ArcademyAudioLevels ?? AppSettings.DefaultArcademyAudioLevels();
            double Level(string group, double fallback) => levels.TryGetValue(group, out var v) && double.IsFinite(v)
                ? Math.Clamp(v, 0.0, AppSettings.ArcademyAudioCeiling(group)) : fallback;
            return new { fx = Level("fx", 0.48), voice = Level("voice", 0.85), tutorial = Level("tutorial", 0.85),
                drops = Level("drops", 0.4), music = Level("music", 1.0) };
        }

        /// <summary>WPF PresenceShare (:5902): the rung, clamped to the four known; anything else is off.</summary>
        internal static string ArcademyPresenceRung(AppSettings s)
        {
            var v = (s.ArcademyPresenceShare ?? "").Trim().ToLowerInvariant();
            return Array.IndexOf(AppSettings.ArcademyPresenceShares, v) >= 0 ? v : "off";
        }

        /// <summary>WPF ParseJsonObject (:3630): null for blank or unparseable text.</summary>
        private static JObject? ArcademyJsonObject(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JObject.Parse(json); } catch { return null; }
        }

        /// <summary>WPF LoadOverrideCalendar (:1713): the cached server calendar beside the user data, or null for
        /// the seeded timetable (the designed offline fallback).</summary>
        internal static JObject? ArcademyOverrideCalendar()
        {
            try
            {
                var path = System.IO.Path.Combine(CorePaths.UserData, "arcademy_calendar.json");
                return System.IO.File.Exists(path) ? JObject.Parse(System.IO.File.ReadAllText(path)) : null;
            }
            catch (Exception ex) { Log.Debug("[Arcademy] override calendar unreadable: {E}", ex.Message); return null; }
        }

        // WPF ArcademyHostService.cs:1209-1228: names of the bundled flat mp3 samples.
        private static string[] ArcademySfxSamples()
        {
            try
            {
                var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "web", "arcademy", "assets", "sfx");
                return System.IO.Directory.Exists(dir) ? System.IO.Directory.EnumerateFiles(dir, "*.mp3")
                    .Select(System.IO.Path.GetFileNameWithoutExtension).Where(n => !string.IsNullOrWhiteSpace(n))
                    .OrderBy(n => n, StringComparer.Ordinal).ToArray()! : Array.Empty<string>();
            }
            catch (Exception ex) { Log.Debug(ex, "[Arcademy] sound samples unavailable"); return Array.Empty<string>(); }
        }

        // WPF ArcademyHostService.cs:3358-3408: only the active mod's Arcademy resources.
        private static string? ArcademyModFile(string name)
        {
            try
            {
                var root = CoreMods.ActiveModPackage?.InstalledPath;
                if (string.IsNullOrWhiteSpace(root)) return null;
                var path = System.IO.Path.Combine(root, "resources", "arcademy", name);
                return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;
            }
            catch (Exception ex) { Log.Debug(ex, "[Arcademy] mod table unavailable"); return null; }
        }

        private static JObject ArcademyLexicon()
        {
            var result = JObject.FromObject(ArcademyNeutralLexicon);
            try
            {
                foreach (var p in JObject.Parse(ArcademyModFile("lexicon.json") ?? "{}").Properties())
                    if (ArcademyNeutralLexicon.ContainsKey(p.Name) && p.Value.Type == JTokenType.String && (string?)p.Value is { Length: > 0 and <= 96 } text && !string.IsNullOrWhiteSpace(text))
                        result[p.Name] = text;
            }
            catch (Exception ex) { Log.Debug(ex, "[Arcademy] invalid lexicon"); }
            return result;
        }

        private static JObject ArcademyModPalette() => ArcademyPalette.Resolve(ArcademyModFile("palette.json"));

        // WPF ArcademyHostService.cs:3444-3615: values are clamped before their echo.
        private object? ApplyArcademySetting(AppSettings s, string key, JToken? value)
        {
            double Num(double fallback)
            {
                var n = (double?)value ?? fallback;
                return double.IsFinite(n) ? n : fallback;
            }
            bool Flag() => (bool?)value ?? false;
            if (key == "keybinds")
            {
                // WPF :3492-3509: refuse, never wipe; the echo is what is stored.
                if (value is JObject binds && binds.ToString(Formatting.None).Length <= 7000)
                    s.ArcademyKeybindsJson = binds.ToString(Formatting.None);
                else Log.Warning("[Arcademy] keybinds refused ({Type}); existing binds kept", value?.Type.ToString() ?? "null");
                return ArcademyJsonObject(s.ArcademyKeybindsJson);
            }
            string name = key.StartsWith("caps.", StringComparison.Ordinal) ? key[5..] : key;
            switch (name)
            {
                case "masterIntensity": s.ArcademyMasterIntensity = Num(.7); return s.ArcademyMasterIntensity;
                case "flashRate": s.ArcademyCapFlashRate = Num(1); return s.ArcademyCapFlashRate;
                case "flashOpacity": s.ArcademyCapFlashOpacity = Num(1); return s.ArcademyCapFlashOpacity;
                case "subDensity": s.ArcademyCapSubDensity = Num(1); return s.ArcademyCapSubDensity;
                case "duckDepth": s.ArcademyCapDuckDepth = Num(1); return s.ArcademyCapDuckDepth;
                case "bubbleRate": s.ArcademyCapBubbleRate = Num(1); return s.ArcademyCapBubbleRate;
                case "binauralDepth": s.ArcademyCapBinauralDepth = Num(1); return s.ArcademyCapBinauralDepth;
                case "bgIntensity": s.ArcademyCapBgIntensity = Num(1); return s.ArcademyCapBgIntensity;
                case "effectIntensity": s.ChaosEffectIntensity = Num(.85); return s.ChaosEffectIntensity;
                case "audioMute": s.ArcademyAudioMute = Flag(); return s.ArcademyAudioMute;
                case "hideTutorial": s.ArcademyHideTutorial = Flag(); return s.ArcademyHideTutorial;
                case "presenceShare": s.ArcademyPresenceShare = value?.Type == JTokenType.String ? (string?)value ?? "off" : "off"; return s.ArcademyPresenceShare;
                case "masterVolume": s.MasterVolume = (int)Math.Round(Math.Clamp(Num(.32), 0, 1) * 100); return s.MasterVolume / 100.0;
                case "remoteMediaRatio": s.RemoteMediaRatio = (int)Math.Round(Math.Clamp(Num(.3), 0, 1) * 100); return s.RemoteMediaRatio / 100.0;
            }
            var group = key.StartsWith("audioLevels.", StringComparison.Ordinal) ? key[12..] : key;
            if (AppSettings.DefaultArcademyAudioLevels().ContainsKey(group))
            {
                var levels = s.ArcademyAudioLevels;
                levels[group] = Math.Clamp(Num(.5), 0, AppSettings.ArcademyAudioCeiling(group));
                s.ArcademyAudioLevels = levels;
                return levels[group];
            }
            JObject bag;
            try { bag = JObject.Parse(s.ArcademySettingsJson); } catch { bag = new JObject(); }
            var previous = bag[key]?.DeepClone();
            if (key == "de_board_size" && (value as JValue)?.Value as string == "5x5" && (previous as JValue)?.Value as string != "5x5"
                && _arcademyMeta?.WalletOwns(ArcademyEconomy.SkuDeepEndWideBoard) != true) return previous;   // WPF PrizeGateAllows: the stored value
            // WPF SetGameSetting (:3576-3600): a non-scalar, a long string or a full bag is refused with null.
            if (value == null || value.Type is JTokenType.Object or JTokenType.Array
                || (value.Type == JTokenType.String && ((string?)value)?.Length > 256)
                || (previous == null && bag.Count >= 200)) return null;
            bag[key] = value.DeepClone();
            bag.Remove("localAssets");
            string json = bag.ToString(Formatting.None);
            if (json.Length > 60000) return previous;
            s.ArcademySettingsJson = json;
            return bag[key];
        }

        // #6224 (WPF MainWindow.Patreon.cs:279-290): a Lab access lapse closes the live window.
        internal static void CloseArcademy()
        {
            GameWindow[] windows;
            lock (Open) windows = Open.Where(w => w.Spec.Id == "arcademy").ToArray();
            // Kept stricter than WPF CloseActive (:365, end-run + 1200 ms): the Lab lapse and the mod switch close at once.
            foreach (var window in windows) window.Close();
        }

        /// <summary>WPF ShutdownFlush (:393, App.OnExit:6664): app exit closes at once (the meta flush runs in
        /// StopArcademyWatch), with no round trip to the page and no 1200 ms wait.</summary>
        internal static void CloseArcademyForExit()
        {
            GameWindow[] windows;
            lock (Open) windows = Open.Where(w => w.Spec.Id == "arcademy").ToArray();
            foreach (var window in windows) { window._shellExiting = true; window.Close(); }
        }


        internal static Func<DateTime> ArcademyUtcNow = () => DateTime.UtcNow;
        internal static bool ArcademyRelaunchedOnce;
        private DispatcherTimer? _arcademyWatch;
        private DateTime _arcademyLastBeat, _arcademyBeatChecked;
        private bool _arcademyClassActive, _arcademyRecovering;
        internal bool ArcademyWatchRunning => _arcademyWatch?.IsEnabled == true;
        /// <summary>The control panel the Arcademy tucks into the tray (WPF Application.Current.MainWindow). Tests hand theirs.</summary>
        internal static Func<Windows.MainShellWindow?> ArcademyPanel = () => Windows.MainShellWindow.Current;
        private Windows.MainShellWindow? _arcademyTuckedPanel;

        private void StartArcademyWatch()
        {
            _arcademyLastBeat = _arcademyProgress = _arcademyBeatChecked = ArcademyUtcNow();
            _arcademyWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _arcademyWatch.Tick += (_, _) => ArcademyWatchTick(ArcademyUtcNow());
            _arcademyWatch.Start();
            // WPF ArcademyHostService.cs:341-351: tuck the control panel away while the Arcademy owns the screen;
            // StopArcademyWatch puts it back on every close path (the DtRH shape, GameWindow.Dtrh.cs:604).
            try
            {
                if (ArcademyPanel() is { } panel)
                {
                    panel.MinimizeToTrayForChaos();
                    _arcademyTuckedPanel = panel;
                    Activate();
                    Web.FocusPage();
                }
            }
            catch (Exception ex) { Log.Debug("[Arcademy] minimize main window failed: {E}", ex.Message); }
            // WPF ArcademyHostService.cs:354: the friends list shows "in the Arcademy" while the window is up.
            try { Platform.FriendsHead.Service?.EnterActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Arcademy); }
            catch (Exception ex) { Log.Debug("[Arcademy] presence enter: {E}", ex.Message); }
        }

        internal string ArcademyWatchTick(DateTime now)
        {
            ArcademyPushSuspension();
            if (CheckArcademyBoot(now)) return "boot";
            // WPF ArcademyHostService.cs:5939 polls the heartbeat every 5 s; only suspension polls faster.
            if (now - _arcademyBeatChecked < TimeSpan.FromSeconds(5)) return "wait";
            _arcademyBeatChecked = now;
            return CheckArcademyHeartbeat(now);
        }

        internal bool CheckArcademyBoot(DateTime now)
        {
            if (_closing || _shellExiting || IsReady || now - _arcademyProgress < TimeSpan.FromSeconds(45)) return false;
            ArcademyBootFailed("boot deadline: no progress for 45s");
            return true;
        }

        internal static Action<string> ShowArcademyBootError = message =>
            _ = new Dialogs.MessageDialog(Loc.Get("launcher_game_arcademy_title"), message, showCancel: false, icon: Dialogs.MessageIcon.Warning).ShowDialogSafe<bool?>(null);

        /// <summary>WPF ArcademyHostService.BootFailedThisSession (:137): the page's LAST boot failed (boot-error or
        /// the 45 s deadline). Set before the teardown, cleared only by a boot that reaches ready (:520).</summary>
        internal static bool ArcademyBootFailedThisSession { get; set; }

        // WPF ArcademyHostService.cs:5986-6005: tear down, then say so; a black window is the worse failure.
        private void ArcademyBootFailed(string? msg)
        {
            ArcademyBootFailedThisSession = true;
            Close();
            ShowArcademyBootError(Loc.GetF("arcademy_boot_error_body", Loc.Get("launcher_game_arcademy_title"), msg ?? ""));
        }

        private void StopArcademyWatch()
        {
            _arcademyWatch?.Stop();
            _arcademyWatch = null;
            ArcademyCancelLink(tellPage: false);
            ArcademyCancelNet();
            _arcademyAssetsClosed.Cancel();
            if (_arcademySettings != null) _arcademySettings.PropertyChanged -= ArcademySettingChanged;
            if (_arcademySettingsService != null) _arcademySettingsService.CurrentReplaced -= ArcademySettingsReplaced;
            if (_arcademyVideo != null) { _arcademyVideo.VideoStarted -= ArcademyVideoChanged; _arcademyVideo.VideoEnded -= ArcademyVideoEnded; }
            ArcademyClassLeft();
            ArcademySyncService.Detach();
            ArcademyWalletSyncService.Detach();
            ArcademyPresenceService.Detach();   // WPF ArcademyHostService.cs:6106
            _arcademyMeta?.FlushSave();
            ArcademyEmiClosed();   // WPF DisposeAll :6029-6043, read from the save just flushed
            // WPF DisposeAll :6070-6075: the panel comes back from the tray if this window tucked it.
            var tucked = _arcademyTuckedPanel;
            _arcademyTuckedPanel = null;
            try { tucked?.ShowFromTray(); } catch (Exception ex) { Log.Debug("[Arcademy] restore main window failed: {E}", ex.Message); }
            // WPF DisposeAll :6081, the partner of the enter on open.
            try { Platform.FriendsHead.Service?.LeaveActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Arcademy); }
            catch (Exception ex) { Log.Debug("[Arcademy] presence leave: {E}", ex.Message); }
        }

        partial void HandleArcademyMessage(JObject message, ref bool handled)
        {
            _arcademyProgress = ArcademyUtcNow();
            switch ((string?)message["type"])
            {
                case "set-setting":
                    handled = true;
                    // WPF OnSetSetting (:3419-3444): one key, written, saved and echoed post-clamp; a throw answers nothing.
                    var key = ((string?)message["key"] ?? "").Trim();
                    if (key.Length == 0 || key.Length > 64) return;
                    var value = message["value"];
                    var settings = CoreSettings.Current;
                    object? echo;
                    _arcademyWriting = true;
                    try { echo = ApplyArcademySetting(settings, key, value); }
                    catch (Exception ex) { Log.Debug(ex, "[Arcademy] invalid setting {Key}", key); return; }
                    finally { _arcademyWriting = false; }
                    CoreSettings.Save();
                    Post(new { type = "setting", key, value = echo });
                    break;
                case "ready":
                    handled = true;
                    _arcademyLastBeat = ArcademyUtcNow();
                    if (_arcademyInit || _closing) break;
                    _arcademyInit = true;
                    IsReady = true;
                    ArcademyBootFailedThisSession = false;   // WPF OnPageReady :520: the last attempt did not stick
                    Post(ArcademyInit());
                    if (_arcademyPendingPresence is { } held)
                    {
                        _arcademyPendingPresence = null;
                        Post(new { type = "presence", self = held.Self, snapshot = held.Snapshot });
                    }
                    Post(new { type = "fullscreen", on = WindowState == WindowState.FullScreen });
                    ArcademyPushSuspension();
                    Web.FocusPage();
                    ArcademyKickAvatar();   // WPF ArcademyHostService.cs:529-532
                    break;
                case "resume-request":
                    ArcademyResume(message);
                    handled = true;
                    break;
                case "meta-command":
                    _arcademyMeta?.Handle(message);
                    // WPF :592-602: a Locker equip dresses the desk at once, read back through the store and the wallet.
                    if (string.Equals((string?)message["key"], ArcademyEmiOutfitKey, StringComparison.Ordinal)) ArcademyPushEmiOutfit();
                    handled = true;
                    break;
                case "fullscreen-request":
                    SetPageFullscreen((bool?)message["on"] ?? false);
                    Post(new { type = "fullscreen", on = WindowState == WindowState.FullScreen });
                    handled = true;
                    break;
                case "heartbeat":
                case "pong":
                    _arcademyLastBeat = ArcademyUtcNow();
                    break;
                case "assets-request":
                    PostArcademyAssetsUnavailable(message);
                    handled = true;
                    break;
                case "local-sample-request":
                    ArcademyLocalSample(message);
                    handled = true;
                    break;
                case "probe-sub":
                    ArcademyProbeSub(message);
                    handled = true;
                    break;
                case "share-image":
                    ArcademyShareImage((string?)message["png"]);
                    handled = true;
                    break;
                case "annex-stats":
                    ArcademyAnnexStats();   // WPF ArcademyHostService.cs:663-667
                    handled = true;
                    break;
                case "link-discord":
                    ArcademyLinkDiscord();   // WPF ArcademyHostService.cs:652-657
                    handled = true;
                    break;
                case "library-remove":
                    FypRules.RemoveLibrarySub(CoreSettings.Current, (string?)message["name"] ?? (string?)message["sub"]);
                    ArcademyPushLibrary();   // WPF OnLibraryRemove :5393, whatever the outcome
                    handled = true;
                    break;
                case "enrollment-done":
                    ArcademyEnroll(message);
                    handled = true;
                    break;
                case "prize-buy":
                    ArcademyBuy(message);
                    handled = true;
                    break;
                case "class-started":
                    ArcademyClassStarted(message);
                    ArcademyPresenceService.NoteRoomEnter((string?)message["gameKey"]);   // WPF ArcademyHostService.cs:618
                    _arcademyClassActive = true;
                    handled = true;
                    break;
                case "class-left":
                    ArcademyClassLeft();
                    _arcademyClassActive = false;
                    handled = true;
                    break;
                case "class-ended":
                    ArcademyClassEnded(message);
                    _arcademyClassActive = false;
                    handled = true;
                    break;
            }
        }

        // WPF polls only after ready, strictly after 12 seconds in class or 20 on campus.
        internal string CheckArcademyHeartbeat(DateTime now)
        {
            if (_closing || _shellExiting || !IsReady) return "idle";
            if (_arcademyRecovering) return "recovering";
            if ((now - _arcademyLastBeat).TotalSeconds <= (_arcademyClassActive ? 12 : 20)) return "ok";
            return RecoverArcademy("heartbeat-silent");
        }

        /// <summary>Bumped by every panic that reaches the Arcademy (its own suspend rung and the games' close pass).</summary>
        private static int _arcademyPanicEpoch;

        /// <summary>WPF Recover (ArcademyHostService.cs:5966-5984): tear down on the next dispatcher turn and relaunch once
        /// per session through the gates, so a lapsed entitlement gets no free second window. Kept stricter than WPF: a
        /// panic pressed after the recovery was queued, or a run still held by a panic suspend, closes without the
        /// relaunch (a fresh page would play again after panic), and a window already on its way out is left to close.</summary>
        internal string RecoverArcademy(string reason)
        {
            if (_closing || _shellExiting) return "idle";
            if (_arcademyRecovering) return "recovering";
            _arcademyRecovering = true;
            int panicEpoch = _arcademyPanicEpoch;
            Dispatcher.UIThread.Post(() =>
            {
                if (_closing || _shellExiting) return;
                bool panicked = panicEpoch != _arcademyPanicEpoch || _arcademyPanicSuspended;
                bool retry = !panicked && !ArcademyRelaunchedOnce;
                if (retry) ArcademyRelaunchedOnce = true;
                Log.Warning("ArcademyHost: recovery ({Reason}) - {Action}", reason,
                    retry ? "relaunching once" : panicked ? "closing after panic" : "giving up");
                Close();
                if (retry && panicEpoch == _arcademyPanicEpoch)
                {
                    ArcademyNextLaunchDev = _arcademyDevDoor;   // WPF :5981 Launch(devDoor: _devDoor)
                    try { LaunchWindow(Spec); }
                    catch (Exception ex) { Log.Warning(ex, "Arcademy recovery launch failed"); }
                    finally { ArcademyNextLaunchDev = false; }
                }
            });
            return "recovering";
        }
    }
}
