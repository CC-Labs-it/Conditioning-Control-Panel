using System;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Services.Fyp.Online;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// The Assets tab's "Online media today" card, the one-time official note and the Scrolller credit (WPF
    /// MainWindow.OnlineMeter.cs PaintOnlineMeterCard / PaintOnlineOfficialNote + AssetsTabView.xaml:273-465). What
    /// shows is Core <see cref="OnlineMeterRules"/> through <see cref="OnlineMeterHead"/>; this file only paints it.
    /// <para>The spent corner notice lives with the title-bar pill (MainShellWindow.OnlineMeter.cs) and the licence
    /// card on the startup ladder in MainShellWindow.OnlineLicence.cs.</para>
    /// </summary>
    public partial class AssetsTabView
    {
        private bool _meterWired;
        internal Button? OnlineHelp => OnlineMeterHelp.Content as Button;
        internal Button OnlineHelpButton => (Button)OnlineMeterHelp.Content!;

        internal void PinOnlineHelp()
        {
            OnlineMeterHelp.BringIntoView();
            if (OnlineHelp is { IsVisible: true } help) LeashHelpButton.Pin(help);
        }

        /// <summary>Hooks the meter's clock, "Nice", the credit link and the "?" help. Idempotent.</summary>
        internal void WireOnlineMeter()
        {
            if (_meterWired) return;
            _meterWired = true;
            InitializeOfficialNoteLanding();
            try
            {
                OnlineMeterHead.Start();
                // The static event holds the tab (and its window) only while it is on screen: a view built and never
                // attached, or one whose window closed, must not stay subscribed (31 closed shells were kept this way).
                if (global::Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(this)) OnlineMeterHead.Refresh += RefreshOnlineMeter;
                DetachedFromVisualTree += (_, _) => OnlineMeterHead.Refresh -= RefreshOnlineMeter;
                AttachedToVisualTree += (_, _) => { OnlineMeterHead.Refresh -= RefreshOnlineMeter; OnlineMeterHead.Refresh += RefreshOnlineMeter; };
                BtnOnlineOfficialNice.Click += (_, _) => OnlineOfficialNice();
                BtnOnlineSeePlans.Click += (_, _) =>
                {
                    if (OnlineMeterHead.Now().SeePlansTier is int tier)
                        (TopLevel.GetTopLevel(this) as Windows.MainShellWindow ?? Windows.MainShellWindow.Current)?.OpenOnlinePlans(tier);
                };
                // The credit is the shared ScrolllerCreditLine: its own link opens scrolller.com and refuses under
                // Strict Lock, Lockdown or a Chaos run (a second click handler here would open it twice).
                OnlineMeterHelp.Content = LeashHelpButton.Create(() => new OnlineMediaHelpSlip(), "online-help");   // WPF MainWindow.OnlineMeter.cs:105
            }
            catch (Exception ex) { Log.Warning(ex, "Online meter wiring failed"); }
            RefreshOnlineMeter();
        }

        /// <summary>The help's text: the title, then every paragraph (OnlineMeterRules.HelpParagraphKeys).</summary>
        internal static string HelpText() =>
            string.Join("\n\n", new[] { Loc.Get(OnlineMeterRules.HelpTitleKey) }.Concat(OnlineMeterRules.HelpParagraphs(Loc.Get)));

        /// <summary>Repaints the card and the note from the live allowance. UI thread.</summary>
        internal void RefreshOnlineMeter()
        {
            try { PaintOnlineMeter(OnlineMeterHead.Now(), DateTime.Now, ScrolllerAllowance.NextResetLocal); }
            catch (Exception ex) { Log.Debug("Online meter refresh failed: {E}", ex.Message); }
        }

        internal void PaintOnlineMeter(OnlineMeterState st, DateTime now, DateTime reset)
        {
            // No ToolTip on the host: the LeashHelpButton's hover card is the help (WPF MainWindow.OnlineMeter.cs:104-106);
            // a tip on top showed the same text twice.
            OnlineMeterCard.IsVisible = st.Show;
            OnlineMeterStamped.IsVisible = st.ShowStampedLine;
            OnlineOfficialNote.IsVisible = st.ShowOfficialNote;
            BtnOnlineSeePlans.IsVisible = st.Show && st.SeePlansTier != null;
            OnlinePlansSpace.Text = st.Show && st.SeePlansTier != null ? "   " : "";
            if (st.ShowOfficialNote) TxtOnlineOfficialPlan.Text = Loc.Get(OnlineMeterRules.OfficialPlanKey(st.Plan));
            if (!st.Show) return;
            var tone = new SolidColorBrush(ToneColor(st.Tone));
            TxtOnlineMeterPct.Text = string.Format(Loc.Get("online_meter_pct"), st.Percent);
            TxtOnlineMeterPct.Foreground = st.Spent ? new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xE0)) : tone;
            OnlineMeterBar.ColumnDefinitions[0].Width = new GridLength(st.Percent, GridUnitType.Star);
            OnlineMeterBar.ColumnDefinitions[1].Width = new GridLength(100 - st.Percent, GridUnitType.Star);
            OnlineMeterBarFill.Background = tone;
            TxtOnlineMeterSummary.Text = OnlineMeterHead.CardLine(st with { UpsellKey = null }, now, reset);
            TxtOnlineMeterSummary.Foreground = new SolidColorBrush(st.Spent ? Color.FromRgb(0xF0, 0xF0, 0xF5) : Color.FromRgb(0xA7, 0xA7, 0xC1));
            TxtOnlineMeterSummary.FontSize = st.Spent ? 12.5 : 11.5;
            TxtOnlineMeterUpsell.Text = st.UpsellKey == null ? "" : "   " + Loc.Get(st.UpsellKey);
        }

        /// <summary>WPF OnlineMeterRing.ColorFor: pink, amber from 80%, grey once used up.</summary>
        internal static Color ToneColor(OnlineMeterTone tone) => tone switch
        {
            OnlineMeterTone.Spent => Color.FromRgb(0xA7, 0xA7, 0xC1),
            OnlineMeterTone.Amber => Color.FromRgb(0xFF, 0xB3, 0x47),
            _ => Color.FromRgb(0xFF, 0x69, 0xB4),
        };

        /// <summary>"Nice": the note folds away for good on this PC; the stamped line stays (WPF OnlineOfficialNice).</summary>
        internal void OnlineOfficialNice()
        {
            try
            {
                var s = CoreSettings.Current;
                if (s != null) { s.ScrolllerOfficialNoteSeen = true; CoreSettings.Save(); }
                OnlineMeterHead.Poke();
                RefreshOnlineMeter();
            }
            catch (Exception ex) { Log.Debug("Official note Nice: {E}", ex.Message); }
        }

        private void ScrolllerLink_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
            => ScrolllerCreditLine.OpenHome();
    }
}
