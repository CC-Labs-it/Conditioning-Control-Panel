using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// The VR page's pictures: a catalogue thumbnail (https, fetched once a run through the default proxy, so a
    /// CCP_USERDATA_DIR sandbox refuses it), a local file, or this head's own avares still. WPF hands an https address to
    /// BitmapImage, which downloads it; Avalonia's Bitmap takes a stream, so the fetch is here. Bitmaps decode off the UI
    /// thread; brushes are made on it. Offline mode fetches nothing.
    /// </summary>
    internal static class VrPictures
    {
        /// <summary>The placeholder a picture shows until it arrives, or when there is none.</summary>
        internal static readonly IBrush None = new ImmutableSolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x2E));

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Cache = new(StringComparer.Ordinal);

        /// <summary>Paints <paramref name="target"/> with the picture, the placeholder until it arrives or when there is none.
        /// A later call on the same target wins.</summary>
        public static void Paint(Border target, string? source, int decodeWidth)
        {
            target.Tag = source;
            target.Background = None;
            Load(source, decodeWidth, brush => { if (Equals(target.Tag, source)) target.Background = brush; });
        }

        /// <summary>Calls <paramref name="done"/> on the UI thread with the picture's brush; never when there is none.</summary>
        public static void Load(string? source, int decodeWidth, Action<IBrush> done)
        {
            var uri = Accept(source);
            if (uri == null) return;
            var key = uri.AbsoluteUri + "|" + decodeWidth;
            var task = Cache.GetOrAdd(key, _ => Task.Run(() => DecodeAsync(uri, decodeWidth)));
            if (task.IsCompletedSuccessfully && task.Result is { } ready)
            {
                done(Brush(ready));
                return;
            }
            _ = task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result is { } bmp) Dispatcher.UIThread.Post(() => done(Brush(bmp)));
                else Cache.TryRemove(new KeyValuePair<string, Task<Bitmap?>>(key, t));   // a failed fetch is tried again next paint
            }, TaskScheduler.Default);
        }

        internal static Uri? Accept(string? source)
        {
            if (string.IsNullOrWhiteSpace(source) || !Uri.TryCreate(source, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme == Uri.UriSchemeHttps) return CoreSettings.HasProvider && CoreSettings.Current.OfflineMode ? null : uri;
            return uri.IsFile || uri.Scheme == "avares" ? uri : null;
        }

        private static IBrush Brush(Bitmap bmp) => new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };

        private static async Task<Bitmap?> DecodeAsync(Uri uri, int decodeWidth)
        {
            try
            {
                Stream stream;
                if (uri.Scheme == "avares") stream = AssetLoader.Open(uri);
                else if (uri.IsFile) stream = File.OpenRead(uri.LocalPath);
                else stream = new MemoryStream(await Http.GetByteArrayAsync(uri).ConfigureAwait(false));
                using (stream) return Bitmap.DecodeToWidth(stream, decodeWidth);
            }
            catch (Exception ex)
            {
                Log.Debug("[VR] picture not loaded: {E}", ex.Message);
                return null;
            }
        }
    }
}
