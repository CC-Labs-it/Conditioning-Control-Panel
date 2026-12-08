using System;
using System.Collections.Generic;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Super.Draw;

/// <summary>
/// Draws one monitor's <see cref="SteamField"/>: the fog as a small bitmap stretched soft over the
/// monitor. Skia only, no WPF and no App, so
/// the Avalonia head can take this file as it is. One instance per monitor; it owns its image.
/// </summary>
public sealed class SteamDraw : IDisposable
{
    private SKImage? _fogImg;
    private byte[] _fogPx = Array.Empty<byte>();
    private readonly SKPaint _soft = new() { FilterQuality = SKFilterQuality.Low };

    /// <summary>True once a rasterized fog image is ready to blit via <see cref="DrawCached"/>.</summary>
    public bool HasCachedImage => _fogImg != null;

    /// <summary>Blits the last rasterized fog image with zero CPU synthesis or GPU texture upload.</summary>
    public void DrawCached(SKCanvas canvas, SKRect bounds)
    {
        if (_fogImg != null) canvas.DrawImage(_fogImg, bounds, _soft);
    }

    // The fog's texture: one small tile of smooth noise that wraps, read at three sizes that
    // slide past each other. Built once from a fixed seed so every monitor and every run match.
    private const int NoiseN = 64;
    private static readonly float[] Noise = MakeNoise();

    private static float[] MakeNoise()
    {
        var a = new float[NoiseN * NoiseN];
        uint seed = 0x9E3779B9;
        for (int i = 0; i < a.Length; i++)
        {
            seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
            a[i] = (seed & 0xFFFF) / 65535f;
        }
        return a;
    }

    /// <summary>Smooth noise 0..1 at a point of the wrapping tile (one unit = one lattice step).</summary>
    private static float NoiseAt(float x, float y)
    {
        int ix = (int)x; if (x < ix) ix--;
        int iy = (int)y; if (y < iy) iy--;
        float tx = x - ix, ty = y - iy;
        tx = tx * tx * tx * (tx * (tx * 6f - 15f) + 10f);
        ty = ty * ty * ty * (ty * (ty * 6f - 15f) + 10f);
        int x0 = ix & (NoiseN - 1), y0 = iy & (NoiseN - 1), x1 = (x0 + 1) & (NoiseN - 1), y1 = (y0 + 1) & (NoiseN - 1);
        int r0 = y0 * NoiseN, r1 = y1 * NoiseN;
        var noise = Noise;
        float a = noise[r0 + x0], b = noise[r0 + x1], c = noise[r1 + x0], d = noise[r1 + x1];
        float top = a + (b - a) * tx, bot = c + (d - c) * tx;
        return top + (bot - top) * ty;
    }

    /// <summary>
    /// <paramref name="bounds"/> is where the monitor sits on the canvas. <paramref name="maxAlpha"/>
    /// is the fog at its thickest (0..1). The words are drawn by SteamWordsDraw now;
    /// words, line and face are unused here. <paramref name="t"/> drifts the cloud.
    /// Two-tone (shop look): with <paramref name="mix"/> and <paramref name="ramp"/> each cell takes its
    /// colour from the ramp where the mix field says, read through the fog's own drag and roughened by
    /// its wisps, so the second colour rides and curls with the fog. Without them: one colour, as always.
    /// </summary>
    public void Draw(SKCanvas canvas, SKRect bounds, SteamField f, SKColor colour, double maxAlpha, IReadOnlyList<string> words, string? line, SKTypeface? face, double t,
        FogMixField? mix = null, IReadOnlyList<(byte R, byte G, byte B)>? ramp = null)
    {
        bool twoTone = mix != null && ramp is { Count: > 1 };
        int top = twoTone ? ramp!.Count - 1 : 0;
        byte cr = colour.Red, cg = colour.Green, cb = colour.Blue;
        int w = f.W, h = f.H, n = w * h;
        if (_fogPx.Length != n * 4) _fogPx = new byte[n * 4];
        float fMaxAlpha = (float)maxAlpha;
        float ft = (float)t;
        float tBankX = ft * 0.036f, tBankY = -ft * 0.022f;
        float tMidX = -ft * 0.11f, tMidY = ft * 0.06f;
        float tFineX = ft * 0.18f, tFineY = -ft * 0.1f;
        const float inv34 = 1f / 34f, inv26 = 1f / 26f, inv15 = 1f / 15f, inv10 = 1f / 10f, inv75 = 1f / 7.5f, inv55 = 1f / 5.5f;
        var fogArr = f.Fog; var sxArr = f.ShiftX; var syArr = f.ShiftY; var px = _fogPx;
        float invW = 1f / w, invH = 1f / h;
        for (int gy = 0, i = 0, j = 0; gy < h; gy++)
        {
            for (int gx = 0; gx < w; gx++, i++, j += 4)
            {
                float fog = fogArr[i];
                if (fog <= 0.002f || fMaxAlpha <= 0.001f)
                {
                    px[j] = 0; px[j + 1] = 0; px[j + 2] = 0; px[j + 3] = 0;
                    continue;
                }
                float u = gx - sxArr[i], v = gy - syArr[i];
                float bank = NoiseAt((u * 0.914f + v * 0.407f) * inv34 + tBankX, (v * 0.914f - u * 0.407f) * inv26 + tBankY);
                float bend = (bank - 0.5f) * 12f;
                float mid = NoiseAt((u * 0.788f - v * 0.616f + bend) * inv15 + tMidX, (v * 0.788f + u * 0.616f - bend * 0.6f) * inv10 + tMidY);
                float fine = NoiseAt((u * 0.530f + v * 0.848f - bend * 0.5f) * inv75 + tFineX, (v * 0.530f - u * 0.848f + bend) * inv55 + tFineY);
                float cloud = 0.56f + 0.26f * bank + 0.36f * mid + 0.17f * fine;
                float thin = 1f - (fog < 1f ? fog : 1f);
                cloud += (mid - 0.5f) * 0.5f * thin;
                float thick = fog <= 1f ? fog : 1f + (fog - 1f) * 0.5f;
                float a = Math.Clamp(thick * cloud * fMaxAlpha, 0f, 1f);
                if (twoTone)
                {
                    double s = mix!.At(u * invW, v * invH) + (mid - 0.5f) * 0.55 + (fine - 0.5f) * 0.25;
                    var c = ramp![(int)(FogMix.Shape(s) * top + 0.5)];
                    cr = c.R; cg = c.G; cb = c.B;
                }
                px[j] = (byte)(cb * a); px[j + 1] = (byte)(cg * a);
                px[j + 2] = (byte)(cr * a); px[j + 3] = (byte)(a * 255f);
            }
        }
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        _fogImg?.Dispose();
        _fogImg = SKImage.FromPixelCopy(info, px, w * 4);
        canvas.DrawImage(_fogImg, bounds, _soft);
    }

    public void Dispose()
    {
        _fogImg?.Dispose();
        _fogImg = null;
        _soft.Dispose();
    }
}
