using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SkiaSharp;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.UI;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The head half of WPF <c>BubbleService</c>'s ambient field (Services/BubbleService.cs):
    /// Core <see cref="AmbientBubbleField"/> moves and scores, this draws. WPF's default render is
    /// the shared host (one click-through surface, pops from a hook); here that is one override-
    /// redirect window per targeted screen whose X11 input region is exactly the live bubbles'
    /// hit discs, so the desktop stays clickable everywhere else. With the unified host on, the
    /// drawing moves to the shared stage (WPF BubbleService.cs:2353, :3544) and this window keeps
    /// only the input region (WPF :3033 hook-pop contract). Reached through
    /// <see cref="CoreBubbles"/>, which App seeds.
    ///
    /// <para>Hot path is allocation-free: one cached frame delegate, one Render pass over the
    /// field with struct transforms, a reused rect buffer for the input region.</para>
    ///
    /// <para>Chaos runs share the field: ChaosRunHost spawns treat bubbles here (BeginChaos/
    /// SpawnChaos/EndChaos) and gets their pops; they draw tinted and pay no ambient XP.</para>
    ///
    /// <para>Natasha's red bubble is BubbleOverlay.Natasha.cs. The milestone popup is App.ShowBubbleMilestonePopup (WPF AchievementService.cs:468). The lucky gold glow is wired (LuckyGlow).
    /// Gaze pops, pop sparkles, pop haptics, mod pop audio and achievement credit are wired.
    /// See the feat-bubble-pop ledger row for the current parity evidence.</para>
    /// </summary>
    internal static partial class BubbleOverlay
    {
        internal static readonly AmbientBubbleField Field = new()
        {
            LuckyProc = multiplier => FlashOverlay.LuckyProc(App.Mods?.GetLuckyBubbleLabel()
                ?? ConditioningControlPanel.Localization.Loc.Get("skill_lucky_bubble"), multiplier),
            AmbientMissed = _ => { try { Missed?.Invoke(); } catch (Exception ex) { Log.Debug("bubble missed handler: {E}", ex.Message); } },
            // WPF Bubble.Dissolve (BubbleService.cs:5042-5050): an ambient trigger bubble nobody popped floats "FADED".
            AmbientTreatExpired = b => AmbientLabel(b, ConditioningControlPanel.Localization.Loc.Get("chaos_expiry_label"), Color.FromRgb(0xB8, 0xB8, 0xD0)),
        };

        /// <summary>WPF Bubble.ShowChaosLabel (BubbleService.cs:5089-5099) for an ambient trigger bubble: the word at its
        /// centre through the chaos pop text, which the ChaosAnnouncerEnabled switch gates.</summary>
        private static void AmbientLabel(AmbientBubble b, string word, Color color)
        {
            if (b.Spec == null || string.IsNullOrEmpty(word)) return;
            try { ChaosRunHost.PopText?.Invoke(b.X + b.Size / 2, b.Y + b.Size / 2, word, color); }
            catch (Exception ex) { Log.Debug("bubble label: {E}", ex.Message); }
        }
        internal static readonly AmbientPayloadRunner Payloads = new();
        private static readonly BubbleAvatarEgg DefaultEgg = new(
            () => BubbleAvatarEgg.Gates(CoreSettings.Current.BubbleAvatarEggEnabled, CoreSettings.Current.BubbleTriggersEnabled,
                _chaosPopped != null, CoreEngine.Video?.IsPlaying == true),
            () => Views.AvatarTube.AvatarTubeWindow.Live is { CanPerformBubbleEgg: true } avatar
                ? new BubbleAvatarEgg.Avatar(avatar.GlideToBubbleAsync, avatar.ReturnFromBubbleAsync,
                    (text, audio) => avatar.GigglePriority(text, playSound: audio != null, aiGenerated: false,
                        phraseAudioPath: audio, barkVoice: audio != null, mood: "playful")) : null,
            Field.Bubbles, Field.Random, () => DateTime.UtcNow,
            id => BarkHead.Engine?.PickVoiceLine(id), BubbleAvatarEgg.ClipDuration,
            (b, volume) => Pop(b, volume));
        internal static BubbleAvatarEgg? EggOverride;
        private static BubbleAvatarEgg Egg => EggOverride ?? DefaultEgg;
        private static readonly List<BubbleOverlayWindow> Windows = new();
        private static readonly List<Screen> Targets = new();
        private static TopLevel? _frameHost;
        private static bool _hostedOnDemand;
        private static Action<TimeSpan>? _hostedFrameCallback;
        private static DispatcherTimer? _spawnTimer;
        internal static Func<SuperEffect, bool> FrothEffectOn = SuperAccess.IsOn;
        private static bool _frothHooked, _frothStar;
        private static long _frothAsked;
        private static double FrothFresh => BubbleSizing.Scale((BubbleSizing.BaseMinDip + BubbleSizing.BaseMaxDip) / 2,
            CoreSettings.Current.BubblesSize, (CoreMods.ActiveModTokenProvider?.Invoke() as ModManifest)?.BubbleScale) * FrothRules.GlassOfSprite;
        // WPF BubbleService.Froth.cs:44: the star, the latched ambient host (_ambientHost), no chaos run, the compositor read live.
        private static bool FrothOn => IsRunning && Field.HostLatched && _chaosPopped == null && _frothStar && CoreSettings.Current.UnifiedOverlayHost;
        private static void HookFroth()
        {
            if (_frothHooked) return;
            _frothHooked = true;
            SuperAccess.Changed += FrothChanged;
            SuperStageHost.Stage.Blasted += FrothBlasted;
            SuperStageHost.Stage.Swept += FrothSwept;
        }
        /// <summary>WPF OnStageSwept: the bouncing word pops the Froth bubbles under it (only with "Moving effects pop" on).</summary>
        private static void FrothSwept(double left, double top, double right, double bottom)
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => FrothSwept(left, top, right, bottom)); return; }
            if (FrothOn) Field.FrothSweep(ScaleFor, left, top, right, bottom, Pop);
        }
        // One step's read of the cursor and the push option, so the per-bubble force allocates nothing.
        private static (double X, double Y)? _frothCursor;
        private static double _frothPush, _frothFreshNow;
        /// <summary>WPF StepFroth :149-162: the pool's pull (and eye) and the cursor's push. Every stage read
        /// holds <see cref="SteamOverlay.Gate"/>; the pop of an eaten bubble happens outside it.</summary>
        private static readonly Func<AmbientBubble, FrothPush> FrothForceOf = b =>
        {
            lock (SteamOverlay.Gate)
                return AmbientBubbleField.FrothForce(SuperStageHost.Stage, b, ScaleFor(b), _frothCursor, _frothFreshNow, _frothPush);
        };
        private static void StepFrothNow(double dt)
        {
            var s = CoreSettings.Current;
            bool on = FrothOn;
            if (on)
            {
                _frothFreshNow = FrothFresh;
                _frothPush = FrothOptions.PushFactor(s.FrothCursorPush);
                (int X, int Y)? cur = null;
                try { cur = SuperStageHost.CursorProvider(); } catch (Exception ex) { Log.Debug("Froth cursor: {E}", ex.Message); }
                _frothCursor = cur is { } c ? (c.X, c.Y) : null;
            }
            Field.StepFroth(on, dt, on ? _frothFreshNow : FrothFresh, s.FrothMaxSize, Pop, on ? FrothForceOf : null);
        }
        private static void FrothChanged(SuperEffect effect)
        {
            if (effect != SuperEffect.InnerBloom) return;
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => FrothChanged(effect)); return; }
            RefreshFroth();
            SyncAll();
        }
        private static void RefreshFroth()
        {
            _frothAsked = Environment.TickCount64;
            _frothStar = FrothEffectOn(SuperEffect.InnerBloom);
            Field.StepFroth(FrothOn, 0, FrothFresh, CoreSettings.Current.FrothMaxSize, Pop);
        }
        private static void FrothBlasted(Blast blast)
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => FrothBlasted(blast)); return; }
            if (!FrothOn || blast.ReachPx <= 0) return;
            for (int i = 0; i < Windows.Count; i++)
            {
                double scale = Windows[i].Scaling;
                Field.FrothBlast(i, blast.X / scale, blast.Y / scale, blast.ReachPx / scale, FrothFresh);
            }
        }

        private static bool _running, _oneShotWindows;
        internal static bool SkipPlatformChecksForTests;
        internal static Func<BubbleOverlayWindow, PixelRect[], int, PixelRect, bool, bool>? ConfigureWindowForTests;
        internal static bool ConfigureWindow(BubbleOverlayWindow w, int rectCount) =>
            ConfigureWindowForTests?.Invoke(w, w.Rects, rectCount, w.Bounds, w.Topmost)
            ?? (SkipPlatformChecksForTests || (X11Overlay.SetInputRects(w, w.Rects, rectCount) && X11Overlay.SetOverrideRedirect(w, w.Bounds, topmost: w.Topmost)));
        private static TimeSpan? _lastStep;
        /// <summary>The last composed frame while a chaos run drives the field (WPF OnChaosRendering's _lastRenderTs).</summary>
        private static TimeSpan? _lastChaosFrame;
        private static bool _pending;   // a frame is requested; the loop idles while the field is empty
        internal static Bitmap? Image;
        internal static Bitmap? TeaseImage;
        internal static Bitmap? BrainDrainImage;   // WPF the bundled molten-spiral bubble (braindrain_melt.png)
        internal static readonly Dictionary<AmbientBubble, (List<Bitmap> Frames, double Delay, long Start, bool Animated)> TeaseFaces = new();
        internal sealed class RemoteFaceClip
        {
            public FlashClipPlayer? Player;
            public Bitmap? LiveFrame;
        }
        internal static readonly Dictionary<AmbientBubble, RemoteFaceClip> TeaseClips = new();
        private static int _teaseAnimated;
        internal static int TeaseAnimatedCount => _teaseAnimated;

        // WPF BubbleService.cs:5397: a random local face from the effective assets pool.
        internal static string? PickTeaseFace(string root, Random random)
        {
            try
            {
                var dir = Path.Combine(root, "teasebubble");
                if (!Directory.Exists(dir)) return null;
                var files = Directory.GetFiles(dir).Where(f => new[] { ".gif", ".png", ".jpg", ".jpeg", ".webp", ".bmp" }
                    .Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToArray();
                return files.Length == 0 ? null : files[random.Next(files.Length)];
            }
            catch (Exception ex) { Log.Debug("Tease face pool: {E}", ex.Message); return null; }
        }

        internal static (List<Bitmap> Frames, double Delay, bool Animated) DecodeTeaseFace(string path, int width, bool allowAnimation, bool teaseCap = true)
        {
            try
            {
                using var codec = SKCodec.Create(path);
                if (codec == null) return (new(), 0, false);
                // WPF AnimatedWebp.cs:173 decode limit (16 Mpx canvas) and the 48-frame AttachAnimation default.
                if (allowAnimation && codec.FrameCount > 1 && (long)codec.Info.Width * codec.Info.Height <= 4096L * 4096L
                    // WPF BubbleService.cs:5481-5484: only a Tease has the file-size cap; a flash face is bounded by decoded memory.
                    && (!teaseCap || new FileInfo(path).Length <= Services.Chaos.ChaosTuning.TEASE_ANIMATED_MAX_BYTES))
                {
                    var (frames, delay) = SpiralOverlay.Decode(path, width, 48, maxDecodedFrames: FlashFrames.DecodeCeiling, averageFrameDelay: true);
                    if (frames.Count > 0) return (frames, Math.Clamp(delay.TotalMilliseconds, 20, 2000), true);
                }
                using var stream = File.OpenRead(path);
                int w = codec.Info.Width, h = codec.Info.Height, target = Math.Max(1, width);
                if ((long)Math.Min(w, h) * target < Math.Max(w, h))
                {
                    using var thin = h > w ? Bitmap.DecodeToWidth(stream, 1) : Bitmap.DecodeToHeight(stream, 1);
                    var size = h > w ? new PixelSize(1, target) : new PixelSize(target, 1);
                    return (new() { Helpers.UprightBitmap.From(thin.CreateScaledBitmap(size), codec.EncodedOrigin) }, 0, false);
                }
                var still = h > w ? Bitmap.DecodeToHeight(stream, target) : Bitmap.DecodeToWidth(stream, target);
                return (new() { Helpers.UprightBitmap.From(still, codec.EncodedOrigin) }, 0, false);
            }
            catch (Exception ex) { Log.Debug("Tease face decode: {E}", ex.Message); return (new(), 0, false); }
        }

        private static int _teaseGeneration;

        /// <param name="picture">A Flash Images bubble's picture; null picks a tease face.</param>
        private static async void LoadTeaseFace(AmbientBubble bubble, string? picture = null)
        {
            // A remote pick is "\0poster[\0clip]" (ChaosGifCascadeOverlay.PickFiles); the face is the cached poster.
            var generation = _teaseGeneration;
            var parts = picture?.StartsWith('\0') == true ? picture.Split('\0') : null;
            if (parts is { Length: < 2 }) return;
            var path = parts == null ? picture : parts[1];
            string? clipPath = parts is { Length: > 2 } && parts[2].Length > 0 ? parts[2] : null;
            if (path == null)
            {
                var root = CorePaths.EffectiveAssets;
                var seed = Field.Random.Next();
                path = await Task.Run(() => PickTeaseFace(root, new Random(seed)));
                if (path == null || generation != _teaseGeneration || !Field.Bubbles.Contains(bubble) || bubble.Popping) return;
            }
            bool wantsClip = clipPath != null && CanAnimateRemote;
            bool wantsDecodeAnim = clipPath == null && (path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));
            bool slot = (wantsClip || wantsDecodeAnim)
                && _teaseAnimated < MaxAnimatedTease(global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier);
            if (slot) _teaseAnimated++;
            int facePx = Math.Clamp((int)(bubble.Size * .86), 64, 512);
            var (frames, delay, animated) = await Task.Run(() => DecodeTeaseFace(path, facePx, slot && wantsDecodeAnim, teaseCap: picture == null));
            bool clipSlot = slot && wantsClip;
            if (slot && !wantsClip && !animated) _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
            if (generation != _teaseGeneration || !Field.Bubbles.Contains(bubble) || bubble.Popping || (parts != null && !RemoteAllowed))
            {
                foreach (var frame in frames) frame.Dispose();
                if (animated || clipSlot) _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
                return;
            }
            // WPF BubbleService.cs:5489: "via Scrolller" while a remote face is up; no credit, no face (as ChaosGifCascadeOverlay does).
            if (frames.Count > 0 && (parts != null || Services.Fyp.Online.ScrolllerCreditRules.IsScrolllerMedia(path))
                && !global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.Hold(bubble, bubble.Screen >= 0 && bubble.Screen < Targets.Count ? Targets[bubble.Screen].Bounds : default))
            {
                foreach (var frame in frames) frame.Dispose();
                if (animated || clipSlot) _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
                frames.Clear();
                clipSlot = false;
            }
            if (frames.Count > 0)
            {
                DisposeBubbleClip(bubble);
                if (TeaseFaces.Remove(bubble, out var previous))
                {
                    foreach (var frame in previous.Frames) frame.Dispose();
                    if (previous.Animated) _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
                }
                TeaseFaces[bubble] = (frames, delay, Environment.TickCount64, animated);
                // WPF BubbleService.cs:5418: only a face the user can see is delivered.
                if (picture != null && bubble.Spec?.Payload is FlashPayload flash) flash.ImagePath = picture;
                // WPF BubbleService.cs:5554-5561: poster first, then stream the remote clip in the shared budget.
                if (clipSlot) StartBubbleClip(bubble, clipPath!, facePx);
            }
            else if (clipSlot)
            {
                _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
            }
            RequestFrame();
        }

        private static bool RemoteAllowed => Services.Fyp.Online.ScrolllerPolicy.Enabled &&
            Services.Flash.FlashSourceRules.RemoteEnabled(CoreSettings.Current);
        internal static bool CanAnimateRemote => RemoteAllowed && !RenderProof.Rendering &&
            CoreSettings.Current.MotionLevel != MotionLevel.Off && !Services.Safety.GentleVisuals.On;

        private static void StartBubbleClip(AmbientBubble bubble, string clipPath, int facePx)
        {
            if (!CanAnimateRemote
                || !Field.Bubbles.Contains(bubble) || bubble.Popping)
            {
                _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
                return;
            }
            var clip = new RemoteFaceClip();
            TeaseClips[bubble] = clip;
            void OnFrame(Bitmap frame)
            {
                if (!Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(() => OnFrame(frame), DispatcherPriority.Render);
                    return;
                }
                if (!TeaseClips.TryGetValue(bubble, out var live) || !ReferenceEquals(live, clip)) return;
                if (!Field.Bubbles.Contains(bubble) || bubble.Popping)
                {
                    DisposeBubbleClip(bubble);
                    return;
                }
                if (!CanAnimateRemote)
                {
                    DisposeBubbleClip(bubble);
                    RequestFrame();
                    return;
                }
                clip.LiveFrame = frame;
                RequestFrame();
            }
            void OnEvicted()
            {
                if (Dispatcher.UIThread.CheckAccess()) ReleaseEvictedClip(bubble, clip);
                else Dispatcher.UIThread.Post(() => ReleaseEvictedClip(bubble, clip));
            }
            var player = FlashClipPlayer.TryStart(clipPath, facePx, 1, OnFrame, OnEvicted, out _, flash: false);
            if (player == null)
            {
                if (TeaseClips.TryGetValue(bubble, out var live) && ReferenceEquals(live, clip))
                {
                    TeaseClips.Remove(bubble);
                    clip.LiveFrame = null;
                    _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
                }
                return;
            }
            if (!TeaseClips.TryGetValue(bubble, out var current) || !ReferenceEquals(current, clip))
            {
                player.Dispose();
                return;
            }
            clip.Player = player;
        }

        private static void ReleaseEvictedClip(AmbientBubble bubble, RemoteFaceClip clip)
        {
            if (!TeaseClips.TryGetValue(bubble, out var live) || !ReferenceEquals(live, clip)) return;
            TeaseClips.Remove(bubble);
            clip.LiveFrame = null;
            clip.Player = null;
            _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
            RequestFrame();
        }

        internal static void DisposeBubbleClip(AmbientBubble bubble)
        {
            if (!TeaseClips.Remove(bubble, out var clip)) return;
            clip.LiveFrame = null;
            var player = clip.Player;
            clip.Player = null;
            _teaseAnimated = Math.Max(0, _teaseAnimated - 1);
            player?.Dispose();
        }

        // WPF BubbleService.cs:5183, :5411-5421: a Flash Images bubble wears a picture from the flash pool
        // (picked off the UI thread: a pack pick decrypts).
        internal static async void LoadFlashFace(AmbientBubble bubble)
        {
            try
            {
                var s = CoreSettings.Current;
                int generation = _teaseGeneration;
                // The first trigger can precede both the first flash and the first completed
                // download. Return as soon as one item is ready, without waiting for the batch.
                if (RemoteAllowed)
                {
                    Services.Flash.RemoteFlashSource.EnsurePrefetch();
                    var batch = Services.Flash.RemoteFlashSource.Prefetching;
                    for (int i = 0; i < 20 && !batch.IsCompleted && Services.Flash.RemoteFlashSource.ReadyCount == 0; i++)
                    {
                        await Task.WhenAny(batch, Task.Delay(100));
                        if (generation != _teaseGeneration || bubble.Popping || !Field.Bubbles.Contains(bubble)) return;
                    }
                }
                var path = await Task.Run(() => PickFlashFace(s));
                if (generation != _teaseGeneration || (path?.StartsWith('\0') == true && !RemoteAllowed)) return;
                if (path == null || !Field.Bubbles.Contains(bubble) || bubble.Popping) return;
                bubble.FlashFacePath = path;   // WPF PrepareFlashFace: _flashFacePath is the pick, face or no face
                LoadTeaseFace(bubble, path);
            }
            catch (Exception ex) { Log.Debug("Flash bubble face pick failed: {E}", ex.Message); }   // WPF PrepareFlashFace catches and logs
        }

        /// <summary>The cascade's flash pool pick, one picture. A remote pick becomes "\0poster\0clip\0url"
        /// (clip may be empty): the delivered picture is recorded by its item URL (WPF FlashService.cs:1226-1236).</summary>
        internal static Func<AppSettings, string?> PickFlashFace = s =>
        {
            string? url = null;
            var pick = ChaosGifCascadeOverlay.PickFiles(1, s, () =>
            {
                var item = Services.Flash.RemoteFlashSource.TryTake(FlashOverlay.Rng);
                url = item?.Url;
                return item;
            }).FirstOrDefault();
            if (pick?.StartsWith('\0') != true || url == null) return pick;
            var parts = pick.Split('\0');
            return "\0" + parts[1] + "\0" + (parts.Length > 2 ? parts[2] : "") + "\0" + url;
        };

        /// <summary>WPF BubbleFace.Diameter: the picture sits inside the sprite's glass rim.</summary>
        internal static double FaceScale(AmbientBubble b) => b.Spec?.IsTease == true ? .86 : .60;

        /// <summary>WPF BubbleService.cs:5424-5430: a bubble showing its picture hands the flash its
        /// centre and face diameter in physical px.</summary>
        internal static void PrepareFlashDelivery(AmbientBubble b)
        {
            if (!RemoteAllowed) RevokeRemote(b);
            if (b.Spec?.Payload is not FlashPayload flash || flash.ImagePath == null || !TeaseFaces.ContainsKey(b)) return;
            var c = CenterPx(b);
            flash.OriginPx = (c.X, c.Y);
            flash.FaceDiameterPx = b.Size * FaceScale(b) * ScaleFor(b) * b.FrothShown;
        }

        // WPF PerformanceProfile.cs:69 MaxAnimatedTeaseBubbles.
        internal static int MaxAnimatedTease(PerformanceTier tier) =>
            tier switch { PerformanceTier.Performance => Services.Chaos.ChaosTuning.TEASE_MAX_ANIMATED, PerformanceTier.Balanced => 6, _ => 10 };

        // WPF BubbleService.cs:5300-5340, :1935-1944: every chaos bubble wears its verb pill until that verb is learned or the
        // bubble dies; learning a verb strips the pill from every bubble at once. Returns the pill's text (WPF's English
        // literal in every language), or null.
        internal static string? HintText(AmbientBubble b)
        {
            if (b.Spec == null || b.Popping || b.HintSuppressed) return null;
            var learned = Services.Chaos.ChaosVerbHints.KeyFor(b.Spec);
            if (learned == null || Services.Chaos.ChaosVerbHints.IsLearned(learned)) return null;
            var text = Services.Chaos.ChaosVerbHints.TextFor(b.Spec);
            return text.Length == 0 ? null : text;
        }

        internal static bool ShowsTeaseHint(AmbientBubble b) => b.Spec?.IsTease == true && HintText(b) != null;

        /// <summary>Super Froth: the stills a merged bubble took in (WPF BubbleItem.FrothPictures), and the
        /// carriers holding "via Scrolller" for a remote picture inside (WPF Bubble._frothCredit).</summary>
        internal static readonly Dictionary<AmbientBubble, List<Bitmap>> FrothFaces = new();
        private static readonly HashSet<AmbientBubble> FrothCredit = new();

        // WPF BubbleService.Froth.cs:405-437: a merge takes the part's face in as a still, then what the part
        // carried, up to FrothRules.MaxPictures; "via Scrolller" moves to the carrier with a Scrolller picture.
        private static void AdoptFrothFaces()
        {
            foreach (var carrier in Field.Bubbles)
            {
                if (carrier.FrothParts is not { } parts) continue;
                foreach (var part in parts)
                {
                    DisposeBubbleClip(part);
                    bool hadFace = TeaseFaces.Remove(part, out var face);
                    FrothFaces.Remove(part, out var carried);
                    // WPF :432: "via Scrolller" comes in with a Scrolller pick, whether or not its face ever drew,
                    // because the pop delivers that picture (PayFrothParts).
                    var pick = part.FlashFacePath;   // WPF other._flashFacePath, nothing else (decision 2026-12-09)
                    bool credit = FrothCredit.Remove(part) | (pick != null
                        && (pick.StartsWith('\0') || Services.Fyp.Online.ScrolllerCreditRules.IsScrolllerMedia(pick)));
                    if (!hadFace && carried == null && !credit) continue;
                    var incoming = new List<Bitmap>();
                    if (hadFace)
                    {
                        incoming.Add(face.Frames[0]);
                        for (int i = 1; i < face.Frames.Count; i++) face.Frames[i].Dispose();
                        if (face.Animated) _teaseAnimated--;
                    }
                    if (carried != null) incoming.AddRange(carried);
                    // Hold for the carrier before the part lets go, so the chip never blinks; no credit, no pictures.
                    if (credit && global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.Hold(carrier,
                            carrier.Screen >= 0 && carrier.Screen < Targets.Count ? Targets[carrier.Screen].Bounds : default)) FrothCredit.Add(carrier);
                    else if (credit) { foreach (var still in incoming) still.Dispose(); incoming.Clear(); }
                    global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.Release(part);
                    if (!FrothFaces.TryGetValue(carrier, out var stills)) FrothFaces[carrier] = stills = new();
                    int room = FrothRules.MaxPictures - (TeaseFaces.ContainsKey(carrier) ? 1 : 0) - stills.Count;
                    foreach (var still in incoming) if (room-- > 0) stills.Add(still); else still.Dispose();
                    if (stills.Count == 0) FrothFaces.Remove(carrier);
                }
            }
        }

        private static void RevokeRemote(AmbientBubble b)
        {
            bool remote = b.FlashFacePath?.StartsWith('\0') == true;
            if (remote)
            {
                b.FlashFacePath = null;
                if (b.Spec?.Payload is FlashPayload flash) flash.ImagePath = null;
                DisposeBubbleClip(b);
                if (TeaseFaces.Remove(b, out var face))
                {
                    foreach (var frame in face.Frames) frame.Dispose();
                    if (face.Animated) _teaseAnimated--;
                }
            }
            // Merged froth keeps only bitmaps, so discard that mixed batch on revocation.
            if (FrothCredit.Remove(b))
            {
                remote = true;
                if (FrothFaces.Remove(b, out var batch))
                    foreach (var still in batch) still.Dispose();
            }
            if (remote) global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.Release(b);
        }

        internal static void PruneTeaseFaces()
        {
            if (!RemoteAllowed)
            {
                foreach (var b in Field.Bubbles)
                {
                    RevokeRemote(b);
                    if (b.FrothParts is { } parts)
                        foreach (var part in parts) RevokeRemote(part);
                }
            }
            AdoptFrothFaces();
            foreach (var entry in TeaseClips)
                if (!CanAnimateRemote || entry.Key.Popping || !Field.Bubbles.Contains(entry.Key) || entry.Value.Player is { IsDisposed: true })
                    DisposeBubbleClip(entry.Key);
            foreach (var entry in TeaseFaces)
                if (!Field.Bubbles.Contains(entry.Key))
                {
                    foreach (var frame in entry.Value.Frames) frame.Dispose();
                    if (entry.Value.Animated) _teaseAnimated--;
                    TeaseFaces.Remove(entry.Key);
                    global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.Release(entry.Key);   // WPF BubbleService.cs:5698
                }
            foreach (var entry in FrothFaces)
                if (!Field.Bubbles.Contains(entry.Key))
                {
                    foreach (var still in entry.Value) still.Dispose();
                    FrothFaces.Remove(entry.Key);
                }
            // WPF BubbleService.Froth.cs:431-436: the carrier's credit is released in its Destroy.
            FrothCredit.RemoveWhere(b =>
            {
                if (Field.Bubbles.Contains(b)) return false;
                global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.Release(b);
                return true;
            });
        }
        internal static int WindowCount => Windows.Count;
        internal static IReadOnlyList<BubbleOverlayWindow> OpenWindows => Windows;

        /// <summary>WPF BubbleService.LoadBubbleImage (BubbleService.cs:221, :918-936): every Start re-resolves
        /// the active mod's bubble.png, so a mod switch shows its sprite on the next start (a <c>??=</c>
        /// cache kept the first mod's art for the life of the process).</summary>
        internal static void LoadBubbleImage()
        {
            Image = Helpers.ModArt.TryLoad("bubble.png", out var modApplied);
            var modId = CoreMods.ActiveModId;
            ImageCarriesLock = ConditioningControlPanel.BubbleCore.BubbleSkinChoice.CarriesLock(modId,
                modId == ConditioningControlPanel.BubbleCore.BubbleSkinChoice.LockModId && modApplied);
            PlainImage = ImageCarriesLock ? Helpers.ModArt.TryLoadBuiltIn("bubble.png") : null;
        }

        /// <summary>WPF SpriteForNewBubble (BubbleService.cs:1299-1321): the Locked mod's own bubble picture carries a lock.</summary>
        internal static bool ImageCarriesLock;
        /// <summary>The shipped plain bubble.png, loaded only while <see cref="ImageCarriesLock"/>.</summary>
        internal static Bitmap? PlainImage;

        /// <summary>The picture a plain-glass bubble draws: the plain bubble when its worn skin would sit on the lock.</summary>
        internal static Bitmap? SpriteFor(bool skinned) => skinned && ImageCarriesLock && PlainImage != null ? PlainImage : Image;

        /// <summary>The "N/300 today" line listens to this (WPF AmbientXpBudgetChanged).</summary>
        internal static event Action? XpBudgetChanged;

        /// <summary>WPF BubbleService.OnBubblePopped (the leash bubble task counts these).</summary>
        internal static event Action? Popped;

        /// <summary>WPF BubbleService.OnBubbleMissed: a bubble exited the screen unpopped.</summary>
        internal static event Action? Missed;

        // CCP_FRAME_STATS=1: one stdout line per 10 s - step+region cost per frame with N bubbles.
        private static readonly bool Stats = Environment.GetEnvironmentVariable("CCP_FRAME_STATS") == "1";
        private static readonly Stopwatch StatClock = new();
        private static double _statMax, _statSum;
        private static int _statN, _statBubbles, _statRectMax;
        private static long _statRects;

        /// <summary>The ambient game is running (windows opened only for a Chaos run do not count).</summary>
        internal static void RaiseAll(Action<Window> raise)
        {
            foreach (var window in Windows)
            {
                if (window.StageWindow is { IsVisible: true } stage) raise(stage);   // drawing under its input window
                if (!window.HostedOnDemand && window.IsVisible) raise(window);
            }
        }

        /// <summary>WPF BubbleService.HostBubbleAt (FlashService.cs:2688, #1416): a live bubble covers this screen-px
        /// point, so a press there is the bubble's even when a clickable flash lies under it.</summary>
        internal static bool BubbleAt(PixelPoint px)
        {
            foreach (var w in Windows)
                if (w.Bounds.Contains(px) && Field.HitTest(w.Index, px.X / w.Scaling, px.Y / w.Scaling) is { Clickable: true, Popping: false })
                    return true;
            return false;
        }

        // WPF BubbleService.cs:3428-3435: flash uses the base image; sweepers try their own art first.
        internal static Bitmap? VariantImage(EffectBubbleSpec? spec)
        {
            if (spec == null) return null;
            if (spec.VariantId == "flash") return Image;
            return (spec.IsSweeper ? ChaosArt.Resolve("bubbles", "sweeper") : null)
                ?? ChaosArt.Resolve("bubbles", spec.VariantId);
        }

        internal static bool ShowVariantLabel(EffectBubbleSpec? spec, Bitmap? image) =>
            spec != null && image == null && !string.IsNullOrEmpty(spec.Label);

        public static bool IsRunning => _running && !_chaosOpenedWindows && !_oneShotWindows;

        // WPF draws ambient bubbles on the compositor host (BubbleLayer, CompositorLayers.Bubbles) but a Chaos run's on
        // their own ChaosBubbleHostOverlay, which the run lifts over a playing video (ChaosModeService.cs:760-776) while the
        // compositor host, pink tint and spiral included, stays under it (#497). So a run's bubbles keep their own
        // per-screen windows and the stage keeps the tint and the spiral. Read live at Start and at every stage acquire.
        internal static bool OnDemandStageAllowed => !ChaosRunHost.IsActive;
        internal static bool IsFrameOwner(BubbleOverlayWindow w) => Windows.Count > 0 && Windows[0] == w;

        /// <summary><paramref name="frequency"/> per minute overrides the setting (WPF Start's).</summary>
        public static void Start(Visual host, int? frequency = null) => Start(host, frequency, ambient: true);

        /// <param name="ambient">False opens the windows for a Chaos run only: no ambient spawn timer.</param>
        private static void Start(Visual host, int? frequency, bool ambient)
        {
            if (_running && ambient && (_chaosOpenedWindows || _oneShotWindows))
            {
                _oneShotWindows = false;
                _chaosOpenedWindows = false;   // the ambient game starts mid-run: it owns the windows now
                Field.HostLatched = AmbientBubbleField.HostWanted(CoreSettings.Current);   // WPF Start :226, before the first spawn
                StartSpawning(frequency);
                return;
            }
            if (_running) return;
            if (!SkipPlatformChecksForTests && !X11Overlay.IsAvailable) { Log.Warning("Bubbles: this platform cannot show click-through overlays; skipped"); return; }
            var screens = ScreenList.Enumerate(host);
            if (screens.Count == 0) return;
            var s = CoreSettings.Current;
            var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
            LoadBubbleImage();
            TeaseImage = ChaosArt.Resolve("bubbles", "tease");
            BrainDrainImage = ChaosArt.Resolve("bubbles", Services.Chaos.BrainDrainBubble.VariantId);
            _frameHost = TopLevel.GetTopLevel(host);
            _spawnHost = host;
            _hostedOnDemand = s.UnifiedOverlayHost && SharedOverlayHost.CanUseHost && OnDemandStageAllowed;
            foreach (var i in PinkFilterOverlay.ResolveScreenIndices(MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary))
            {
                if (OpenTarget(screens[i], s) < 0)
                {
                    Stop(force: true);
                    return;
                }
            }
            _running = true;
            // WPF BeginAmbientHostIfEnabled (BubbleService.cs:226, :864-870): only the ambient game's Start latches the
            // host (the 40 cap and Froth), read once here before the first spawn; a one-shot or a Chaos run keeps WPF's 3.
            Field.HostLatched = ambient && AmbientBubbleField.HostWanted(s);
            HookFroth();
            _lastStep = null;
            RefreshFroth();
            if (ambient) StartSpawning(frequency);
        }

        private static Visual? _spawnHost;

        /// <summary>Opens the overlay window for one screen; its index in <see cref="Targets"/>, or -1 when the platform
        /// refused the click-through window.</summary>
        private static int OpenTarget(Screen sc, AppSettings s)
        {
            var topmost = !ChaosRunHost.IsActive || s.ChaosPinOnTop;
            var w = new BubbleOverlayWindow(Targets.Count, sc.Bounds, sc.Scaling > 0 ? sc.Scaling : 1, topmost);
            if (!ConfigureWindow(w, 0))
            {
                Log.Warning("Bubbles: the platform refused a click-through topmost overlay window; skipped");
                w.Close();
                return -1;
            }
            if (_hostedOnDemand) w.HostedOnDemand = true;
            else
            {
                w.Show();
                w.TryHost(s.UnifiedOverlayHost && !ChaosRunHost.IsActive, sc.Bounds);   // a run's bubbles keep their own window
            }
            Windows.Add(w);
            Targets.Add(sc);
            return Targets.Count - 1;
        }

        /// <summary>WPF SpawnBubble (BubbleService.cs:1001-1004) resolves the target screens through the shared path on
        /// EVERY spawn, so a monitor-target change applies to the next bubble without a restart. The indices are into
        /// <see cref="Targets"/>; a newly targeted screen gets its window here. When the screens cannot be read (no host,
        /// an empty enumeration mid display change) the open targets stand.</summary>
        internal static IReadOnlyList<int> SpawnTargets(AppSettings s)
        {
            var all = Enumerable.Range(0, Targets.Count).ToArray();
            if (_spawnHost == null) return all;
            IReadOnlyList<Screen> screens;
            try { screens = ScreenList.Enumerate(_spawnHost); }
            catch (Exception ex) { Log.Debug("bubble screens: {E}", ex.Message); return all; }
            if (screens.Count == 0) return all;
            var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
            var picked = new List<int>();
            foreach (var i in PinkFilterOverlay.ResolveScreenIndices(MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary))
            {
                var bounds = screens[i].Bounds;
                var t = Targets.FindIndex(x => x.Bounds == bounds);
                if (t < 0) t = OpenTarget(screens[i], s);
                if (t >= 0 && !picked.Contains(t)) picked.Add(t);
            }
            return picked.Count > 0 ? picked : all;
        }

        private static void StartSpawning(int? frequency)
        {
            var s = CoreSettings.Current;
            if (RemoteAllowed && s.BubbleTriggersEnabled && s.BubbleTriggerChance > 0 && s.BubbleTriggerVariants?.Contains("flash") == true)
                Services.Flash.RemoteFlashSource.EnsurePrefetch();
            _spawnTimer = new DispatcherTimer { Interval = AmbientBubbleField.SpawnInterval(frequency ?? s.BubblesFrequency) };
            _spawnTimer.Tick += (_, _) => Spawn();
            _spawnTimer.Start();
            Spawn();   // WPF: first bubble immediately (and wakes the frame loop)
            if (!_running) return;
            if (Stats) StatClock.Restart();
            App.DiscordRpc?.SetBubbleActivity();   // WPF BubbleService.cs:244
            Log.Information("BubbleService started - {Freq} bubbles/min", frequency ?? s.BubblesFrequency);
        }

        public static void Stop() => Stop(force: false);

        /// <param name="stopPayloads">False when one-shot windows close because their field emptied: WPF never started
        /// the service for a one-shot (SpawnOnce), so nothing stops the effect its pop just fired.</param>
        private static void Stop(bool force, bool stopPayloads = true)
        {
            Egg.Cancel();
            if (stopPayloads) BubblePayloadHost.Stop();
            // WPF Stop returns early when the ambient game is idle, so a chaos-only teardown keeps presence.
            var wasRunning = IsRunning;
            if (wasRunning || force) Field.HostLatched = false;   // WPF Stop -> EndAmbientHost (:853, :901-904)
            if (!force && _chaosPopped != null && _running)
            {
                // The ambient game stops mid-run: its bubbles go, the run keeps the windows.
                _spawnTimer?.Stop();
                _spawnTimer = null;
                Field.Bubbles.RemoveAll(b => b.Spec == null || b.AmbientTrigger);
                ClearSkinFx();
                PruneTeaseFaces();
                _chaosOpenedWindows = true;
                SyncAll();
                if (wasRunning) App.DiscordRpc?.SetIdleActivity();   // WPF BubbleService.cs:853
                return;
            }
            _chaosOpenedWindows = false;
            ClearEStimHops();
            ChaosRunHost.ClearBodyBuzzHops();
            ClearBoundPairs();
            ChaosRipples.Clear();
            PlayerRipples.Clear();
            ChaosResidues.Clear();
            RabbitTrails.Clear();
            RabbitTrailSteps.Clear();
            Field.Held = false;
            _hoverScreen = -1;
            Field.CursorX = double.PositiveInfinity;
            Field.CursorY = double.PositiveInfinity;
            _oneShotWindows = false;
            _running = false;
            _hostedOnDemand = false;
            _frameHost = null;
            _spawnHost = null;
            _hostedFrameCallback = null;   // a frame the stopped run still has requested must not become a second chain
            Field.StepFroth(false, 0, FrothFresh, CoreSettings.Current.FrothMaxSize, Pop);
            _pending = false;
            _spawnTimer?.Stop();
            _spawnTimer = null;
            _teaseGeneration++;
            Field.Bubbles.Clear();
            ClearSkinFx();   // WPF PopAllBubbles :2366: and every skin pop burst
            PruneTeaseFaces();   // WPF PopAllBubbles: force-destroy, no animation
            foreach (var w in Windows) { w.ReleaseStage(restore: false); w.Close(); }
            Windows.Clear();
            Targets.Clear();
            ChaosRunHost.RefreshRippleInput();
            if (wasRunning) App.DiscordRpc?.SetIdleActivity();   // WPF BubbleService.cs:827 (WPF Stop returns early when idle)
        }

        /// <summary>WPF Services/BubbleService.cs:1018-1054: a capped, display-gated one-shot
        /// works with the ambient service stopped, without starting its spawn schedule.</summary>
        internal static void SpawnOnce(Visual host)
        {
            if (DisplayChangeCoordinator.SpawnsSuppressed || !Field.CanSpawn()) return;
            if (!_running)
            {
                Start(host, null, ambient: false);
                if (!_running) return;
                _oneShotWindows = true;
            }
            Spawn();
        }

        private static bool _paused;

        /// <summary>The Pause / Resume seam (App seeds CoreBubbles with it): inline on the UI thread, as WPF's
        /// PauseAndClear clears in the caller's own call (BubbleService.cs:929-938); posted from any other thread.</summary>
        internal static void OnUi(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action);
        }

        /// <summary>WPF BubbleService.PauseAndClear (BubbleService.cs:929-938), for a Bubble Count round or a mandatory
        /// video: only while the ambient game runs, stop the spawn timer and wipe the field silently (WPF PopAllBubbles:
        /// the egg is cancelled, skin bursts go, no pay and no callbacks). Discord, the windows and the frequency stay.</summary>
        internal static void PauseAndClear()
        {
            if (!IsRunning) return;
            _paused = true;
            _spawnTimer?.Stop();
            Egg.Cancel();
            Field.Held = false;
            // A Chaos run's own bubbles stay with the run (WPF wipes them too, but a round never starts inside a run).
            Field.Bubbles.RemoveAll(b => b.Spec == null || b.AmbientTrigger || _chaosPopped == null);
            ClearSkinFx();
            PruneTeaseFaces();
            SyncAll();
        }

        /// <summary>WPF BubbleService.Resume (BubbleService.cs:943-951): restart the spawn timer a pause stopped, keeping its
        /// interval. No spawn at once, no Discord update, nothing after a Stop.</summary>
        internal static void Resume()
        {
            if (!IsRunning || !_paused) return;
            _paused = false;
            _spawnTimer?.Start();
        }

        public static void RefreshFrequency()
        {
            if (_spawnTimer == null) return;
            _spawnTimer.Interval = AmbientBubbleField.SpawnInterval(CoreSettings.Current.BubblesFrequency);
        }

        /// <summary>WPF SpawnBubble: under the cap, not during a display change, on a random target.</summary>
        internal static void Spawn()
        {
            var s = CoreSettings.Current;
            if (!_running || Targets.Count == 0 || DisplayChangeCoordinator.SpawnsSuppressed || !Field.CanSpawn()) return;
            var targets = SpawnTargets(s);
            var i = targets[Field.Random.Next(targets.Count)];
            var a = Targets[i].WorkingArea;
            // Outside sessions, bubbles are always clickable (no UI toggle exists for the setting).
            var clickable = !CoreSession.IsSessionRunning || s.BubblesClickable;
            var mod = (CoreMods.ActiveModTokenProvider?.Invoke() as ModManifest)?.BubbleScale;
            var bubble = CreateAmbient(i, a, Windows[i].Scaling, s, mod, clickable);
            MarkIfNatasha(bubble);   // WPF BubbleService.cs:1009, :1058 (SpawnOnce comes through here too)
            Field.Bubbles.Add(bubble);
            if (bubble.AmbientTrigger && bubble.Spec?.VariantId == "flash") LoadFlashFace(bubble);
            if (_hostedOnDemand && i < Windows.Count && !Windows[i].Sync()) { Stop(force: true); return; }
            RequestFrame();
        }

        // WPF BubbleService.cs:1230-1265: ambient triggers share the field and its reward path.
        internal static AmbientBubble CreateAmbient(int screen, PixelRect a, double scaling,
            AppSettings settings, double? mod, bool clickable, Random? random = null)
        {
            var rng = random ?? Field.Random;
            var spec = AmbientBubblePayloads.Roll(settings, rng,
                Field.Bubbles.Count(b => b.AmbientTrigger || b.Spec is { IsLive: false }), PrizeOwnership.BubbleV2Owned());
            AmbientBubble b;
            if (spec == null)
            {
                // WPF AmbientBubbleMotion.RollForSpawn: picker + grants + motion level -> one concrete style.
                var level = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level; // WPF MotionFx.Level, capped by OS and Gentle Visuals
                var motion = BubbleMotionRoll.Resolve(settings.BubbleMotionStyle,
                    PrizeOwnership.IsGranted(PrizeOwnership.BubbleRain),
                    PrizeOwnership.IsGranted(PrizeOwnership.BubbleSpiralIn),
                    level, rng.NextDouble());
                b = AmbientBubble.Spawn(rng, screen, a.X, a.Y, a.Width, a.Height, scaling, settings, mod, clickable, level, motion);
            }
            else
                b = AmbientBubble.SpawnChaos(rng, screen, a.X, a.Y, a.Width, a.Height, scaling, spec, spec.Motion, settings.BubbleSpeedBoost);
            b.AmbientTrigger = spec != null;
            b.Clickable = clickable;
            ApplySkin(b, ConditioningControlPanel.BubbleCore.BubbleSkinChoice.Current());   // WPF :1310, the worn skin (Baubles: a free pick on the Bubbles page)
            return b;
        }

        /// <summary>WPF StartAnimationDriver/StopAnimationTimerIfIdle: one chain, parked while empty.</summary>
        private static void RequestFrame()
        {
            if (_pending || !_running || Windows.Count == 0) return;
            _pending = true;
            if (_hostedOnDemand)
            {
                var driver = Windows.FirstOrDefault(w => w.StageWindow is { IsVisible: true })?.StageWindow ?? _frameHost;
                if (driver != null)
                {
                    if (_hostedFrameCallback == null)
                    {
                        Action<TimeSpan>? chain = null;
                        chain = now => { if (ReferenceEquals(chain, _hostedFrameCallback)) OnFrame(now); };
                        _hostedFrameCallback = chain;
                    }
                    driver.RequestAnimationFrame(_hostedFrameCallback);
                    return;
                }
            }
            Windows[0].RequestAnimationFrame(Windows[0].FrameCallback);
        }

        // ---- Chaos field (WPF BubbleService.BeginChaosMode / SpawnChaosBubble / EndChaosMode) ----
        // WPF BubbleService.cs:1631-1632, 1669-1677, 1704-1719. Physical-pixel
        // distances, advanced once per logical field tick, never by the render clock.
        private static readonly List<(Point Center, double AgeMs)> ChaosRipples = new();

        /// <summary>The bubble owner's scale: its screen index is into the target-filtered list (WPF BubbleService.cs:4336-4337).</summary>
        internal static double ScaleFor(AmbientBubble b) => ScreenScaleForTests?.Invoke(b.Screen)
            ?? (b.Screen >= 0 && b.Screen < Targets.Count ? Targets[b.Screen].Scaling : 1);
        /// <summary>Tests: per-screen scale without real monitors.</summary>
        internal static Func<int, double>? ScreenScaleForTests;

        internal static Point CenterPx(AmbientBubble b)
        {
            double scale = ScaleFor(b);
            return new Point(b.CenterX * scale, b.CenterY * scale);
        }

        internal static void TriggerChaosRipple(AmbientBubble b)
        {
            if (_chaosPopped == null || Field.HoldChaos) return;
            var center = CenterPx(b);
            ChaosRipples.Add((center, 0));
            if (ChaosSkiaFxOverlay.Enabled) ChaosSkiaFxOverlay.Ripple(center, 430, 550, strong: false);
            else ChaosFieldFxOverlay.Ripple(center, 430, 550);
            RequestFrame();
        }

        private static readonly List<AmbientBubble> BubbleScratch = new();
        private static int SnapshotBubbles() { BubbleScratch.Clear(); BubbleScratch.AddRange(Field.Bubbles); return BubbleScratch.Count; }

        internal static void TickChaosRipples()
        {
            // WPF TickFieldHazards (BubbleService.cs:1754): a frozen field (the freeze pickup or a pause) holds every hazard.
            if (Field.HoldChaos || Field.FreezeChaos || _chaosPopped == null || ChaosRipples.Count == 0) return;
            for (int i = ChaosRipples.Count - 1; i >= 0; i--)
            {
                var (center, age) = ChaosRipples[i];
                age += 32;
                double radius = 430 * Math.Min(1, age / 550);
                for (int j = 0, n = SnapshotBubbles(); j < n; j++)
                {
                    var b = BubbleScratch[j];
                    if (b.Popping || b.Spec == null || b.Spec.IsLive || b.Spec.IsDarter || b.Spec.IsFreeze) continue;
                    if (b.Spec.IsTease || b.Spec.IsBrittle) continue; // WPF BubbleService.cs:4653-4659
                    var point = CenterPx(b);
                    double dx = point.X - center.X, dy = point.Y - center.Y;
                    if (dx * dx + dy * dy <= radius * radius) PopChaos(b);
                }
                if (age >= 550) ChaosRipples.RemoveAt(i);
                else ChaosRipples[i] = (center, age);
            }
            BubbleScratch.Clear();
        }

        // WPF BubbleService.cs:1680-1685, 1729-1737, 1786-1802 (hand-ported from #3502): Aftermath
        // residue, a 2 s zone where treats drifting through pop and lives snap, with a small strike
        // from the zone to each victim. Expiry is wall time; a held field neither pops nor ages it.
        internal const double ResidueRadiusPx = 170, ResidueLifeMs = 2000;
        private static readonly List<(Point Center, DateTime Until)> ChaosResidues = new();
        internal static int ChaosResidueCount => ChaosResidues.Count;

        internal static void AddChaosResidue(AmbientBubble b)
        {
            if (_chaosPopped == null) return;
            var center = CenterPx(b);
            ChaosResidues.Add((center, Field.Clock().AddMilliseconds(ResidueLifeMs)));
            ChaosFieldFxOverlay.Residue(center, ResidueRadiusPx, ResidueLifeMs);
            RequestFrame();
        }

        internal static void TickChaosResidues()
        {
            // WPF :1754: a frozen field holds the residue (no pops); its wall-clock expiry is only read unfrozen (WPF :1804),
            // so a residue that lapsed during a freeze is dropped at the first unfrozen tick, as here.
            if (Field.HoldChaos || Field.FreezeChaos || _chaosPopped == null || ChaosResidues.Count == 0) return;
            var now = Field.Clock();
            for (int i = ChaosResidues.Count - 1; i >= 0; i--)
            {
                if (i >= ChaosResidues.Count) continue;   // a pop callback cleared the field
                var (center, until) = ChaosResidues[i];
                if (now >= until) { ChaosResidues.RemoveAt(i); continue; }
                for (int j = 0, n = SnapshotBubbles(); j < n; j++)
                {
                    var b = BubbleScratch[j];
                    // WPF :1794 skips darters and freeze pickups; Pop() itself keeps Tease/Brittle immune.
                    if (b.Popping || b.Spec is not { } spec || spec.IsDarter || spec.IsFreeze
                        || spec.IsTease || spec.IsBrittle || !Field.Bubbles.Contains(b)) continue;
                    var point = CenterPx(b);
                    double dx = point.X - center.X, dy = point.Y - center.Y;
                    if (dx * dx + dy * dy > ResidueRadiusPx * ResidueRadiusPx) continue;
                    if (IsShielded(b)) { BounceShield(b); continue; }
                    StrikeEStimBolts(new[] { (center, point) });
                    if (b.IsLiveThreat) { if (b.Snap()) Field.ChaosDefused?.Invoke(b); }
                    else PopChaos(b);
                    if (_chaosPopped == null) { BubbleScratch.Clear(); return; }   // the callback ended the run
                }
            }
            BubbleScratch.Clear();
        }

        private static Action<AmbientBubble>? _chaosPopped;
        private static int _hoverScreen = -1;
        private static double _hoverX, _hoverY;

        internal static void SetHover(int screen, double x, double y)
        {
            _hoverScreen = screen;
            _hoverX = x;
            _hoverY = y;
            Field.CursorX = x;
            Field.CursorY = y;
        }

        internal static void ClearHover(int screen)
        {
            if (_hoverScreen != screen) return;
            _hoverScreen = -1;
            if (!Field.Held) { Field.CursorX = double.PositiveInfinity; Field.CursorY = double.PositiveInfinity; }
        }

        // WPF BubbleService.IsCursorOverLiveChaosBubble: scan all armed lives, even behind a treat.
        internal static bool CursorOnLive
        {
            get
            {
                if (_chaosPopped == null || _hoverScreen < 0) return false;
                foreach (var b in Field.Bubbles)
                    if (b.Screen == _hoverScreen && b.Spec is { IsLive: true } && !b.Popping
                        && b.Contains(_hoverX, _hoverY)) return true;
                return false;
            }
        }
        private static Func<AmbientBubble, bool>? _chaosCanChannel;
        private static Action<AmbientBubble>? _chaosTeaseTouched;
        private static Action<AmbientBubble>? _chaosBrittleShattered;

        // WPF BubbleService.cs:1640-1664, 1722-1736: expanding player wavefronts.
        private sealed class PlayerRipple
        {
            public Point Center;
            public double Radius, Life, Age;
            public readonly HashSet<AmbientBubble> Hit = new();
        }
        private static readonly List<PlayerRipple> PlayerRipples = new();
        internal static int PlayerRippleCount => PlayerRipples.Count;

        internal static void TriggerPlayerRipple(Point centerPx, double radiusPx, double lifeMs)
        {
            if (_chaosPopped == null) return;
            PlayerRipples.Add(new PlayerRipple { Center = centerPx, Radius = radiusPx, Life = Math.Max(100, lifeMs) });
            if (ChaosSkiaFxOverlay.Enabled) ChaosSkiaFxOverlay.Ripple(centerPx, radiusPx, lifeMs, strong: true);
            else ChaosFieldFxOverlay.SnapRipple(centerPx, radiusPx, lifeMs);
            RequestFrame();
        }

        internal static void StepPlayerRipples()
        {
            if (Field.HoldChaos || Field.FreezeChaos || PlayerRipples.Count == 0) return;   // WPF :1754
            for (int i = PlayerRipples.Count - 1; i >= 0; i--)
            {
                var wave = PlayerRipples[i];
                wave.Age += 32;
                double reach = wave.Radius * Math.Min(1, wave.Age / wave.Life);
                for (int j = 0, n = SnapshotBubbles(); j < n; j++)
                {
                    var b = BubbleScratch[j];
                    if (b.Popping || b.Spec is not { } spec || wave.Hit.Contains(b)) continue;   // WPF :1788: trigger bubbles too
                    if (spec.IsFreeze || spec.IsTease || spec.IsBrittle) continue;
                    var point = CenterPx(b);
                    double dx = point.X - wave.Center.X, dy = point.Y - wave.Center.Y;
                    if (dx * dx + dy * dy > reach * reach) continue;
                    wave.Hit.Add(b);
                    if (b.IsLiveThreat)
                    {
                        if (b.Snap()) Field.ChaosDefused?.Invoke(b);
                    }
                    else if (spec.IsDarter)
                    {
                        bool first = !b.Spanked;
                        b.Spank(Field.Random, 1, dx, dy);
                        if (first && b.Spanked)
                            ChaosRunHost.PopText?.Invoke(b.CenterX, b.CenterY, ConditioningControlPanel.Localization.Loc.Get("chaos_label_flung"), Color.FromRgb(0x7A, 0xE0, 0xFF));
                    }
                    else PopChaos(b);
                    // A pop callback may end the run and clear the field reentrantly.
                    if (i >= PlayerRipples.Count || !ReferenceEquals(PlayerRipples[i], wave)) { BubbleScratch.Clear(); return; }
                }
                if (wave.Age >= wave.Life) PlayerRipples.RemoveAt(i);
            }
            BubbleScratch.Clear();
        }

        /// <summary>WPF Detonate/CompleteDefuse anchor the pop point at the bubble's centre.</summary>
        private static void AnchorPop(AmbientBubble b) { DisposeBubbleClip(b); ChaosLastPopX = b.CenterX; ChaosLastPopY = b.CenterY; }

        /// <summary>WPF OnPlayerPress: a live chaos bubble starts a hold-to-defuse channel (if the
        /// focus gate allows) at the press point (global DIPs); every other bubble pops.</summary>
        internal static bool IsShielded(AmbientBubble b) => b.Spec is { IsChaperoneLive: true }
            && b.Escort is { Popping: false } escort && Field.Bubbles.Contains(escort);

        internal static void BounceShield(AmbientBubble b)
        {
            if (b.BounceShield(Field.Clock()))
            {
                var cue = File.Exists(ChaosCuePath("shield_thunk")) ? "shield_thunk" : "toy_denied";
                if (File.Exists(ChaosCuePath(cue))) PlayChaosCue(cue, 0.45f);
            }
            RequestFrame();
        }

        internal static void Press(AmbientBubble b, double x, double y)
        {
            // WPF BubbleService.cs:4665-4671: Natasha's favourite is a choice; a press starts the hold.
            if (b.IsNatasha) { BeginNatashaHold(b, x, y); return; }
            if (b.Spec?.IsTease == true)
            {
                if (Field.HoldChaos || b.Popping) return;
                b.Popping = true;
                AnchorPop(b);
                if (ChaosSkiaFxOverlay.Enabled)
                    ChaosSkiaFxOverlay.Burst(CenterPx(b), Color.FromRgb(0xFF, 0x3D, 0x5A), 1.4);
                _chaosTeaseTouched?.Invoke(b);
                RequestFrame();
                return;
            }
            // WPF BubbleService.cs:4677-4684: deliberate press shatters Brittle even during arm grace or freeze.
            if (b.Spec?.IsBrittle == true)
            {
                if (Field.HoldChaos || b.Popping) return;
                b.Popping = true;
                AnchorPop(b);
                _chaosBrittleShattered?.Invoke(b);
                RequestFrame();
                return;
            }
            if (!b.IsLiveThreat)
            {
                PlayerClickPop(b);   // WPF PopByClick
                return;
            }
            if (Field.HoldChaos) return;
            if (IsShielded(b)) { BounceShield(b); return; }
            Field.PressLive(b, _chaosCanChannel?.Invoke(b) ?? true, x, y);
            RequestFrame();
        }

        /// <summary>WPF ChaosMouseHeld/CursorPx: the hold moved or let go.</summary>
        internal static void PointerHold(bool held, double x, double y)
        {
            if (!held) StepNatasha(released: true);   // WPF TickResist: the let-go is judged as it happens
            Field.Held = held;
            if (!held && _hoverScreen < 0)
            {
                Field.CursorX = double.PositiveInfinity;
                Field.CursorY = double.PositiveInfinity;
                return;
            }
            Field.CursorX = x; Field.CursorY = y;
        }
        private static bool _chaosOpenedWindows;
        /// <summary>WPF BubbleService.ChaosLastPopXDip/YDip: the last chaos pop's centre, global DIPs.</summary>
        internal static double ChaosLastPopX, ChaosLastPopY;

        /// <summary>Live (not popping) chaos bubbles: WPF ActiveBubbles during a run.</summary>
        internal static int ChaosCount
        {
            get { var n = 0; foreach (var b in Field.Bubbles) if (b.Spec != null && !b.AmbientTrigger && !b.Popping) n++; return n; }
        }

        // Immutable physical-pixel snapshot for the input hook (WPF BubbleService.cs:560-569).
        internal static Point[] ChaosCenters()
        {
            var centers = new List<Point>();
            foreach (var b in Field.Bubbles)
            {
                if (b.Spec == null || b.AmbientTrigger || b.Popping) continue;
                centers.Add(CenterPx(b));
            }
            return centers.ToArray();
        }

        // WPF BubbleService.cs:1538, 1800-1894: both halves share a clock and a tether.
        private static readonly ChaosBoundPairs BoundPairs = new();
        private static readonly Dictionary<int, (AmbientBubble A, AmbientBubble B)> BoundHalves = new();
        internal static int BoundPairCount => BoundHalves.Count;
        private static Action<AmbientBubble>? _chaosBoundEnraged;   // WPF _chaosOnBoundEnraged (:1791)

        internal static (AmbientBubble A, AmbientBubble B) SpawnBoundPair(EffectBubbleSpec a, EffectBubbleSpec b,
            double hitboxScale = 1, bool liveMagnet = false)
        {
            // WPF BubbleService.cs:1550-1563: primary screen, an anchor clear of the edges, a random angle in [0, pi)
            // with the vertical spread flattened to 0.6, each half half the separation from the anchor.
            int i = Math.Max(0, Targets.FindIndex(t => t.IsPrimary));
            var wa = i < Targets.Count ? Targets[i].WorkingArea : new PixelRect(0, 0, 1920, 1080);
            double sepPx = ChaosTuning.BOUND_SEPARATION_DIP * (i < Targets.Count ? Targets[i].Scaling : 1);
            var r = Field.Random;
            double mx = sepPx / 2 + 120;
            double ax = wa.X + mx + r.NextDouble() * Math.Max(1, wa.Width - 2 * mx);
            double ay = wa.Y + 160 + r.NextDouble() * Math.Max(1, wa.Height - 320);
            double ang = r.NextDouble() * Math.PI;
            double ox = Math.Cos(ang) * sepPx / 2, oy = Math.Sin(ang) * sepPx / 2 * 0.6;
            a.SpawnAtPxX = ax - ox; a.SpawnAtPxY = ay - oy;
            b.SpawnAtPxX = ax + ox; b.SpawnAtPxY = ay + oy;
            // WPF CreateChaosBubble (BubbleService.cs:1620-1621) gives both halves the run's hitbox and magnet.
            var first = SpawnChaos(a, motion: ChaosMotion.RoamBounce, hitboxScale: hitboxScale, liveMagnet: liveMagnet);
            var second = SpawnChaos(b, motion: ChaosMotion.RoamBounce, hitboxScale: hitboxScale, liveMagnet: liveMagnet);
            second.MirrorVelocityFrom(first);   // WPF BubbleService.cs:1567
            BoundPairs.Add(a.PairId, first, second);
            BoundHalves.Add(a.PairId, (first, second));
            TickBoundPairs();
            return (first, second);
        }

        private static void ResolveBound(AmbientBubble half, bool defused)
        {
            if (half.Spec is not { IsBoundHalf: true } spec || !BoundHalves.TryGetValue(spec.PairId, out var pair)) return;
            // WPF BubbleService.cs:1862-1869: the pair cleared by the player's own hold teaches the bound verb.
            var partner = ReferenceEquals(pair.A, half) ? pair.B : pair.A;
            if (defused && half.DefusedViaChannel && partner.Popping) Services.Chaos.ChaosVerbHints.MarkLearned("bound");
            if (BoundPairs.Resolve(spec.PairId, half, defused, Field.Clock()) is { } survivor) _chaosBoundEnraged?.Invoke(survivor);
            ChaosFieldFxOverlay.ClearTether(spec.PairId);
            if (!defused || (pair.A.Popping && pair.B.Popping)) BoundHalves.Remove(spec.PairId);
        }

        private static readonly List<(int Id, (AmbientBubble A, AmbientBubble B) Pair)> BoundScratch = new();

        internal static void TickBoundPairs()
        {
            if (BoundHalves.Count == 0) return;
            var expired = BoundPairs.Step(Field.Clock(), Field.FreezeChaos || Field.HoldChaos);
            BoundScratch.Clear();
            foreach (var entry in BoundHalves) BoundScratch.Add((entry.Key, entry.Value));
            for (int i = 0; i < BoundScratch.Count; i++)
            {
                var (id, pair) = BoundScratch[i];
                if (expired.Contains(pair.A) || expired.Contains(pair.B))
                {
                    BoundHalves.Remove(id); ChaosFieldFxOverlay.ClearTether(id);
                    _chaosBoundEnraged?.Invoke(expired.Contains(pair.A) ? pair.A : pair.B);   // WPF :1873
                }
                else if (!pair.A.Popping && !pair.B.Popping && Field.Bubbles.Contains(pair.A) && Field.Bubbles.Contains(pair.B))
                    ChaosFieldFxOverlay.SetTether(id, CenterPx(pair.A), CenterPx(pair.B));
                else ChaosFieldFxOverlay.ClearTether(id);
            }
            BoundScratch.Clear();
        }

        private static void ClearBoundPairs()
        {
            foreach (var id in BoundHalves.Keys) ChaosFieldFxOverlay.ClearTether(id);
            BoundHalves.Clear();
            BoundPairs.Clear();
        }

        /// <summary>WPF BeginChaosMode: chaos pops go to <paramref name="onPop"/>; opens the windows
        /// if the ambient field is not already running.</summary>
        internal static void BeginChaos(Visual host, Action<AmbientBubble> onPop,
            Action<AmbientBubble>? onDefuse = null, Action<AmbientBubble>? onDetonate = null,
            Func<AmbientBubble, bool>? canChannel = null,
            Action<AmbientBubble>? onTeaseTouched = null, Action<AmbientBubble>? onTeaseDenied = null,
            Action<AmbientBubble>? onTreatExpired = null, Action<AmbientBubble>? onBoundEnraged = null,
            Action<AmbientBubble>? onBrittleShattered = null)
        {
            // WPF BubbleService.cs:4891: every chaos pop lets Poppers' burst sweep its neighbours.
            _chaosPopped = b => { onPop(b); ChainPopNeighbors(b); };
            _chaosBoundEnraged = onBoundEnraged;
            Field.StepFroth(false, 0, FrothFresh, CoreSettings.Current.FrothMaxSize, Pop);
            _chaosCanChannel = canChannel;
            _chaosTeaseTouched = onTeaseTouched;
            _chaosBrittleShattered = onBrittleShattered;
            Field.ChaosTeaseDenied = onTeaseDenied == null ? null : b => { AnchorPop(b); onTeaseDenied(b); };
            Field.ChaosBrittleShattered = onBrittleShattered == null ? null : b => { AnchorPop(b); onBrittleShattered(b); RequestFrame(); };
            Field.Held = false;
            Field.ChaosDefused = onDefuse == null ? null : b =>
            {
                ResolveBound(b, true);
                AnchorPop(b);
                // WPF CreateChaosBubble onDefuse (:1571): a held snap deflates with a hiss, a sweep snaps.
                PlayChaosCue(b.DefusedViaChannel && File.Exists(ChaosCuePath("defuse_hiss")) ? "defuse_hiss" : "snap", 0.6f);
                onDefuse(b);
                ChainPopNeighbors(b);   // WPF BubbleService.cs:4788: a snap is still a pop
            };
            // WPF BubbleService.cs:1611-1612, :5111: a detonation delivers the picture its bubble shows.
            Field.ChaosDetonated = onDetonate == null ? null : b => { AnchorPop(b); PrepareFlashDelivery(b); onDetonate(b); ResolveBound(b, false); };
            Field.ChaosTreatExpired = onTreatExpired;
            if (_running) return;
            Start(host, null, ambient: false);
            _chaosOpenedWindows = _running;
        }

        /// <summary>WPF SetChaosFrozen + SetChaosInputLocked (manual pause): chaos bubbles hold
        /// still and a click on one is swallowed, so a paused field cannot be farmed.</summary>
        internal static void HoldChaos(bool held)
        {
            Field.HoldChaos = held;
            ChaosRunHost.RefreshRippleInput();
            RequestFrame();
        }

        /// <summary>WPF PopAllBubbles at a wave boundary, retaining the chaos callbacks.</summary>
        internal static void ClearChaos()
        {
            Egg.Cancel();
            ClearBoundPairs();
            ClearEStimHops();
            ChaosRunHost.ClearBodyBuzzHops();
            Field.Held = false;
            _teaseGeneration++;
            Field.Bubbles.Clear();
            ClearSkinFx();
            PruneTeaseFaces();
            ChaosRipples.Clear();   // hand-ported from #4776: no ripple or hover outlives the field
            ChaosResidues.Clear();
            RabbitTrails.Clear();
            RabbitTrailSteps.Clear();
            _hoverScreen = -1;
            Field.CursorX = double.PositiveInfinity;
            Field.CursorY = double.PositiveInfinity;
            SyncAll();
            RequestFrame();
        }

        internal static bool IsChaosActive => _chaosPopped != null;

        /// <summary>WPF EndChaosMode: every chaos bubble goes at once (panic/stop clear the field).</summary>
        internal static void EndChaos()
        {
            ClearBoundPairs();
            Field.HoldChaos = false;
            ClearEStim();
            Field.FreezeChaos = false;
            Field.ChaosTimeScale = 1.0;   // WPF BubbleService.cs:2037
            Field.ClearFreezeVisuals();
            ChaosRipples.Clear();
            ChaosResidues.Clear();   // WPF EndChaosMode :2069
            RabbitTrails.Clear();
            RabbitTrailSteps.Clear();
            ChaosRunHost.ClearBodyBuzzHops();
            _hoverScreen = -1;
            Field.CursorX = double.PositiveInfinity;
            Field.CursorY = double.PositiveInfinity;
            _chaosPopped = null;
            _chaosCanChannel = null;
            _chaosTeaseTouched = null;
            _chaosBrittleShattered = null;
            _chaosBoundEnraged = null;
            Field.ChaosTeaseDenied = null;
            Field.ChaosBrittleShattered = null;
            Field.ChaosDefused = Field.ChaosDetonated = Field.ChaosTreatExpired = null;
            Field.Held = false;
            PlayerRipples.Clear();
            Field.Bubbles.RemoveAll(b => b.Spec != null && !b.AmbientTrigger);
            PruneTeaseFaces();
            // WPF BubbleService.cs:2031, :1388: ending Chaos also retires an idle one-shot driver.
            if (_chaosOpenedWindows || (_oneShotWindows && Field.Bubbles.Count == 0)) { Stop(); return; }
            SyncAll();
        }

        // ---- E-Stim charged pops (hand-ported from #4356; WPF BubbleService.cs:352-440) ----
        // A charge is spent only when a player pop finds a conductor. Each hop is a one-shot
        // timer kept in EStimHops, so wave clear, run end, panic and EndChaos cancel every pending hit.
        private static int _estimCharges;
        private static bool _estimFork;
        private static readonly List<IDisposable> EStimHops = new();
        internal static int EStimCharges => _estimCharges;
        internal static int EStimHopCount => EStimHops.Count;
        /// <summary>Called after each conduction with the charges left (the run's event line and banner).</summary>
        internal static Action<int>? EStimArc;

        internal static void ArmEStim(int charges, bool fork)
        {
            if (_chaosPopped == null) return;
            _estimCharges = Math.Max(1, charges);
            _estimFork = fork;
            ChaosEStimOverlay.Arm();
        }

        private static void ClearEStimHops()
        {
            foreach (var hop in EStimHops) hop.Dispose();
            EStimHops.Clear();
        }

        private static void ClearEStim()
        {
            ClearEStimHops();
            _estimCharges = 0;
            _estimFork = false;
            EStimArc = null;
            ChaosEStimOverlay.Disarm();
        }

        private static bool EscortShielded(AmbientBubble b) => IsShielded(b);

        /// <summary>WPF ChainHopMs: the stagger that makes a cluster ripple outward instead of vanishing in one frame.</summary>
        internal const int ChainHopMs = 80;

        /// <summary>WPF ChainPopNeighbors (BubbleService.cs:1997-2020), the Poppers accessory: a chaos pop's burst, the
        /// bubble's box grown by the run's reach (1 or less = off), pops every chainable neighbour it overlaps after one
        /// 80 ms hop; each chained pop re-enters here, and the popping guard ends the chain at the cluster's edge. The hops
        /// share the E-Stim list, so wave clear, run end, panic and EndChaos cancel them.</summary>
        internal static void ChainPopNeighbors(AmbientBubble source)
        {
            double reachMult = ChaosRunHost.State?.ChainReactionReach ?? 0;
            if (reachMult <= 1.0 || source.Spec == null || source.AmbientTrigger || _chaosPopped == null) return;
            double grow = source.Size * (reachMult - 1.0);
            var reach = new Rect(source.X - grow / 2, source.Y - grow / 2, source.Size + grow, source.Size + grow);
            foreach (var b in Field.Bubbles.ToArray())
            {
                if (ReferenceEquals(b, source) || !IsChainable(b) || b.Screen != source.Screen) continue;
                if (!reach.Intersects(new Rect(b.X, b.Y, b.Size, b.Size))) continue;
                var target = b;
                IDisposable? hop = null;
                hop = DispatcherTimer.RunOnce(() =>
                {
                    EStimHops.Remove(hop!);
                    if (Field.HoldChaos || _chaosPopped == null || !Field.Bubbles.Contains(target) || !IsChainable(target)) return;
                    // WPF :2015 target.Pop(): a dashboard trigger bubble caught in the burst pops as itself (its
                    // reward, word and payload), never as a chaos treat, and its own pop chains no further.
                    if (target.AmbientTrigger) Pop(target); else PopChaos(target);
                    RequestFrame();
                }, TimeSpan.FromMilliseconds(ChainHopMs));
                EStimHops.Add(hop);
            }
        }

        /// <summary>WPF Bubble.IsChainable (BubbleService.cs:3141-3142): alive, carries a spec (a chaos bubble OR a
        /// dashboard trigger bubble, which WPF builds with a spec too), not shielded, not the Tease or the Brittle.</summary>
        internal static bool IsChainable(AmbientBubble b) =>
            !b.Popping && b.Spec is { IsTease: false, IsBrittle: false } && !IsShielded(b);

        internal static void StrikeEStimBolts(IReadOnlyList<(Point From, Point To)> bolts)
        {
            if (bolts.Count == 0) return;
            // Gentle Visuals: the Skia bolt re-jitters every frame (flicker), the overlay path fades.
            if (ChaosSkiaFxOverlay.Enabled && ConditioningControlPanel.Services.Safety.GentleVisuals.AllowFlicker)
                ChaosSkiaFxOverlay.Strike(bolts);
            else
                ChaosEStimOverlay.Strike(bolts.Select(b => (new PixelPoint((int)b.From.X, (int)b.From.Y),
                    new PixelPoint((int)b.To.X, (int)b.To.Y))).ToList());
        }

        private static DateTime _lastFreeZap;
        private static void EStimClick(AmbientBubble source, bool free = false, Point? origin = null)
        {
            // #6078 (WPF BubbleService.cs:1686-1689,1719): an ambient trigger pop never conducts or spends a charge.
            if (!free && (_estimCharges <= 0 || source.AmbientTrigger || source.Spec is not { IsLive: false, IsDarter: false, IsFreeze: false })) return;
            double Dist2(AmbientBubble a, AmbientBubble b)
            {
                var x = free ? origin ?? CenterPx(a) : new Point(a.CenterX, a.CenterY);
                var y = free ? CenterPx(b) : new Point(b.CenterX, b.CenterY);
                return (x.X - y.X) * (x.X - y.X) + (x.Y - y.Y) * (x.Y - y.Y);
            }
            double Reach2 = free ? 620 * 620 : 600 * 600;
            const int MaxChain = 40;
            // WPF Suitable (BubbleService.cs:379, :461) = IsChainable minus rabbits and freeze pickups: a dashboard trigger bubble
            // carries a spec, so a charged click conducts into it as well and its pop is its own (the hop below).
            var pool = Field.Bubbles.Where(b => !ReferenceEquals(b, source) && !b.Popping &&
                b.Spec is { IsDarter: false, IsFreeze: false, IsTease: false, IsBrittle: false } && !EscortShielded(b)).ToList();
            var hits = new List<(AmbientBubble From, AmbientBubble To, int DelayMs)>();
            if (free || !_estimFork)
            {
                foreach (var target in pool.Where(b => Dist2(source, b) <= Reach2).OrderBy(b => Dist2(source, b)).Take(3))
                    hits.Add((source, target, 70 * (hits.Count + 1)));
            }
            else
            {
                // The capstone fork chains breadth-first from each struck bubble.
                var queue = new Queue<(AmbientBubble Bubble, int Depth)>();
                var taken = new HashSet<AmbientBubble> { source };
                queue.Enqueue((source, 0));
                while (queue.Count > 0 && hits.Count < MaxChain)
                {
                    var (current, depth) = queue.Dequeue();
                    foreach (var target in pool)
                    {
                        if (taken.Contains(target) || Dist2(current, target) > Reach2) continue;
                        taken.Add(target);
                        hits.Add((current, target, 70 * (depth + 1)));
                        queue.Enqueue((target, depth + 1));
                        if (hits.Count == MaxChain) break;
                    }
                }
            }
            if (hits.Count == 0) return;
            if (!free && --_estimCharges == 0) { _estimFork = false; ChaosEStimOverlay.Disarm(); }
            foreach (var hit in hits)
            {
                var to = hit.To;
                IDisposable? hop = null;
                hop = DispatcherTimer.RunOnce(() =>
                {
                    EStimHops.Remove(hop!);
                    // WPF BubbleService.cs:4661: a held (paused) field swallows the hop.
                    if (Field.HoldChaos || _chaosPopped == null || !Field.Bubbles.Contains(to) || to.Popping || EscortShielded(to)) return;
                    if (to.AmbientTrigger) Pop(to); else if (free) PopChaos(to);
                    else if (to.IsLiveThreat) { if (to.Snap()) Field.ChaosDefused?.Invoke(to); }
                    else PopChaos(to);
                    RequestFrame();
                }, TimeSpan.FromMilliseconds(hit.DelayMs));
                EStimHops.Add(hop);
            }
            var bolts = hits.Select(h => (free ? origin ?? CenterPx(h.From) : CenterPx(h.From), CenterPx(h.To))).ToList();
            // Gentle Visuals: the Skia bolt re-jitters every frame (flicker), the overlay path fades.
            if (ChaosSkiaFxOverlay.Enabled && ConditioningControlPanel.Services.Safety.GentleVisuals.AllowFlicker)
                ChaosSkiaFxOverlay.Strike(bolts);
            else
                ChaosEStimOverlay.Strike(bolts.Select(b => (new PixelPoint((int)b.Item1.X, (int)b.Item1.Y),
                    new PixelPoint((int)b.Item2.X, (int)b.Item2.Y))).ToList());
            if (!free) EStimArc?.Invoke(_estimCharges);
            else if ((DateTime.UtcNow - _lastFreeZap).TotalMilliseconds >= 140)
            { _lastFreeZap = DateTime.UtcNow; PlayChaosCue("estim_zap", 0.45f); }
        }

        /// <summary>WPF SpawnChaosBubble (FloatUp, RainDown, Chaperone roaming). Without an overlay window (headless, or a
        /// platform that refuses click-through) the bubble lives on a 1920x1080 model screen.</summary>
        internal static AmbientBubble SpawnChaos(Services.Chaos.EffectBubbleSpec spec, Random? random = null,
            Services.Chaos.ChaosMotion? motion = null, double? hitboxScale = null, bool? liveMagnet = null)
        {
            // WPF ChaosModeService.cs:371,378 + BubbleService.cs:1675: EVERY chaos spawn samples the run's hitbox scale and
            // Silk Touch magnet, so a caller that names neither still gets them.
            var run0 = ChaosRunHost.State;
            double hitScale = hitboxScale ?? run0?.Config.HitboxScale ?? 1.0;
            bool magnet = liveMagnet ?? run0?.MagnetEnabled == true;
            // WPF BubbleService.cs:3503: a chaos bubble flies its spec's own row (side drift, rain, roam), FloatUp by default.
            var row = motion ?? spec.Motion;
            if (spec.IsDarter) row = Services.Chaos.ChaosMotion.RoamBounce;
            AmbientBubble b;
            if (Targets.Count == 0)
                b = AmbientBubble.SpawnChaos((random ?? Field.Random), 0, 0, 0, 1920, 1080, 1, spec, row);
            else
            {
                // WPF PickScreenFor (BubbleService.cs:1639-1644): a run plays on the HUD's screen, the primary, even with
                // dual-monitor flashes on; a pinned spawn lands on the screen holding its point.
                var i = PrimaryTarget();
                if (spec.SpawnAtPxX is double x && spec.SpawnAtPxY is double y)
                {
                    for (var n = 0; n < Targets.Count; n++)
                    {
                        var bounds = Targets[n].Bounds;
                        if (x >= bounds.X && x < bounds.Right && y >= bounds.Y && y < bounds.Bottom)
                        { i = n; break; }
                    }
                }
                var a = Targets[i].WorkingArea;
                b = AmbientBubble.SpawnChaos((random ?? Field.Random), i, a.X, a.Y, a.Width, a.Height, Windows[i].Scaling, spec, row);
            }
            // WPF BubbleService.cs:3060,5085: golden chaos bubbles glow while alive.
            if (spec.IsGolden) b.LuckyGlowBlur = 20;
            b.ApplyChaosHitbox(hitScale, magnet);
            // WPF ChaosModeService.cs:368 bubbleOpacity and BubbleService.cs:5306-5307, both sampled at spawn.
            var run = ChaosRunHost.State;
            b.ApplyBlindfold(run?.BlindfoldActive == true ? run.BlindfoldOpacity : 1.0);
            b.HintSuppressed = spec.IsDarter && run?.SpankerActive == true;
            Field.Bubbles.Add(b);
            if (spec.IsTease) LoadTeaseFace(b);
            else if (spec.VariantId == "flash") LoadFlashFace(b);   // WPF BubbleService.cs:5182-5183: a run's flash bubble wears its picture too
            ChaosRunHost.RefreshRippleInput();
            RequestFrame();
            return b;
        }

        /// <summary>WPF Screen.PrimaryScreen for a Chaos spawn: the primary's target, opening its window when the monitor
        /// target left it out; the first target when the screens cannot be read.</summary>
        internal static int PrimaryTarget()
        {
            int t = Targets.FindIndex(x => x.IsPrimary);
            if (t >= 0 || _spawnHost == null) return Math.Max(0, t);
            try
            {
                foreach (var sc in ScreenList.Enumerate(_spawnHost))
                    if (sc.IsPrimary) return Math.Max(0, OpenTarget(sc, CoreSettings.Current));
            }
            catch (Exception ex) { Log.Debug("chaos primary screen: {E}", ex.Message); }
            return 0;
        }

        /// <summary>WPF Bubble.Pop with a spec: anchor the pop point, start the burst, hand it to the run.</summary>
        internal static void PopChaos(AmbientBubble b)
        {
            if (b.Popping || b.Spec == null || Field.HoldChaos) return;   // held: the click is swallowed
            // WPF Bubble.Pop (BubbleService.cs:4823-4891): every chaos sweep (Size Queen, the DVD logo, residue, the player's
            // ripple) pops whatever spec'd bubble it reaches with the one Pop(), and a dashboard trigger bubble's pop is its
            // own benign pop (reward, word, payload), never a chaos treat handed to the run.
            if (b.AmbientTrigger) { Pop(b); return; }
            if (b.Spec is { IsDarter: true } rabbit)
            {
                if (_chaosPopped == null) return;
                if (rabbit.IsSweeper || ChaosRunHost.State?.SpankerActive == true)
                {
                    bool first = !b.Spanked;
                    b.Spank(Field.Random, ChaosRunHost.State?.SpankGrowFactor ?? 1);
                    if (first && b.Spanked)
                    {
                        ChaosLessons.Tick("rabbit_caller");
                        ChaosRunHost.PopText?.Invoke(b.CenterX, b.CenterY, ConditioningControlPanel.Localization.Loc.Get("chaos_label_spanked"), Color.FromRgb(0xFF, 0x4D, 0xC4));
                    }
                    RequestFrame();
                    return;
                }
            }
            // WPF BubbleService.cs:4645-4669: instant pops preserve touch-only and escort immunity.
            if (b.Spec.IsTease || b.Spec.IsBrittle) return;
            if (IsShielded(b)) { BounceShield(b); return; }
            if (b.IsLiveThreat)
            {
                if (!b.Snap()) return;
                AnchorPop(b);
                // WPF BubbleService.cs:4686-4688: a live snap is a bigger release, in SnapColor at 1.3,
                // burst before the defuse callback can clear the field.
                SnapBurst(b);
                Field.ChaosDefused?.Invoke(b);
                RequestFrame();
                return;
            }
            b.Popping = true;
            DisposeBubbleClip(b);
            ChaosLastPopX = b.CenterX;
            ChaosLastPopY = b.CenterY;
            // WPF BubbleService.cs:4682-4688: burst before the callback can clear the field.
            var scaling = b.Screen >= 0 && b.Screen < Windows.Count ? Windows[b.Screen].Scaling : 1;
            ChaosSkiaFxOverlay.Burst(new Point(b.CenterX * scaling, b.CenterY * scaling),
                b.Spec.IsLive ? Color.FromRgb(0x7A, 0xE0, 0xFF) : Color.FromUInt32(b.Spec.Tint),
                b.Spec.IsLive ? 1.3 : 1.0);
            // WPF BubbleService.cs:1614-1616: the darter and freeze pickups have their own catch cue.
            PlayChaosCue(b.Spec.IsFreeze ? "freeze_catch" : b.Spec.IsDarter ? "rabbit_catch" : null, b.Spec.IsFreeze || b.Spec.IsDarter ? 0.6f : 1f);
            if (!b.Spec.IsDarter && !b.Spec.IsFreeze) PrepareFlashDelivery(b);   // WPF BubbleService.cs:4933: a treat delivers its picture
            _chaosPopped?.Invoke(b);
            RequestFrame();
        }

        /// <summary>WPF BubbleService.cs:325-340: paid DVD sweep, darters/freeze exempt.
        /// Use the existing pop/snap callbacks so payloads, score and lessons still run.</summary>
        internal static void PopChaosInRect(Rect rect)
        {
            if (Field.HoldChaos) return;
            for (int i = Field.Bubbles.Count - 1; i >= 0; i--)
            {
                if (i >= Field.Bubbles.Count) continue;
                var b = Field.Bubbles[i];
                // WPF BubbleService.cs:4652-4660: instant sweeps cannot end Tease or Brittle.
                if (b.Popping || b.Spec == null || b.Spec.IsDarter || b.Spec.IsFreeze || b.Spec.IsTease || b.Spec.IsBrittle) continue;
                if (!rect.Intersects(new Rect(b.X, b.Y, b.Size, b.Size))) continue;
                if (IsShielded(b)) { BounceShield(b); continue; }
                if (b.IsLiveThreat)
                {
                    // WPF ChaosDvdOverlay.cs:390 -> BubbleService.cs:4696: a swept live snap bursts too.
                    if (b.Snap()) { SnapBurst(b); Field.ChaosDefused?.Invoke(b); RequestFrame(); }
                }
                else PopChaos(b);
            }
        }

        /// <summary>WPF BubbleService.cs:4686-4696: live snap burst in SnapColor at 1.3.</summary>
        static void SnapBurst(AmbientBubble b)
        {
            var snapScale = b.Screen >= 0 && b.Screen < Windows.Count ? Windows[b.Screen].Scaling : 1;
            ChaosSkiaFxOverlay.Burst(new Point(b.CenterX * snapScale, b.CenterY * snapScale),
                Color.FromRgb(0x7A, 0xE0, 0xFF), 1.3);
        }

        /// <summary>WPF BubbleService.AnyDarterIntersects (:1963): a live rabbit's box touches <paramref name="rect"/>
        /// (desktop DIPs). A read only, so the Intrusive Thoughts split never pops or pays anything.</summary>
        internal static bool AnyDarterIntersects(Rect rect)
        {
            foreach (var b in Field.Bubbles)
                if (!b.Popping && b.Spec is { IsDarter: true } && rect.Intersects(new Rect(b.X, b.Y, b.Size, b.Size))) return true;
            return false;
        }

        /// <summary>WPF ChaosSfx.ResolvePath (ChaosSfx.cs:51-59): ModResourceResolver.ResolveAudioPath("chaos/{name}.mp3").</summary>
        internal static string ChaosCuePath(string name) => Platform.SoundPath.Resolve($"chaos/{name}.mp3");

        /// <summary>WPF PlayChaosCue/PlayCue (BubbleService.cs:2135-2155): the chaos cue at
        /// (master x bubbles)^1.5 x scale, or PlayPopSound(false) when the cue is absent (or null): the
        /// plain pop through the mod resolver, never a skin's clip.</summary>
        internal static void PlayChaosCue(string? name, float scale)
        {
            var s = CoreSettings.Current;
            var vol = (float)Math.Pow(s.MasterVolume / 100f * (s.BubblesVolume / 100f), 1.5);
            var cue = name == null ? "" : ChaosCuePath(name);
            if (cue.Length > 0 && File.Exists(cue)) { CoreAudio.PlayOneShot(cue, Math.Min(vol * scale, 1f), "chaos-cue"); return; }
            var pop = ResolvePopSound(false, false, Field.Random).Path;
            if (File.Exists(pop)) CoreAudio.PlayOneShot(pop, Math.Min(vol, 1f), "bubble-pop");
        }

        /// <summary>WPF AwardAmbientPop, head half: sound, XP, quest credit.</summary>
        internal static void Pop(AmbientBubble b) => Pop(b, 1f);

        internal static void Pop(AmbientBubble b, float volumeMultiplier)
        {
            if (b.Popping || b.ClaimedByAvatar) return;   // WPF BubbleService.cs:4647-4659.
            if (b.Spec != null && !b.AmbientTrigger) { PopChaos(b); return; }
            // WPF :4839: a paused chaos run swallows every pop of a spec'd bubble, a dashboard trigger bubble's included.
            if (b.Spec != null && Field.HoldChaos) return;
            PrepareFlashDelivery(b);
            // WPF Bubble.Pop :4890: a trigger bubble's pop flashes its variant's word before the reward and the payload.
            if (b.AmbientTrigger && b.Spec != null)
                AmbientLabel(b, ConditioningControlPanel.Services.Chaos.ChaosBubbleVariants.PopWordFor(b.Spec.VariantId), Color.FromUInt32(b.Spec.Tint));
            var s = CoreSettings.Current;
            bool guardStop = _running && FrothOn;
            bool Stopped() => guardStop && !_running;
            var parts = Field.FrothTakeParts(b);
            var paid = Field.Pop(b, s);
            DisposeBubbleClip(b);
            if (Stopped()) return;
            // WPF BubbleService.cs:1111, :4456-4472: a paid lucky pop with perk visuals gets a gold glow,
            // skipped on the Performance tier and capped by it otherwise, sampled once at the pop.
            var tier = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier;
            if (b.Lucky && PerkEffectsRules.ShowsVisuals(s.PerkEffects) && global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowGlow(tier))
                b.LuckyGlowBlur = Math.Min(50, global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.MaxGlowBlurRadius(tier));
            if (paid > 0) CoreProgression.AddXP(paid, "Bubble");
            if (Stopped()) return;
            if (b.AmbientTrigger && b.Spec?.Payload is { } payload) BubblePayloadHost.Run(payload);
            if (Stopped()) return;
            XpBudgetChanged?.Invoke();
            if (Stopped()) return;
            App.NoteFeatureUsed(ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.FeatureBubbles);   // WPF OnBubblePopped
            if (Stopped()) return;
            var master = s.MasterVolume / 100f;
            var vol = (float)Math.Pow(master * (s.BubblesVolume / 100f), 1.5);
            var (path, chime) = ResolvePopSound(b.Lucky, s.SuppressPerkNotifications, Field.Random, b.PopSkin ?? b.Skin, s.BubbleClassicPop,
                Platform.WinterSounds.PlaysBaublePops);
            if (chime) vol *= 0.35f;
            vol *= volumeMultiplier;
            if (File.Exists(path)) CoreAudio.PlayOneShot(path, Math.Min(vol, 1f), "bubble-pop");
            App.Achievements?.TrackBubblePopped();   // WPF BubbleService.cs:1117
            if (Stopped()) return;
            try { App.Quests?.TrackBubblePopped(); } catch (Exception ex) { Log.Debug("bubble quest credit: {E}", ex.Message); }
            if (Stopped()) return;
            // WPF BubbleService.cs:1140-1142: the red one popped. +5:00 on the tab, but only when the player
            // popped it; the companion's egg, chains and sweeps book nothing.
            NoteNatashaEnd(b);
            _ = CoreHaptics.Service?.BubblePopAsync();   // WPF BubbleService.cs:1089
            if (Stopped()) return;
            try { Popped?.Invoke(); } catch (Exception ex) { Log.Debug("bubble popped handler: {E}", ex.Message); }   // WPF OnBubblePopped
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Note("pop");
            if (Stopped()) return;
            // WPF BubbleService.Froth.cs:185-245 pays the carrier first, then each part.
            // A pop callback can close the host; never launch another part after that stop.
            int flashes = b.AmbientTrigger && b.Spec?.Payload != null ? 1 : 0;
            foreach (var part in parts)
            {
                int partPaid = Field.Pop(part, s);
                if (Stopped()) return;
                if (partPaid > 0) CoreProgression.AddXP(partPaid, "Bubble");
                if (Stopped()) return;
                if (part.AmbientTrigger && part.Spec?.Payload is { } partPayload && flashes++ < FrothRules.MaxPictures)
                {
                    // WPF BubbleService.Froth.cs:231-237: a part's picture (its pick, even if the face never
                    // loaded) leaves from the carrier's centre.
                    // Only the pick (WPF part.FacePath != null); a payload with no pick fires as it is, no origin.
                    if (!RemoteAllowed) RevokeRemote(part);
                    if (partPayload is FlashPayload partFlash && part.FlashFacePath is { } partPicture)
                    {
                        partFlash.ImagePath = partPicture;
                        var c = CenterPx(b);
                        partFlash.OriginPx = (c.X, c.Y);
                        partFlash.FaceDiameterPx = b.FrothRadius * ScaleFor(b);
                    }
                    BubblePayloadHost.Run(partPayload);
                }
                if (Stopped()) return;
                XpBudgetChanged?.Invoke();
                if (Stopped()) return;
                App.Achievements?.TrackBubblePopped();
                try { App.Quests?.TrackBubblePopped(); } catch (Exception ex) { Log.Debug("Froth quest credit: {E}", ex.Message); }
                if (Stopped()) return;
                try { Popped?.Invoke(); } catch (Exception ex) { Log.Debug("Froth popped handler: {E}", ex.Message); }
                ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Note("pop");   // WPF: OnBubblePopped once per part
                if (Stopped()) return;
            }
            // WPF OnFrothPopped (BubbleService.Froth.cs:200) blasts only an IsFrothKind bubble (:321-322): plain or a picture
            // trigger, and never the red one.
            if (FrothOn && !b.IsNatasha && (b.Spec == null || (b.AmbientTrigger && b.Spec.VariantId == "flash")))
            {
                double scale = ScaleFor(b), radius = b.FrothRadius * scale, fresh = FrothFresh * scale;
                double reach = FrothRules.Chains(radius, fresh) ? FrothRules.Reach(radius) * FrothOptions.ReachFactor(s.FrothPopReach) : 0;
                try
                {
                    lock (SteamOverlay.Gate)
                        SuperStageHost.Stage.Blast(new Blast(b.CenterX * scale, b.CenterY * scale, reach,
                            radius * FrothRules.HoleRadii, FrothRules.Ripe(radius, fresh) ? BlastKind.RipePop : BlastKind.BubblePop));
                }
                catch (Exception ex) { Log.Debug("Froth blast: {E}", ex.Message); }   // WPF OnFrothPopped
            }
        }

        // WPF BubbleService.cs:2191-2236: mod audio, perk opt-out and missing-chime fallback.
        // WPF BubbleService.cs:2275-2285: a skinned bubble plays one of its own three clips (BubbleSkinSounds),
        // soap and unknown skins the three pops, a skin clip missing on disk falls back to them, and the
        // Classic pop sound switch (BubbleClassicPop) gives every skin the original pop.
        // WPF BubbleService.cs:2278 (7.4.5): with the winter sounds started (WinterSounds.PlaysBaublePops, true from app
        // start) a Baubles pop plays NO pop of its own, because the winter sounds were to play it from SeasonCues.
        // BaublePopped; nothing on WPF raises that cue (BubbleLayer.Skins.Baubles.cs:130 has no caller), so a Baubles
        // pop is silent there unless it is a lucky chime or Classic pop is on. An empty path here plays nothing.
        internal static (string Path, bool Chime) ResolvePopSound(bool lucky, bool suppressed, Random random,
            string? skin = null, bool classicPop = false, bool winterPlaysBaubles = false)
        {
            // WPF ModResourceResolver.ResolveAudioPath: the mod's cue, then the install folder, then a content pack.
            static string Resolve(string cue) => Platform.SoundPath.Resolve(cue);
            if (lucky && !suppressed)
            {
                var chime = Resolve($"chime{random.Next(1, 4)}.mp3");
                if (File.Exists(chime)) return (chime, true);
            }
            if (classicPop) skin = null;
            else if (skin == ConditioningControlPanel.BubbleCore.BubbleSkinIds.Baubles && winterPlaysBaubles) return (string.Empty, false);
            var clips = ConditioningControlPanel.BubbleCore.BubbleSkinSounds.PopClips(skin);
            var pop = Resolve(clips[random.Next(clips.Count)]);
            if (!File.Exists(pop) && ConditioningControlPanel.BubbleCore.BubbleSkinSounds.HasOwnPop(skin))
            {
                var soap = ConditioningControlPanel.BubbleCore.BubbleSkinSounds.SoapPops;
                pop = Resolve(soap[random.Next(soap.Count)]);
            }
            return (pop, false);
        }

        internal static void OnFrame(TimeSpan now)
        {
            _pending = false;
            if (!_running || Windows.Count == 0) return;
            // WPF OnChaosRendering (:883-893): during a run every frame gap feeds the perf governor.
            if (_chaosPopped != null)
            {
                if (_lastChaosFrame is { } lastFrame) ChaosRunHost.Perf.OnFrameGap((now - lastFrame).TotalMilliseconds);
                _lastChaosFrame = now;
            }
            else _lastChaosFrame = null;
            // WPF OnAnimationRenderTick: one logical step per >= 30 ms, re-based to the real frame
            // time so a late frame drops rather than bursting catch-up steps.
            if (_lastStep is not { } last || (now - last).TotalMilliseconds >= AmbientBubbleField.StepMs)
            {
                double frothDt = _lastStep is { } previous ? (now - previous).TotalSeconds : AmbientBubbleField.StepMs / 1000;
                _lastStep = now;
                var t0 = Stats ? Stopwatch.GetTimestamp() : 0;
                if (Environment.TickCount64 - _frothAsked >= 1000) RefreshFroth();
                StepFrothNow(frothDt);
                StepNatasha();   // WPF AnimateFrame :3903: a press held on the red bubble fills the mint ring
                StepChaosField();
                StepSkins();
                Egg.Scan();
                PruneTeaseFaces();
                TickChaosRipples();
                StepPlayerRipples();
                TickChaosResidues();
                ChaosRunHost.RefreshRippleInput();
                SyncAll();
                if (!_running) return;
                if (Stats) Sample(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                if (Field.Bubbles.Count == 0 && ChaosRipples.Count == 0 && PlayerRipples.Count == 0
                    && ChaosResidues.Count == 0 && SkinBursts.Count == 0)
                {
                    _lastStep = null;
                    _lastChaosFrame = null;   // a parked chain is idle, not a stalled render thread
                    if (_oneShotWindows && _chaosPopped == null) Stop(force: false, stopPayloads: false);
                    return;
                }   // idle until the next spawn
            }
            RequestFrame();
        }

        internal static void StepChaosField()
        {
            SteerRabbits();
            Field.Step();
            PullField();
            TickBoundPairs();
            if (Field.HoldChaos) return;
            StepRabbitTrails();
            TickDarterSweeps();
            foreach (var b in Field.Bubbles)
            {
                if (b.Spec is not { IsEscort: true } || b.Popping || b.OrbitFrames == 0 || b.OrbitFrames % 7 != 0 || b.OrbitTarget is not { Popping: false } live) continue;
                double t = Field.Random.NextDouble();
                var a = CenterPx(b);
                var z = CenterPx(live);
                var p = new Point(a.X + (z.X - a.X) * t, a.Y + (z.Y - a.Y) * t);
                if (ChaosSkiaFxOverlay.Enabled) ChaosSkiaFxOverlay.TrailDot(p, 0.35);
                else ChaosFieldFxOverlay.TrailDot(p, 0.35);
            }
        }

        /// <summary>Per-rabbit trails (WPF Bubble._trailPts).</summary>
        internal static readonly Dictionary<AmbientBubble, ChaosRabbitTrails> RabbitTrails = new();
        /// <summary>Per darter: its age in field steps (WPF _telegraphRemainingMs: no trail while telegraphing).</summary>
        internal static readonly Dictionary<AmbientBubble, int> RabbitTrailSteps = new();

        /// <summary>WPF BubbleService.cs:4126-4153: every rabbit records a point each ~40 DIPs (22 under Skia)
        /// while Tail-Plug holds, GG sweepers always (amber, min 0.5 s); each point is mirrored as a trail spark;
        /// silent while telegraphing or popping, held while the field is frozen.
        /// WPF :1763-1780: with Tail-Plug on, a treat or live bubble within 46 px of a trail point pops.</summary>
        internal static void StepRabbitTrails()
        {
            if (Field.HoldChaos || Field.FreezeChaos) return;
            double trailSec = ChaosRunHost.State?.RabbitTrailSec ?? 0;
            var now = Field.Clock();
            bool skia = ChaosSkiaFxOverlay.Enabled;
            foreach (var b in Field.Bubbles)
            {
                if (b.Spec is not { IsDarter: true } spec || b.AmbientTrigger || b.Popping) continue;
                if (!RabbitTrails.TryGetValue(b, out var trail)) RabbitTrails[b] = trail = new ChaosRabbitTrails();
                int steps = RabbitTrailSteps.TryGetValue(b, out var n) ? n + 1 : 1;
                RabbitTrailSteps[b] = steps;
                var p = CenterPx(b);
                double life = spec.IsSweeper ? Math.Max(0.5, trailSec) : trailSec;
                bool telegraphing = steps * AmbientBubbleField.StepMs < spec.TelegraphMs;
                if (trail.Step(p.X, p.Y, ScaleFor(b), trailSec, spec.IsSweeper, telegraphing, b.Popping, skia, now) is not { } d) continue;
                if (skia) ChaosSkiaFxOverlay.TrailDot(p, life, spec.IsSweeper, d.X, d.Y);
                else ChaosFieldFxOverlay.TrailDot(p, life, warm: spec.IsSweeper);
            }
            if (RabbitTrails.Count > 0)
            {
                BubbleScratch.Clear();
                foreach (var k in RabbitTrails.Keys) if (!Field.Bubbles.Contains(k)) BubbleScratch.Add(k);
                for (int i = 0; i < BubbleScratch.Count; i++) { RabbitTrails.Remove(BubbleScratch[i]); RabbitTrailSteps.Remove(BubbleScratch[i]); }
                BubbleScratch.Clear();
            }
            if (trailSec <= 0 || RabbitTrails.Count == 0) return;
            const double r2 = 46 * 46;
            BubbleScratch.Clear();
            foreach (var (darter, trail) in RabbitTrails)
            {
                var pts = trail.Points;
                if (pts.Count == 0) continue;
                foreach (var b in Field.Bubbles)
                {
                    if (b.Popping || b.Spec is not { IsDarter: false, IsFreeze: false } || ReferenceEquals(b, darter) || BubbleScratch.Contains(b)) continue;
                    var c = CenterPx(b);
                    for (int p = 0; p < pts.Count; p++)
                    {
                        double dx = pts[p].X - c.X, dy = pts[p].Y - c.Y;
                        if (dx * dx + dy * dy <= r2) { BubbleScratch.Add(b); break; }
                    }
                }
            }
            if (BubbleScratch.Count == 0) return;
            // Copy out: a pop can re-enter code that reuses the scratch list (E-Stim chains, ambient triggers).
            var hits = BubbleScratch.ToArray();
            BubbleScratch.Clear();
            foreach (var b in hits)
            {
                if (!Field.Bubbles.Contains(b)) continue;
                if (b.AmbientTrigger) Pop(b); else PopChaos(b);
            }
        }

        private static void SyncAll()
        {
            for (var i = 0; i < Windows.Count; i++)
            {
                if (!Windows[i].Sync())
                {
                    Stop(force: true);
                    return;
                }
            }
        }

        private static void Sample(double ms)
        {
            _statSum += ms; _statN++; _statBubbles += Field.Bubbles.Count;
            // Disc input regions send about one native rect per pixel row per bubble.
            var rects = 0;
            foreach (var w in Windows) rects += w.InputRectCount;
            _statRects += rects;
            if (rects > _statRectMax) _statRectMax = rects;
            if (ms > _statMax) _statMax = ms;
            if (StatClock.Elapsed.TotalSeconds < 10) return;
            Console.WriteLine(FormattableString.Invariant(
                $"[Bubbles] {_statN} steps, avg {(double)_statBubbles / _statN:F1} bubbles, step+sync mean {_statSum / _statN:F3} ms, max {_statMax:F3} ms, input rects mean {(double)_statRects / _statN:F0} max {_statRectMax}, gen0 GCs {GC.CollectionCount(0)}"));
            _statSum = _statMax = 0; _statN = _statBubbles = _statRectMax = 0; _statRects = 0;
            StatClock.Restart();
        }
    }

    /// <summary>One screen of the field: draws its bubbles (WPF Bubble visuals: bubble.png, or the
    /// gradient ellipse fallback, scaled and rotated about the centre at the pop fade) and takes
    /// presses only inside their hit discs.</summary>
    internal sealed class BubbleOverlayWindow : Window
    {
        private static readonly IBrush FallbackFill = new ImmutableRadialGradientBrush(
            new[]
            {
                new ImmutableGradientStop(0, Color.FromArgb(180, 200, 220, 255)),
                new ImmutableGradientStop(1, Color.FromArgb(80, 255, 255, 255)),
            },
            radiusX: new RelativeScalar(0.5, RelativeUnit.Relative),
            radiusY: new RelativeScalar(0.5, RelativeUnit.Relative));
        private static readonly IPen FallbackPen = new ImmutablePen(Brushes.White, 2);
        private static readonly IBrush TeaseBack = new ImmutableSolidColorBrush(Color.FromRgb(0x14, 0x07, 0x0C));
        private static readonly IBrush TeaseEdge = new ImmutableRadialGradientBrush(
            new[]
            {
                new ImmutableGradientStop(.8, Colors.White),
                new ImmutableGradientStop(1, Colors.Transparent),
            },
            radiusX: new RelativeScalar(0.5, RelativeUnit.Relative),
            radiusY: new RelativeScalar(0.5, RelativeUnit.Relative));
        private static readonly IBrush TeaseShine = new ImmutableLinearGradientBrush(
            new[]
            {
                new ImmutableGradientStop(0, Color.FromArgb(150, 255, 255, 255)),
                new ImmutableGradientStop(.7, Colors.Transparent),
            },
            startPoint: new RelativePoint(0, 0, RelativeUnit.Relative),
            endPoint: new RelativePoint(1, 1, RelativeUnit.Relative));
        /// <summary>WPF BubbleService.cs:2533-2550, :3551-3565 (hand-ported from #4599): the glassy
        /// specular highlight on a plain chaos bubble while the Skia FX layer is on. Variant sprites
        /// bring their own art; ambient bubbles keep their bubble.png highlights.</summary>
        private static readonly IBrush ChaosShine = new ImmutableRadialGradientBrush(
            new[]
            {
                new ImmutableGradientStop(0, Color.FromArgb(190, 255, 255, 255)),
                new ImmutableGradientStop(0.5, Color.FromArgb(70, 255, 255, 255)),
                new ImmutableGradientStop(1, Color.FromArgb(0, 255, 255, 255)),
            },
            center: new RelativePoint(0.34, 0.27, RelativeUnit.Relative),
            gradientOrigin: new RelativePoint(0.34, 0.27, RelativeUnit.Relative),
            radiusX: new RelativeScalar(0.32, RelativeUnit.Relative),
            radiusY: new RelativeScalar(0.32, RelativeUnit.Relative));
        internal static bool HasChaosShine(AmbientBubble b, bool variantSprite) =>
            b.Spec != null && !variantSprite && ChaosSkiaFxOverlay.Enabled;
        private static readonly IBrush HintBack = new ImmutableSolidColorBrush(Color.FromArgb(0xA0, 0x12, 0x0A, 0x18)), HintFore = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xE2, 0xF2));
        /// <summary>WPF BubbleLayer.cs:380-388 (the default compositor path): 3.5 DIP, dashed 3 on 2 off in DIPs. A dash
        /// style here counts in pen widths, so the 3 and 2 are divided by 3.5.</summary>
        internal static readonly IPen ShieldPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x9C, 0xE8, 0xFF)), 3.5,
            dashStyle: new ImmutableDashStyle(new[] { 3.0 / 3.5, 2.0 / 3.5 }, 0));
        private static readonly Dictionary<(uint, double), IPen> FuseCache = new();
        /// <summary>WPF BubbleService.cs:5169 StrokeThickness 5 (BubbleLayer.cs:355 5 x dpi): the live bubble's fuse ring.</summary>
        internal const double FuseRingDip = 5;
        /// <summary>WPF BubbleService.cs:5292 StrokeThickness 4 (BubbleLayer.cs:409 4 x dpi): the rabbit's telegraph ring.</summary>
        internal const double TelegraphRingDip = 4;
        private static readonly Dictionary<(uint, double), ValueTuple<IBrush>> TintCache = new();   // one brush per tint and Froth size, kept in a tuple as the old (fill, pen) pair was

        /// <summary>One pen per ring colour+opacity (a few hundred at most), so the render pass stays allocation-free.</summary>
        internal static IPen RingPen(uint argb, double thickness)
        {
            var key = (argb, Math.Round(thickness, 3));
            if (FuseCache.TryGetValue(key, out var p)) return p;
            return FuseCache[key] = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromUInt32(argb)), key.Item2);
        }

        /// <summary>One fill + pen per variant tint, built once (the render pass stays allocation-free).</summary>
        /// <summary>WPF tint overlay (BubbleLayer.cs:277-288): a radial gradient of the spec tint at alpha 150 to 90, centred at
        /// (0.35, 0.30) of the sprite and as wide as the body (half the sprite times the Froth size). Relative to the body's
        /// box, so one immutable brush per tint and Froth size.</summary>
        internal static IBrush TintGradient(uint argb, double frothScale)
        {
            var froth = Math.Round(Math.Max(frothScale, 0.01), 2);
            if (TintCache.TryGetValue((argb, froth), out var cached)) return cached.Item1;
            var c = Color.FromUInt32(argb);
            var centre = new RelativePoint(0.5 - 0.15 / froth, 0.5 - 0.20 / froth, RelativeUnit.Relative);
            IBrush brush = new ImmutableRadialGradientBrush(new[]
                {
                    new ImmutableGradientStop(0, Color.FromArgb(150, c.R, c.G, c.B)),
                    new ImmutableGradientStop(1, Color.FromArgb(90, c.R, c.G, c.B)),
                }, 1, null, null, GradientSpreadMethod.Pad, centre, centre,
                new RelativeScalar(0.5, RelativeUnit.Relative), new RelativeScalar(0.5, RelativeUnit.Relative));
            TintCache[(argb, froth)] = new ValueTuple<IBrush>(brush);
            return brush;
        }
        /// <summary>WPF paints the tint at 0.55 of the bubble's opacity.</summary>
        internal const double TintOpacity = 0.55;

        internal readonly int Index;
        internal readonly PixelRect Bounds;
        internal readonly double Scaling;
        internal PixelRect[] Rects = new PixelRect[64];
        internal int InputRectCount { get; private set; }
        private int _lastCount = -1;
        private readonly Layer _layer;
        private SharedOverlayHost.Lease? _stage;
        private bool _stageInputHooked;
        internal bool HostedOnDemand;
        internal Window? StageWindow { get; private set; }
        /// <summary>Cached (no per-frame closure); a closed window's late frame is ignored.</summary>
        internal readonly Action<TimeSpan> FrameCallback;
        private readonly Func<int, int, bool> _hitsPixel;

        /// <summary>--render-all only: two bubbles on a grey backdrop (the proof PNG has no desktop).</summary>
        internal BubbleOverlayWindow() : this(0, new PixelRect(0, 0, 1280, 720), 1)
        {
            Width = 1280;
            Height = 720;
            Background = Brushes.DimGray;
            BubbleOverlay.Image ??= Helpers.ModArt.TryLoad("bubble.png");
            if (!BubbleOverlay.IsRunning && BubbleOverlay.Field.Bubbles.Count == 0)
            {
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 300, Y = 250, Size = 200, Angle = 20 });
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 750, Y = 300, Size = 240, Popping = true, Scale = 1.4, Fade = 0.5 });
                // Super Froth: two that touched became one ripe bubble with its gold rim.
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 950, Y = 330, Size = 180 });
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 1010, Y = 360, Size = 180 });
                for (var i = 0; i < 40; i++) BubbleOverlay.Field.StepFroth(true, 0.03, 45, FrothOptions.MaxSizeDefault, _ => { });
            }
        }

        public BubbleOverlayWindow(int index, PixelRect bounds, double scaling, bool topmost = true)
        {
            Index = index;
            Bounds = bounds;
            Scaling = scaling;
            WindowDecorations = WindowDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            Topmost = topmost;
            ShowInTaskbar = false;
            ShowActivated = false;
            CanResize = false;
            Content = _layer = new Layer(this);
            Closed += (_, _) => ReleaseStage(restore: false);
            _hitsPixel = HitsPixel;
            FrameCallback = now => { if (BubbleOverlay.IsFrameOwner(this)) BubbleOverlay.OnFrame(now); };
            PointerPressed += OnPressed;
            PointerEntered += (_, e) => UpdateHover(e);
            PointerMoved += (_, e) => { UpdateHover(e); OnHold(e, true); };
            PointerExited += (_, _) => BubbleOverlay.ClearHover(Index);
            PointerReleased += (_, e) => OnHold(e, false);
            // WPF polls the physical button (BubbleService.cs:545): a release the window never saw
            // (alt-tab, compositor grab) still breaks the hold.
            PointerCaptureLost += (_, _) =>
            {
                if (!BubbleOverlay.Field.Held) return;
                BubbleOverlay.NatashaHoldLost();   // not a let-go the player made: the red hold books nothing
                BubbleOverlay.PointerHold(false, BubbleOverlay.Field.CursorX, BubbleOverlay.Field.CursorY);
            };
        }

        /// <summary>WPF BubbleService.cs:3544: under the unified host the drawing rides the shared stage at
        /// <see cref="CompositorLayers.Bubbles"/>; this window keeps its native input region and pointer
        /// capture. Off, a stage for another rect, a refused stage: the classic drawing stays here.</summary>
        internal bool TryHost(bool enabled, PixelRect stageBounds)
        {
            if (!enabled || stageBounds != Bounds || _stage != null) return false;
            var lease = SharedOverlayHost.Acquire(stageBounds);
            if (lease == null) return false;
            if (TopLevel.GetTopLevel(lease.Canvas) is not Window stage) { lease.Dispose(); return false; }
            Content = null;
            _layer.ZIndex = CompositorLayers.Bubbles;
            lease.Canvas.Children.Add(_layer);
            (_stage, StageWindow) = (lease, stage);
            // Windows: keep WS_EX_NOACTIVATE even while SetInputRects clears WS_EX_TRANSPARENT over a bubble.
            X11Overlay.SetPassive(stage);
            stage.Closed += StageClosed;
            stage.ScalingChanged += OnStageScalingChanged;
            return true;
        }

        private void OnStageScalingChanged(object? sender, EventArgs e) => _layer.InvalidateVisual();

        private void StageClosed(object? sender, EventArgs e) => ReleaseStage(restore: !HostedOnDemand);

        private void OnStagePressed(object? sender, PointerPressedEventArgs e)
        {
            if (StageWindow is not { } sw) return;
            HandlePressed(sw, e);
        }
        private void OnStageEntered(object? sender, PointerEventArgs e) { if (StageWindow is { } sw) UpdateHover(sw, e); }
        private void OnStageMoved(object? sender, PointerEventArgs e) { if (StageWindow is { } sw) { UpdateHover(sw, e); OnHold(sw, e, true); } }
        private void OnStageExited(object? sender, PointerEventArgs e) => BubbleOverlay.ClearHover(Index);
        private void OnStageReleased(object? sender, PointerReleasedEventArgs e) { if (StageWindow is { } sw) OnHold(sw, e, false); }
        private void OnStageCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!BubbleOverlay.Field.Held) return;
            BubbleOverlay.NatashaHoldLost();
            BubbleOverlay.PointerHold(false, BubbleOverlay.Field.CursorX, BubbleOverlay.Field.CursorY);
        }

        private bool AcquireOnDemandStage()
        {
            if (_stage != null) return true;
            if (!BubbleOverlay.OnDemandStageAllowed) return false;   // Sync falls back to this override-redirect window
            var lease = SharedOverlayHost.Acquire(Bounds);
            if (lease == null) return false;
            if (lease.WmManaged) { lease.Dispose(); return false; }   // a stage born in a Free Desktop run, kept open by another lease
            if (TopLevel.GetTopLevel(lease.Canvas) is not Window stage) { lease.Dispose(); return false; }
            if (ReferenceEquals(Content, _layer)) Content = null;
            _layer.ZIndex = CompositorLayers.Bubbles;
            lease.Canvas.Children.Add(_layer);
            (_stage, StageWindow) = (lease, stage);
            // Windows: keep WS_EX_NOACTIVATE even while SetInputRects clears WS_EX_TRANSPARENT over a bubble.
            X11Overlay.SetPassive(stage);
            stage.Closed += StageClosed;
            stage.ScalingChanged += OnStageScalingChanged;
            stage.PointerPressed += OnStagePressed;
            stage.PointerEntered += OnStageEntered;
            stage.PointerMoved += OnStageMoved;
            stage.PointerExited += OnStageExited;
            stage.PointerReleased += OnStageReleased;
            stage.PointerCaptureLost += OnStageCaptureLost;
            _stageInputHooked = true;
            return true;
        }

        /// <summary>Stage closed under a live run: draw classically again. Own close: drop only this lease.</summary>
        internal void ReleaseStage(bool restore)
        {
            if (_stage is not { } lease) return;
            var stage = StageWindow!;
            stage.Closed -= StageClosed;
            stage.ScalingChanged -= OnStageScalingChanged;
            if (_stageInputHooked)
            {
                _stageInputHooked = false;
                stage.PointerPressed -= OnStagePressed;
                stage.PointerEntered -= OnStageEntered;
                stage.PointerMoved -= OnStageMoved;
                stage.PointerExited -= OnStageExited;
                stage.PointerReleased -= OnStageReleased;
                stage.PointerCaptureLost -= OnStageCaptureLost;
                SharedOverlayHost.SetInputRects(stage, this, Rects, 0);   // a clickable flash may still hold its rects
            }
            (_stage, StageWindow) = (null, null);
            lease.Canvas.Children.Remove(_layer);
            if (restore) { Content = _layer; _layer.InvalidateVisual(); }
            lease.Dispose();
        }

        /// <summary>Global bubble DIPs (screen px / scaling) to this window's DIPs.</summary>
        private double K => Scaling / (StageWindow?.RenderScaling is > 0 and var s ? s : RenderScaling);

        /// <summary>WPF: left or right press on a bubble pops it (topmost first); a miss passes through.</summary>
        private void OnPressed(object? sender, PointerPressedEventArgs e) => HandlePressed(this, e);

        private void HandlePressed(Window source, PointerPressedEventArgs e)
        {
            var button = e.GetCurrentPoint(source).Properties.PointerUpdateKind;
            if (button is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)) return;

            var p = e.GetPosition(source);
            var rs = source.RenderScaling;
            var b = BubbleOverlay.Field.HitTest(Index, (Bounds.X + p.X * rs) / Scaling, (Bounds.Y + p.Y * rs) / Scaling);
            if (b == null) return;
            if (b.Spec != null && button == PointerUpdateKind.RightButtonPressed &&
                ChaosRunHost.OnBubbleRightDown(new Point(Bounds.X + p.X * rs, Bounds.Y + p.Y * rs),
                    source.Screens.Primary?.Scaling ?? 1))
            {
                e.Handled = true;
                return;
            }
            BubbleOverlay.Press(b, (Bounds.X + p.X * rs) / Scaling, (Bounds.Y + p.Y * rs) / Scaling);
            e.Handled = true;
        }

        private void UpdateHover(PointerEventArgs e) => UpdateHover(this, e);

        private void UpdateHover(Window source, PointerEventArgs e)
        {
            var p = e.GetPosition(source);
            var rs = source.RenderScaling;
            BubbleOverlay.SetHover(Index, (Bounds.X + p.X * rs) / Scaling, (Bounds.Y + p.Y * rs) / Scaling);
        }

        /// <summary>The press is captured, so the hold's moves and release land here (WPF TickChannel reads them).</summary>
        private void OnHold(PointerEventArgs e, bool held) => OnHold(this, e, held);

        private void OnHold(Window source, PointerEventArgs e, bool held)
        {
            if (!BubbleOverlay.Field.Held) return;
            var p = e.GetPosition(source);
            var rs = source.RenderScaling;
            BubbleOverlay.PointerHold(held, (Bounds.X + p.X * rs) / Scaling, (Bounds.Y + p.Y * rs) / Scaling);
        }

        // On Windows WS_EX_TRANSPARENT depends on one cursor pixel, never on a full
        // rasterised disc. Use the same DIP conversion and hit test as HandlePressed.
        internal bool HitsPixel(int x, int y)
        {
            if ((uint)x >= (uint)Bounds.Width || (uint)y >= (uint)Bounds.Height) return false;
            var px = (Bounds.X + x) / Scaling;
            var py = (Bounds.Y + y) / Scaling;
            foreach (var b in BubbleOverlay.Field.Bubbles)
                if (AcceptsInput(b) && b.Contains(px, py)) return true;
            return false;
        }

        private bool AcceptsInput(AmbientBubble b) =>
            b.Screen == Index && b.Clickable && !b.Popping && !b.ClaimedByAvatar && b.Size > 0;

        private void BuildInputRects()
        {
            var n = 0;
            var bubbles = BubbleOverlay.Field.Bubbles;
            for (var i = 0; i < bubbles.Count; i++)
            {
                var b = bubbles[i];
                if (!AcceptsInput(b)) continue;
                // WPF BubbleService.cs:661/:3023-3027: the shared-host hook tests a physical-pixel disc;
                // :581 and :3013 exclude non-clickable and popping bubbles.
                // X11 needs a union of rectangles: rasterise each
                // physical pixel row, clipped to this screen. Keep the buffer across frames.
                var cx = b.CenterX * Scaling - Bounds.X;
                var cy = b.CenterY * Scaling - Bounds.Y;
                var r = b.HitSize * b.FrothShown * Scaling / 2;   // WPF hit disc, not the sprite (#3500); a merged bubble's grown disc
                var first = Math.Max(0, (int)Math.Ceiling(cy - r));
                var last = Math.Min(Bounds.Height - 1, (int)Math.Floor(cy + r));
                for (var y = first; y <= last; y++)
                {
                    var dy = y - cy;
                    var half = Math.Sqrt(Math.Max(0, r * r - dy * dy));
                    var left = Math.Max(0, (int)Math.Ceiling(cx - half));
                    var right = Math.Min(Bounds.Width - 1, (int)Math.Floor(cx + half));
                    // Round trips through mixed-DPI global DIPs can differ by an ULP at the
                    // radius. Use the same predicate as the press handler at the endpoints.
                    bool Hit(int x) => b.Contains((Bounds.X + x) / Scaling, (Bounds.Y + y) / Scaling);
                    if (left > 0 && Hit(left - 1)) left--;
                    if (right < Bounds.Width - 1 && Hit(right + 1)) right++;
                    while (left <= right && !Hit(left)) left++;
                    while (right >= left && !Hit(right)) right--;
                    if (left > right) continue;
                    var rect = new PixelRect(left, y, right - left + 1, 1);
                    // Coalesce identical adjacent rows (especially useful for small bubbles).
                    if (n > 0 && Rects[n - 1] is var prev && prev.X == rect.X && prev.Width == rect.Width && prev.Bottom == y)
                        Rects[n - 1] = new PixelRect(prev.X, prev.Y, prev.Width, prev.Height + 1);
                    else
                    {
                        if (n == Rects.Length) Array.Resize(ref Rects, Rects.Length * 2);
                        Rects[n++] = rect;
                    }
                }
            }
            InputRectCount = n;
        }

        /// <summary>Refresh the click region and repaint the live field. A refused fallback stops the run.</summary>
        internal bool Sync()
        {
            var target = HostedOnDemand ? StageWindow : this;
            var handle = target?.TryGetPlatformHandle();
            var poll = X11Overlay.BackendOf(handle) == OverlayBackend.Win32;
            if (poll) InputRectCount = 0;
            else BuildInputRects();
            var drawn = HasBubbles() || BubbleOverlay.HasSkinFx(Index);
            if (HostedOnDemand)
            {
                if (!drawn)
                {
                    if (_stage != null) ReleaseStage(restore: false);
                    _lastCount = 0;
                    return true;
                }
                // A Chaos run began while ambient bubbles rode the stage: the run's bubbles take their own window
                // (OnDemandStageAllowed), so lifting them over a video never lifts the tint and spiral with them.
                if (_stage != null && !BubbleOverlay.OnDemandStageAllowed) ReleaseStage(restore: false);
                if (_stage == null && !AcquireOnDemandStage())
                {
                    // On a transition use the full shape for the pre-map check on the new window.
                    if (poll) BuildInputRects();
                    // Stage refused mid-run: fall back to showing this classic window only if click-through is accepted.
                    if (!IsVisible && !BubbleOverlay.ConfigureWindow(this, InputRectCount))
                    {
                        Log.Warning("Bubbles: the platform refused a click-through topmost overlay window; skipped");
                        return false;
                    }
                    HostedOnDemand = false;
                    if (!ReferenceEquals(Content, _layer)) Content = _layer;
                    if (!IsVisible) Show();
                    X11Overlay.SetInputRects(this, Rects, InputRectCount);
                    _layer.InvalidateVisual();
                    _lastCount = 1;
                    return true;
                }
                if (StageWindow is { } sw)
                {
                    SharedOverlayHost.SetInputRects(sw, this, Rects, InputRectCount, poll ? _hitsPixel : null);
                }
                _layer.InvalidateVisual();
                _lastCount = 1;
                return true;
            }
            if (!drawn && _lastCount == 0) return true;   // stayed empty: region already empty, nothing to repaint
            if (poll) Win32Overlay.SetInputRects(this, handle!.Handle, Rects, 0, _hitsPixel);
            else X11Overlay.SetInputRects(this, Rects, InputRectCount);
            _layer.InvalidateVisual();
            _lastCount = drawn ? 1 : 0;
            return true;
        }

        private bool HasBubbles()
        {
            foreach (var b in BubbleOverlay.Field.Bubbles) if (b.Screen == Index) return true;
            return false;
        }

        private static readonly Dictionary<(uint Color, double Blur, double Opacity), DropShadowEffect> LuckyShadows = new();
        private static readonly Dictionary<double, DropShadowEffect> EnragedShadows = new();
        internal static DropShadowEffect? GlowEffect(AmbientBubble b, double k)
        {
            // WPF Bubble.Enrage (BubbleService.cs:2756) replaces any glow with a #FF2D2D flare, blur 30 at 0.95.
            if (b.Enraged)
            {
                var blur = 30 * k;
                if (!EnragedShadows.TryGetValue(blur, out var flare))
                    EnragedShadows[blur] = flare = new DropShadowEffect { Color = Color.FromRgb(0xFF, 0x2D, 0x2D), BlurRadius = blur, OffsetX = 0, OffsetY = 0, Opacity = 0.95 };
                return flare;
            }
            var key = b.Spec?.IsSweeper == true ? (0xFFFF8A14u, 36 * k, 1.0)
                : b.Spanked ? (0xFFFF1493u, 34 * k, 1.0)
                : b.Spec is { IsDarter: true } darter ? (darter.Tint | 0xFF000000u, 26 * k, 0.9)
                : (0xFFFFD700u, b.LuckyGlowBlur * k, b.Spec?.IsGolden == true ? 0.55 : 0.8);
            if (key.Item2 <= 0) return BubbleOverlay.NatashaHalo(b, k);   // WPF :3228: the red halo only when nothing louder is on
            if (!LuckyShadows.TryGetValue(key, out var effect))
                LuckyShadows[key] = effect = new DropShadowEffect { Color = Color.FromUInt32(key.Item1), BlurRadius = key.Item2, OffsetX = 0, OffsetY = 0, Opacity = key.Item3 };
            return effect;
        }

        internal static double BrittleCrackOpacity(AmbientBubble b) => b.BrittleCrackOpacity(BubbleOverlay.Field.FreezeChaos);

        /// <summary>WPF Shatter (:4994-5002): the mimic's sprite ghosts out 0.6 -> 0 under the burst; gone with the bubble.</summary>
        internal static double BrittleGhostOpacity(AmbientBubble b) =>
            b.Spec?.IsBrittle == true && b.Popping ? 0.6 * Math.Clamp(b.Fade, 0, 1) : 0;

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AmbientBubble, Point[]> BrittleCracks = new();
        private static readonly IBrush CrackBrush = new ImmutableSolidColorBrush(Color.FromArgb(0xD8, 0xEC, 0xF7, 0xFF));
        // WPF's cold DropShadowEffect (BlurRadius 22, :5207), painted as a soft ring instead of a per-frame blur.
        // Immutable: a static brush is built on whichever thread first touches the type (StaticBrushThreadTests).
        private static readonly IBrush BrittleGlow = new ImmutableRadialGradientBrush(
            new[] { new ImmutableGradientStop(0.70, Color.FromArgb(200, 0xBF, 0xE6, 0xFF)), new ImmutableGradientStop(1.0, Color.FromArgb(0, 0xBF, 0xE6, 0xFF)) },
            center: RelativePoint.Center, gradientOrigin: RelativePoint.Center,
            radiusX: new RelativeScalar(0.5, RelativeUnit.Relative), radiusY: new RelativeScalar(0.5, RelativeUnit.Relative));

        /// <summary>WPF :5216-5236: three jagged 3-point cracks from near the centre to the rim, in units of the bubble size.</summary>
        private static Point[] NewCracks(AmbientBubble _)
        {
            var r = Random.Shared;
            var pts = new Point[9];
            for (int i = 0; i < 3; i++)
            {
                double a = r.NextDouble() * Math.PI * 2, k1 = a + (r.NextDouble() - .5) * .7, k2 = k1 + (r.NextDouble() - .5) * .7;
                pts[i * 3] = new Point(Math.Cos(a) * .12, Math.Sin(a) * .12);
                pts[i * 3 + 1] = new Point(Math.Cos(k1) * .27, Math.Sin(k1) * .27);
                pts[i * 3 + 2] = new Point(Math.Cos(k2) * .44, Math.Sin(k2) * .44);
            }
            return pts;
        }

        private sealed class Layer : Control
        {
            private readonly BubbleOverlayWindow _w;
            public Layer(BubbleOverlayWindow w) { _w = w; IsHitTestVisible = false; }

            private static readonly IBrush FreezeAura = new ImmutableRadialGradientBrush(
                new[]
                {
                    new ImmutableGradientStop(0.30, Color.FromArgb(0, 150, 210, 255)),
                    new ImmutableGradientStop(0.66, Color.FromArgb(190, 150, 210, 255)),
                    new ImmutableGradientStop(1.0, Color.FromArgb(0, 150, 210, 255)),
                },
                center: RelativePoint.Center,
                gradientOrigin: RelativePoint.Center,
                radiusX: new RelativeScalar(0.5, RelativeUnit.Relative),
                radiusY: new RelativeScalar(0.5, RelativeUnit.Relative));
            private static readonly Dictionary<(string, int), (FormattedText Text, FormattedText Shadow)> LabelCache = new();
            private static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
            private static readonly IBrush LabelShadow = new ImmutableSolidColorBrush(Colors.Black, 0.8);
            // Per layer, not static: a Geometry is a thread-bound AvaloniaObject, and a static one is built on whichever
            // thread first touches the type (StaticBrushThreadTests PartD). One per layer still saves the per-frame allocation.
            private readonly EllipseGeometry TeaseClip = new(new Rect(0, 0, 1, 1));
            private static readonly Typeface HintFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
            private static readonly Dictionary<(string, double), FormattedText> HintCache = new();
            private static readonly Dictionary<(uint, double), IPen> EchoPens = new();
            private static IPen EchoPen(uint tint, double k)
            {
                var key = (tint, Math.Round(k, 3));
                if (!EchoPens.TryGetValue(key, out var pen))
                    EchoPens[key] = pen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(110, (byte)(tint >> 16), (byte)(tint >> 8), (byte)tint)), 3 * k);
                return pen;
            }

            /// <summary>WPF variant label (BubbleService.cs:4967): white bold glyph at 30% of the bubble with a
            /// soft black shadow, centred. Cached per glyph and size so the render pass stays allocation-free
            /// (hand-ported from #3890).</summary>
            /// <summary>One picture clipped to a circle of <paramref name="edge"/> with the soft glass edge.</summary>
            private void DrawFace(DrawingContext dc, Bitmap frame, double cx, double cy, double edge, bool disc, bool shine)
            {
                if (edge <= 0) return;
                // #6404: drawn in a unit square scaled into place, so the shared TeaseClip replaces a per-frame EllipseGeometry
                var unit = new Rect(0, 0, 1, 1); var center = new Point(0.5, 0.5);
                double side = Math.Min(frame.Size.Width, frame.Size.Height);
                var src = new Rect((frame.Size.Width - side) / 2, (frame.Size.Height - side) / 2, side, side);
                using (dc.PushTransform(Matrix.CreateScale(edge, edge) * Matrix.CreateTranslation(cx - edge / 2, cy - edge / 2)))
                using (dc.PushGeometryClip(TeaseClip))
                using (dc.PushOpacityMask(TeaseEdge, unit))
                {
                    if (disc) dc.DrawEllipse(TeaseBack, null, center, 0.5, 0.5);
                    using (dc.PushOpacity(.92)) dc.DrawImage(frame, src, unit);
                    if (shine)
                        using (dc.PushOpacity(.16 + .14 * (.5 + .5 * Math.Sin(Environment.TickCount64 / 1000.0 * 5.2))))
                            dc.DrawEllipse(TeaseShine, null, center, 0.5, 0.5);
                }
            }

            internal static void DrawLabel(DrawingContext dc, string label, double cx, double cy, double size, double k)
            {
                int em = (int)Math.Round(Math.Max(14 * k, size * 0.30));
                if (!LabelCache.TryGetValue((label, em), out var t))
                    LabelCache[(label, em)] = t = (
                        new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, em, Brushes.White),
                        new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, em, LabelShadow));
                double x = cx - t.Text.Width / 2, y = cy - t.Text.Height / 2, d = 1.5 * k;
                dc.DrawText(t.Shadow, new Point(x - d, y));
                dc.DrawText(t.Shadow, new Point(x + d, y));
                dc.DrawText(t.Shadow, new Point(x, y - d));
                dc.DrawText(t.Shadow, new Point(x, y + d));
                dc.DrawText(t.Text, new Point(x, y));
            }

            public override void Render(DrawingContext dc)
            {
                var k = _w.K;
                double ox = _w.Bounds.X / _w.Scaling, oy = _w.Bounds.Y / _w.Scaling;
                var bubbles = BubbleOverlay.Field.Bubbles;
                for (var i = 0; i < bubbles.Count; i++)
                {
                    var b = bubbles[i];
                    if (b.Screen != _w.Index) continue;
                    var variantImage = BubbleOverlay.VariantImage(b.Spec);
                    var img = variantImage ?? BubbleOverlay.SpriteFor(b.PlainSprite);
                    double cx = (b.CenterX - ox) * k, cy = (b.CenterY - oy) * k, size = b.Size * k, s = b.DrawScale * b.ChannelScale * b.ResistScale * b.FrothScale;
                    // WPF SyncFrothItem: the merge wobble draws it q wide and 2 - q tall (1 = round; Gentle shallower).
                    double q = b.FrothSquash(ConditioningControlPanel.Services.Safety.GentleVisuals.On);
                    var m = Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(b.Angle * Math.PI / 180)
                          * Matrix.CreateScale(s * q, s * (2 - q)) * Matrix.CreateTranslation(cx, cy);
                    var glow = LuckyGlow(dc, b, cx, cy, size, s, k, ox, oy);
                    try
                    {
                        using (dc.PushTransform(m))
                        using (dc.PushOpacity(Math.Clamp(b.DisplayFade * b.MotionFade * b.BaseOpacity, 0, 1)))   // WPF :4522 x _baseOpacity (Blindfold)
                        {
                            // WPF BubbleService.cs:4446-4457: only the sprite carries the breathe, channel shrink and rotation; the
                            // aura, the rings, the cracks, the shine, the tint, the face and the label are its siblings and keep
                            // their own size (BubbleLayer.cs:180-415 draws them after the sprite transform is restored).
                            var flatM = m.TryInvert(out var inv) ? inv : Matrix.Identity;
                            if (b.Spec != null && BubbleOverlay.Field.FreezeChaos)
                            {
                                using (dc.PushTransform(flatM))
                                using (dc.PushOpacity(BubbleOverlay.Field.FreezeAuraOpacity))
                                    dc.DrawEllipse(FreezeAura, null, new Point(cx, cy), (size + 6 * k) / 2, (size + 6 * k) / 2);
                            }
                            if (b.Spec?.IsBrittle == true)
                            using (dc.PushTransform(flatM))
                            {
                                if (BrittleGhostOpacity(b) is > 0 and var ghostOp && ChaosArt.Resolve("bubbles", b.Spec.MimicVariantId) is { } ghost)
                                    using (dc.PushOpacity(ghostOp / Math.Max(b.DisplayFade, 0.01)))   // undo the bubble fade: the ghost runs its own 0.6 -> 0
                                        dc.DrawImage(ghost, new Rect(cx - size * .45, cy - size * .45 + 14 * k, size * .9, size * .9));
                                using (dc.PushOpacity(.6)) dc.DrawEllipse(BrittleGlow, null, new Point(cx, cy), size / 2 + 11 * k, size / 2 + 11 * k);
                            }
                            // WPF BubbleLayer.cs:226-248: a skinned bubble draws its skin and its own (tinted) sprite, or none for a skin
                            // that owns the body; once its burst draws the pop, nothing here.
                            if (b.Skin != null)
                            {
                                if (!b.SkinBodyHanded)
                                {
                                    double glass = size / 2 * BubbleOverlay.GlassOfHalf;
                                    dc.Custom(new BubbleOverlay.SkinOp(b, (Environment.TickCount64 - b.SkinStartMs) / 1000.0, BubbleOverlay.SkinMotion(),
                                        cx, cy, glass, BubbleOverlay.ArtFor(b, glass * _w.Scaling), BubbleOverlay.SkinSprite()));
                                }
                            }
                            else if (img != null) dc.DrawImage(img, new Rect(cx - size / 2, cy - size / 2, size, size));
                            else dc.DrawEllipse(FallbackFill, FallbackPen, new Point(cx, cy), size / 2 - 5, size / 2 - 5);
                            if (b.FrothRim > 0) using (dc.PushTransform(m.TryInvert(out var unscaled) ? unscaled : Matrix.Identity))
                            {
                                // WPF DrawFrothRim (BubbleLayer.cs:251-252, BubbleLayer.Froth.cs:20-31): drawn after the sprite's scale
                                // and squash are undone, a round circle of radius half x 0.9 x Scale with fixed pens, a soft 7 DIP
                                // band at 35% under a 3 DIP gold line, eased in over 400 ms.
                                using (dc.PushOpacity(b.FrothRim * 235 / 255.0))
                                {
                                    double rr = size * FrothRules.GlassOfSprite * s;
                                    var (halo, line) = FrothRimPens(k);
                                    dc.DrawEllipse(null, halo, new Point(cx, cy), rr, rr);
                                    dc.DrawEllipse(null, line, new Point(cx, cy), rr, rr);
                                }
                            }
                            BubbleOverlay.DrawNatashaWash(dc, b, cx, cy, size);   // WPF BubbleLayer.cs:254: Natasha's red blink across the body
                            using var unscaledFurniture = dc.PushTransform(flatM);
                            if (b.Spec?.IsBrittle == true)
                            {
                                var crack = BrittleCracks.GetValue(b, NewCracks);
                                var pen = new Pen(CrackBrush, 1.6 * k);
                                using (dc.PushOpacity(BrittleCrackOpacity(b)))
                                    for (int c = 0; c < crack.Length; c++)
                                        if (c % 3 != 2)
                                            dc.DrawLine(pen, new Point(cx + crack[c].X * size, cy + crack[c].Y * size),
                                                new Point(cx + crack[c + 1].X * size, cy + crack[c + 1].Y * size));
                            }
                            if (HasChaosShine(b, variantImage != null))
                                dc.DrawEllipse(ChaosShine, null, new Point(cx, cy), size / 2, size / 2);
                            if (b.Spec != null && variantImage == null)   // WPF hasTint (BubbleService.cs:3197): no tint over a variant sprite
                                using (dc.PushOpacity(TintOpacity))
                                {
                                    // WPF BubbleLayer.cs:277-288: over the sprite and the shine, under the face, unscaled and unrotated.
                                    double half = size / 2 * b.FrothScale;
                                    dc.DrawEllipse(TintGradient(b.Spec.Tint, b.FrothScale), null, new Point(cx, cy), half, half);
                                }
                            var hasFace = BubbleOverlay.TeaseFaces.TryGetValue(b, out var face);
                            Bitmap? liveClip = BubbleOverlay.TeaseClips.Count > 0
                                && BubbleOverlay.CanAnimateRemote
                                && !b.Popping
                                && BubbleOverlay.TeaseClips.TryGetValue(b, out var clip)
                                && clip.Player is not { IsDisposed: true }
                                ? clip.LiveFrame
                                : null;
                            var own = liveClip ?? (hasFace ? face.Frames[face.Animated
                                ? (int)((Environment.TickCount64 - face.Start) / face.Delay % face.Frames.Count) : 0] : null);
                            if (BubbleOverlay.FrothFaces.TryGetValue(b, out var stills))
                            {
                                // WPF BubbleLayer.Froth.cs:35-72: its own face first, then the stills it took in, circling inside the glass.
                                int count = Math.Min(FrothRules.MaxPictures, stills.Count + (own != null ? 1 : 0));
                                double glass = size * b.FrothScale * FrothRules.GlassOfSprite;
                                for (int slotIndex = 0; slotIndex < count; slotIndex++)
                                {
                                    var slot = FrothRules.PictureSlot(slotIndex, count, Environment.TickCount64 / 1000.0);
                                    DrawFace(dc, own != null ? (slotIndex == 0 ? own : stills[slotIndex - 1]) : stills[slotIndex],
                                        cx + slot.Dx * glass, cy + slot.Dy * glass, slot.Size * glass, disc: true, shine: false);
                                }
                            }
                            else if (own != null)
                                // WPF BubbleService.cs:5457: only the Tease gets the dark backing disc.
                                DrawFace(dc, own, cx, cy, size * BubbleOverlay.FaceScale(b), disc: b.Spec?.IsTease == true, shine: true);
                            // WPF BubbleService.cs:4967-4975: the tease face sits under the label.
                            if (BubbleOverlay.ShowVariantLabel(b.Spec, variantImage)) DrawLabel(dc, b.Spec!.Label, cx, cy, size, k);
                            if (!b.Popping && BubbleOverlay.IsShielded(b))
                            {
                                using (dc.PushOpacity(b.ShieldOpacity))
                                    dc.DrawEllipse(null, ShieldPen, new Point(cx, cy), size / 2 + 6 * k, size / 2 + 6 * k);
                            }
                            if (b.Spec is { IsDarter: true } rabbit && !b.Popping && b.TelegraphFraction > 0)
                            {
                                // WPF BubbleLayer.cs:405-411: a 4 DIP ring of radius half x (1 + 0.30 x left), 0.85 x left opaque.
                                double frac = b.TelegraphFraction, r = size / 2 * b.FrothScale * (1 + 0.30 * frac);
                                using (dc.PushOpacity(0.85 * frac)) dc.DrawEllipse(null, BubbleOverlayWindow.RingPen(rabbit.Tint, BubbleOverlayWindow.TelegraphRingDip * k), new Point(cx, cy), r, r);
                            }
                            if (b.FuseTotalMs > 0 && !b.Popping)
                            {
                                // WPF BubbleLayer.cs:351-357 (BubbleService.cs:5165-5172, :4365-4368): a 5 DIP ring of radius
                                // half x (0.45 + 0.55 x fuse left); yellow, the yellow-red flash, the red brink.
                                double rr = size / 2 * b.FrothScale * (0.45 + 0.55 * b.FuseFraction);
                                dc.DrawEllipse(null, BubbleOverlayWindow.RingPen(b.FuseRingArgb, BubbleOverlayWindow.FuseRingDip * k), new Point(cx, cy), rr, rr);
                            }
                            if (b.Spec?.IsEcho == true)   // WPF BubbleLayer.cs:371-376: the doubled, ghosted outline, offset 5,4 at 110 alpha
                                dc.DrawEllipse(null, EchoPen(b.Spec.Tint, k), new Point(cx + 5 * k, cy + 4 * k), size / 2 * b.FrothScale, size / 2 * b.FrothScale);
                        }
                        BubbleOverlay.DrawNatashaRing(dc, b, cx, cy, size, k);   // WPF BubbleLayer.cs:359: the mint ring, outside the shrink
                        if (BubbleOverlay.HintText(b) is { } hintText)   // WPF BubbleService.cs:5300-5340: pulsing 0.55-1 pill under the bubble
                        {
                            var hKey = (hintText, Math.Round(12.5 * k, 2));
                            if (!HintCache.TryGetValue(hKey, out var hint))
                                HintCache[hKey] = hint = new FormattedText(hKey.Item1, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, HintFace, hKey.Item2, HintFore);
                            // WPF BubbleLayer.DrawHint (:421-444): a pill 12.5 + 6 tall around the text, centred HintYOffset below
                            // the bubble's centre, the text's baseline 0.35 of the type size under that line.
                            double th = 12.5 * k, py = cy + AmbientBubble.HintYOffset(b.Size, b.HitSize, b.Spec?.IsDarter == true) * k;
                            var box = new Rect(cx - hint.Width / 2 - 8 * k, py - th / 2 - 3 * k, hint.Width + 16 * k, th + 6 * k);
                            using (dc.PushOpacity(Math.Clamp(b.Fade * b.MotionFade * b.BaseOpacity, 0, 1) * AmbientBubble.HintPulse(Environment.TickCount64)))
                            {
                                dc.DrawRectangle(HintBack, null, box, 9 * k, 9 * k);
                                dc.DrawText(hint, new Point(cx - hint.Width / 2, py + th * 0.35 - hint.Baseline));
                            }
                        }
                        // WPF BubbleService.cs:3477, :3517, :3791: sparkles are above the sprite,
                        // outside its breathe/rotate transform, with particle alpha times field fade.
                        foreach (var sp in b.Sparkles)
                        {
                            if (sp.Alpha <= 0) continue;
                            using (dc.PushOpacity(Math.Clamp(sp.Alpha * b.Fade, 0, 1)))
                                dc.DrawEllipse(b.Lucky ? GoldSparkle : PinkSparkle, null,
                                    new Point((b.X + sp.X - ox) * k, (b.Y + sp.Y - oy) * k),
                                    sp.Size * k / 2, sp.Size * k / 2);
                        }
                    }
                    finally { glow?.Dispose(); }
                }
                // WPF BubbleLayer.Render :418: the skin pop bursts over every bubble.
                long nowMs = Environment.TickCount64;
                foreach (var fx in BubbleOverlay.SkinBursts)
                    if (fx.Screen == _w.Index)
                        dc.Custom(new BubbleOverlay.SkinOp(fx, (nowMs - fx.StartMs) / 1000.0, (fx.X - ox) * k, (fx.Y - oy) * k, fx.R * k, new Rect(Bounds.Size)));
            }
            /// <summary>WPF Bubble.SetLucky: #FFD700 at 0.8, no offset. The shadow is taken of what is drawn,
            /// so it fades with the bubble and its sparkles. Bounds cover the turned sprite and every live sparkle.</summary>
            private static DrawingContext.PushedState? LuckyGlow(DrawingContext dc, AmbientBubble b, double cx, double cy,
                double size, double scale, double k, double ox, double oy)
            {
                var effect = GlowEffect(b, k);
                if (effect == null) return null;
                var angle = b.Angle * Math.PI / 180;
                var half = size * Math.Abs(scale) / 2 * (Math.Abs(Math.Cos(angle)) + Math.Abs(Math.Sin(angle))) + 2 * k;
                double left = cx - half, top = cy - half, right = cx + half, bottom = cy + half;
                foreach (var sp in b.Sparkles)
                {
                    if (sp.Alpha <= 0) continue;
                    double x = (b.X + sp.X - ox) * k, y = (b.Y + sp.Y - oy) * k, r = sp.Size * k / 2;
                    left = Math.Min(left, x - r); top = Math.Min(top, y - r); right = Math.Max(right, x + r); bottom = Math.Max(bottom, y + r);
                }
                return dc.PushEffect(effect, new Rect(left, top, right - left, bottom - top));
            }
            private static readonly ImmutableSolidColorBrush FrothRimGold = new(Color.FromRgb(255, 215, 0));
            private static readonly ImmutableSolidColorBrush FrothRimGlow =new ImmutableSolidColorBrush(Color.FromArgb(89, 255, 215, 0));
            private static readonly Dictionary<double, (IPen Halo, IPen Line)> FrothRimCache = new();
            /// <summary>The rim's pens at this window's DIP scale: 7 and 3 DIPs whatever the bubble's size (WPF 7 x dpi, 3 x dpi).</summary>
            internal static (IPen Halo, IPen Line) FrothRimPens(double k)
            {
                if (!FrothRimCache.TryGetValue(k, out var p))
                    FrothRimCache[k] = p = (new ImmutablePen(FrothRimGlow, 7 * k), new ImmutablePen(FrothRimGold, 3 * k));
                return p;
            }
            private static readonly IBrush GoldSparkle = new ImmutableSolidColorBrush(Color.FromUInt32(0xFFFFD700));
            private static readonly IBrush PinkSparkle = new ImmutableSolidColorBrush(Color.FromUInt32(0xFFFF69B4));
        }
    }
}
