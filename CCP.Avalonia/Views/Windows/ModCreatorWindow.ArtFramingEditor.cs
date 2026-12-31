using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Shapes;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class ModCreatorWindow
    {
        private readonly Dictionary<string, Button> _frameButtons = new(StringComparer.OrdinalIgnoreCase);

        // WPF ModCreatorWindow.ArtFraming.cs:62-65: the box every preview mock is fitted into.
        private const double FramePreviewMaxWidth = 260;
        private const double FramePreviewMaxHeight = 170;

        // WPF ArtFraming.cs:592: the share of a fluid surface's height the runtime centre crop may take.
        private const double FluidTrimFraction = 0.15;

        // WPF ArtFraming.cs:89-109: an unstyled button (stock Aero2 template) in the slot's bottom-left corner.
        private Button CreateFrameButton(string slot)
        {
            var button = new Button
            {
                Theme = Aero2ButtonTheme,
                Content = Loc.Get("mod_art_frame"), FontSize = 9, Padding = new Thickness(4, 1, 4, 1),
                Background = Brush.Parse("#BE1E1E32"), Foreground = Brush.Parse("#B0B0C8"),
                BorderThickness = new Thickness(0), Cursor = new Cursor(StandardCursorType.Hand),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(2, 0, 0, 2), IsVisible = false,
                Tag = slot,
            };
            ModCreatorEditSignal.MarkPassive(button);
            button.Click += async (_, _) => await OpenFramingEditor(slot);
            _frameButtons[slot] = button;
            UpdateFrameButton(slot);
            return button;
        }

        // WPF ArtFraming.cs:112-141: shown while the slot has an image; "Framed" in pink once any surface is framed.
        private void UpdateFrameButton(string slot)
        {
            if (!_frameButtons.TryGetValue(slot, out var button)) return;
            button.IsVisible = _imageSlots.TryGetValue(slot, out var path) && !string.IsNullOrEmpty(path);
            var count = _artFraming.TryGetValue(slot, out var values) ? values.Count : 0;
            button.Content = Loc.Get(count > 0 ? "mod_art_framed" : "mod_art_frame");
            button.Foreground = Brush.Parse(count > 0 ? "#FF69B4" : "#B0B0C8");
            ToolTip.SetTip(button, count switch
            {
                0 => "Choose which part of this image each UI surface shows",
                1 => "Framed for 1 surface -- click to adjust",
                _ => $"Framed for {count} surfaces -- click to adjust",
            });
        }

        // WPF ArtFraming.cs:159-327.
        private async System.Threading.Tasks.Task OpenFramingEditor(string slot)
        {
            _artFraming.TryGetValue(slot, out var stored);
            var working = BeginFramingEdit(slot, stored);
            if (working.Count == 0) return;
            if (!_imageSlots.TryGetValue(slot, out var path) || string.IsNullOrEmpty(path))
            {
                await MessageDialog.ShowAsync(this, "Nothing to frame",
                    "Pick an image for this slot first -- there is nothing to frame yet.", MessageIcon.Information);
                return;
            }
            Bitmap? bitmap = null;
            try { bitmap = DecodeFramingPreview(path); }
            catch (Exception ex) { Serilog.Log.Warning("[ModCreator] could not decode {File} for the framing preview: {Error}", System.IO.Path.GetFileName(path), ex.GetType().Name); }
            if (bitmap == null || bitmap.PixelSize.Width <= 0 || bitmap.PixelSize.Height <= 0)
            {
                bitmap?.Dispose();
                await MessageDialog.ShowAsync(this, "Cannot read that image",
                    Loc.GetF("mod_art_frame_decode", System.IO.Path.GetFileName(path)), MessageIcon.Warning);
                return;
            }
            using (bitmap)
            {
                var dialog = CreateFramingDialog(slot, bitmap, working);
                if (await dialog.ShowDialogSafe<bool>(this))
                {
                    CommitFramingEdit(_artFraming, slot, working);
                    NoteDraftEdit();
                    UpdateFrameButton(slot);
                    UpdateStatusBar();
                }
            }
        }

        // Decode directly at a supported size, or sample scanlines when the codec cannot scale.
        // Avalonia's DecodeToWidth can otherwise decode a full PNG before resizing it.
        internal static Bitmap DecodeFramingPreview(string path)
        {
            using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("Invalid image");
            int width = codec.Info.Width, height = codec.Info.Height;
            if (width <= 0 || height <= 0 || width > 65536 || height > 65536)
                throw new InvalidDataException("Invalid image size");
            double scale = Math.Min(1, 900d / Math.Max(width, height));
            int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
            int targetHeight = Math.Max(1, (int)Math.Round(height * scale));
            var nearest = codec.GetScaledDimensions((float)scale);
            var targetInfo = new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var target = new SKBitmap(targetInfo);
            if (nearest.Width <= 900 && nearest.Height <= 900)
            {
                using var decoded = new SKBitmap(new SKImageInfo(nearest.Width, nearest.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
                    throw new InvalidDataException("Cannot decode image");
                if (!decoded.ScalePixels(target, new SKSamplingOptions(SKFilterMode.Linear)))
                    throw new InvalidDataException("Cannot scale image");
            }
            else
            {
                var sourceInfo = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (codec.StartScanlineDecode(sourceInfo) != SKCodecResult.Success || (codec.ScanlineOrder != SKCodecScanlineOrder.TopDown && codec.ScanlineOrder != SKCodecScanlineOrder.BottomUp))
                    return DecodeFramingPng(path, width, height, targetWidth, targetHeight);
                using var row = new SKBitmap(width, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
                var line = new byte[width * 4];
                var pixels = new byte[targetWidth * targetHeight * 4];
                var rows = new Dictionary<int, int>();
                for (int y = 0; y < targetHeight; y++) rows[(int)((long)y * height / targetHeight)] = y;
                for (int i = 0; i < height; i++)
                {
                    int sourceY = codec.NextScanline;
                    if (!rows.TryGetValue(sourceY, out var destY))
                    {
                        if (!codec.SkipScanlines(1)) throw new InvalidDataException("Incomplete image");
                        continue;
                    }
                    if (codec.GetScanlines(row.GetPixels(), 1, row.RowBytes) != 1) throw new InvalidDataException("Incomplete image");
                    Marshal.Copy(row.GetPixels(), line, 0, line.Length);
                    for (int x = 0; x < targetWidth; x++)
                        Buffer.BlockCopy(line, (int)((long)x * width / targetWidth) * 4, pixels, (destY * targetWidth + x) * 4, 4);
                }
                Marshal.Copy(pixels, 0, target.GetPixels(), pixels.Length);
            }
            return new Bitmap(global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul,
                target.GetPixels(), new PixelSize(targetWidth, targetHeight), new Vector(96, 96), target.RowBytes);
        }

        // Skia does not offer scanline decoding for PNG. Inflate one row at a time so a
        // compressed poster never allocates its full pixel buffer, including for Adam7 passes.
        private static Bitmap DecodeFramingPng(string path, int width, int height, int tw, int th)
        {
            using var input = File.OpenRead(path);
            var data = new byte[33]; input.ReadExactly(data);
            if (!data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) throw new InvalidDataException("Unsupported image");
            int depth = data[24], color = data[25], channels = color switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
            if (channels == 0 || data[28] > 1 || !(depth == 8 || depth == 16 || ((color == 0 || color == 3) && (depth == 1 || depth == 2 || depth == 4))) || (color == 3 && depth == 16))
                throw new InvalidDataException("Unsupported PNG");
            byte[]? palette = null, transparency = null;
            using var compressed = new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            var header = new byte[8]; var buffer = new byte[65536];
            while (input.Position < input.Length)
            {
                input.ReadExactly(header); uint size = BinaryPrimitives.ReadUInt32BigEndian(header);
                if (size > input.Length - input.Position - 4) throw new InvalidDataException("Invalid PNG chunk");
                var type = System.Text.Encoding.ASCII.GetString(header, 4, 4);
                if (type == "PLTE" || type == "tRNS")
                {
                    if (size > 768) throw new InvalidDataException("Invalid PNG palette");
                    var chunk = new byte[size]; input.ReadExactly(chunk);
                    if (type == "PLTE") palette = chunk; else transparency = chunk;
                }
                else if (type == "IDAT")
                {
                    for (uint left = size; left > 0;) { int count = (int)Math.Min(left, (uint)buffer.Length); input.ReadExactly(buffer.AsSpan(0, count)); compressed.Write(buffer, 0, count); left -= (uint)count; }
                }
                else input.Seek(size, SeekOrigin.Current);
                input.Seek(4, SeekOrigin.Current);
                if (type == "IEND") break;
            }
            if (color == 3 && (palette == null || palette.Length % 3 != 0)) throw new InvalidDataException("Invalid PNG palette");
            compressed.Position = 0;
            using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
            int bpp = Math.Max(1, (channels * depth + 7) / 8);
            var pixels = new byte[tw * th * 4];
            int Sample(byte[] row, int index) => depth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(index * 2, 2)) : depth == 8 ? row[index] : (row[index * depth / 8] >> (8 - depth - index * depth % 8)) & ((1 << depth) - 1);
            int ToByte(int value) => depth == 16 ? value >> 8 : depth == 8 ? value : value * 255 / ((1 << depth) - 1);
            var passes = data[28] == 0 ? new[] { (0, 0, 1, 1) } : new[]
            {
                (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4),
                (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)
            };
            foreach (var (x0, y0, dx, dy) in passes)
            {
                int pw = Math.Max(0, (width - x0 + dx - 1) / dx), ph = Math.Max(0, (height - y0 + dy - 1) / dy);
                if (pw == 0 || ph == 0) continue;
                int rowBytes = checked((pw * channels * depth + 7) / 8);
                var current = new byte[rowBytes]; var previous = new byte[rowBytes];
                for (int py = 0; py < ph; py++)
                {
                int y = y0 + py * dy;
                int ty = (int)(((long)y * th + height - 1) / height);
                int filter = zlib.ReadByte(); if (filter < 0 || filter > 4) throw new InvalidDataException("Invalid PNG filter");
                zlib.ReadExactly(current);
                for (int i = 0; i < rowBytes; i++)
                {
                    int a = i >= bpp ? current[i - bpp] : 0, b = previous[i], c = i >= bpp ? previous[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    int predictor = filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => pa <= pb && pa <= pc ? a : pb <= pc ? b : c };
                    current[i] = unchecked((byte)(current[i] + predictor));
                }
                if (ty < th && y == (int)((long)ty * height / th))
                {
                    for (int x = 0; x < tw; x++)
                    {
                        int sourceX = (int)((long)x * width / tw);
                        if (sourceX < x0 || (sourceX - x0) % dx != 0) continue;
                        int src = (sourceX - x0) / dx * channels, r, g, b, alpha = 255, first = Sample(current, src);
                        if (color == 3)
                        {
                            if (first * 3 + 2 >= palette!.Length) throw new InvalidDataException("Invalid PNG palette index");
                            r = palette[first * 3]; g = palette[first * 3 + 1]; b = palette[first * 3 + 2];
                            if (transparency != null && first < transparency.Length) alpha = transparency[first];
                        }
                        else if (color == 0 || color == 4) { r = g = b = ToByte(first); if (color == 4) alpha = ToByte(Sample(current, src + 1)); else if (transparency?.Length >= 2 && first == BinaryPrimitives.ReadUInt16BigEndian(transparency)) alpha = 0; }
                        else { int green = Sample(current, src + 1), blue = Sample(current, src + 2); r = ToByte(first); g = ToByte(green); b = ToByte(blue); if (color == 6) alpha = ToByte(Sample(current, src + 3)); else if (transparency?.Length >= 6 && first == BinaryPrimitives.ReadUInt16BigEndian(transparency) && green == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2)) && blue == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4))) alpha = 0; }
                        int dst = (ty * tw + x) * 4; pixels[dst] = (byte)((b * alpha + 127) / 255); pixels[dst + 1] = (byte)((g * alpha + 127) / 255); pixels[dst + 2] = (byte)((r * alpha + 127) / 255); pixels[dst + 3] = (byte)alpha;
                    }
                }
                (current, previous) = (previous, current);
                }
            }
            using var bitmap = new SKBitmap(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul);
            Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            return new Bitmap(global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul, bitmap.GetPixels(), new PixelSize(tw, th), new Vector(96, 96), bitmap.RowBytes);
        }

        // WPF ArtFraming.cs:689-702: approximations of the chip and card scrims. Built per preview (a static
        // brush here would have to be immutable; these are tiny).
        private static LinearGradientBrush FramingScrim(ArtScrim scrim) => new()
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = scrim == ArtScrim.FullFace
                ? new GradientStops { new(Color.FromArgb(0x59, 0, 0, 0), 0), new(Color.FromArgb(0xB8, 0, 0, 0), .42), new(Color.FromArgb(0xE6, 0, 0, 0), 1) }
                : new GradientStops { new(Color.FromArgb(0x00, 0, 0, 0), .28), new(Color.FromArgb(0x73, 0, 0, 0), .62), new(Color.FromArgb(0xDE, 0, 0, 0), 1) },
        };

        // WPF ArtFraming.cs:206-297: heading, blurb, one card per surface, source footer, Reset all / Cancel / Done.
        internal Window CreateFramingDialog(string slot, Bitmap bitmap, Dictionary<string, ModArtFraming> working)
        {
            var aspect = (double)bitmap.PixelSize.Width / bitmap.PixelSize.Height;
            var surfaces = working.Keys.Select(ModArtFramingRegistry.FindSurface).OfType<ArtSurface>().ToList();
            var resets = new List<Action>();
            var body = new StackPanel { Margin = new Thickness(16) };

            body.Children.Add(new TextBlock
            {
                Text = $"Framing {System.IO.Path.GetFileName(slot)}",
                Foreground = Brush.Parse("#FF69B4"),
                FontSize = 16,
                FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            });

            // WPF :222-231: the single-surface blurb only promises exactness for a fixed-size surface.
            var blurb = surfaces.Count > 1
                ? $"This one file paints {surfaces.Count} differently-shaped surfaces, so each gets its own crop. " +
                  "Frame them one at a time -- what you choose here is stored per surface, which is why you do " +
                  "not have to pre-crop the PNG and lose your original."
                : surfaces.Count == 1 && surfaces[0].FluidWidth
                    ? "This is a mock of the real surface, with the same darkening the app lays over the art. Its " +
                      "height is fixed but its width follows the window, so the shape here is representative rather " +
                      "than exact -- see the note under the preview."
                    : "This is a mock of the real surface, at its real shape, with the same darkening the app lays " +
                      "over the art. What you see is what ships.";
            body.Children.Add(new TextBlock
            {
                Text = blurb + "\n\n" + Loc.Get("mod_art_frame_help"),
                Foreground = Brush.Parse("#909090"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                MaxWidth = 780,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 14),
            });

            var cards = new WrapPanel { MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left };
            var caption = FramingCaptionFor(slot);
            foreach (var surface in surfaces)
                cards.Children.Add(BuildFramingCard(surface, bitmap, aspect, working[surface.Id], caption, resets));
            body.Children.Add(cards);

            body.Children.Add(new TextBlock
            {
                Text = $"Source image: {bitmap.PixelSize.Width}x{bitmap.PixelSize.Height} " +
                       $"({aspect.ToString("0.00", CultureInfo.InvariantCulture)}:1). " +
                       "The numbers under each preview are what lands in mod.json under artFraming, " +
                       "if you ever want to nudge them by hand.",
                Foreground = Brush.Parse("#707080"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 780,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 14, 0, 0),
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var resetAll = CreateFramingDialogButton(Loc.Get("mod_art_frame_reset_all"), accent: false);
            var cancel = CreateFramingDialogButton(Loc.Get("btn_cancel"), accent: false);
            var ok = CreateFramingDialogButton("Done", accent: true);
            row.Children.Add(resetAll); row.Children.Add(cancel); row.Children.Add(ok);
            body.Children.Add(row);

            // WPF :276-293: sized to its content up to 920 x 840, not resizable, kept out of the taskbar.
            var dialog = new Window
            {
                Title = Loc.Get("mod_art_frame_title"),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brush.Parse("#1A1A2E"),
                SizeToContent = SizeToContent.WidthAndHeight,
                CanResize = false,
                ShowInTaskbar = false,
                MaxWidth = 920,
                MaxHeight = 840,
                Content = new ScrollViewer
                {
                    Content = body,
                    VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                },
            };
            resetAll.Click += (_, _) => { foreach (var reset in resets) reset(); };
            cancel.Click += (_, _) => dialog.Close(false);
            ok.Click += (_, _) => dialog.Close(true);
            return dialog;
        }

        // WPF ArtFraming.cs:334-527: the mock, its scrim and caption, the fluid band and note, the readout, and
        // drag / wheel / double-click. There is no per-card Reset button on WPF: double-click resets a card.
        private Control BuildFramingCard(ArtSurface surface, Bitmap bitmap, double sourceAspect,
                                         ModArtFraming framing, string caption, List<Action> resets)
        {
            var width = Math.Min(FramePreviewMaxWidth, FramePreviewMaxHeight * surface.AspectRatio);
            var height = width / surface.AspectRatio;
            if (height > FramePreviewMaxHeight)
            {
                height = FramePreviewMaxHeight;
                width = height * surface.AspectRatio;
            }

            var card = new StackPanel { Margin = new Thickness(0, 0, 14, 14), Tag = surface.Id };
            card.Children.Add(new TextBlock
            {
                Text = Loc.Get("mod_art_frame_surface_" + surface.Id),
                Foreground = Brush.Parse("#FFB6C1"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 0, 0, 4),
            });

            var brush = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
            var holder = new Grid
            {
                Width = width,
                Height = height,
                Cursor = new Cursor(StandardCursorType.SizeAll),
                Background = Brushes.Transparent,   // hit-testable, so the drag lives on the holder
                ClipToBounds = true,
            };
            holder.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(surface.CornerRadius), IsHitTestVisible = false });
            if (surface.Scrim != ArtScrim.None)
            {
                holder.Children.Add(new Border { Background = FramingScrim(surface.Scrim), CornerRadius = new CornerRadius(surface.CornerRadius), IsHitTestVisible = false });
                holder.Children.Add(BuildScrimCaption(surface, caption, height));
            }
            // Under the outline, over the scrim (WPF :398-401).
            if (surface.FluidWidth) holder.Children.Add(BuildFluidTrimBand(height));
            holder.Children.Add(new Border { CornerRadius = new CornerRadius(surface.CornerRadius), BorderBrush = Brush.Parse("#505070"), BorderThickness = new Thickness(1), IsHitTestVisible = false });
            card.Children.Add(holder);

            if (surface.FluidWidth)
            {
                card.Children.Add(new TextBlock
                {
                    Text = Loc.Get("mod_art_frame_fluid"),
                    Foreground = Brush.Parse("#C8B08A"),
                    FontSize = 10,
                    LineHeight = 14,
                    Margin = new Thickness(0, 4, 0, 0),
                    MaxWidth = width + 20,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            var readout = new TextBlock
            {
                Foreground = Brush.Parse("#808090"),
                FontSize = 10,
                Margin = new Thickness(0, 4, 0, 0),
                MaxWidth = width + 20,
                HorizontalAlignment = HorizontalAlignment.Left,
                TextWrapping = TextWrapping.Wrap,
            };
            card.Children.Add(readout);

            void Refresh()
            {
                var box = ModArtFramingRegistry.ToViewbox(framing, sourceAspect, surface.AspectRatio);
                brush.SourceRect = new RelativeRect(box.X, box.Y, box.Width, box.Height, RelativeUnit.Relative);
                readout.Text = framing.IsDefault ? Loc.Get("mod_art_frame_auto") : Loc.GetF("mod_art_frame_values",
                    framing.CenterX.ToString("0.###", CultureInfo.InvariantCulture), framing.CenterY.ToString("0.###", CultureInfo.InvariantCulture),
                    framing.Zoom.ToString("0.##", CultureInfo.InvariantCulture));
            }
            void Reset() { framing.CenterX = .5; framing.CenterY = .5; framing.Zoom = 1; Refresh(); }
            resets.Add(Reset);

            Point? start = null; double x = .5, y = .5;
            holder.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(holder).Properties.IsLeftButtonPressed) return;
                if (e.ClickCount >= 2) { Reset(); start = null; e.Pointer.Capture(null); }
                else { start = e.GetPosition(holder); x = framing.CenterX; y = framing.CenterY; e.Pointer.Capture(holder); }
                e.Handled = true;
            };
            holder.PointerMoved += (_, e) =>
            {
                if (start == null) return;
                var p = e.GetPosition(holder);
                PanFraming(framing, sourceAspect, surface.AspectRatio, x, y, (p.X - start.Value.X) / width, (p.Y - start.Value.Y) / height);
                Refresh();
            };
            holder.PointerReleased += (_, e) => { start = null; e.Pointer.Capture(null); };
            holder.PointerCaptureLost += (_, _) => start = null;
            holder.PointerWheelChanged += (_, e) => { if (e.Delta.Y == 0) return; ZoomFraming(framing, sourceAspect, surface.AspectRatio, e.Delta.Y > 0); Refresh(); e.Handled = true; };
            Refresh();
            return card;
        }

        // WPF ArtFraming.cs:535-577: the foot caption, or (full-face scrim) the top caption over a stepper stand-in.
        internal static Control BuildScrimCaption(ArtSurface surface, string caption, double height)
        {
            var fontSize = Math.Max(9, Math.Min(13, height / 9));
            var text = new TextBlock
            {
                Text = caption,
                Foreground = Brushes.White,
                FontSize = fontSize,
                FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
            };
            if (surface.Scrim != ArtScrim.FullFace)
            {
                text.VerticalAlignment = VerticalAlignment.Bottom;
                text.HorizontalAlignment = HorizontalAlignment.Center;
                text.Margin = new Thickness(4, 0, 4, 3);
                return text;
            }
            return new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(3, 2, 3, 3),
                IsHitTestVisible = false,
                Children =
                {
                    text,
                    new TextBlock
                    {
                        Text = "−   15m   +",
                        Foreground = Brushes.White,
                        FontSize = Math.Max(8, fontSize - 2),
                        TextAlignment = TextAlignment.Center,
                        Margin = new Thickness(0, 4, 0, 0),
                        IsHitTestVisible = false,
                    },
                },
            };
        }

        // WPF ArtFraming.cs:599-613: the dashed safe band, inset top and bottom by a rounded 15 % of the height.
        internal static Control BuildFluidTrimBand(double height)
        {
            var inset = Math.Round(height * FluidTrimFraction);
            return new Rectangle
            {
                Margin = new Thickness(0, inset, 0, inset),
                Stroke = new SolidColorBrush(Color.FromArgb(150, 0xE8, 0xD8, 0xB0)),
                StrokeThickness = 1,
                StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double> { 4, 3 },
                IsHitTestVisible = false,
            };
        }

        // WPF ArtFraming.cs:615-630: an unstyled button (stock Aero2 template), pink for Done.
        private Button CreateFramingDialogButton(string text, bool accent) => new()
        {
            Theme = Aero2ButtonTheme,
            Content = text,
            MinWidth = 84,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(8, 0, 0, 0),
            FontSize = 12,
            Cursor = new Cursor(StandardCursorType.Hand),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush.Parse(accent ? "#FF69B4" : "#505070"),
            Background = Brush.Parse(accent ? "#FF1493" : "#252542"),
            Foreground = Brushes.White,
        };

        // WPF ArtFraming.cs:637-646: the slot's display name without its pixel hint, else the file name.
        private string FramingCaptionFor(string slot)
        {
            var name = _imageNames.TryGetValue(slot, out var n) && !string.IsNullOrWhiteSpace(n)
                ? n
                : System.IO.Path.GetFileNameWithoutExtension(slot);
            var paren = name.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) name = name[..paren];
            return name.Trim();
        }

        // Working copies keep pointer edits isolated until the dialog is accepted.
        internal static Dictionary<string, ModArtFraming> BeginFramingEdit(
            string slot, IReadOnlyDictionary<string, ModArtFraming>? stored)
            => ModArtFramingRegistry.FramableBindingsFor(slot).Select(b => b.SurfaceId).Distinct(StringComparer.Ordinal)
                .ToDictionary(id => id, id => stored != null && stored.TryGetValue(id, out var value)
                    ? ModArtFramingRules.Sanitize(value) : new ModArtFraming(), StringComparer.Ordinal);

        internal static void CommitFramingEdit(
            Dictionary<string, Dictionary<string, ModArtFraming>> destination, string slot,
            IReadOnlyDictionary<string, ModArtFraming> working)
        {
            var entries = new Dictionary<string, Dictionary<string, ModArtFraming>> { [slot] = new(working) };
            var kept = ModArtFramingRules.ReadManifestSection(entries);
            if (kept.TryGetValue(slot, out var surfaces)) destination[slot] = surfaces;
            else destination.Remove(slot);
        }

        internal static double ClampFramingCenter(double value, double size)
        {
            if (double.IsNaN(value) || double.IsNaN(size) || size <= 0 || size >= 1) return 0.5;
            return Math.Clamp(value, size / 2, 1 - size / 2);
        }

        internal static void PanFraming(ModArtFraming framing, double sourceAspect, double surfaceAspect,
            double startX, double startY, double deltaX, double deltaY)
        {
            var window = ModArtFramingRegistry.ToViewbox(framing, sourceAspect, surfaceAspect);
            framing.CenterX = ClampFramingCenter(startX - deltaX * window.Width, window.Width);
            framing.CenterY = ClampFramingCenter(startY - deltaY * window.Height, window.Height);
        }

        internal static void ZoomFraming(ModArtFraming framing, double sourceAspect, double surfaceAspect, bool zoomIn)
        {
            framing.Zoom = Math.Clamp(framing.Zoom * (zoomIn ? 1.12 : 1 / 1.12), 1, ModArtFramingRegistry.MaxZoom);
            PanFraming(framing, sourceAspect, surfaceAspect, framing.CenterX, framing.CenterY, 0, 0);
        }
    }
}
