using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Super;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// Super Flicker Deck on this head (WPF FlashService.cs:2717-2965 + FlashLayer.cs:929): which
    /// flashes become cards, the press that flips or breaks one, the next picture, and one shared
    /// tick that steps every card. Panic and Stop reach it through <see cref="CloseAll"/>. The next
    /// picture is got ready while a card rests (WPF dfc1565889, Core <see cref="ConditioningControlPanel.Services.DeckPrefetch"/>); the
    /// shared stage (break blasts, knocks, the Whirlpool) is FlashOverlay.Stage.cs.
    /// </summary>
    internal static partial class FlashOverlay
    {
        /// <summary>The Deck switch (tests swap it).</summary>
        internal static Func<bool> DeckOn = () => SuperAccess.IsOn(SuperEffect.FlickerDeck);

        /// <summary>The next face for a card (tests swap it): a picture decoded at the card's width, and its
        /// source path; the flag asks for local pictures only (a card's first prefetch).</summary>
        internal static Func<FlashOverlayWindow, bool, Task<(Bitmap Picture, string Path)?>> DeckPicture = LoadDeckPicture;

        /// <summary>Decodes a face kept by its path alone (an animated one) on the click (tests swap it).</summary>
        internal static Func<string, PixelRect, Task<Bitmap?>> DeckDecode = (path, rect) =>
        {
            var decodeMax = ComputeDecodeMaxDim(CoreSettings.Current);
            var genToken = CurrentGenerationToken();
            return Task.Run(() => DeckDecodeWithCap(path, rect, decodeMax, genToken));
        };

        internal static Bitmap? DeckDecodeNow(string path, PixelRect rect) =>
            DeckDecodeWithCap(path, rect, ComputeDecodeMaxDim(CoreSettings.Current), CurrentGenerationToken());

        private static Bitmap? DeckDecodeWithCap(string path, PixelRect rect, int decodeMax, CancellationToken cancellationToken)
        {
            try { return DecodeDeckFace(path, rect, decodeMax, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
            catch (Exception ex) { Log.Debug("Flicker Deck: could not decode {Path}: {E}", path, ex.Message); return null; }
        }

        /// <summary>Windows has no input shape: each tick tests the cursor against the card and toggles
        /// click-through, as the bubble field does (tests swap it). WPF's card window is the picture's
        /// own size (FlashService.cs:1770, the layer draws around it), so the grown margin never takes a click.</summary>
        internal static Func<FlashOverlayWindow, PixelRect[], bool> DeckInput = (w, r) =>
            X11Overlay.BackendOf(w.TryGetPlatformHandle()) == OverlayBackend.Win32 && X11Overlay.SetInputRects(w, r, 1);

        // WPF FlashService.cs:2720: phase variety for the idle sway. UI thread only.
        private static int _deckIndex;
        private static DispatcherTimer? _deckTimer;
        private static long _lastDeckTick;
        private static bool _deckSwitchHooked;

        /// <summary>WPF AttachDeck (:2734-2743): a clickable flash becomes a card when Super is on and nothing
        /// owned acts on the same click. Returns the margin (px) the window grew by, 0 when it stays plain.
        /// Only a compositor flash is ever a card on WPF (window.UsesLayer, :1702 and :1769-1770, true only
        /// under the "Unified overlay renderer" switch), so with that switch off every flash stays plain here
        /// too; and an authored Back Room burst (PreviewV2) is never a card.</summary>
        internal static int AttachDeck(FlashOverlayWindow w, PixelRect rect, double scaling, bool clickable)
        {
            var s = CoreSettings.Current;
            var owned = PrizeOwnership.OwnsFlashV2();
            if (!FlickerDeck.Applies(DeckOn(), usesLayer: UnifiedRenderer.On, clickable, w.PreviewV2, w.IsRemix, w.IsNatasha,
                    dragOwnedOn: s.FlashDraggable && owned, shatterOwnedOn: s.FlashShatterEnabled && owned))
                return 0;
            // Fewest / Most flips (ccp-bugs #1636): unset ends follow the older single slider (WPF :2744).
            var (min, max) = ConditioningControlPanel.SuperCore.DeckOptions.BreakRange(s.DeckFlips, s.DeckFlipsFewest, s.DeckFlipsMost);
            // Room for the lift (x1.1 and 10% up), the wobble, the peek, the shadow and the puff.
            var pad = FlashOverlayWindow.DeckRoomPx(rect.Width, rect.Height);
            w.AttachDeck(FlickerDeck.Create(_deckIndex++ % 8, Rng, min, max), pad, scaling);
            var glow = w.GlowPadPx - pad;   // the picture and its glow keep the mouse, the grown margin does not
            w.DeckInputPx = new[] { new PixelRect(pad, pad, rect.Width + 2 * glow, rect.Height + 2 * glow) };
            w.DeckRect = rect;
            w.HitTarget.PointerEntered += (_, _) => DeckHover(w, true);   // staged: the slot on the stage
            w.HitTarget.PointerExited += (_, _) => DeckHover(w, false);
            // WPF ApplyDeckSwap (:3007): a new face deserves a full look, and the one after it is got ready.
            w.DeckSwapped = () =>
            {
                w.BoostLifetime((int)w.Lifetime.TotalMilliseconds);
                _ = PrefetchDeck(w, localOnly: false);
            };
            HookDeckSwitch();
            HookDeckStage();
            if (_deckTimer == null)
            {
                _lastDeckTick = Clock.GetTimestamp();
                _deckTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => DeckTick());
                _deckTimer.Start();
            }
            // The first flip's picture, now: local only, so a card nobody clicks never spends the Scrolller share.
            _ = PrefetchDeck(w, localOnly: true);
            return pad;
        }

        internal static bool DeckTickRunning => _deckTimer != null;

        /// <summary>WPF FlashLayer._giltClock (:409): the Year One band's own clock, shared by every card. It runs only
        /// while a card wears that band and motion is on (0 with motion Off, half at Reduced, never above half under
        /// Gentle visuals: <see cref="ConditioningControlPanel.SuperCore.DeckLooks.GiltSpeed"/>). UI thread.</summary>
        internal static double GiltClock { get; private set; }
        private static double _giltSince;

        /// <summary>WPF FlashLayer.StepGilt (:411): advance the band's clock; true on the frames the worn band redraws
        /// (GiltFps a second, never every tick).</summary>
        internal static bool StepGilt(double dt, MotionLevel level)
        {
            if (DeckLookChoice.Back != ConditioningControlPanel.SuperCore.DeckBack.YearOne) return false;
            var any = false;
            foreach (var (w, _) in Active) if (w.Deck != null) { any = true; break; }
            if (!any) return false;
            var speed = ConditioningControlPanel.SuperCore.DeckLooks.GiltSpeed(level == MotionLevel.Off,
                ConditioningControlPanel.Services.Safety.GentleVisuals.On, level == MotionLevel.Reduced ? 0.5 : 1.0);
            if (speed <= 0) return false;
            GiltClock += dt * speed;
            _giltSince += dt;
            if (_giltSince < 1.0 / ConditioningControlPanel.SuperCore.DeckLooks.GiltFps) return false;
            _giltSince = 0;
            return true;
        }

        private static void StopDeckTick() { _deckTimer?.Stop(); _deckTimer = null; }

        /// <summary>One frame for every card on real elapsed time (WPF FlashLayer tick :410); stops itself
        /// when no card is left. A card that asked to be raised goes on top, list and screen.</summary>
        internal static void DeckTick()
        {
            var now = Clock.GetTimestamp();
            var dt = Clock.GetElapsedTime(_lastDeckTick, now).TotalSeconds;
            _lastDeckTick = now;
            var level = FlashOverlayWindow.DeckLevel;
            var gilt = StepGilt(dt, level);
            var any = false;
            List<FlashOverlayWindow>? raise = null;
            for (var i = 0; i < Active.Count; i++)   // by index: a card that takes a new shape rewrites its own rect
            {
                var w = Active[i].Window;
                if (w.DeckInputPx is { } input) { any = true; if (!w.Staged) DeckInput(w, input); }   // still a card's size after the switch goes off
                if (w.Deck != null && w.StepDeck(dt, level, gilt)) (raise ??= new()).Add(w);
            }
            foreach (var w in Exiting)
                if (w.Deck != null) { any = true; w.StepDeck(dt, level, gilt); }
            if (raise != null) foreach (var w in raise) RaiseDeck(w);
            // WPF UpdateDeckHover runs every tick: a raise or a new flash moves no still pointer, so no crossing event.
            foreach (var (w, _) in Active) if (w.Deck != null && w.HitTarget.IsPointerOver) DeckHover(w, true);
            if (!any) StopDeckTick();
        }

        private static int IndexOfActive(FlashOverlayWindow w) { for (var i = 0; i < Active.Count; i++) if (Active[i].Window == w) return i; return -1; }

        /// <summary>WPF RaiseDeckWindow (:2938) + FlashLayer.BringToFront: in the air, it is the top card.</summary>
        private static void RaiseDeck(FlashOverlayWindow w)
        {
            var i = IndexOfActive(w);
            if (i < 0) return;
            var entry = Active[i];
            Active.RemoveAt(i);
            Active.Add(entry);
            w.BringToFront();   // staged: last of the flash layer; classic: the window
        }

        /// <summary>WPF FlashLayer.UpdateDeckHover (:839): only a buried card peeks, away from the middle
        /// of the cluster it sits in. Later in <see cref="Active"/> is higher, as WPF's draw order.</summary>
        private static void DeckHover(FlashOverlayWindow w, bool over)
        {
            if (w.Deck is not { } deck) return;
            var at = IndexOfActive(w);
            if (!over || at < 0) { deck.Hover = false; return; }
            var r = Active[at].Rect;
            double sx = 0, sy = 0;
            var n = 0;
            var buried = false;
            for (var j = 0; j < Active.Count; j++)
            {
                var o = Active[j];
                if (o.Window.Exit != null || o.Window.DeckShatter != null || o.Window.Shatter != null) continue;
                if (j != at && !o.Rect.Intersects(r)) continue;
                if (j > at) buried = true;
                sx += o.Rect.X + o.Rect.Width / 2.0;
                sy += o.Rect.Y + o.Rect.Height / 2.0;
                n++;
            }
            deck.Hover = buried && n > 1;
            if (deck.Hover)
                (w.DeckPeekDx, w.DeckPeekDy) = FlickerDeck.PeekDirection(r.X + r.Width / 2.0, r.Y + r.Height / 2.0, sx / n, sy / n);
        }

        /// <summary>WPF DeckPress (:2829): a left click on a card flips it, breaks it, or does nothing while it is busy.
        /// <paramref name="knocked"/>: the press came from a break ring or the bouncing word, not the player.</summary>
        internal static void DeckPress(FlashOverlayWindow w, bool knocked = false)
        {
            if (w.Deck is not { } deck) { Pop(w, fromKnock: knocked); return; }
            if (w.IsFadingOut || w.Exit != null || w.DeckShatter != null) return;
            switch (FlickerDeck.Press(deck, FlashOverlayWindow.DeckLevel))
            {
                case FlickerPress.Shatter:
                    w.DeckBreak = true;
                    Pop(w, fromKnock: knocked);
                    break;
                case FlickerPress.Flip:
                    // WPF :2853: keep the card alive through its lift and the longest edge-on wait.
                    w.BoostLifetime((int)((FlickerDeck.LiftSpanSec + FlickerDeck.MaxHoldSec) * 1000) + 250);
                    // WPF :2854: words behind the card worn, every other flip turns to the spiral back, no picture to fetch.
                    if (!w.PrepareDeckBack()) _ = FetchDeckPicture(w, deck);
                    break;
            }
        }

        /// <summary>WPF LoadDeckPictureAsync (:2959): the picture the card got ready while it rested, else a
        /// fresh draw; the frames wait on the card until its flip reaches the edge. No picture: the flip opens
        /// on the old face at once. One that lands after the flip gave up is kept for the next click.</summary>
        private static async Task FetchDeckPicture(FlashOverlayWindow w, FlickerDeckState deck)
        {
            (Bitmap Picture, string Path)? next = null;
            try { next = await TakeDeckReady(w) ?? await DeckPicture(w, false); }
            catch (Exception ex) { Log.Debug("Flicker Deck picture failed: {E}", ex.Message); }
            if (next is not { } got)
            {
                if (ReferenceEquals(w.Deck, deck)) deck.NoPicture = true;
                return;
            }
            // WPF ApplyDeckSwap (FlashService.cs:3007-3026): an animated face plays at the GIF speed slider, and a
            // moving online face brings its clip, which plays on the card once the flip lands.
            GifFrames.TryGetValue(got.Picture, out var gif);
            ClipPaths.TryGetValue(got.Picture, out var clip);
            if (w.OfferDeckPicture(deck, got.Picture, got.Path, gif?.Frames,
                    gif is null ? default : GifFrameDelay(gif.Delay, CoreSettings.Current.FlashGifSpeedMultiplier, gentle: false), clip?.Path))
                GifFrames.Remove(got.Picture);
            else if (ReferenceEquals(w.Deck, deck) && !w.IsClosed && !w.IsFadingOut && !w.HasDeckReady && !w.DeckPrefetching)
                StashDeck(w, got);   // too late for this flip: kept for the next one
            else Drop(got.Picture);
        }

        /// <summary>WPF PrefetchDeckPictureAsync (:2900): get the card's NEXT picture ready while it rests, one
        /// at a time per card. UI thread in, UI thread out.</summary>
        internal static async Task PrefetchDeck(FlashOverlayWindow w, bool localOnly)
        {
            if (w.DeckPrefetching || w.HasDeckReady || w.Deck is not { } deck) return;
            if (deck.Flips + 1 >= deck.BreakAt) return;   // the next press shatters, it cannot use another picture
            w.DeckPrefetching = true;
            try
            {
                // Animations and clips wait by path. Reading all their frames here only to drop
                // them ties up the same decode permits needed by a flip already in flight.
                var load = DeckPicture;
                (Bitmap? Picture, string Path)? result;
                if (load == LoadDeckPicture) result = await PickDeckFace(w, localOnly, prefetch: true);
                else result = await load(w, localOnly);
                if (result is not { } got) return;
                if (ReferenceEquals(w.Deck, deck) && !w.IsClosed && !w.IsFadingOut && !w.HasDeckReady)
                {
                    if (got.Picture != null) StashDeck(w, (got.Picture, got.Path));
                    else w.StashDeckReady(null, got.Path, SourceIdentity(got.Path));
                }
                else if (got.Picture != null) Drop(got.Picture);
            }
            catch (Exception ex) { Log.Debug("Flicker Deck prefetch failed: {E}", ex.Message); }
            finally { w.DeckPrefetching = false; }
        }

        /// <summary>WPF StashDeckPicture (:2921): a still is kept decoded, an animated face by its path only,
        /// so up to 30 MB of frames never wait in memory (<see cref="ConditioningControlPanel.Services.DeckPrefetch.KeepDecoded"/>).</summary>
        private static void StashDeck(FlashOverlayWindow w, (Bitmap Picture, string Path) got)
        {
            GifFrames.TryGetValue(got.Picture, out var gif);
            var key = SourceIdentity(got.Path);
            // WPF :2925: a face with a clip is kept by its path, so the flip reads its files again as they are then.
            if (ConditioningControlPanel.Services.DeckPrefetch.KeepDecoded(gif?.Frames.Count ?? 1, hasClip: ClipPaths.TryGetValue(got.Picture, out _)))
                w.StashDeckReady(got.Picture, got.Path, key);
            else
            {
                Drop(got.Picture);
                w.StashDeckReady(null, got.Path, key);
            }
        }

        /// <summary>WPF TakeDeckReadyAsync (:2939): the waiting picture, decoded, or decoded again from its path.</summary>
        private static async Task<(Bitmap Picture, string Path)?> TakeDeckReady(FlashOverlayWindow w)
        {
            var (still, path) = w.TakeDeckReady();
            if (path == null) return null;
            if (still != null) return (still, path);
            if (path.Contains("://", StringComparison.Ordinal))
            {
                // An online face waits by its URL (WPF LoadImageAsync + CurrentRemoteClipPath, FlashService.cs:1218-1220):
                // its poster and clip as they stand now, nothing once remote media is off or the files are swept.
                if (RemoteFlashSource.TryReuse(path) is not { } item) return null;
                if (await DeckDecode(item.PosterPath, w.DeckRect) is not { } poster) return null;
                if (item.ClipPath.Length > 0) TagClip(poster, item.ClipPath);
                return (poster, path);
            }
            return await DeckDecode(path, w.DeckRect) is { } decoded ? (decoded, path) : null;
        }

        /// <summary>WPF SourceIdentityLocked: a pack decrypt is a fresh temp file on every draw, so a pack
        /// picture is known by its source key; anything else by its whole path (or url).</summary>
        internal static string SourceIdentity(string? path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (path.Contains("://", StringComparison.Ordinal)) return path;
            try { return ConditioningControlPanel.Services.ContentPackStore.Current is { } store && store.TryGetSourceKey(path, out var key) ? key : path; }
            catch (Exception) { return path; }
        }

        /// <summary>WPF PickDeckPictureAsync (:2865): up to four draws from the flash pool (a remote one only
        /// after the first flip, under the flash consent rule), preferring a picture not up on any card nor
        /// waiting on one, then anything but the card's own face, decoded off the UI thread.</summary>
        internal static async Task<(Bitmap Picture, string Path)?> LoadDeckPicture(FlashOverlayWindow w, bool localOnly)
        {
            var got = await PickDeckFace(w, localOnly, prefetch: false).ConfigureAwait(false);
            return got is { Picture: { } face } pick ? (face, pick.Path) : null;
        }

        private static Task<(Bitmap? Picture, string Path)?> PickDeckFace(FlashOverlayWindow w, bool localOnly, bool prefetch)
        {
            var up = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (card, _) in Active)
            {
                up.Add(SourceIdentity(card.SourcePath));
                if (card.DeckReadyKey != null) up.Add(card.DeckReadyKey);
            }
            var own = SourceIdentity(w.SourcePath);
            up.Add(own);   // AttachDeck starts prefetch before the new card joins Active
            var rect = w.DeckRect;
            var s = CoreSettings.Current;
            var decodeMax = ComputeDecodeMaxDim(s);
            var genToken = CurrentGenerationToken();
            return Task.Run<(Bitmap? Picture, string Path)?>(() =>
            {
                if (genToken.IsCancellationRequested) return null;
                var files = FlashFiles(s);
                // Drawing can consume a remote item or decrypt a pack file. Stop at the first
                // usable fresh face, saving already visible alternatives for a second pass.
                List<(string File, string Source, string? Clip)>? fallback = null;
                for (var i = 0; i < 4; i++)
                {
                    if (genToken.IsCancellationRequested) return null;
                    var remote = !localOnly && FlashSourceRules.ShouldDrawRemote(s, HasLocalImages(files.Count), Rng)
                        ? RemoteFlashSource.TryTake(Rng) : null;
                    (string File, string Source, string? Clip) pick;
                    if (remote is { PosterPath: { Length: > 0 } poster, Url: { Length: > 0 } url } item)
                        pick = (poster, url, item.ClipPath);
                    else if (NextFlashPath(files) is { } p) pick = (p, p, null);
                    else break;
                    var key = SourceIdentity(pick.Source);
                    if (!up.Contains(key))
                    {
                        if (TryPick(pick) is { } fresh) return fresh;
                    }
                    else if (!string.Equals(key, own, StringComparison.OrdinalIgnoreCase)) (fallback ??= new()).Add(pick);
                }
                if (fallback != null)
                    foreach (var pick in fallback)
                        if (TryPick(pick) is { } other) return other;
                return null;

                (Bitmap? Picture, string Path)? TryPick((string File, string Source, string? Clip) pick)
                {
                    if (genToken.IsCancellationRequested) return null;
                    try
                    {
                        if (DeckHeader(pick.File) is not { } header || genToken.IsCancellationRequested) return null;
                        if (prefetch && (header.Animated || pick.Clip is { Length: > 0 })) return (null, pick.Source);
                        var face = DecodeDeckPixels(pick.File, rect, decodeMax, genToken, header);
                        if (pick.Clip is { Length: > 0 } clip) TagClip(face, clip);
                        return (face, pick.Source);
                    }
                    catch (OperationCanceledException) when (genToken.IsCancellationRequested) { return null; }
                    catch (Exception ex) { Log.Debug("Flicker Deck: could not decode {Path}: {E}", pick.File, ex.Message); return null; }
                }
            });
        }

        // Close the probe before waiting for a decode permit or reopening the file.
        private static (SkiaSharp.SKImageInfo Info, bool Animated)? DeckHeader(string file)
        {
            using var codec = SkiaSharp.SKCodec.Create(file);
            if (codec == null) return null;
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0) return null;
            return (info, codec.FrameCount > 1 && FlashFrames.IsSourceWithinGuard(info.Width, info.Height));
        }

        private static Bitmap? DecodeDeckFace(string file, PixelRect rect, int decodeMax, CancellationToken cancellationToken) =>
            DeckHeader(file) is { } header ? DecodeDeckPixels(file, rect, decodeMax, cancellationToken, header) : null;

        private static Bitmap DecodeDeckPixels(string file, PixelRect rect, int decodeMax, CancellationToken cancellationToken,
            (SkiaSharp.SKImageInfo Info, bool Animated) header)
        {
            if (header.Animated && DecodeAnimated(file, rect, decodeMax, cancellationToken) is { } first)
                return first;
            return DecodeStill(file, header.Info.Width, header.Info.Height, rect, decodeMax, cancellationToken);
        }

        /// <summary>WPF OnSuperChanged (:2948): the switch went off, every card is a plain flash again.</summary>
        private static void HookDeckSwitch()
        {
            if (_deckSwitchHooked) return;
            _deckSwitchHooked = true;
            SuperAccess.Changed += effect =>
            {
                if (effect != SuperEffect.FlickerDeck) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (DeckOn()) return;
                    foreach (var (w, _) in Active) w.ClearDeck();
                });
            };
        }
    }
}
