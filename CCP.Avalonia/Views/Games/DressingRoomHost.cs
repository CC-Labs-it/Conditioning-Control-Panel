using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>A window with its own dressing-room sheet under its wallet bar (the panel).</summary>
    internal interface IDressingRoomDoor
    {
        /// <summary>The window's dressing-room sheet, in its tree under the wallet bar. Null = none.</summary>
        CounterSheetView? DressingSheet { get; }
    }

    /// <summary>
    /// THE DRESSING ROOM, step one (owner 2026-12-08, ccp-avatar editor/PLAN.md "Build order" 1): the 3D companion's
    /// live try-on page in the panel's own counter sheet, opened from the hanger on the tube. It is the Prize
    /// Counter's sheet host (<see cref="CounterSheetView"/>: the same frame, slide, scrim, page bridge and reset), a
    /// second sheet on the panel with no wallet hole in its scrim, carrying <see cref="DressingRoom.PagePath"/>.
    /// Nothing is bought or owned and the tube is never touched. What she wears IS saved (owner 2026-12-10): every
    /// <c>init</c> carries the saved look record (<see cref="Avatar3dLookRecord"/>, <c>AppSettings.Avatar3dLook</c>), and
    /// the page posts <c>{type:"look", look}</c> after each change and on its <c>reset</c>, which this stores.
    /// One sheet at a time: opening it closes the counter sheet, and any counter launch closes it
    /// (GameWindow.LaunchPrizeCounter). It closes on the page's <c>close</c>, the scrim, a second hanger press, the door
    /// gone (switch off, pill on Classic, files missing), its window hiding or closing, and panic (PanicSurfaces
    /// "dressing-room"). Escape is never kept for it: with the panic key on Escape the press is
    /// a full panic, which closes it with everything else.
    /// </summary>
    internal static class DressingRoomHost
    {
        internal const string CloseBack = "back", ClosePanic = "panic", CloseDoorGone = "door-gone", CloseCounter = "counter", CloseVideo = "video";

        /// <summary>The panel (settable for tests).</summary>
        internal static Func<Window?> PanelDoor { get; set; } = () => Windows.MainShellWindow.Current;

        /// <summary>The page's address (a seam: tests and the render shot never start the asset server).</summary>
        internal static Func<Uri> PageUrl { get; set; } = () => new Uri(GameWindow.Server().Url(DressingRoom.PagePath));

        /// <summary>Gentle visuals as the page is told it on each open (a seam for tests).</summary>
        internal static Func<bool> Gentle { get; set; } = () => GentleVisuals.On;

        /// <summary>The app's master volume, 0..100 (a seam for tests). The page scales its pops and her laughs by it and
        /// plays nothing at 0 (preview bug 47: the room played at full volume with the master at 0).</summary>
        internal static Func<int> MasterVolume { get; set; } = () => CoreSettings.Current?.MasterVolume ?? 100;

        /// <summary>The master volume as the page is told it: 0..1.</summary>
        internal static double MasterLevel()
        {
            try { return Math.Clamp(MasterVolume() / 100.0, 0, 1); }
            catch (Exception ex) { Log.Debug("DressingRoom: master volume read: {E}", ex.Message); return 1; }
        }

        /// <summary>The init frame of an open: Gentle visuals, the master volume and the saved look.</summary>
        private static object InitFrame() => new { type = "init", gentle = Gentle(), master = MasterLevel(), look = LookForPage(),
                                                   saveForLook = Avatar3dLookRecord.Read(SavedSaveForLook()),
                                                   slots = Avatar3dOutfitSlots.Read(SavedOutfits()) };

        /// <summary>Her saved outfit slots as stored (round 3; a seam for tests, the app keeps them in the settings).</summary>
        internal static Func<string?> SavedOutfits { get; set; } = () => CoreSettings.Current.Avatar3dOutfits;

        /// <summary>Store the slots' text, "" = none (a seam for tests).</summary>
        internal static Action<string> KeepOutfits { get; set; } = json =>
        {
            CoreSettings.Current.Avatar3dOutfits = json;
            CoreSettings.Save();
        };

        /// <summary>Where a photo of her goes (round 3, Mort): the Pictures folder the season card saves to. Returns the
        /// file's path or null (a seam for tests: they never write into the real Pictures folder).</summary>
        internal static Func<byte[], string, string?> SavePhoto { get; set; } = SeasonRecapWindow.SaveToPictures;

        /// <summary>The largest photo the page may hand over (a 1600 px PNG is far below it).</summary>
        internal const int MaxPhotoBytes = 16 * 1024 * 1024;

        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>A <c>data:image/png;base64,</c> URL's bytes when they are a PNG of a sane size, else null.</summary>
        internal static byte[]? PhotoBytes(string? dataUrl)
        {
            const string head = "data:image/png;base64,";
            if (dataUrl == null || !dataUrl.StartsWith(head, StringComparison.Ordinal)) return null;
            if ((dataUrl.Length - head.Length) / 4 * 3 > MaxPhotoBytes) return null;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(dataUrl.Substring(head.Length)); }
            catch (FormatException) { return null; }
            if (bytes.Length < PngSignature.Length || bytes.Length > MaxPhotoBytes) return null;
            for (int i = 0; i < PngSignature.Length; i++) if (bytes[i] != PngSignature[i]) return null;
            return bytes;
        }

        /// <summary>The page's <c>photo</c> frame: save it and say where.</summary>
        private static void TakePhoto(JObject m, Action<object> reply)
        {
            var bytes = PhotoBytes(m["png"]?.Type == JTokenType.String ? (string?)m["png"] : null);
            string? path = null;
            if (bytes != null)
            {
                var name = "CCP companion " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".png";
                try { path = SavePhoto(bytes, name); }
                catch (Exception ex) { Log.Warning("DressingRoom: saving a photo failed: {E}", ex.Message); }
            }
            else Log.Debug("DressingRoom: the page's photo is not a PNG");
            if (path != null) Log.Information("DressingRoom: photo saved ({Bytes} bytes)", bytes!.Length);
            reply(new { type = "photo-saved", ok = path != null, folder = SeasonRecapWindow.PicturesFolderName });
        }

        /// <summary>The page's <c>slots</c> frame: the whole list, checked (records or nulls, at most six).</summary>
        internal static void StoreOutfits(JToken? list)
        {
            if (list is not JArray) { Log.Debug("DressingRoom: the page's slots are not a list"); return; }
            var json = Avatar3dOutfitSlots.ToStored(Avatar3dOutfitSlots.Normalize(list));
            if (json == (SavedOutfits() ?? "")) return;
            try { KeepOutfits(json); }
            catch (Exception ex) { Log.Warning("DressingRoom: keeping her saved outfits failed: {E}", ex.Message); }
        }

        /// <summary>The bookmarked look to save for (round 3), as stored (a seam for tests; the app keeps it in the
        /// settings). Never clamped: its pieces are the ones the account does not own yet.</summary>
        internal static Func<string?> SavedSaveForLook { get; set; } = () => CoreSettings.Current.Avatar3dSaveForLook;

        /// <summary>Store the bookmark's text, "" = none (a seam for tests).</summary>
        internal static Action<string> KeepSaveForLook { get; set; } = json =>
        {
            CoreSettings.Current.Avatar3dSaveForLook = json;
            CoreSettings.Save();
        };

        /// <summary>The page's <c>save-for-look</c> frame: a record bookmarks it, null drops it; anything else is ignored.</summary>
        internal static void StoreSaveForLook(JToken? look)
        {
            string json;
            if (look == null || look.Type == JTokenType.Null) json = "";
            else if (Avatar3dLookRecord.ToStored(Avatar3dLookRecord.Normalize(look)) is { } stored) json = stored;
            else { Log.Debug("DressingRoom: the page's bookmark is not a record"); return; }
            if (json == (SavedSaveForLook() ?? "")) return;
            try { KeepSaveForLook(json); }
            catch (Exception ex) { Log.Warning("DressingRoom: keeping the bookmarked look failed: {E}", ex.Message); }
        }

        /// <summary>The settings the open room listens to for a master volume change (null = none).</summary>
        private static System.ComponentModel.INotifyPropertyChanged? _volumeSource;

        private static void ListenForVolume(bool on)
        {
            if (_volumeSource != null) _volumeSource.PropertyChanged -= OnSettingChanged;
            _volumeSource = null;
            if (!on) return;
            try { _volumeSource = CoreSettings.Current; }
            catch (Exception ex) { Log.Debug("DressingRoom: settings for volume: {E}", ex.Message); }
            if (_volumeSource != null) _volumeSource.PropertyChanged += OnSettingChanged;
        }

        private static void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(ConditioningControlPanel.Models.AppSettings.MasterVolume) or null or "")) return;
            Dispatcher.UIThread.Post(PostVolume);
        }

        /// <summary>The master volume moved while the room is down: the page hears it at once. UI thread.</summary>
        internal static void PostVolume()
        {
            if (_session == 0 || _view is not { } view) return;
            view.Post(_session, new { type = "volume", master = MasterLevel() });
        }

        /// <summary>The saved look record's text (a seam for tests; the app keeps it in the settings).</summary>
        internal static Func<string?> SavedLook { get; set; } = () => CoreSettings.Current.Avatar3dLook;

        /// <summary>Store a look record's text (a seam for tests; the app writes the settings and saves them).</summary>
        internal static Action<string> SaveLook { get; set; } = json =>
        {
            CoreSettings.Current.Avatar3dLook = json;
            CoreSettings.Save();
            Platform.Avatar3dLookSyncHead.NoteLocalChange();   // the account's copy follows (owner 2026-12-10)
        };

        /// <summary>What this account may wear of a record (a seam for tests; the app clamps to its grants, and keeps
        /// the record whole while the grants are unknown).</summary>
        internal static Func<JObject?, JObject?> Clamp { get; set; } = DressingRoomShop.ClampForAccount;

        /// <summary>The saved look as the page is handed it: read and clamped to what the account owns.</summary>
        internal static JObject? LookForPage() => Clamp(Avatar3dLookRecord.Read(SavedLook()));

        /// <summary>Whether Linux launches the dressing room in the generalized Electron 3D shell (seam for tests).</summary>
        internal static Func<bool> UseLinuxShell { get; set; } = () => GameWindow.UseGameShell(GameWindow.DressingId);

        private static CounterSheetView? _view;
        private static GameWindow? _shellWindow;
        private static CancellationTokenSource? _shellLaunch;
        private static int _shellGen;
        private static bool _shellFailedThisRun;
        private static int _session;
        private static bool _closing;

        /// <summary>Pending async Electron shell launch for tests.</summary>
        internal static Task ShellLaunchPending { get; private set; } = Task.CompletedTask;

        /// <summary>Test helper: resets the per-run shell fallback latch.</summary>
        internal static void ResetShellFailedForTests() => _shellFailedThisRun = false;

        /// <summary>Raised on the UI thread once the room has closed, for any reason (the tube's look reveal and the
        /// look bake read the saved look then, never while the room is down).</summary>
        internal static event Action<string>? Closed;

        /// <summary>Raised on the UI thread once the room has slid down (a guide card over the panel steps aside).</summary>
        internal static event Action? Opened;

        /// <summary>The mandatory video scheduler this host watches while open (a seam for tests).</summary>
        internal static Func<MandatoryVideoScheduler?> VideoScheduler { get; set; } = () =>
            CoreEngine.Video ?? Overlays.MandatoryVideoOverlay.Instance.Scheduler;

        /// <summary>Whether any covering video (mandatory or fullscreen browser) is active now (a seam for tests).</summary>
        internal static Func<bool> IsVideoPlaying { get; set; } = DefaultIsVideoPlaying;

        /// <summary>Whether the active video covers the full screen (veils the panel sheet / hides the Electron shell;
        /// floating videos pause the 3D loop while keeping her frame visible behind them). A seam for tests.</summary>
        internal static Func<bool> IsFullscreenVideo { get; set; } = DefaultIsFullscreenVideo;

        private static bool DefaultIsVideoPlaying() =>
            VideoScheduler()?.IsPlaying == true || Windows.MainShellWindow.Current?.IsBrowserFullscreenActive == true;

        private static bool DefaultIsFullscreenVideo()
        {
            if (Windows.MainShellWindow.Current?.IsBrowserFullscreenActive == true) return true;
            if (VideoScheduler() is not { IsPlaying: true } sched) return false;
            var overlay = Overlays.MandatoryVideoOverlay.Instance;
            bool floating = overlay.Surfaces.Count > 0 ? overlay.Floating : overlay.IsFloating(sched.IsStrict);
            return !floating;
        }

        /// <summary>True while the open dressing room's 3D render loop is paused for a playing video.</summary>
        internal static bool IsVideoPaused { get; private set; }

        /// <summary>True while the open dressing room is veiled/hidden under a fullscreen video.</summary>
        internal static bool IsVideoVeiled { get; private set; }

        private static MandatoryVideoScheduler? _videoSource;

        private static bool SafeVideoPlaying()
        {
            try { return IsVideoPlaying(); }
            catch (Exception ex) { Log.Debug("DressingRoom: video playing read: {E}", ex.Message); return false; }
        }

        private static bool SafeFullscreenVideo()
        {
            try { return IsFullscreenVideo(); }
            catch (Exception ex) { Log.Debug("DressingRoom: fullscreen video read: {E}", ex.Message); return false; }
        }

        private static void ListenForVideo(bool on)
        {
            if (_videoSource != null)
            {
                _videoSource.VideoAboutToStart -= OnVideoStartOrChange;
                _videoSource.VideoStarted -= OnVideoStartOrChange;
                _videoSource.VideoEnded -= OnVideoEnded;
                _videoSource.VideoForceStopped -= OnVideoStopped;
                _videoSource.VideoSequenceAborted -= OnVideoStopped;
                _videoSource = null;
            }
            Windows.MainShellWindow.BrowserFullscreenStateChanged -= OnBrowserFullscreenChanged;
            if (!on) return;
            try { _videoSource = VideoScheduler(); }
            catch (Exception ex) { Log.Debug("DressingRoom: video scheduler read: {E}", ex.Message); }
            if (_videoSource != null)
            {
                _videoSource.VideoAboutToStart += OnVideoStartOrChange;
                _videoSource.VideoStarted += OnVideoStartOrChange;
                _videoSource.VideoEnded += OnVideoEnded;
                _videoSource.VideoForceStopped += OnVideoStopped;
                _videoSource.VideoSequenceAborted += OnVideoStopped;
            }
            Windows.MainShellWindow.BrowserFullscreenStateChanged += OnBrowserFullscreenChanged;
        }

        private static void OnVideoStartOrChange() => PostVideoSync();
        private static void OnVideoEnded()
        {
            if (_videoSource?.AttentionReplayPending == true) return;
            PostVideoSync();
        }
        private static void OnVideoStopped() => PostVideoSync();
        private static void OnBrowserFullscreenChanged(bool _) => PostVideoSync();

        private static void PostVideoSync()
        {
            if (Dispatcher.UIThread.CheckAccess()) SyncVideoPause();
            else Dispatcher.UIThread.Post(SyncVideoPause);
        }

        /// <summary>Pause the dressing room's 3D loop (and veil/lower its native surface for fullscreen videos) while a
        /// video plays, and resume cleanly when playback ends. UI thread.</summary>
        internal static void SyncVideoPause()
        {
            if (!IsOpen)
            {
                IsVideoPaused = false;
                IsVideoVeiled = false;
                return;
            }
            bool playing = SafeVideoPlaying();
            bool veil = playing && SafeFullscreenVideo();
            if (_session != 0 && _view is { } view)
            {
                if (playing != IsVideoPaused)
                {
                    IsVideoPaused = playing;
                    view.Post(_session, new { type = "pause", on = playing });
                }
                if (veil != IsVideoVeiled)
                {
                    IsVideoVeiled = veil;
                    view.SetVeiled(veil);
                }
                return;
            }
            if (_shellWindow is { } shellWin)
            {
                bool wasPaused = IsVideoPaused, wasVeiled = IsVideoVeiled;
                IsVideoPaused = playing;
                IsVideoVeiled = veil;
                if (playing != wasPaused)
                    shellWin.PostNow(new { type = "pause", on = playing });
                if (playing != wasPaused || veil != wasVeiled)
                    shellWin.RaceShell?.Send(new { type = "shell-video-cover", on = playing, fullscreen = veil });
            }
        }

        /// <summary>True while the dressing room is down as a panel sheet inside <paramref name="window"/>.</summary>
        internal static bool IsOpenIn(Window? window) =>
            _session != 0 && _view != null && window != null && ReferenceEquals(_view.DoorWindow, window);

        /// <summary>True while the dressing room is down (or on its way).</summary>
        internal static bool IsOpen => _session != 0 || _shellWindow != null || _shellLaunch != null;

        /// <summary>The open sheet's view (tests).</summary>
        internal static CounterSheetView? OpenView => _session == 0 ? null : _view;

        /// <summary>The open Electron shell session window (tests).</summary>
        internal static GameWindow? OpenShellWindow => _shellWindow;

        /// <summary>The hanger: open the room, or close it when it is already down. False = it could not open (no
        /// panel, no room under the bar).</summary>
        internal static bool Toggle()
        {
            if (IsOpen) { CloseFor(CloseBack); return true; }
            return Open();
        }

        /// <summary>Open the dressing room: on Linux tries the generalized Electron 3D shell first, falling back cleanly
        /// to the panel's counter sheet when Electron is absent, disabled or fails to start.</summary>
        internal static bool Open()
        {
            if (IsOpen) return true;
            if (UseLinuxShell() && !_shellFailedThisRun && TryOpenElectronShell()) return true;
            return OpenInPanelSheet();
        }

        private static bool TryOpenElectronShell()
        {
            if (PrizeSheetHost.IsOpen) PrizeSheetHost.CloseFor(ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseBack);
            var url = PageUrl();
            var sessionWin = new GameWindow(new GameWindow.Game(GameWindow.DressingId, "dressing_room_title", DressingRoom.PagePath));
            var gen = ++_shellGen;
            var cancel = new CancellationTokenSource();
            _shellLaunch = cancel;
            Task<LinuxRaceHost?> launch;
            try { launch = GameWindow.LaunchRaceShell(sessionWin, url, cancel.Token); }
            catch (Exception ex) { launch = Task.FromException<LinuxRaceHost?>(ex); }
            if (launch.IsCompleted)
            {
                ClearShellLaunch(cancel);
                LinuxRaceHost? shell = null;
                try { shell = launch.GetAwaiter().GetResult(); }
                catch (Exception ex) { Log.Warning(ex, "DressingRoom: Electron shell did not start; falling back to panel sheet"); }
                if (shell == null) { try { sessionWin.Close(); } catch { } return false; }
                AttachElectronShell(gen, sessionWin, shell, url);
                return true;
            }
            ShellLaunchPending = FinishElectronShellAsync(gen, sessionWin, launch, cancel, url);
            return true;
        }

        private static async Task FinishElectronShellAsync(int gen, GameWindow sessionWin, Task<LinuxRaceHost?> launch, CancellationTokenSource cancel, Uri url)
        {
            var token = cancel.Token;
            LinuxRaceHost? shell = null;
            try { shell = await launch; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Log.Warning(ex, "DressingRoom: Electron shell did not start; falling back to panel sheet"); }
            finally { ClearShellLaunch(cancel); }
            if (token.IsCancellationRequested || gen != _shellGen)
            {
                shell?.Dispose();
                try { sessionWin.Close(); } catch { }
                return;
            }
            if (shell != null) { AttachElectronShell(gen, sessionWin, shell, url); return; }
            try { sessionWin.Close(); } catch { }
            OpenInPanelSheet();
        }

        private static void AttachElectronShell(int gen, GameWindow sessionWin, LinuxRaceHost shell, Uri url)
        {
            _shellWindow = sessionWin;
            StopTimer(ref _releaseTimer);
            DressingRoomShop.Start();
            ListenForVideo(true);
            sessionWin.ShellMessageHandler = m => OnShellPage(gen, sessionWin, m);
            sessionWin.ShellFailedHandler = () =>
            {
                _shellFailedThisRun = true;
                if (_shellWindow == sessionWin)
                {
                    _shellWindow = null;
                    ListenForVideo(false);
                    IsVideoPaused = false;
                    IsVideoVeiled = false;
                    DressingRoomShop.Stop();
                }
                Dispatcher.UIThread.Post(() => { if (!IsOpen) OpenInPanelSheet(); });
            };
            sessionWin.Closed += (_, _) =>
            {
                if (_shellWindow == sessionWin && !_closing)
                    Dispatcher.UIThread.Post(() => { if (_shellWindow == sessionWin) CloseFor(CloseBack); });
            };
            sessionWin.AttachExternalShell(shell, url);
            SyncVideoPause();
            Log.Information("DressingRoom: running in the Electron 3D game shell");
            try { Opened?.Invoke(); }
            catch (Exception ex) { Log.Debug("DressingRoom: opened listener: {E}", ex.Message); }
        }

        private static void OnShellPage(int gen, GameWindow sessionWin, JObject m)
        {
            var type = (string?)m["type"];
            if (type == "look") { StoreLook(m["look"]); return; }
            if (gen != _shellGen || _shellWindow != sessionWin) return;
            if (type == "ready")
            {
                sessionWin.PostNow(new { type = "init", gentle = Gentle(), look = LookForPage() });
                if (IsVideoPaused) sessionWin.PostNow(new { type = "pause", on = true });
                return;
            }
            if (DressingRoomShop.Handle(m, f => { if (gen == _shellGen && _shellWindow == sessionWin) sessionWin.PostNow(f); })) return;
            if (type == "close") Dispatcher.UIThread.Post(() => { if (gen == _shellGen && _shellWindow == sessionWin) CloseFor(CloseBack); });
            else Log.Debug("DressingRoom: shell page message '{Type}'", type);
        }

        private static void ClearShellLaunch(CancellationTokenSource cancel)
        {
            if (_shellLaunch == cancel) { _shellLaunch = null; cancel.Dispose(); }
        }

        private static bool OpenInPanelSheet()
        {
            if (PanelDoor() is not { } panel || panel is not IDressingRoomDoor door) return false;
            if (!panel.IsVisible || panel.WindowState == WindowState.Minimized)
            {
                try { (panel as Windows.MainShellWindow)?.ShowFromTray(); }
                catch (Exception ex) { Log.Debug("DressingRoom: panel up: {E}", ex.Message); }
            }
            if (door.DressingSheet is not { } view) return false;
            if (PrizeSheetHost.IsOpen) PrizeSheetHost.CloseFor(ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseBack);
            int session = 0;
            session = view.Open(why => WantsClose(session, why));
            if (session == 0) { Log.Information("DressingRoom: no room under the panel's bar"); return false; }
            (_view, _session, _kept) = (view, session, view);
            StopTimer(ref _releaseTimer);
            DressingRoomShop.Start();
            view.KeptPageMessage = m => { if ((string?)m["type"] == "look") StoreLook(m["look"]); };
            view.Load(session, PageUrl(), () => view.Post(session, InitFrame()), m => OnPage(session, m));
            ListenForVolume(true);
            ListenForVideo(true);
            SyncVideoPause();
            try { if (!SafeVideoPlaying() && !panel.IsActive) panel.Activate(); } catch (Exception ex) { Log.Debug("DressingRoom: panel forward: {E}", ex.Message); }
            Log.Information("DressingRoom: sheet down");
            try { Opened?.Invoke(); }
            catch (Exception ex) { Log.Debug("DressingRoom: opened listener: {E}", ex.Message); }
            return true;
        }

        /// <summary>The page's frames once it is live: <c>close</c> and <c>look</c> (logs are the bridge's). A look also
        /// counts after its open has closed (<see cref="CounterSheetView.KeptPageMessage"/>): the page sends its last one
        /// when it hears <c>reset</c>.</summary>
        private static void OnPage(int session, JObject m)
        {
            if ((string?)m["type"] == "look") { StoreLook(m["look"]); return; }
            if (session != _session) return;
            if (_view is { } view && DressingRoomShop.Handle(m, f => { if (session == _session) view.Post(session, f); })) return;
            if ((string?)m["type"] == "save-for-look") { StoreSaveForLook(m["look"]); return; }
            if ((string?)m["type"] == "slots") { StoreOutfits(m["list"]); return; }
            if ((string?)m["type"] == "photo" && _view is { } photoView)
            {
                TakePhoto(m, f => Dispatcher.UIThread.Post(() => { if (session == _session) photoView.Post(session, f); }));
                return;
            }
            if ((string?)m["type"] == "close") Dispatcher.UIThread.Post(() => { if (session == _session) CloseFor(CloseBack); });
            else Log.Debug("DressingRoom: page message '{Type}'", (string?)m["type"]);
        }

        /// <summary>Keep the page's look record when it is one and differs from the saved one.</summary>
        internal static void StoreLook(JToken? look)
        {
            // what was only tried on is never kept: a sold piece the account does not own comes off before saving
            var json = Avatar3dLookRecord.ToStored(Clamp(Avatar3dLookRecord.Normalize(look)));
            if (json == null) { Log.Debug("DressingRoom: the page's look is not a record"); return; }
            if (json == (Avatar3dLookRecord.Read(SavedLook())?.ToString(Newtonsoft.Json.Formatting.None))) return;
            try { SaveLook(json); Log.Debug("DressingRoom: look saved ({Chars} chars)", json.Length); }
            catch (Exception ex) { Log.Warning("DressingRoom: saving her look failed: {E}", ex.Message); }
        }

        /// <summary>The sheet asks to go (scrim, its door hid or closed, no room, a dead page): queued, never inside the
        /// view's own handler.</summary>
        private static void WantsClose(int session, string why)
        {
            if (session == 0 || session != _session) return;
            Log.Information("DressingRoom: sheet closing ({Why})", why);
            Dispatcher.UIThread.Post(() => { if (session == _session) CloseFor(why == "scrim" ? CloseBack : why); });
        }

        /// <summary>Close the room: it slides up on a calm close (the page's Close, the scrim, the hanger) and cuts on
        /// anything else. The page is kept for the next open and told to put her back.</summary>
        internal static void CloseFor(string reason)
        {
            if (_closing || !IsOpen) return;
            _closing = true;
            try
            {
                _shellGen++;
                var launchCancel = _shellLaunch;
                _shellLaunch = null;
                try { launchCancel?.Cancel(); } catch (AggregateException) { } catch (ObjectDisposedException) { }
                var shellWin = _shellWindow;
                _shellWindow = null;
                var (view, session) = (_view, _session);
                (_view, _session) = (null, 0);
                ListenForVolume(false);
                ListenForVideo(false);
                bool wasVeiled = IsVideoVeiled;
                IsVideoPaused = false;
                IsVideoVeiled = false;
                DressingRoomShop.Stop();
                if (shellWin != null)
                {
                    try { shellWin.RaceShell?.Dispose(); }
                    catch (Exception ex) { Log.Debug("DressingRoom: shell dispose: {E}", ex.Message); }
                    try { shellWin.Close(); }
                    catch (Exception ex) { Log.Debug("DressingRoom: shell window close: {E}", ex.Message); }
                }
                if (wasVeiled)
                {
                    try { view?.SetVeiled(false); }
                    catch (Exception ex) { Log.Debug("DressingRoom: sheet unveil: {E}", ex.Message); }
                }
                try { view?.Close(session, animate: reason == CloseBack); }
                catch (Exception ex) { Log.Debug("DressingRoom: sheet close: {E}", ex.Message); }
                Log.Information("DressingRoom: closed ({Reason})", reason);
                ArmRelease(view);
            }
            finally { _closing = false; }
            try { Closed?.Invoke(reason); }
            catch (Exception ex) { Log.Debug("DressingRoom: closed hook: {E}", ex.Message); }
        }

        /// <summary>Her look came from the account's copy (another PC saved one): an open room puts it on her. UI thread.</summary>
        internal static void Refresh()
        {
            if (_shellWindow is { } shellWin)
            {
                shellWin.PostNow(new { type = "init", gentle = Gentle(), look = LookForPage() });
                return;
            }
            if (_session == 0 || _view is not { } view) return;
            view.Post(_session, InitFrame());
        }

        /// <summary>PanicSurfaces "dressing-room".</summary>
        internal static void CloseForPanic() => CloseFor(ClosePanic);

        // ============================== loading behind the scenes (lane zroomload) ==============================
        // Owner 2026-12-10 ("the framerate is super slow when loading the dressing page, we might wanna load behind the
        // scenes and have a loading page"): the page shows its own loading card until she is ready (room.js), and the
        // room is warmed before the first press. When the hanger shows and the app is idle (no engine, session or
        // Lockdown on screen) the panel's dressing sheet loads the page hidden, so a press opens it at once; the page
        // builds her there and draws nothing until it is opened. A room not opened for ReleaseAfter (after its warm-up
        // or its last close) lets its page go, browser and memory with it; the next press then opens it cold, behind its
        // loading card. A released room is warmed again only when the hanger shows anew.

        /// <summary>How long the hanger shows before the room is warmed, and how long a kept room waits unused before it
        /// is let go: ten minutes, one on Linux, where the kept page is the weight measured below.</summary>
        internal static readonly TimeSpan WarmAfter = TimeSpan.FromSeconds(15),
            ReleaseAfter = TimeSpan.FromMinutes(OperatingSystem.IsLinux() ? 1 : 10);

        /// <summary>Whether the room is warmed behind the scenes at all (a seam for tests). Not on Linux. Measured on the
        /// Linux desk with the published 7.5.0 (2026-12-21, WebKitGTK, panel idle on Home): 18 s after the start the
        /// hidden page's web process took about a core and a half for 20 s and grew to 4 GB of memory, then held it for
        /// the ten minutes of <see cref="ReleaseAfter"/>, in every run, for a room most runs never open. A member's
        /// report of the same build (ccp-bugs #1979, "extremely laggy" after the update, a 17.9 s stall of the idle
        /// panel five minutes in) carries this warm-up in its log. On Linux the first press opens the room cold, behind
        /// the page's own loading card.</summary>
        internal static Func<bool> WarmsBehindTheScenes { get; set; } = static () => !OperatingSystem.IsLinux();

        /// <summary>Whether a warm-up may start now (a seam for tests): never while the show is on screen.</summary>
        internal static Func<bool> WarmAllowed { get; set; } = () => !ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.PanelQuiet;

        /// <summary>Starts a one-shot timer (a seam: tests run the step at once or count it).</summary>
        internal static Func<TimeSpan, Action, IDisposable?> Schedule { get; set; } = static (after, step) =>
        {
            var t = new DispatcherTimer { Interval = after };
            t.Tick += (_, _) => { t.Stop(); step(); };
            t.Start();
            return new TimerStop(t);
        };

        private sealed class TimerStop(DispatcherTimer t) : IDisposable { public void Dispose() => t.Stop(); }

        private static IDisposable? _warmTimer, _releaseTimer;
        private static bool _doorShown;
        private static CounterSheetView? _kept;   // the sheet whose page this host warmed or opened

        private static void StopTimer(ref IDisposable? timer) { timer?.Dispose(); timer = null; }

        /// <summary>The tube's hanger came or went (AvatarTubeWindow.UpdateDressingRoomDoor). Shown: warm the room after
        /// <see cref="WarmAfter"/>. Gone: no warm-up, and a kept room is let go after <see cref="ReleaseAfter"/>.</summary>
        internal static void DoorShown(bool shown)
        {
            _doorShown = shown;
            StopTimer(ref _warmTimer);
            if (shown) _warmTimer = Schedule(WarmAfter, WarmStep);
            else if (!IsOpen) ArmRelease(_kept);
        }

        /// <summary>The warm-up's step: load the page hidden in the panel's sheet, or try again later when the show is on
        /// screen or the panel is hidden (a hidden window has no room to load into).</summary>
        internal static void WarmStep()
        {
            _warmTimer = null;
            if (!_doorShown || IsOpen || !WarmsBehindTheScenes()) return;
            // On Linux with the Electron 3D shell installed, skip hidden WebKitGTK pre-warming.
            if (UseLinuxShell() && !_shellFailedThisRun && LinuxRaceHost.IsElectronInstalled) return;
            if (!WarmAllowed() || PanelDoor() is not { IsVisible: true } panel || panel.WindowState == WindowState.Minimized)
            {
                _warmTimer = Schedule(TimeSpan.FromMinutes(1), WarmStep);
                return;
            }
            if (panel is not IDressingRoomDoor door || door.DressingSheet is not { } view) return;
            try
            {
                if (!view.WarmPageNow(PageUrl())) return;   // it has a page already (warm, kept or open)
                Log.Information("DressingRoom: warming the room in the background");
                _kept = view;
                ArmRelease(view);
            }
            catch (Exception ex) { Log.Debug("DressingRoom: warm-up: {E}", ex.Message); }
        }

        private static void ArmRelease(CounterSheetView? view)
        {
            StopTimer(ref _releaseTimer);
            if (view == null) return;
            _releaseTimer = Schedule(ReleaseAfter, () =>
            {
                _releaseTimer = null;
                if (IsOpen) return;
                try { if (view.ReleasePage()) Log.Information("DressingRoom: let the room go (not opened for {Min} minutes)", (int)ReleaseAfter.TotalMinutes); }
                catch (Exception ex) { Log.Debug("DressingRoom: release: {E}", ex.Message); }
            });
        }
    }
}
