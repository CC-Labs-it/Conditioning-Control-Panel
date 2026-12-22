using System;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The portable half of an animated flash decode: WPF FlashService.LoadGifFrames ->
    /// AnimatedWebp.DecodeFrames (maxFrames 60, 30 MB) under ComputeDecodeMaxDim (tier/ImageScale,
    /// clamped 256..2048 px) and the 4096x4096 source pixel guard.
    /// The spiral keeps its own <see cref="SpiralFrames"/> rules; this is the flash's.
    /// </summary>
    public static class FlashFrames
    {
        /// <summary>WPF FlashService.cs:1499 ComputeDecodeMaxDim: never decoded below 256 px or above 2048 px.</summary>
        public const int MinDecodeDimension = 256;
        public const int MaxDecodeDimension = 2048;
        /// <summary>WPF AnimatedWebp.cs:175 &amp; FlashService.cs:4615: refuse canvases above 4096x4096 before allocation.</summary>
        public const long MaxSourcePixels = 4096L * 4096L;
        /// <summary>WPF FlashService.cs:1404,1432 (maxFrames: 60, maxMemoryMb: 30.0).</summary>
        public const int MaxFrames = 60;
        public const double MaxMemoryMb = 30.0;
        /// <summary>WPF AnimatedWebp.cs:89 DECODE_CEILING: frames past this are never composed.</summary>
        public const int DecodeCeiling = 600;
        /// <summary>No picture of a burst starts decoding after this long: twenty ordinary GIFs need up to 6 s on a busy CPU, one long 4K clip over 20 s.</summary>
        public static readonly TimeSpan BurstDecodeBudget = TimeSpan.FromSeconds(6);
        /// <summary>Each started picture's decode time, not split over the burst: an ordinary 720p GIF needs up to 1.2 s on a
        /// busy CPU, and fewer moving pictures beat many frozen ones.</summary>
        public static readonly TimeSpan PictureDecodeBudget = TimeSpan.FromSeconds(2);

        /// <summary>WPF PerformanceProfile.MaxDecodeDimension (:47-52): base flash decode cap per performance tier.</summary>
        public static int TierDecodeDimension(PerformanceTier tier) => tier switch
        {
            PerformanceTier.Performance => 512,
            PerformanceTier.Balanced => 768,
            _ => 1024,
        };

        /// <summary>WPF FlashService.ComputeDecodeMaxDim (:1494-1500): active tier cap scaled by ImageScale, clamped 256..2048.</summary>
        public static int ComputeDecodeMaxDim(PerformanceTier tier, int imageScale) =>
            Math.Clamp((int)(TierDecodeDimension(tier) * (imageScale / 100.0)), MinDecodeDimension, MaxDecodeDimension);

        /// <summary>WPF AnimatedWebp.cs:175 &amp; FlashService.cs:4615: reject empty or &gt;4096x4096 source canvases.</summary>
        public static bool IsSourceWithinGuard(int width, int height) =>
            width > 0 && height > 0 && (long)width * height <= MaxSourcePixels;

        /// <summary>
        /// The decode size (long side at most the display long side and 2048, never upscaled) and
        /// the frames kept: WPF AnimatedWebp.cs:182-188, at least 10 when the 30 MB budget bites,
        /// at most 60, with a ceiling stride across the portion we actually decode (up to 600 frames).
        /// </summary>
        public static (int Width, int Height, int Keep, int Step, int DecodeCount) Plan(
            int width, int height, int frameCount, int displayLongSide)
        {
            var maxDim = displayLongSide > 0 ? Math.Min(displayLongSide, MaxDecodeDimension) : MaxDecodeDimension;
            int longest = Math.Max(1, Math.Max(width, height));
            int w = Math.Max(1, width), h = Math.Max(1, height);
            if (longest > maxDim)
            {
                var scale = maxDim / (double)longest;
                (w, h) = (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
            }
            frameCount = Math.Max(1, frameCount);
            var estimatedMb = (long)w * h * 4 * frameCount / (1024.0 * 1024.0);
            int keep = frameCount;
            if (estimatedMb > MaxMemoryMb)
                keep = Math.Max(10, (int)(frameCount * (MaxMemoryMb / estimatedMb)));
            keep = Math.Max(1, Math.Min(keep, MaxFrames));
            int decodeCount = Math.Min(frameCount, DecodeCeiling);
            int step = Math.Max(1, (int)Math.Ceiling(decodeCount / (double)keep));
            return (w, h, keep, step, decodeCount);
        }

        /// <summary>
        /// WPF AnimatedWebp.cs:242-244: the average delay of the kept frames that carry one
        /// (none -> 100 ms, under 20 ms -> 100 ms), times the stride, held to 20..2000 ms.
        /// </summary>
        public static double DelayMs(long keptDurationTotalMs, int keptDurationSamples, int step)
        {
            double avgMs = keptDurationSamples > 0 ? (double)keptDurationTotalMs / keptDurationSamples : 100;
            if (avgMs < 20) avgMs = 100;
            return Math.Clamp(avgMs * Math.Max(1, step), 20, 2000);
        }
    }
}
