using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

// ============================================================================
// GOON GAME — dev play-test cockpit (launched with `--goon-test`).
//
// PORTED from ConditioningControlPanel/GoonTestWindow.xaml.cs.
//
// NOT A PLAYER SURFACE ON EITHER HEAD. WPF opens this window only for the developer
// switch `--goon-test` (App.xaml.cs:3927-3935); no menu, tab or button reaches it.
// This head registers no such switch, so the window is reachable only from the
// headless render. By the parity brief's rule (what a WPF player never sees does
// not belong here either) its verbs stay inert on purpose, and that is not a gap a
// player can see or feel.
//
// The WPF original drove two INDEPENDENT player panels, each with its own
// GoonGameService, over either the real /v2/goon signaling + WebRTC transport or
// GoonLoopbackTransport.CreatePair(). GoonTestPanel and GoonGameService live only
// in the WPF head; GoonMatchService and the transports are in CCP.Core. This layer
// carries the COCKPIT CHROME — mode bar, enablement rules, status strip, panel
// hosts — with every service verb inert. The ordering comment that mattered most on
// the original (AdoptLobby BEFORE ConnectAsync, or both sides strand in Idle) is
// kept verbatim on the inert verb.
// ============================================================================

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class GoonTestWindow : Window
    {
        private readonly RadioButton _radioLoopback;
        private readonly ComboBox _cmbLoopProfile;
        private readonly Button _btnCreateLoopback, _btnOutage, _btnTearDown;
        private readonly TextBlock _txtStatus;

        public GoonTestWindow()
        {
            AvaloniaXamlLoader.Load(this);

            _radioLoopback = this.FindControl<RadioButton>("RadioLoopback")!;
            _cmbLoopProfile = this.FindControl<ComboBox>("CmbLoopProfile")!;
            _btnCreateLoopback = this.FindControl<Button>("BtnCreateLoopback")!;
            _btnOutage = this.FindControl<Button>("BtnOutage")!;
            _btnTearDown = this.FindControl<Button>("BtnTearDown")!;
            _txtStatus = this.FindControl<TextBlock>("TxtStatus")!;

            // Inert by design (see the file header): the live panel is GoonTestPanel, a WPF
            // UserControl built entirely in code (1,120 lines) over the WPF head's GoonGameService.
            // Core holds the match engine and transports (GoonMatchService, GoonLoopbackTransport,
            // GoonRelayTransport), so only the developer panel and its service are head-side.
            // The WPF original built two panels with different sim seeds — 1337 and
            // 8675309 — because two sides posting the SAME round time make every sudden-death
            // round a draw and the ladder never resolves. Keep the two seeds different when this
            // comes back.
            this.FindControl<Border>("PanelHostA")!.Child = PanelPlaceholder("Player A", 1337);
            this.FindControl<Border>("PanelHostB")!.Child = PanelPlaceholder("Player B", 8675309);

            // Handlers live here rather than in markup, per the porting convention.
            // WPF's Checked= becomes IsCheckedChanged; it fires for both halves of the group, and
            // Mode_Changed is idempotent, so that is harmless.
            this.FindControl<RadioButton>("RadioServer")!.IsCheckedChanged += (_, _) => Mode_Changed();
            _radioLoopback.IsCheckedChanged += (_, _) => Mode_Changed();
            _btnCreateLoopback.Click += (_, _) => BtnCreateLoopback_Click();
            _btnOutage.Click += (_, _) => BtnOutage_Click();
            _btnTearDown.Click += (_, _) => BtnTearDown_Click();

            // ponytail: the WPF 1 s DispatcherTimer polled _a.RefreshLive()/_b.RefreshLive(). With
            // the panels stubbed there is nothing live to poll, so the timer is dropped rather
            // than left spinning; restore it with the panels.
            UpdateStatus();
        }

        // ---------------------------------------------------------------- mode

        private bool LoopbackSelected => _radioLoopback.IsChecked == true;

        private void Mode_Changed()
        {
            var loopback = LoopbackSelected;
            _cmbLoopProfile.IsEnabled = loopback;
            _btnCreateLoopback.IsEnabled = loopback;
            // WPF: `loopback && _pair != null`. There is never a pair without the transport.
            _btnOutage.IsEnabled = false;
            UpdateStatus();
        }

        private void BtnCreateLoopback_Click()
        {
            // Inert by design (file header). WPF: GoonLoopbackTransport.CreatePair (now in Core) with one
            // GoonGameService per panel (WPF head only). The profile index maps 1 -> Relay(),
            // 2 -> Instant(), default -> P2P().
            //
            // ORDER MATTERS when this comes back. AdoptLobby BEFORE ConnectAsync: the hello is sent
            // from the transport's connected state change, and a hello that lands while the peer is
            // still Idle is dropped (HandleHello only advances a match that is in Lobby), which
            // would strand both sides forever.
            Stub("Create Loopback Pair");
        }

        private void BtnOutage_Click()
        {
            // ponytail: needs GoonLoopbackPair.SimulateOutage(20000) from
            // ConditioningControlPanel/Services/GoonGame/GoonLoopbackTransport.cs.
            // Expect Wobbly at 15 s and Dead/abandon at 60 s once it is back.
            Stub("Simulate 20s Outage");
        }

        private void BtnTearDown_Click()
        {
            // ponytail: needs GoonTestPanel.LeaveAsync (ConditioningControlPanel/GoonTestPanel.cs)
            // plus the loopback dispose chain in Services/GoonGame/GoonLoopbackTransport.cs.
            Stub("Tear Down Both");
        }

        // -------------------------------------------------------------- render

        private void UpdateStatus()
        {
            var mode = LoopbackSelected ? "loopback (no pair)" : "server";
            _txtStatus.Text = $"mode={mode}   ||   Player A: not wired   ||   Player B: not wired";
        }

        private void Stub(string verb)
        {
            _txtStatus.Text = $"{verb}: not wired on this head — GoonGame transports are still in the WPF project.";
        }

        /// <summary>
        /// Stands in for a GoonTestPanel until that control is ported. Placeholder only: it names
        /// the side and the sim seed the real panel would carry, so the two hosts are visibly
        /// distinct in the render proof rather than two identical empty panes.
        /// </summary>
        private static Control PanelPlaceholder(string side, int simSeed)
        {
            return new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = side,
                        FontSize = 20,
                        FontWeight = FontWeight.Bold,
                        Foreground = new SolidColorBrush(Color.Parse("#FFFF69B4")),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = $"sim seed {simSeed}",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Color.Parse("#FF9A9ABF")),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "GoonTestPanel is not ported yet.\nIt owns GoonGameService and the WebRTC / loopback\ntransports, which are still in the WPF project.",
                        FontSize = 12,
                        TextAlignment = TextAlignment.Center,
                        Foreground = new SolidColorBrush(Color.Parse("#FFEDEDF5")),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new global::Avalonia.Thickness(0, 10, 0, 0),
                    },
                },
            };
        }
    }
}
