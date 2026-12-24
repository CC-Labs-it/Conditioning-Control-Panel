using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Fast, zero-allocation HDR color math and tone mapping for desktop capture and blur compositing.
/// Uses precomputed static lookup tables for sRGB/linear conversion so per-pixel loops never call
/// <see cref="MathF.Pow"/> on the hot capture thread.
/// </summary>
internal static class HdrToneMap
{
    private const int LinearLutSize = 4096;
    private const float LinearLutScale = LinearLutSize - 1;

    internal static readonly float[] SrgbToLinearLut = BuildSrgbToLinearLut();
    internal static readonly byte[] LinearToSrgbLut = BuildLinearToSrgbLut();

    private static float[] BuildSrgbToLinearLut()
    {
        var lut = new float[256];
        for (int i = 0; i < 256; i++)
        {
            float s = i / 255f;
            lut[i] = s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
        }
        return lut;
    }

    private static byte[] BuildLinearToSrgbLut()
    {
        var lut = new byte[LinearLutSize];
        for (int i = 0; i < LinearLutSize; i++)
        {
            float c = i / LinearLutScale;
            float s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
            lut[i] = (byte)Math.Clamp((int)MathF.Round(s * 255f), 0, 255);
        }
        return lut;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float SrgbByteToLinear(byte v) => SrgbToLinearLut[v];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte LinearToSrgbByte(float linear)
    {
        if (!float.IsFinite(linear) || linear <= 0f) return 0;
        if (linear >= 1f) return 255;
        return LinearToSrgbLut[(int)(linear * LinearLutScale + 0.5f)];
    }

    /// <summary>
    /// Hue-preserving soft-knee Reinhard-like rolloff in linear light. Above 80% of
    /// <paramref name="maxChannel"/>, all three channels scale uniformly by the peak curve so
    /// bright HDR highlights pop cleanly instead of hard-clipping per channel into RGB primaries.
    /// Negative/non-finite channels are sanitized first.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (float R, float G, float B) ToneMapPreserveHue(float r, float g, float b, float maxChannel = 1.0f)
    {
        r = float.IsFinite(r) && r > 0f ? r : 0f;
        g = float.IsFinite(g) && g > 0f ? g : 0f;
        b = float.IsFinite(b) && b > 0f ? b : 0f;

        if (!float.IsFinite(maxChannel) || maxChannel <= 0f) return (0f, 0f, 0f);

        float peak = MathF.Max(r, MathF.Max(g, b));
        float knee = 0.80f * maxChannel;
        if (peak > knee && peak > 0f)
        {
            float margin = maxChannel - knee;
            float excess = peak - knee;
            float mapped = knee + margin * (excess / (excess + margin));
            float scale = mapped / peak;
            r *= scale;
            g *= scale;
            b *= scale;
        }

        return (r, g, b);
    }

    /// <summary>
    /// Box-downscales a linear scRGB FP16 desktop frame (<c>DXGI_FORMAT_R16G16B16A16_FLOAT</c>)
    /// directly in linear light, normalizes by <paramref name="sdrWhiteLevelNits"/> (Windows scRGB
    /// puts 80 nits at 1.0), applies hue-preserving tone mapping, and writes opaque BGRA8888 into
    /// <paramref name="dst"/>.
    /// </summary>
    internal static void DownscaleFp16ToSrgbBgra(
        ReadOnlySpan<byte> srcBytes, int srcW, int srcH, int srcRowPitch,
        float sdrWhiteLevelNits, byte[] dst, int dstW, int dstH)
    {
        if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0) return;
        float normScale = 80f / Math.Clamp(sdrWhiteLevelNits, 80f, 1000f);
        int bx = Math.Max(1, srcW / dstW);
        int by = Math.Max(1, srcH / dstH);
        float invN = normScale / (bx * by);

        for (int y = 0; y < dstH; y++)
        {
            int sy0 = Math.Min(srcH - by, y * srcH / dstH);
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = Math.Min(srcW - bx, x * srcW / dstW);
                float sr = 0f, sg = 0f, sb = 0f;
                for (int yy = 0; yy < by; yy++)
                {
                    int rowOff = (sy0 + yy) * srcRowPitch + sx0 * 8;
                    var rowHalfs = MemoryMarshal.Cast<byte, Half>(srcBytes.Slice(rowOff, bx * 8));
                    for (int xx = 0; xx < bx * 4; xx += 4)
                    {
                        float r = (float)rowHalfs[xx];
                        float g = (float)rowHalfs[xx + 1];
                        float b = (float)rowHalfs[xx + 2];
                        if (float.IsFinite(r) && r > 0f) sr += r;
                        if (float.IsFinite(g) && g > 0f) sg += g;
                        if (float.IsFinite(b) && b > 0f) sb += b;
                    }
                }

                var (tr, tg, tb) = ToneMapPreserveHue(sr * invN, sg * invN, sb * invN, 1.0f);
                int o = (y * dstW + x) * 4;
                dst[o] = LinearToSrgbByte(tb);
                dst[o + 1] = LinearToSrgbByte(tg);
                dst[o + 2] = LinearToSrgbByte(tr);
                dst[o + 3] = 255;
            }
        }
    }

    /// <summary>
    /// Box-downscales a 10-bit packed RGB10A2 desktop frame (<c>DXGI_FORMAT_R10G10B10A2_UNORM</c>)
    /// with ST.2084 PQ EOTF into linear light, normalizes by <paramref name="sdrWhiteLevelNits"/>,
    /// tone-maps with hue preservation, and writes opaque BGRA8888 into <paramref name="dst"/>.
    /// </summary>
    internal static void DownscaleRgb10A2PqToSrgbBgra(
        ReadOnlySpan<byte> srcBytes, int srcW, int srcH, int srcRowPitch,
        float sdrWhiteLevelNits, byte[] dst, int dstW, int dstH)
    {
        if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0) return;
        float normScale = 10000f / Math.Clamp(sdrWhiteLevelNits, 80f, 1000f);
        int bx = Math.Max(1, srcW / dstW);
        int by = Math.Max(1, srcH / dstH);
        float invN = normScale / (bx * by);

        for (int y = 0; y < dstH; y++)
        {
            int sy0 = Math.Min(srcH - by, y * srcH / dstH);
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = Math.Min(srcW - bx, x * srcW / dstW);
                float sr = 0f, sg = 0f, sb = 0f;
                for (int yy = 0; yy < by; yy++)
                {
                    int rowOff = (sy0 + yy) * srcRowPitch + sx0 * 4;
                    var words = MemoryMarshal.Cast<byte, uint>(srcBytes.Slice(rowOff, bx * 4));
                    for (int xx = 0; xx < bx; xx++)
                    {
                        uint p = words[xx];
                        sr += Pq10ToLinearLut[p & 0x3FFu];
                        sg += Pq10ToLinearLut[(p >> 10) & 0x3FFu];
                        sb += Pq10ToLinearLut[(p >> 20) & 0x3FFu];
                    }
                }

                var (tr, tg, tb) = ToneMapPreserveHue(sr * invN, sg * invN, sb * invN, 1.0f);
                int o = (y * dstW + x) * 4;
                dst[o] = LinearToSrgbByte(tb);
                dst[o + 1] = LinearToSrgbByte(tg);
                dst[o + 2] = LinearToSrgbByte(tr);
                dst[o + 3] = 255;
            }
        }
    }

    /// <summary>
    /// Fast hue-preserving highlight rolloff for GDI fallback captures taken on a Windows HDR display
    /// when DXGI Desktop Duplication is unavailable (UAC/RDP), softening hard-clipped neon primaries
    /// without altering midtones.
    /// </summary>
    internal static void SoftRolloffSrgbBgra(byte[] pixels, int length)
    {
        for (int i = 0; i + 3 < length; i += 4)
        {
            float b = SrgbToLinearLut[pixels[i]];
            float g = SrgbToLinearLut[pixels[i + 1]];
            float r = SrgbToLinearLut[pixels[i + 2]];
            var (tr, tg, tb) = ToneMapPreserveHue(r, g, b, 1.0f);
            pixels[i] = LinearToSrgbByte(tb);
            pixels[i + 1] = LinearToSrgbByte(tg);
            pixels[i + 2] = LinearToSrgbByte(tr);
            pixels[i + 3] = 255;
        }
    }

    // 1024-entry ST.2084 PQ EOTF LUT (maps 10-bit code value to normalized [0..1] where 1.0 = 10,000 nits).
    private static readonly float[] Pq10ToLinearLut = BuildPq10Lut();

    private static float[] BuildPq10Lut()
    {
        const double m1 = 2610.0 / 16384.0;
        const double m2 = 2523.0 / 32.0;
        const double c1 = 3424.0 / 4096.0;
        const double c2 = 2413.0 / 128.0;
        const double c3 = 2392.0 / 128.0;

        var lut = new float[1024];
        for (int i = 0; i < 1024; i++)
        {
            double v = i / 1023.0;
            double vp = Math.Pow(v, 1.0 / m2);
            double num = Math.Max(0.0, vp - c1);
            double den = c2 - c3 * vp;
            lut[i] = den > 1e-9 ? (float)Math.Pow(num / den, 1.0 / m1) : 0f;
        }
        return lut;
    }
}
