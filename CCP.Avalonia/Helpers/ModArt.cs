using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Helpers
{
    /// <summary>
    /// The head's half of <see cref="CoreModArt"/>: turn a Resources-relative logical name into a
    /// decoded bitmap, mod override first, this head's shipped <c>avares://</c> copy second.
    ///
    /// <para>This is the Avalonia twin of the WPF head's
    /// <c>Services.ModResourceResolver.ResolveImage</c>, split the way the seam requires - Core
    /// answers "is there an override and where", and the decode plus the built-in fallback stay
    /// here because <c>avares://</c> is this head's packaging and Core must never learn it.</para>
    ///
    /// <para>Order matters and is the WPF order: probing the shipped copy first would always hit
    /// the bundled PNG and make mod art unreachable. Null means "neither exists", which every
    /// caller must treat as the WPF null path (draw the glyph, collapse the plate) rather than as
    /// a failure.</para>
    ///
    /// <para>All three private copies of this two-step are folded in: <c>TubeFitDialog</c> and
    /// <c>AvatarTubeWindow</c> call <see cref="TryLoad"/> directly, and
    /// <c>ModCreatorWindow.TryLoadSlotHint</c> is gone. Exactly two notes still point a future
    /// wirer at "TubeFitDialog.TryLoadImage is the decode pattern" - a method this file's fold
    /// deleted - and THIS is the answer they should name:
    /// <c>Views/Features/BubbleCountFeatureControl.axaml.cs</c> and
    /// <c>Views/Features/PinkFilterFeatureControl.axaml.cs</c>. Neither is reachable from
    /// Helpers/, so the layer that owns them makes the swap.</para>
    ///
    /// <para>ponytail: <see cref="TryLoad"/> keeps no decode cache, and that is a measured decision.
    /// The one exception is <see cref="FirstOf"/> (program art chains), which caches hits AND
    /// misses per (active mod, path, width), cleared on mod switches and pack installs.
    /// All 42 call sites on this head were read: every one sits in a constructor, a one-shot
    /// build (BubbleCountWindow.LoadBubbleImage, AvatarTubeWindow.LoadAvatarPoses), or a
    /// user-driven repaint (SetTubeStyle, a ModChanged handler) that stores the Bitmap it gets.
    /// Nothing decodes inside a render or a tick, so a cache would buy nothing and would need
    /// invalidating on every mod switch. WPF's resolver keys one on (event skin, mod id, path)
    /// because it also serves per-frame bubble sprites; this head does not. Add one the first
    /// time a caller loads inside a render or a tick. (A launch's first loads are prewarmed off the UI thread by
    /// <see cref="StartupArt"/>, which hands each decode out once: not a cache.) <c>Controls/TierBadge</c> keeps its own
    /// three-bitmap cache and does NOT come through here on purpose - tier livery is commerce chrome that a mod must
    /// not be able to restyle, which is why the WPF badge also reaches past ModResourceResolver.</para>
    /// </summary>
    internal static class ModArt
    {
        static ModArt() => Platform.MemoryTrim.Trimming += compact => { if (compact) ClearTransientCaches(); };

        /// <summary>
        /// The mod's override, else this head's shipped copy, else null.
        /// </summary>
        /// <param name="resourceName">
        /// Forward-slash path relative to <c>Resources/</c>, e.g. "bubble.png",
        /// "features/flash.png", "achievements/lv_10.png". Traversal (a ".." segment or a rooted
        /// path) is rejected before resolution.
        /// </param>
        internal static Bitmap? TryLoad(string? resourceName, int? decodeWidth = null, bool downscaleOnly = false) =>
            TryLoad(resourceName, out _, decodeWidth, downscaleOnly);

        internal static Bitmap? TryLoad(string? resourceName, out bool modApplied, int? decodeWidth = null, bool downscaleOnly = false)
        {
            modApplied = false;
            if (string.IsNullOrWhiteSpace(resourceName)) return null;
            // Traversal is refused before any resolution, shipped twin and default included (#3918).
            resourceName = resourceName.Replace('\\', '/');
            if (resourceName.Contains("..") || Path.IsPathRooted(resourceName)) return null;

            var overridePath = CoreModArt.OverridePath(resourceName);
            // A launch's first loads come decoded off the UI thread when the last launch listed them (StartupArt).
            // Skip warm pre-upscales when a caller asks for downscale-only protection on overrides.
            if ((!downscaleOnly || overridePath == null)
                && StartupArt.Take(new("o", resourceName, decodeWidth), overridePath, out var warm))
            {
                // The warm decode ran Load with this same override path (Play framing reads modApplied).
                modApplied = warm != null && overridePath != null && File.Exists(overridePath);
                return warm;
            }
            return Load(resourceName, overridePath, decodeWidth, out modApplied, downscaleOnly);
        }

        private static Bitmap? Load(string resourceName, string? overridePath, int? decodeWidth, bool downscaleOnly = false) =>
            Load(resourceName, overridePath, decodeWidth, out _, downscaleOnly);

        private static Bitmap? Load(string resourceName, string? overridePath, int? decodeWidth, out bool modApplied, bool downscaleOnly = false)
        {
            modApplied = false;
            if (overridePath != null)
            {
                try
                {
                    if (File.Exists(overridePath))
                    {
                        using var file = File.OpenRead(overridePath);
                        var bitmap = Decode(file, decodeWidth, downscaleOnly);
                        modApplied = true;
                        return bitmap;
                    }
                }
                catch (Exception ex) { Log.Warning(ex, "[ModArt] mod override {Path} would not load", overridePath); }
            }

            // WPF ModResourceResolver.EmbeddedModTwin (polish wave 11): after the pack override, a nav/ path
            // takes the active mod's embedded twin (nav/mods/<mod-id>/...), then our own default.
            var modId = CoreMods.ActiveModId;
            if (resourceName.StartsWith("nav/", StringComparison.Ordinal)
                && !resourceName.StartsWith("nav/mods/", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(modId) && !modId.Contains("..")
                && !modId.Contains('/') && !modId.Contains('\\') && !Path.IsPathRooted(modId))
            {
                var twin = LoadBuiltIn("nav/mods/" + modId + "/" + resourceName.Substring(4), decodeWidth, downscaleOnly);
                if (twin != null) return twin;
            }
            return LoadBuiltIn(resourceName, decodeWidth, downscaleOnly);
        }

        /// <summary>The StartupArt prewarm's decode: exactly what <see cref="TryLoad"/> / <see cref="TryLoadBuiltIn"/>
        /// would have done on the UI thread for this request and override.</summary>
        internal static Bitmap? Prewarm(StartupArt.Request r, string? overridePath) =>
            r.Kind == "b" ? LoadBuiltIn(r.Name, r.Width) : Load(r.Name, overridePath, r.Width);

        /// <summary>The override path <see cref="TryLoad"/> would resolve for this request right now.</summary>
        internal static string? PrewarmOverride(StartupArt.Request r) => r.Kind == "b" ? null : CoreModArt.OverridePath(r.Name);

        /// <summary>Compiled art only, for WPF surfaces that bind pack:// directly rather than use a mod resolver.</summary>
        internal static Bitmap? TryLoadBuiltIn(string? resourceName, int? decodeWidth = null)
        {
            if (string.IsNullOrWhiteSpace(resourceName)) return null;
            if (StartupArt.Take(new("b", resourceName, decodeWidth), null, out var warm)) return warm;
            return LoadBuiltIn(resourceName, decodeWidth);
        }

        private static Bitmap? LoadBuiltIn(string resourceName, int? decodeWidth, bool downscaleOnly = false)
        {
            try
            {
                using var stream = ShippedAsset.TryOpen(resourceName);
                return stream == null ? null : Decode(stream, decodeWidth, downscaleOnly);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[ModArt] built-in {Name} would not load", resourceName);
                return null;
            }
        }

        private static readonly System.Collections.Generic.Dictionary<string, Bitmap?> WardrobeCache = new();

        /// <summary>WPF WardrobeArt.GetImage: a registry item's PNG off disk at 384px (Core
        /// WardrobeCatalog.ArtPath), cached misses included; null when the id or its art is absent.</summary>
        internal static Bitmap? Wardrobe(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (WardrobeCache)
            {
                if (WardrobeCache.TryGetValue(id, out var cached)) return cached;
                Bitmap? art = null;
                try
                {
                    var path = ConditioningControlPanel.Services.WardrobeCatalog.ArtPath(id);
                    if (path != null && File.Exists(path)) { using var file = File.OpenRead(path); art = Decode(file, 384); }
                }
                catch (Exception ex) { Log.Debug("WardrobeCatalog: art for {Id} failed to load: {E}", id, ex.Message); }
                return WardrobeCache[id] = art;
            }
        }

        private static readonly System.Collections.Generic.Dictionary<(string, int), Bitmap?> BannerCache = new();

        /// <summary>WPF CosmeticsCatalog.GetBannerImage (1024) / GetBannerThumbnail (256) as a brush: a gradient
        /// preset, or the scene art decoded at <paramref name="decodeWidth"/>, UniformToFill. Null for an unknown id
        /// or art that will not load (the caller keeps its default gradient). Decodes, misses included, are cached.</summary>
        internal static IBrush? Banner(string? id, int decodeWidth, AlignmentY alignY = AlignmentY.Center)
        {
            var option = ConditioningControlPanel.Services.CosmeticsPool.FindBanner(id);
            if (option == null) return null;
            if (option.Gradient is { } g)
                return new LinearGradientBrush
                {
                    StartPoint = new global::Avalonia.RelativePoint(0, 0, global::Avalonia.RelativeUnit.Relative),
                    EndPoint = new global::Avalonia.RelativePoint(1, 1, global::Avalonia.RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse(g.From), 0), new GradientStop(Color.Parse(g.Via), 0.5), new GradientStop(Color.Parse(g.To), 1) }
                };
            Bitmap? art;
            lock (BannerCache)
            {
                if (!BannerCache.TryGetValue((option.Id, decodeWidth), out art))
                {
                    try { using var stream = ShippedAsset.TryOpen(option.PackPath); if (stream != null) art = Decode(stream, decodeWidth); }
                    catch (Exception ex) { Log.Debug("CosmeticsCatalog: banner {Id} failed to load: {E}", option.Id, ex.Message); }
                    BannerCache[(option.Id, decodeWidth)] = art;
                }
            }
            return art == null ? null : new ImageBrush(art) { Stretch = Stretch.UniformToFill, AlignmentY = alignY };
        }

        /// <summary>WPF CosmeticsCatalog.GetAvatarImage: a preset avatar's PNG off disk at 256px, cached misses
        /// included; null when the id or its art is absent.</summary>
        internal static Bitmap? AvatarPreset(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (WardrobeCache)
            {
                var key = "avatar:" + id;
                if (WardrobeCache.TryGetValue(key, out var cached)) return cached;
                Bitmap? art = null;
                try
                {
                    var shop = ConditioningControlPanel.Services.ShopCosmeticsRegistry.Find(id);
                    var path = shop is { IsAvatar: true } ? ShopPath(shop) : ConditioningControlPanel.Services.CosmeticsPool.AvatarPath(id);
                    if (path != null && File.Exists(path)) { using var file = File.OpenRead(path); art = Decode(file, 256); }
                }
                catch (Exception ex) { Log.Debug("CosmeticsCatalog: avatar preset {Id} failed to load: {E}", id, ex.Message); }
                return WardrobeCache[key] = art;
            }
        }

        private static string ShopPath(ConditioningControlPanel.Services.ShopProfileItem item) =>
            Path.Combine(AppContext.BaseDirectory, "Resources", "cosmetics", item.File.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>WPF CosmeticsCatalog.GetFrameImage: the art for a Prize Counter frame id, or null (unknown, missing, or
        /// none worn). A drawn frame (Core ProfileFrames) comes back as its still picture for a canvas about
        /// <paramref name="canvasPx"/> pixels wide (small rows get the simpler drawing); anything else is its shop PNG.
        /// A surface where WPF's frame lives (profile card, customize picker, Year One card) calls <see cref="WearFrame"/>.</summary>
        internal static IImage? ShopFrame(string? id, double canvasPx = 133)
        {
            var item = ConditioningControlPanel.Services.ShopCosmeticsRegistry.Find(id);
            if (item is not { IsFrame: true }) return null;
            return ProfileFrameArt.Still(item.Id, canvasPx) ?? ShopFramePng(item);
        }

        /// <summary>WPF AdornedAvatar.ApplyFrame (:217-233): a drawn frame lives on <paramref name="host"/> (ProfileFrameArt:
        /// the shared beat, only while showing); anything else is its PNG. False when nothing shows.</summary>
        internal static bool WearFrame(Image host, string? id, double canvasPx)
        {
            var known = ConditioningControlPanel.Services.ShopCosmeticsRegistry.Find(id) is { IsFrame: true };
            if (known && ProfileFrameArt.Attach(host, id, double.IsFinite(canvasPx) && canvasPx > 0 ? canvasPx : 133)) return true;
            ProfileFrameArt.Detach(host);
            host.Source = ShopFrame(id, canvasPx);
            return host.Source != null;
        }

        private static Bitmap? ShopFramePng(ConditioningControlPanel.Services.ShopProfileItem item)
        {
            var id = item.Id;
            lock (WardrobeCache)
            {
                var key = "frame:" + id;
                if (WardrobeCache.TryGetValue(key, out var cached)) return cached;
                Bitmap? art = null;
                try { using var file = File.OpenRead(ShopPath(item)); art = Decode(file, 256); }
                catch (Exception ex) { Log.Debug("Frame art unavailable: {E}", ex.Message); }
                return WardrobeCache[key] = art;
            }
        }

        private static readonly System.Collections.Generic.Dictionary<(string, string, int?), Bitmap?> FirstOfCache = new();

        // WPF ModResourceResolver.ClearCache: retain bitmaps already in use by views.
        internal static void ClearModCache()
        {
            lock (FirstOfCache) FirstOfCache.Clear();
        }

        internal static void ClearTransientCaches()
        {
            lock (FirstOfCache) FirstOfCache.Clear();
            lock (WardrobeCache) WardrobeCache.Clear();
            lock (BannerCache) BannerCache.Clear();
        }

        /// <summary>
        /// The first of <paramref name="resourceNames"/> that loads (mod override, then built-in), or
        /// null - WPF ProgramArt's resolver chain. Cached per active mod like WPF ModResourceResolver,
        /// so repainting a list of cards decodes each file once.
        /// </summary>
        internal static Bitmap? FirstOf(System.Collections.Generic.IEnumerable<string> resourceNames, int? decodeWidth = null)
        {
            var mod = CoreMods.ActiveModId;
            foreach (var name in resourceNames)
            {
                Bitmap? art;
                lock (FirstOfCache)
                {
                    if (!FirstOfCache.TryGetValue((mod, name, decodeWidth), out art))
                        FirstOfCache[(mod, name, decodeWidth)] = art = TryLoad(name, decodeWidth);
                }
                if (art != null) return art;
            }
            return null;
        }

        /// <summary>WPF's DecodePixelWidth: decode straight to the width a surface shows, never larger.
        /// MediumQuality, not DecodeToWidth's HighQuality default (owner 11-06, startup decode cost under CPU
        /// rendering). Measured on the shipped features/ and achievements/ art: a downscale comes out
        /// pixel-identical or within 13/255 (PSNR 47.6 dB at worst); an upscale (art smaller than its width,
        /// e.g. quests/ at 512) is about half the cost, worst PSNR 43 dB. LowQuality was 2.5-6x cheaper to
        /// resize but visibly aliased (achievement icons at 128), so not that.</summary>
        internal const BitmapInterpolationMode DecodeQuality = BitmapInterpolationMode.MediumQuality;

        private static Bitmap Decode(Stream stream, int? width, bool downscaleOnly = false)
        {
            if (width is not int w) return new Bitmap(stream);
            if (downscaleOnly && stream.CanSeek)
            {
                var start = stream.Position;
                bool fitsWithinWidth;
                using (var managed = new SkiaSharp.SKManagedStream(stream, false))
                using (var codec = SkiaSharp.SKCodec.Create(managed))
                    fitsWithinWidth = codec != null && codec.Info.Width > 0 && codec.Info.Width <= w;
                stream.Position = start;
                if (fitsWithinWidth) return new Bitmap(stream);
            }
            return Bitmap.DecodeToWidth(stream, w, DecodeQuality);
        }

        /// <summary>
        /// A feature card's hero strip and side plate, painted from one feature PNG the way the WPF
        /// cards' HeroArtBrush/SideArtBrush are (UniformToFill, hero right-aligned at 0.9), and
        /// repainted on every mod switch while <paramref name="owner"/> is on screen.
        /// </summary>
        internal static void BindFeaturePlates(Control owner, string resourceName, Border? hero, Border? side, int? heroWidth = null)
        {
            void Paint()
            {
                // Share the 800px decode by default; video keeps WPF's 480px hero cap.
                var art = TryLoad(resourceName, out var modApplied, 800);
                var heroArt = heroWidth is int width ? TryLoad(resourceName, width) : art;
                if (hero != null && heroArt != null) hero.Background = new ImageBrush(heroArt) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right, Opacity = 0.9 };
                if (side != null && art != null) side.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };

                // WPF MainWindow.xaml.cs:2921 frames these two distinct header shapes.
                var surface = resourceName switch
                {
                    "features/lab_quiz_hero.png" => ModArtFramingRegistry.SurfaceIntakeStrip,
                    "features/lab_aimemory_hero.png" => ModArtFramingRegistry.SurfacePageHeader,
                    _ => null,
                };
                var plate = hero ?? side;
                var bitmap = hero != null ? heroArt : art;
                if (surface != null && bitmap != null && plate?.Background is ImageBrush brush)
                {
                    ModArtFraming? framing = null;
                    var map = modApplied ? CoreMods.ActiveModPackage?.Manifest.ArtFraming : null;
                    if (map != null)
                        foreach (var entry in map)
                        {
                            if (entry.Value == null || !string.Equals(entry.Key.Replace('\\', '/'), resourceName, StringComparison.OrdinalIgnoreCase)) continue;
                            foreach (var item in entry.Value)
                                if (string.Equals(item.Key, surface, StringComparison.OrdinalIgnoreCase)) { framing = item.Value; break; }
                            break;
                        }
                    var aspect = bitmap.Size.Height > 0 ? bitmap.Size.Width / bitmap.Size.Height : 0;
                    var crop = ModArtFramingRegistry.ResolveViewbox(resourceName, surface, modApplied, aspect, framing);
                    brush.SourceRect = new RelativeRect(crop.X, crop.Y, crop.Width, crop.Height, RelativeUnit.Relative);
                }
            }
            void OnModChanged(object? sender, ModPackage mod) => Dispatcher.UIThread.Post(Paint);

            // Painted on attach only: a view built but never shown costs no decode.
            owner.AttachedToVisualTree += (_, _) => { CoreMods.ModChanged += OnModChanged; Paint(); };
            owner.DetachedFromVisualTree += (_, _) => CoreMods.ModChanged -= OnModChanged;
        }
    }
}
