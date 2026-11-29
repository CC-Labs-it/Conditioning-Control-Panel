using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Compositor;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// One burst of flash images, the head half of WPF's <c>FlashService.TriggerFlashOnce()</c>
    /// with default arguments (ConditioningControlPanel/Services/Flash/FlashService.cs:696):
    /// SimultaneousImages pictures from the enabled pool, each on a random targeted monitor,
    /// sized and placed by <see cref="FlashPlacement"/> (the math WPF itself calls), staggered
    /// 300 ms, faded by the Fade/Opacity sliders, living FlashDuration + 1 s.
    ///
    /// <para>Every window is override-redirect and click-through (X11Overlay; on Windows its
    /// Win32Overlay half). Where that is not available - a native Wayland backend, headless -
    /// nothing is shown and it is logged
    /// once: a topmost picture that swallows clicks is worse than no picture.</para>
    ///
    /// <para>The ambient rhythm is Core <c>CoreFlash</c>, which calls this.</para>
    ///
    /// <para>ponytail: not here yet, each a later branch - the subliminal whisper source,
    /// the lucky glow pulse, Natasha's favourite, gaze pop/linger, shared-stage hosting of clickable,
    /// gazed, moving or glowing flashes and avatar pre-announce.</para>
    /// </summary>
    internal static partial class FlashOverlay
    {
        // FlashService.ResolveFlashCap on the default (compositor) path.
        private const int MaxConcurrent = 30;
        private const int StaggerMs = 300;

        internal static readonly List<(FlashOverlayWindow Window, PixelRect Rect)> Active = new();
        /// <summary>Passive flashes on the shared stage, each with its own lifetime and Stop handle.</summary>
        internal static readonly List<(Control Item, PixelRect Rect, Action Stop)> Hosted = new();
        internal static int OnScreen => Active.Count + Hosted.Count;

        internal static void RaiseAll(Action<Window> raise)
        {
            foreach (var (window, _) in Active) if (window.IsVisible && !window.IsFadingOut) raise(window);
        }
        internal static Random Rng = new();
        // #627: one shuffled walk of the folder (WPF FlashService DiskBag), so every image comes up
        // before any repeats. Not thread-safe: LoadPictures draws under the bag's own lock.
        internal static readonly ShuffleBag<string> DiskBag = new(p => p, Rng);

        /// <summary>WPF FlashService _packImageList + PackBag + _tempPackFiles (:173-191).</summary>
        internal static readonly ConditioningControlPanel.Services.PackMediaPool PackImages =
            new(ConditioningControlPanel.Services.ContentPackStore.ImageType);
        // WPF FlashService.cs:1674: notify at display, after loading and the pre-display wait.
        internal static event Action? Displayed;
        internal static event Action<int>? DareImagesDisplayed;
        internal static void NoteDareImages(int count)
        {
            try { DareImagesDisplayed?.Invoke(count); }
            catch (Exception ex) { Log.Debug("Dares flash count failed: {E}", ex.Message); }
        }
        /// <summary>WPF FlashService.LastDisplayedImagePaths.Count for the latest Displayed batch.</summary>
        internal static int LastDisplayedCount { get; private set; } = 1;
