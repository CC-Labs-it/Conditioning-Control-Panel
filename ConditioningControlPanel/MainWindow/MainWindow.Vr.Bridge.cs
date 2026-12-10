using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CCP.Core.Vr;
using ConditioningControlPanel.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The home bridge's HypnoTube hook (owner rule, 2026-12-10, BRIEF-BRIDGE): when the headset starts a catalogue
    /// video, this app opens that video's REAL page, VISIBLE on the PC and muted (a normal page view, ads load in view;
    /// the page is never hidden or minimised), reads the video address from the open page, and pauses the page's own
    /// player so HypnoTube serves the file once. The bridge then passes that file to the headset. Owner decision the
    /// same day (survey answer "Show it inside the VR page"): the page shows in a panel on the VR page right under the
    /// send card (<see cref="VrVideoPageView"/>), so the player never leaves the VR page and the dashboard browser is
    /// never touched. This app never fetches a HypnoTube page any other way.
    ///
    /// <para>VR first (BRIEF-VRFIRST): a video the headset picks inside VR reaches this hook with no send behind it.
    /// The app then switches ITS OWN tab to the VR page so the playing card and the page show (never the window to the
    /// foreground over another app); when the app is minimised, a toast says what plays.</para>
    /// </summary>
    public partial class MainWindow
    {
        private readonly SemaphoreSlim _vrResolveGate = new(1, 1);
        private VrVideoPageView? _vrPageView;
        private CancellationTokenSource? _vrResolveCts;

        /// <summary>The bridge's resolver (VrBridgeSources.Resolver). Any thread; one page at a time. A read ends early
        /// when the panel closes or a new pick takes it over.</summary>
        internal async Task<VrVideoInfo?> ResolveVrVideoAsync(string id, CancellationToken ct)
        {
            if (!VrIntent.IsTrackId(id)) return null;
            await _vrResolveGate.WaitAsync(ct).ConfigureAwait(false);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                _vrResolveCts = cts;
                var opened = await Dispatcher.InvokeAsync(() => OpenVrVideoPageAsync(id)).Task.Unwrap().ConfigureAwait(false);
                if (!opened)
                {
                    App.Logger?.Information("[VR bridge] video page not opened");
                    return null;
                }
                var info = await VrPageReader.WaitAsync(c => ReadVrVideoPageAsync(id, c), id, VrPageReader.DefaultTimeout,
                    VrPageReader.DefaultGap, cts.Token).ConfigureAwait(false);
                App.Logger?.Information("[VR bridge] video page read: {Outcome}", info == null ? "no source" : "ok");
                return info;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                App.Logger?.Information("[VR bridge] video page read ended: the panel closed or moved on");
                return null;
            }
            finally
            {
                Interlocked.CompareExchange(ref _vrResolveCts, null, cts);
                _vrResolveGate.Release();
            }
        }

        /// <summary>UI thread: shows the video's page in the VR page's panel (building the VR page, collapsed, when the
        /// player never opened it). False in offline mode or when the panel's browser cannot start.</summary>
        private async Task<bool> OpenVrVideoPageAsync(string id)
        {
            if (App.Settings?.Current?.OfflineMode == true) return false;
            if (_vrView == null) BuildLaneTab(VrTabKey);
            var view = _vrView;
            if (view == null) return false;
            var fromHeadset = _vrTrack == null || _vrTrack.Pick.Track != id;
            if (fromHeadset)
            {
                // Picked inside VR: it replaces a send from this PC that named another video.
                _vrTrack = null;
                _vrQueued = null;
                _vrNow.OnHeadsetPick(id, App.Vr?.Index.Find(id)?.Title, App.Vr?.Bridge?.Counts, DateTime.UtcNow);
            }
            if (_vrPageView == null || _vrPageView.IsClosed) _vrPageView = new VrVideoPageView();
            var page = _vrPageView;
            view.ShowVideoPage(page);
            var opening = page.OpenAsync(id);
            RefreshVrPlaying();
            if (fromHeadset) FollowHeadsetPick();
            var ok = await opening.ConfigureAwait(true);
            if (!ok)
            {
                if (ReferenceEquals(_vrPageView, page)) CloseVrVideoPage();
                return false;
            }
            return true;
        }

        /// <summary>A pick made inside VR: the app shows its own VR page (a tab switch inside the app, never an
        /// activation); minimised or hidden, it says what plays in a toast instead.</summary>
        private void FollowHeadsetPick()
        {
            if (_vrView == null || !_vrView.IsVisible) ShowTab(VrTabKey);
            if (WindowState != WindowState.Minimized && IsVisible) return;
            var title = _vrView?.PlayingShown == true ? _vrView.PlayingTitle : null;
            if (title == null) return;
            App.Notifications?.Show(Loc.GetF("vr_toast_playing_fmt", title), Services.NotificationType.Info,
                TimeSpan.FromSeconds(9), Loc.Get("vr_toast_open_page"), () => ShowTab(VrTabKey));
        }

        /// <summary>One run of the page reader in the panel, on the UI thread. A closed panel, or one that moved on to
        /// another video, cancels the read instead of letting it wait out its timeout.</summary>
        private Task<string?> ReadVrVideoPageAsync(string id, CancellationToken ct) =>
            Dispatcher.InvokeAsync(async () =>
            {
                var page = _vrPageView;
                if (page == null || page.IsClosed || page.VideoId != id)
                {
                    CancelVrResolve();
                    return null;
                }
                return await page.ReadAsync().ConfigureAwait(true);
            }, DispatcherPriority.Normal, ct).Task.Unwrap();

        /// <summary>Closes the panel and its browser, and ends a read in progress. UI thread.</summary>
        private void CloseVrVideoPage()
        {
            CancelVrResolve();
            var page = _vrPageView;
            _vrPageView = null;
            _vrView?.HideVideoPage();
            page?.Close();
        }

        private void CancelVrResolve()
        {
            try { _vrResolveCts?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        /// <summary>The bridge stopped (any thread: panic, Lockdown, sign-out, unpair, a lost Prime, exit): the page
        /// closes, and what played through the bridge is over.</summary>
        internal void OnVrBridgeStopped() =>
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                CloseVrVideoPage();
                if (!_vrInFlight) EndVrPlaying();
            }));
    }
}
