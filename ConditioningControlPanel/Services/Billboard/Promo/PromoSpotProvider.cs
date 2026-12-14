using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Services.Billboard.Promo
{
    /// <summary>What the "promo" art view draws: the cached picture (may be null) and the code.</summary>
    public sealed record PromoArt(string? ImagePath, string? Code);

    /// <summary>
    /// The partner offer on the Tonight Board: at most one card, read from <see cref="ConfigUrl"/>.
    /// No offer, an offer outside its dates, or Offline mode means no card. The last good file and
    /// its picture are kept on disk, so a launch without network still honours the dates.
    /// </summary>
    public sealed class PromoSpotProvider : IBillboardProvider
    {
        public const string ConfigUrl = "https://cclabs.app/promo.json";
        public const string ArtKey = "promo";
        public const string CardPrefix = "promo:";

        public const int MaxConfigBytes = 16 * 1024;
        public const int MaxImageBytes = 1024 * 1024;

        /// <summary>How long a fetched file stands before the next look.</summary>
        public static readonly TimeSpan FreshFor = TimeSpan.FromHours(3);

        /// <summary>After a failed fetch, wait this long before trying again.</summary>
        public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

        private static readonly HttpClient Http = CreateHttp();

        private readonly object _gate = new();
        private readonly string _root;
        private readonly Func<Uri, int, Task<byte[]?>> _fetch;
        private readonly Func<DateTime> _utcNow;
        private readonly Func<bool> _offline;
        private readonly Func<string, string> _text;
        private readonly SynchronizationContext? _ui;

        private bool _loaded;
        private PromoSpot? _spot;
        private DateTime _nextFetchUtc = DateTime.MinValue;
        private Task? _refresh;

        public PromoSpotProvider()
            : this(Path.Combine(App.UserDataPath, "promo-spot"), HttpFetchAsync, () => DateTime.UtcNow,
                () => App.Settings?.Current?.OfflineMode == true, Loc.Get)
        {
        }

        internal PromoSpotProvider(string root, Func<Uri, int, Task<byte[]?>> fetch, Func<DateTime> utcNow,
            Func<bool> offline, Func<string, string> text)
        {
            _root = root;
            _fetch = fetch;
            _utcNow = utcNow;
            _offline = offline;
            _text = text;
            _ui = SynchronizationContext.Current;
        }

        public string Id => "promo";

        public event EventHandler? Changed;

        private string ConfigPath => Path.Combine(_root, "promo.json");

        public IEnumerable<BillboardCardSpec> Current(BillboardContext context)
        {
            if (_offline()) return Array.Empty<BillboardCardSpec>();
            _ = RefreshAsync();
            var card = LiveCard(context.NowUtc);
            return card == null ? Array.Empty<BillboardCardSpec>() : new[] { card };
        }

        /// <summary>The offer's card at a moment, or null when nothing is running.</summary>
        public BillboardCardSpec? LiveCard(DateTime nowUtc)
        {
            EnsureLoaded();
            PromoSpot? spot;
            lock (_gate) spot = _spot;
            if (spot == null || _offline() || !spot.IsLive(new DateTimeOffset(nowUtc, TimeSpan.Zero))) return null;

            var image = spot.Image == null ? null : ImagePath(spot.Image);
            return new BillboardCardSpec(
                Id: CardPrefix + spot.Id,
                // Among the events: after what is live or waiting for the player, before tips and house cards.
                Kind: BillboardCardKind.Event,
                Priority: 10,
                Eyebrow: _text("promo_spot_eyebrow"),
                Title: spot.Title,
                Line: spot.Line,
                AccentHex: spot.Accent,
                ArtKey: ArtKey,
                ArtData: new PromoArt(image != null && File.Exists(image) ? image : null, spot.Code),
                Action: new BillboardAction(BillboardActionKind.Callback, spot.Id,
                    _text(spot.Code == null ? "promo_spot_btn_open" : "promo_spot_btn_code")));
        }

        /// <summary>The button: the code goes on the clipboard, the partner's page opens.</summary>
        public void Invoke(string actionTarget)
        {
            PromoSpot? spot;
            lock (_gate) spot = _spot;
            if (spot == null || !string.Equals(spot.Id, actionTarget, StringComparison.Ordinal)) return;
            if (spot.Code != null)
            {
                try { System.Windows.Clipboard.SetText(spot.Code); }
                catch (Exception ex) { App.Logger?.Debug("Promo spot: clipboard refused the code: {E}", ex.Message); }
            }
            Helpers.BrowserLauncher.OpenUrlOrPrompt(spot.Link.AbsoluteUri, spot.Title);
        }

        /// <summary>Looks at the file again when it is stale. Never throws; one look at a time.</summary>
        public Task RefreshAsync()
        {
            lock (_gate)
            {
                if (_refresh is { IsCompleted: false }) return _refresh;
                if (_offline() || _utcNow() < _nextFetchUtc) return Task.CompletedTask;
                _nextFetchUtc = _utcNow() + RetryAfter;
                return _refresh = Task.Run(FetchAsync);
            }
        }

        private async Task FetchAsync()
        {
            try
            {
                EnsureLoaded();
                var data = await _fetch(new Uri(ConfigUrl), MaxConfigBytes).ConfigureAwait(false);
                if (data == null) return;
                var json = Encoding.UTF8.GetString(data).TrimStart('﻿');
                var spot = PromoSpotRules.Parse(json);

                Directory.CreateDirectory(_root);
                if (spot?.Image != null) await EnsureImageAsync(spot.Image).ConfigureAwait(false);
                await File.WriteAllTextAsync(ConfigPath, json).ConfigureAwait(false);

                bool changed;
                lock (_gate)
                {
                    changed = !Equals(_spot, spot);
                    _spot = spot;
                    _nextFetchUtc = _utcNow() + FreshFor;
                }
                Prune(spot?.Image);
                if (changed) RaiseChanged();
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Promo spot refresh failed: {E}", ex.Message);
            }
        }

        /// <summary>A picture that will not come leaves the card on its plain ground.</summary>
        private async Task EnsureImageAsync(Uri image)
        {
            var path = ImagePath(image);
            if (File.Exists(path)) return;
            var data = await _fetch(image, MaxImageBytes).ConfigureAwait(false);
            if (data == null) return;
            var part = path + ".part";
            await File.WriteAllBytesAsync(part, data).ConfigureAwait(false);
            File.Move(part, path, overwrite: true);
        }

        /// <summary>One file per address, so a new picture goes up under a new name.</summary>
        private string ImagePath(Uri image) =>
            Path.Combine(_root, "img-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(image.AbsoluteUri)))[..16].ToLowerInvariant());

        private void Prune(Uri? keep)
        {
            var wanted = keep == null ? null : ImagePath(keep);
            foreach (var f in Directory.GetFiles(_root, "img-*"))
            {
                if (string.Equals(f, wanted, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private void EnsureLoaded()
        {
            lock (_gate)
            {
                if (_loaded) return;
                _loaded = true;
                try { if (File.Exists(ConfigPath)) _spot = PromoSpotRules.Parse(File.ReadAllText(ConfigPath)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private void RaiseChanged()
        {
            if (_ui != null) _ui.Post(_ => Changed?.Invoke(this, EventArgs.Empty), null);
            else Changed?.Invoke(this, EventArgs.Empty);
        }

        private static async Task<byte[]?> HttpFetchAsync(Uri uri, int cap)
        {
            using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > cap) return null;
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        private static HttpClient CreateHttp()
        {
            // No redirects: the file and the picture are ours, at the address the rules checked.
            var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ConditioningControlPanel-Promo/1");
            return http;
        }
    }
}
