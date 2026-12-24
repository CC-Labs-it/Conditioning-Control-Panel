using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Serilog;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Windows HDR desktop capture for Brain Drain using DXGI Desktop Duplication
/// (<see cref="IDXGIOutput5.DuplicateOutput1"/> requesting <see cref="Format.R16G16B16A16_Float"/>
/// first, then <see cref="Format.R10G10B10A2_UNorm"/>, then <see cref="Format.B8G8R8A8_UNorm"/>).
/// Owned and used exclusively by one <see cref="BrainDrainCapturePump"/> background thread.
/// Reuses its staging texture and cached downscaled frame so idle frames cost ~0 CPU/GPU.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DxgiHdrCapture : IDisposable
{
    private static readonly Format[] HdrFormats =
    {
        Format.R16G16B16A16_Float,
        Format.R10G10B10A2_UNorm,
        Format.B8G8R8A8_UNorm,
    };

    private readonly PixelRect _bounds;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _staging;
    private uint _stagingW, _stagingH;
    private Format _stagingFormat;
    private byte[]? _lastDownscaled;
    private int _lastW, _lastH;
    private byte[]? _rowScratch;
    private bool _broken;
    private bool _disposed;

    internal DxgiHdrCapture(PixelRect bounds) => _bounds = bounds;

    internal bool IsUnavailable => _broken;

    internal BrainDrainCapturePump.Frame? Capture(int downscale, float sdrWhiteLevelNits, int acquireTimeoutMs = 0)
    {
        if (_disposed || _broken || _bounds.Width <= 0 || _bounds.Height <= 0) return null;
        if (_duplication == null && !Init())
        {
            _broken = true;
            return null;
        }

        var (dstW, dstH) = DesktopFrameRules.SmallSize(_bounds.Width, _bounds.Height, downscale);
        int dstLen = checked(dstW * dstH * 4);

        try
        {
            var hr = _duplication!.AcquireNextFrame((uint)Math.Max(0, acquireTimeoutMs), out _, out IDXGIResource? resource);
            if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
            {
                // Desktop did not change (e.g. mouse idle): return cached tone-mapped frame at ~0 cost.
                if (_lastDownscaled != null && _lastW == dstW && _lastH == dstH)
                    return CopyCachedFrame(dstW, dstH, dstLen);
                return null;
            }

            if (hr.Failure || resource == null)
            {
                // AccessLost (mode switch, UAC, HDR toggle): drop and let next tick re-init or fall back.
                ReleaseDevice();
                return null;
            }

            try
            {
                using var desktopTex = resource.QueryInterface<ID3D11Texture2D>();
                var desc = desktopTex.Description;
                int srcW = checked((int)desc.Width);
                int srcH = checked((int)desc.Height);
                EnsureStaging(desc.Width, desc.Height, desc.Format);
                if (_staging == null || _context == null) return null;

                _context.CopyResource(_staging, desktopTex);
                var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    if (_lastDownscaled == null || _lastDownscaled.Length < dstLen)
                        _lastDownscaled = new byte[dstLen];
                    _lastW = dstW;
                    _lastH = dstH;

                    int rowPitch = checked((int)mapped.RowPitch);
                    int totalBytes = checked(rowPitch * srcH);
                    if (_rowScratch == null || _rowScratch.Length < totalBytes)
                        _rowScratch = new byte[totalBytes];
                    Marshal.Copy(mapped.DataPointer, _rowScratch, 0, totalBytes);
                    var srcSpan = _rowScratch.AsSpan(0, totalBytes);

                    switch (desc.Format)
                    {
                        case Format.R16G16B16A16_Float:
                            HdrToneMap.DownscaleFp16ToSrgbBgra(srcSpan, srcW, srcH, rowPitch,
                                sdrWhiteLevelNits, _lastDownscaled, dstW, dstH);
                            break;
                        case Format.R10G10B10A2_UNorm:
                            HdrToneMap.DownscaleRgb10A2PqToSrgbBgra(srcSpan, srcW, srcH, rowPitch,
                                sdrWhiteLevelNits, _lastDownscaled, dstW, dstH);
                            break;
                        default:
                            DesktopFrameRules.Shrink(srcSpan, srcW, srcH, rowPitch,
                                rgbOrder: desc.Format == Format.R8G8B8A8_UNorm, _lastDownscaled, dstW, dstH);
                            break;
                    }
                }
                finally
                {
                    _context.Unmap(_staging, 0);
                }
            }
            finally
            {
                resource.Dispose();
                try { _duplication?.ReleaseFrame(); } catch { }
            }

            return CopyCachedFrame(dstW, dstH, dstLen);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "DxgiHdrCapture: frame grab failed; releasing DXGI session");
            ReleaseDevice();
            return null;
        }
    }

    private BrainDrainCapturePump.Frame CopyCachedFrame(int dstW, int dstH, int dstLen)
    {
        var pool = ArrayPool<byte>.Shared;
        var pixels = pool.Rent(dstLen);
        Buffer.BlockCopy(_lastDownscaled!, 0, pixels, 0, dstLen);
        return new BrainDrainCapturePump.Frame(dstW, dstH, pixels, pool);
    }

    private bool Init()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success && adapter != null; a++)
            {
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success && output != null; o++)
                    {
                        using (output)
                        {
                            var coords = output.Description.DesktopCoordinates;
                            var rect = new PixelRect(coords.Left, coords.Top,
                                coords.Right - coords.Left, coords.Bottom - coords.Top);
                            if (rect != _bounds && !rect.Intersects(_bounds)) continue;

                            var hr = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown,
                                DeviceCreationFlags.BgraSupport,
                                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                                out ID3D11Device? device, out ID3D11DeviceContext? context);
                            if (hr.Failure || device == null || context == null) continue;

                            _device = device;
                            _context = context;

                            try
                            {
                                using var output5 = output.QueryInterface<IDXGIOutput5>();
                                _duplication = DuplicateWithFormats(output5, _device, HdrFormats);
                            }
                            catch
                            {
                                using var output1 = output.QueryInterface<IDXGIOutput1>();
                                _duplication = output1.DuplicateOutput(_device);
                            }

                            if (_duplication != null) return true;
                            ReleaseDevice();
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "DxgiHdrCapture: initialization failed; will fall back to GDI");
            ReleaseDevice();
        }
        return false;
    }

    // Safe pinned call to IDXGIOutput5.DuplicateOutput1 (Vortice exposes DuplicateOutput1(IUnknown, Format[]) or DuplicateOutput1_).
    private static IDXGIOutputDuplication DuplicateWithFormats(IDXGIOutput5 output5, ID3D11Device device, Format[] formats)
        => output5.DuplicateOutput1(device, 0u, formats);

    private void EnsureStaging(uint width, uint height, Format format)
    {
        if (_staging != null && _stagingW == width && _stagingH == height && _stagingFormat == format) return;
        _staging?.Dispose();
        _staging = null;
        if (_device == null) return;

        var desc = new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        _staging = _device.CreateTexture2D(desc);
        _stagingW = width;
        _stagingH = height;
        _stagingFormat = format;
    }

    private void ReleaseDevice()
    {
        _staging?.Dispose(); _staging = null;
        _duplication?.Dispose(); _duplication = null;
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
        _stagingW = _stagingH = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseDevice();
        _lastDownscaled = null;
        _rowScratch = null;
    }
}
