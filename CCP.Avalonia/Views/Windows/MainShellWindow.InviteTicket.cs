// PORTED from ConditioningControlPanel/MainWindow/MainWindow.InviteTicket.cs (main e2d4e35ef): the header
// invite ticket. Shown only while this account holds an unused invite code this month (Core
// InviteTicketRule); wobbles now and then when motion allows; a click opens the invites card.
using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls.Invites;
using ConditioningControlPanel.Services.Invites;
using Serilog;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private DispatcherTimer? _inviteTicketFirst, _inviteTicketRefresh, _inviteTicketWobble;
        private BeatLoop? _inviteTicketBeat;
        private IDisposable? _inviteTicketIdentityDelay, _invitesCardDelay;
        private TaskCompletionSource? _invitesCardDone;
        private bool _inviteTicketReading, _inviteTicketShown;
        private readonly Random _inviteTicketRng = new();

        /// <summary>The ticket's server read (tests swap the wire).</summary>
        internal Func<IInviteApi> InviteTicketApi { get; set; } = () => new InviteApi();

        private InvitePanel? InvitesCard => AppSettingsPageIfCreated?.SectionAccount.PlansView.FindControl<InvitePanel>("InvitesCard");

        /// <summary>WPF InitializeInviteTicket: one delayed read, then every 30 min and on account change;
        /// every read the invites card makes repaints the ticket too.</summary>
        private void InitializeInviteTicket()
        {
            _inviteTicketFirst = new DispatcherTimer { Interval = InviteTicketRule.StartupDelay };
            _inviteTicketFirst.Tick += (_, _) => { _inviteTicketFirst?.Stop(); _ = RefreshInviteTicketAsync(); };
            _inviteTicketFirst.Start();
            _inviteTicketRefresh = new DispatcherTimer { Interval = InviteTicketRule.RefreshEvery };
            _inviteTicketRefresh.Tick += (_, _) => _ = RefreshInviteTicketAsync();
            _inviteTicketRefresh.Start();
            _inviteTicketWobble = new DispatcherTimer { Interval = InviteTicketRule.NextWobble(_inviteTicketRng) };
            _inviteTicketWobble.Tick += (_, _) => WobbleInviteTicket();
            if (InvitesCard is { } card) WireInviteTicketCard(card);
            CoreAccount.UnifiedIdentityChanged += OnInviteTicketIdentityChanged;
            // Better than WPF (P01): no wobble ticks while the panel window is hidden.
            PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) SyncInviteWobble(); };
            Closed += (_, _) =>
            {
                CoreAccount.UnifiedIdentityChanged -= OnInviteTicketIdentityChanged;
                _inviteTicketFirst?.Stop(); _inviteTicketRefresh?.Stop(); _inviteTicketWobble?.Stop();
                _inviteTicketBeat?.Stop(); _inviteTicketBeat = null;
                _inviteTicketIdentityDelay?.Dispose(); _inviteTicketIdentityDelay = null;
                _invitesCardDelay?.Dispose(); _invitesCardDelay = null;
                _invitesCardDone?.TrySetResult(); _invitesCardDone = null;
                InvitePanel.CancelExpiry(); // no end-of-week one-shot outlives the shell
            };
        }

        private void WireInviteTicketCard(InvitePanel card) => card.Read += ApplyInviteTicket;

        /// <summary>A different account: hide at once, read again once the new identity has settled.</summary>
        private void OnInviteTicketIdentityChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (_windowClosed) return;
            ApplyInviteTicket(InviteMine.Unreachable);
            _inviteTicketIdentityDelay?.Dispose();
            _inviteTicketIdentityDelay = DispatcherTimer.RunOnce(() =>
            {
                _inviteTicketIdentityDelay = null;
                _ = RefreshInviteTicketAsync();
            }, TimeSpan.FromSeconds(3));
        });

        internal async Task RefreshInviteTicketAsync()
        {
            if (_windowClosed || _inviteTicketReading) return;
            try
            {
                if (InviteApi.DefaultIdentity() == null) { ApplyInviteTicket(InviteMine.Unreachable); return; }
                _inviteTicketReading = true;
                var api = InviteTicketApi();
                ApplyInviteTicket(await Task.Run(() => api.MineAsync()));
            }
            catch (Exception ex)
            {
                Log.Debug("[Invites] ticket refresh failed: {E}", ex.GetType().Name);
                ApplyInviteTicket(InviteMine.Unreachable);
            }
            finally { _inviteTicketReading = false; }
        }

        internal void ApplyInviteTicket(InviteMine? mine)
        {
            // WPF MainWindow.InviteTicket.cs:99: the Tonight Board's Waiting card reads the same answer.
            try { Services.Billboard.Providers.WaitingSignals.NoteInvites(mine); } catch { }
            PostInviteNews(mine);
            if (Named<Button>("BtnInviteTicket") is not { } ticket) return;
            ticket.IsVisible = _inviteTicketShown = InviteTicketRule.ShouldShow(mine);
            SyncInviteWobble();
        }

        private void PostInviteNews(InviteMine? mine)
        {
            try
            {
                var settings = CoreSettings.Current;
                var news = InviteClaimNotice.Decide(mine, settings.UnifiedId, settings.InboxStamps, out bool changed);
                if (changed) CoreSettings.Save();
                foreach (var item in news)
                {
                    var name = item.Name ?? Loc.Get("invites_news_someone");
                    bool subscribed = item.Kind == InviteNewsKind.Subscribed;
                    var title = subscribed
                        ? (item.Name == null ? Loc.Get("invites_news_subscribed_plain") : Loc.GetF("invites_news_subscribed", name))
                        : Loc.GetF("invites_news_claimed", name);
                    var body = Loc.Get(subscribed ? "invites_news_subscribed_body" : "invites_news_claimed_body");
                    Platform.StartupLadder.PresentOrInbox(new Services.Startup.InboxItem
                    {
                        Key = item.Key, Glyph = subscribed ? IconMap.InviteSubscribedKey : IconMap.InviteClaimedKey, Title = title, Summary = body,
                        Open = () => Dialogs.InboxNoticeCard.Present(this, title, body,
                            Loc.Get("invites_news_see"), OpenInvitesCard),
                    });
                }
            }
            catch (Exception ex) { Log.Debug("[Invites] news failed: {E}", ex.GetType().Name); }
        }

        /// <summary>The wobble runs only while the ticket is up AND the window is shown.</summary>
        private void SyncInviteWobble()
        {
            if (_inviteTicketWobble == null) return;
            bool run = _inviteTicketShown && IsVisible;
            if (run && !_inviteTicketWobble.IsEnabled) _inviteTicketWobble.Start();
            else if (!run) _inviteTicketWobble.Stop();
        }

        internal bool InviteWobbleRunning => _inviteTicketWobble?.IsEnabled == true;

        /// <summary>WPF WobbleInviteTicket: a 420 ms shake about the -8 degree rest and a small pop.
        /// Driven by <see cref="BeatLoop"/>: <c>Animation.RunAsync</c> on a Transform throws InvalidCastException in Avalonia 12.</summary>
        internal void WobbleInviteTicket()
        {
            if (_inviteTicketWobble != null) _inviteTicketWobble.Interval = InviteTicketRule.NextWobble(_inviteTicketRng);
            if (!AmbientFxCanvas.Env.AllowTransitions || !IsVisible || Named<Button>("BtnInviteTicket") is not { IsVisible: true } ticket
                || ticket.Content is not Control { RenderTransform: TransformGroup g } content
                || g.Children[0] is not ScaleTransform scale || g.Children[1] is not RotateTransform tilt) return;
            _inviteTicketBeat?.Stop();
            BeatLoop? loop = null;
            void Reset() { tilt.Angle = InviteTicketRest; scale.ScaleX = scale.ScaleY = 1.0; loop?.Stop(); }
            loop = new BeatLoop(content, t =>
            {
                (tilt.Angle, scale.ScaleX) = InviteTicketPose(t);
                scale.ScaleY = scale.ScaleX;
                if (t >= 0.420) Reset();
            }) { OnParked = Reset };
            _inviteTicketBeat = loop;
            loop.Start();
        }

        private const double InviteTicketRest = -8;

        /// <summary>WPF WobbleInviteTicket (InviteTicket.cs:160-182) at <paramref name="t"/> seconds: the tilt walks its
        /// EasingDoubleKeyFrames with no easing, so straight lines between keys; the pop is a 140 ms quadratic-out rise
        /// to 1.12 played back on AutoReverse.</summary>
        internal static (double Tilt, double Scale) InviteTicketPose(double t)
        {
            const double rest = InviteTicketRest;
            (double At, double V)[] tiltKeys =
            {
                (0, rest), (0.070, rest - 14), (0.160, rest + 11), (0.250, rest - 8), (0.335, rest + 4), (0.420, rest)
            };
            double u = Math.Clamp(t <= 0.140 ? t / 0.140 : (0.280 - t) / 0.140, 0, 1);
            return (BeatLoop.Keys(t, tiltKeys), 1 + 0.12 * (1 - (1 - u) * (1 - u)));
        }

        internal void BtnInviteTicket_Click(object? sender, RoutedEventArgs e) => OpenInvitesCard();

        /// <summary>WPF MainWindow/MainWindow.InviteTicket.cs:200: Settings > Account, a forced read, and the card scrolled into view.
        /// Refused under Lockdown (no veil on this head yet).</summary>
        internal void OpenInvitesCard()
        {
            if (_windowClosed || LockdownActive) return;
            OpenAppSettingsSection("account");
            _invitesCardDelay?.Dispose();
            _invitesCardDone?.TrySetResult();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _invitesCardDone = done;
            InvitesCardOpened = done.Task;
            _invitesCardDelay = DispatcherTimer.RunOnce(async () =>
            {
                _invitesCardDelay = null;
                try
                {
                    if (InvitesCard is not { } card) return;
                    await card.RefreshAsync(force: true);
                    card.BringIntoView();
                }
                catch (Exception ex) { Log.Debug("[Invites] open invites card failed: {E}", ex.GetType().Name); }
                finally { done.TrySetResult(); }
            }, InvitesCardSettle);
        }

        /// <summary>WPF's 300 ms settle before the forced read (tests shorten it).</summary>
        internal TimeSpan InvitesCardSettle { get; set; } = TimeSpan.FromMilliseconds(300);

        /// <summary>Completes when the last OpenInvitesCard has read and scrolled (tests await it).</summary>
        internal Task InvitesCardOpened { get; private set; } = Task.CompletedTask;
    }
}
