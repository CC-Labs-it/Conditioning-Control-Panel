using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>ccp-bugs #1466: Presets, Sessions and Takeaway open and close from their header line. Sessions is the
    /// one that takes the free room; the other two start folded so the session list is not squeezed between them.</summary>
    public partial class PresetsTabView
    {
        private (string Key, Grid Header, Button Chevron, Control[] Body)[] _folds = Array.Empty<(string, Grid, Button, Control[])>();

        private void WireFolds()
        {
            _folds = new[]
            {
                ("presets", PresetsHeader, BtnFoldPresets, new Control[] { TxtPresetScope, PresetChipsScroller }),
                ("sessions", SessionsHeader, BtnFoldSessions, new Control[] { TxtSessionsWhat, RackToolbar, SessionRackScroller }),
                ("takeaway", TakeawayHeader, BtnFoldTakeaway, new Control[] { TakeawayBody }),
            };
            foreach (var (key, header, chevron, _) in _folds)
            {
                chevron.Click += (_, _) => ToggleFold(key);
                header.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left || e.Handled) return;
                    // The buttons on the line keep their own clicks.
                    if (e.Source is Visual v && v.GetSelfAndVisualAncestors().TakeWhile(a => a != header).OfType<Button>().Any()) return;
                    e.Handled = true;
                    ToggleFold(key);
                };
            }
            ShowFolds(SavedFolds());
        }

        private static HashSet<string> SavedFolds() =>
            new((CoreSettings.Current.PresetsPageFolded ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);

        internal bool IsFolded(string key) => !_folds.First(f => f.Key == key).Body[0].IsVisible;

        internal void ToggleFold(string key)
        {
            _statusOpenedTakeaway = false;
            var folded = _folds.Where(f => IsFolded(f.Key)).Select(f => f.Key).ToHashSet();
            if (!folded.Remove(key)) folded.Add(key);
            CoreSettings.Current.PresetsPageFolded = string.Join(',', _folds.Select(f => f.Key).Where(folded.Contains));
            CoreSettings.Save();
            ShowFolds(folded);
        }

        /// <summary>Opens the section that holds a control something is about to point at. The saved choice stays.</summary>
        internal void Unfold(Control inside)
        {
            var folded = _folds.Where(f => IsFolded(f.Key)).ToArray();
            var holder = folded.FirstOrDefault(f => f.Body.Any(b => ReferenceEquals(b, inside) || global::Avalonia.LogicalTree.LogicalExtensions.IsLogicalAncestorOf(b, inside)));
            if (holder.Key == null) return;
            ShowFolds(folded.Select(f => f.Key).Where(k => k != holder.Key).ToHashSet());
            UpdateLayout();
        }

        private bool _statusOpenedTakeaway;

        /// <summary>The line about an import showed for its three seconds; Takeaway folds again unless the member touched it.</summary>
        private void CloseAfterStatus()
        {
            if (!_statusOpenedTakeaway) return;
            _statusOpenedTakeaway = false;
            ShowFolds(_folds.Where(f => IsFolded(f.Key)).Select(f => f.Key).Append("takeaway").ToHashSet());
        }

        private void ShowFolds(HashSet<string> folded)
        {
            foreach (var (key, header, chevron, body) in _folds)
            {
                bool open = !folded.Contains(key);
                foreach (var part in body) part.IsVisible = open;
                header.Margin = new Thickness(0, 0, 0, open ? 6 : 0);
                if (chevron.Content is IconGlyph glyph) glyph.Kind = open ? IconKind.ChevronDown : IconKind.ChevronRight;
            }
            // Sessions takes what the others leave; folded, it stands right under Presets.
            RackColumn.RowDefinitions[1].Height = folded.Contains("sessions") ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            FitChipRail();
        }
    }
}
