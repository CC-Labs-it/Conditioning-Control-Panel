using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Fyp;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Webcam;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>
    /// The For You feed's host (WPF Services/Fyp/FypHostService.cs): <c>fyp/index.html</c> on the app's origin,
    /// the library through the asset gate every game uses, the rules in Core <see cref="FypRules"/> (shared
    /// with WPF). BRIGHT LINE: batches and probes go straight to the provider, media only when RemoteAllowed.
    /// <para>Ghost mode: GameWindow.FypGhost.cs (X11 with a compositor, Windows via a DWM mirror; others refuse as WPF does).</para>
    /// </summary>
    internal sealed partial class GameWindow
    {
        internal const string FypId = "fyp";

        /// <summary>WPF OpenFypFeed (MainWindow.Lab.cs:250-255): a feed that fails to open says why.
        /// launch and owner are test seams.</summary>
        internal static void OpenFypFeed(Func<GameWindow?>? launch = null, Window? owner = null)
        {
            try { (launch ?? (() => Launch(FypId)))(); }
            catch (Exception ex)
            {
                Log.Error(ex, "OpenFypFeed failed");
                if ((owner ?? Windows.MainShellWindow.Current) is { } o)
                    _ = Dialogs.MessageDialog.ShowAsync(o, Loc.Get("tab_fyp"), Loc.GetF("fyp_open_failed_body", ex.Message), Dialogs.MessageIcon.Warning);
            }
        }

        // WPF FeedOwnsTheScreen (BubbleCountService.cs:225): a visible feed that is not a ghost.
        internal static bool IsForYouOnScreen()
        {
            lock (Open) return Open.Any(w => w.Spec.Id == FypId && w.IsVisible && !w._fypGhosted);
        }

        internal static Func<DateTime> FypUtcNow = () => DateTime.UtcNow;
        private static DateTime? _fypOpenedUtc;

        private static void OpenFypVisit()
        {
            try { Windows.EmiDesk.EmiTargets.Moment("fypOpened", null); } catch { }
            _fypOpenedUtc = FypUtcNow();
        }

        private static void CloseFypVisit()
        {
            if (_fypOpenedUtc is not DateTime opened) return;
            _fypOpenedUtc = null;
            int minutes = Math.Max(0, (int)(FypUtcNow() - opened).TotalMinutes);
            try { Windows.EmiDesk.EmiTargets.Moment("fypClosed", new { minutes }); } catch { }
        }

        private FypMetaStore? _fypMeta;
        internal const string FypStrikesClearedMarker = "fyp_strikes_cleared_1703";
        private bool _fypHooked;
        private bool _fypFileMenuHooked;
        internal ContextMenu? FypFileMenu { get; private set; }
        private int _fypRemoteInFlight;   // 0/1 via Interlocked
        private readonly HashSet<string> _fypProbesInFlight = new(StringComparer.OrdinalIgnoreCase);

        // WPF FypHostService.cs:73,318-321: each new feed starts with no remote ids. UI thread only.
        private readonly HashSet<string> _fypRemoteSentIds = new(StringComparer.Ordinal);

        /// <summary>Test seams: the remote batch and the sub probe (default: the Core coordinator).</summary>
        internal Func<CancellationToken, Task<FypOnlineCoordinator.FeedBatch>>? FypFetchOverride;
        internal Func<string, CancellationToken, Task<SubProbe>>? FypProbeOverride;

        /// <summary>WPF FypHostService StatsFilePath: fyp_stats.json under the user data folder.</summary>
        internal static string FypStatsPath => Path.Combine(CorePaths.UserData, "fyp_stats.json");

        /// <summary>WPF OpenFypFeed (MainWindow.Lab.cs:246): premium at the door, refused out loud, free day by key.</summary>
        private static bool FypGate()
        {
            if (!TierGate.DemandPremium(Loc.Get("tab_fyp"), "fyp")) return false;
            EmiState.NoteUsage(FypId);   // WPF Launch :78 NoteOpen("fyp"): the ring learns from every open
            return true;
        }

        /// <summary>WPF PostInit (:162): one init payload on page-ready.</summary>
        private void PostFypInit()
        {
            try
            {
                // WPF PostInit (:170): the page rebooted under the ghost, so give the window back.
                ExitFypGhost();
                _fypMeta ??= new FypMetaStore();
                // ccp-bugs#1703: beta 2 struck linked clips its server refused (404); clear those false strikes once.
                var marker = Path.Combine(CorePaths.UserData, FypStrikesClearedMarker);
                if (!File.Exists(marker))
                {
                    _fypMeta.ClearStrikes();
                    try { Directory.CreateDirectory(CorePaths.UserData); File.WriteAllText(marker, ""); }
                    catch (Exception ex) { Log.Debug("[Game] fyp strike marker: {E}", ex.Message); }
                }
                if (!_fypHooked)
                {
                    _fypHooked = true;
                    // WPF Close (:132): the probes and every channel's rotation are kept.
                    Closed += (_, _) =>
                    {
                        try { _fypMeta?.Save(); } catch (Exception ex) { Log.Debug("[Game] fyp meta save: {E}", ex.Message); }
                        try { FypOnlineCoordinator.SaveAll(); } catch (Exception ex) { Log.Debug("[Game] fyp channels save: {E}", ex.Message); }
                    };
                }
                _fypInitPending = true;
                FypInitTask = SendFypInitAsync(_fypMeta, ++_fypInitAsk);
            }
            catch (Exception ex) { Log.Warning("[Game] fyp: init failed: {E}", ex.Message); }
        }

        private int _fypInitAsk;   // a page that reloads during the scan gets one init, the newest
        private bool _fypInitPending;   // UI thread only: the page has no feed yet, and a batch or a blink would crash it

        /// <summary>Waits, on the UI thread, until the page has its library.</summary>
        private async Task FypPageHasInit() { while (_fypInitPending && !_closing && FypInitTask is { } init) await init; }

        /// <summary>The library scan and the init it feeds (tests await it).</summary>
        internal Task? FypInitTask { get; private set; }

        private async Task SendFypInitAsync(FypMetaStore meta, int ask)
        {
            try
            {
                var (found, hits) = await FypAssetManifest.BuildAsync(meta);   // off this thread: a big library froze the whole app
                if (_closing || ask != _fypInitAsk) return;
                var assets = FypAssets(found);
                Post(FypRules.BuildInit(CoreSettings.Current, assets, eyeControl: true, FypStatsPath,
                    hits.Any ? Loc.Get("fyp_library_limits") : null));
                _fypInitPending = false;
                if (CoreSettings.Current.FypEyeControl) FypEyeTask = EnableFypEyes();
                Log.Information("[Game] fyp: page ready, init sent ({N} library clips)", assets.Count);   // WPF :124 "launched"
            }
            catch (Exception ex) { Log.Warning("[Game] fyp: init failed: {E}", ex.Message); }
            finally { if (ask == _fypInitAsk) _fypInitPending = false; }
        }

        /// <summary>The library manifest with each url on this window's asset gate (WPF's https://ccp.assets/).</summary>
        private List<FypAssetManifest.Entry> FypAssets(List<FypAssetManifest.Entry> list)
        {
            var server = _server;
            if (server == null) return list;
            return list.Select(e => new FypAssetManifest.Entry
            {
                Id = e.Id, Url = server.AssetUrl(e.Id), Type = e.Type, Filename = e.Filename, Folder = e.Folder,
                DurationMs = e.DurationMs, Width = e.Width, Height = e.Height,
                Origin = e.Origin, PosterUrl = e.PosterUrl, SmallUrl = e.SmallUrl,
            }).ToList();
        }

        /// <summary>WPF FypHostService.OnPageMessage (:188). True = claimed.</summary>
        private bool HandleFyp(JObject o)
        {
            switch ((string?)o["type"])
            {
                case "ready":
                    IsReady = true;
                    PostFypInit();
                    return true;
                case "stats-save":
                    if (o["stats"] is JObject stats) FypRules.SaveStats(FypStatsPath, stats);
                    return true;
                case "asset-meta":
                {
                    // Remote pools churn forever: never let their probes grow fyp_meta.json.
                    var id = (string?)o["id"];
                    if (!FypRules.IsRemoteId(id))
                        _fypMeta?.Update(id, (long?)o["durationMs"], (int?)o["width"], (int?)o["height"]);
                    return true;
                }
                case "media-error":
                {
                    // Warning so it lands in bug reports (the "black tiles" class, #562).
                    var id = (string?)o["id"];
                    Log.Warning("[FYP] media-error for {Id}: code={Code} {Message}", id, (int?)o["code"] ?? 0, (string?)o["message"] ?? "");
                    // ccp-bugs#1703: a file this server refuses (404) is not a decode failure; striking it hid the clip for good.
                    if (!FypRules.IsRemoteId(id) && id != null && _server?.ResolveFile(WebAssetServer.AssetPath(id)) != null)
                        _fypMeta?.RecordFailure(id);
                    return true;
                }
                case "clip-viewed":
                {
                    // Remote clips feed the channel-taste average before the XP cap gets a say.
                    var segId = (string?)o["segId"];
                    if (FypRules.IsRemoteId(segId))
                    {
                        try { FypOnlineCoordinator.Fyp.RecordDwell(segId!, (long?)o["dwellMs"] ?? 0); }
                        catch (Exception ex) { Log.Debug("[Game] fyp: dwell record failed: {E}", ex.Message); }
                    }
                    if (FypRules.AllowClipXp()) CoreProgression.AddXP(FypRules.ClipXp, "Fyp");
                    return true;
                }
                case "attention-hit":
                    CoreProgression.AddXP(FypRules.AttentionXp, "Fyp");
                    return true;
                case "need-remote":
                    _ = ServeFypRemoteBatch();
                    return true;
                case "library-remove":
                    FypRules.RemoveLibrarySub(CoreSettings.Current, (string?)o["name"] ?? (string?)o["sub"]);
                    Post(FypRules.LibraryFrame(CoreSettings.Current));
                    return true;
                case "probe-sub":
                    FypLastProbe = ProbeFypSub((string?)o["sub"]);
                    return true;
                case "file-menu":
                    ShowFypFileMenu((string?)o["id"]);
                    return true;
                case "calibrate":
                    FypEyeTask = CalibrateFypEyes();
                    return true;
                case "settings-changed":
                    ApplyFypSetting((string?)o["key"], o["value"]);
                    return true;
                default:
                    return false;   // close / log / boot-error: the shell's
            }
        }

        /// <summary>WPF FypFileMenu.Show: pointer menu for a served, existing library clip only.</summary>
        private void ShowFypFileMenu(string? id)
        {
            FypFileMenu?.Close();
            FypFileMenu = null;
            if (_closing) return;
            var path = FypFileRules.ResolveLocal(CorePaths.EffectiveAssets, id);
            if (path == null || !File.Exists(path)) return;
            var open = new MenuItem { Header = Loc.Get("fyp_menu_open_file") };
            open.Click += (_, _) => { if (File.Exists(path)) ExternalOpener.Open(path); };
            var reveal = new MenuItem { Header = Loc.Get("fyp_menu_show_in_folder") };
            // WPF FypFileMenu.cs:28: select the file, or open its folder if it has gone.
            reveal.Click += (_, _) => FypLastReveal = Task.Run(() => ExternalOpener.Reveal(path));
            var menu = new ContextMenu { Placement = PlacementMode.Pointer, ItemsSource = new[] { open, reveal } };
            FypFileMenu = menu;
            menu.Open(Web);
            // The popup cannot outlive its feed, including the existing games panic surface.
            if (!_fypFileMenuHooked)
            {
                _fypFileMenuHooked = true;
                Closed += (_, _) => { FypFileMenu?.Close(); FypFileMenu = null; };
            }
        }

        /// <summary>The last file reveal started (tests await it).</summary>
        internal Task? FypLastReveal { get; private set; }

        private void ApplyFypSetting(string? key, JToken? value)
        {
            var s = CoreSettings.Current;
            switch (FypRules.ApplySetting(s, key, value))
            {
                case FypRules.SettingEffect.GhostOn: EnterFypGhost(); break;
                case FypRules.SettingEffect.GhostOff: ExitFypGhost(); break;
                case FypRules.SettingEffect.OpacityChanged:   // WPF :294: the live ghost follows the slider
                    if (_fypGhosted) SetFypGhostAlpha(ClampFypGhostOpacity(s.FypWindowOpacity));
                    break;
                case FypRules.SettingEffect.EyeControlOn:
                    FypEyeTask = EnableFypEyes();
                    break;
                case FypRules.SettingEffect.EyeControlOff:
                    DisableFypEyes();
                    PostFypEyeStatus(null);
                    break;
                case FypRules.SettingEffect.EyeGazeChanged:
                    PostFypEyeStatus(null);
                    break;
            }
        }

        /// <summary>WPF PostEyeStatus: what is actually true, so the toggles render reality.</summary>
        private void PostFypEyeStatus(string? reason)
        {
            var s = CoreSettings.Current;
            Post(new { type = "eyeStatus", enabled = s.FypEyeControl, gaze = s.FypEyeGaze, running = FypCameraRunning(), calibrated = WebcamTracker.Instance.Calibration != null, reason });
        }

        /// <summary>WPF ServeRemoteBatch (:360): one batch per ask, single-flight, refused quietly without RemoteAllowed.</summary>
        internal async Task ServeFypRemoteBatch()
        {
            var s = CoreSettings.Current;
            if (!FypRules.RemoteAllowed(s))
            {
                Log.Debug("[Game] fyp: need-remote refused (source {Fyp}/{App}, consent {Consent})", s.FypSource, s.MediaSource, s.HasRemoteMediaConsent);
                return;
            }
            if (Interlocked.CompareExchange(ref _fypRemoteInFlight, 1, 0) != 0) return;
            try
            {
                var fetch = FypFetchOverride ?? (ct => FypOnlineCoordinator.Fyp.FetchBatchDetailedAsync(ct));
                var batch = await Task.Run(() => fetch(CancellationToken.None)).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await FypPageHasInit();
                    if (_closing) return;   // feed closed while fetching
                    // WPF FypHostService.cs:349-354: repeated cached ids must not reset the dry backoff.
                    int newToPage = ScrolllerReuse.CountNewToPage(_fypRemoteSentIds, (batch.Entries ?? new()).Select(e => e.Id));
                    foreach (var frame in FypRules.BatchFrames(batch, newToPage)) Post(frame);
                });
            }
            catch (Exception ex) { Log.Warning("[Game] fyp: remote batch failed: {E}", ex.Message); }
            finally { Interlocked.Exchange(ref _fypRemoteInFlight, 0); }
        }

        /// <summary>The last probe started (tests await it).</summary>
        internal Task? FypLastProbe { get; private set; }

        /// <summary>WPF ProbeCustomSub (:577): one upstream request, committed here, never by the page. No consent
        /// gate, as WPF: only the media fetch needs one.</summary>
        internal async Task ProbeFypSub(string? rawSub)
        {
            var clean = FypOnlineCoordinator.SanitizeSub(rawSub);
            if (clean == null) { Post(FypRules.InvalidProbeFrame(rawSub)); return; }
            lock (_fypProbesInFlight) { if (!_fypProbesInFlight.Add(clean)) return; }
            try
            {
                var run = FypProbeOverride ?? ((sub, ct) => FypOnlineCoordinator.ProbeSubAsync(sub, ct));
                var probe = await Task.Run(() => run(clean, CancellationToken.None)).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await FypPageHasInit();
                    if (_closing) return;   // feed closed while probing
                    Post(FypRules.CommitProbe(CoreSettings.Current, clean, probe));
                    // The pill row is built from the library, so it has to hear about a new keeper.
                    if (probe.Ok) Post(FypRules.LibraryFrame(CoreSettings.Current));
                });
            }
            catch (Exception ex) { Log.Warning("[Game] fyp: sub probe failed: {E}", ex.Message); }
            finally { lock (_fypProbesInFlight) _fypProbesInFlight.Remove(clean); }
        }
    }
}
