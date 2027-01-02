using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace CCP.Avalonia.Tests;

internal static class MacTestPixels
{
    // Tests compare premultiplied BGRA, while Skia can back a Mac render target with RGBA.
    // Preserve stride, padding, alpha and premultiplication. Do not infer the order from the OS.
    internal static void CopyBgraPixels(this Bitmap source, PixelRect rect, IntPtr buffer, int bytes, int stride)
    {
        source.CopyPixels(rect, buffer, bytes, stride);
        if (!OperatingSystem.IsMacOS() || source.Format == PixelFormat.Bgra8888) return;
        if (source.Format != PixelFormat.Rgba8888)
            throw new NotSupportedException($"Expected an eight-bit RGBA or BGRA source, got {source.Format}.");
        if (rect.Width <= 0 || rect.Height <= 0 || stride < checked(rect.Width * 4) ||
            bytes < checked((rect.Height - 1) * stride + rect.Width * 4))
            throw new ArgumentOutOfRangeException(nameof(bytes));
        for (int y = 0; y < rect.Height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < rect.Width; x++)
            {
                int i = row + x * 4;
                byte r = Marshal.ReadByte(buffer, i);
                Marshal.WriteByte(buffer, i, Marshal.ReadByte(buffer, i + 2));
                Marshal.WriteByte(buffer, i + 2, r);
            }
        }
    }
}
