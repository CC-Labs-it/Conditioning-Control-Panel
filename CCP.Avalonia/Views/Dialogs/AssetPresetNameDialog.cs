using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>
    /// WPF MainWindow.Assets.cs:1560-1631 (BtnSaveAssetPreset_Click): the small tool window that names a new asset
    /// preset. Window title only (no in-body heading), "Enter a name for this preset:" (an English literal in WPF
    /// too), the name box framed in the mod's accent and pre-filled, then Save in the accent and Cancel, Save first.
    /// WPF gives neither button a default nor a cancel role, so Enter and Escape do nothing here either.
    /// </summary>
    internal sealed class AssetPresetNameDialog : Window
    {
        internal const string Prompt = "Enter a name for this preset:";

        internal TextBox NameBox { get; }
        internal Button SaveButton { get; }
        internal Button CancelButton { get; }

        /// <summary>The name typed when Save closed the window.</summary>
        internal string ResultText { get; private set; } = "";

        /// <summary>--render-all (RenderProof): the dialog as Assets' Save Preset opens it with one preset saved already.</summary>
        internal AssetPresetNameDialog() : this(Loc.Get("title_save_asset_preset"), Loc.GetF("label_asset_preset_default_0", 1)) { }

        internal AssetPresetNameDialog(string title, string defaultName)
        {
            Title = title;
            Width = 350;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            CanResize = false;
            ShowInTaskbar = false;   // WPF WindowStyle.ToolWindow
            Background = Brush("DarkerBgBrush", Color.Parse("#0D0D1A"));

            CoreMods.TryParseHexColor(CoreMods.AccentColorHex, out var a);   // a miss is hot pink, as WPF's "#FF69B4"
            var accent = new SolidColorBrush(Color.FromRgb(a.R, a.G, a.B));
            var grid = new Grid { Margin = new Thickness(15), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
            grid.Children.Add(new TextBlock { Text = Prompt, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) });

            NameBox = new TextBox
            {
                Text = defaultName,
                Background = Brush("PanelBgBrush", Color.Parse("#1A1A2E")),
                Foreground = Brushes.White,
                BorderBrush = accent,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 15),
            };
            Grid.SetRow(NameBox, 1);
            grid.Children.Add(NameBox);

            SaveButton = new Button
            {
                Content = new TextBlock { Text = "Save" },
                Width = 80, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 8, 0),
                Background = accent, Foreground = Brushes.White, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            CancelButton = new Button
            {
                Content = new TextBlock { Text = "Cancel" },
                Width = 80, Padding = new Thickness(8, 5, 8, 5),
                Background = Brush("PanelAccentBrush", Color.Parse("#2A2A4A")), Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            SaveButton.Click += (_, _) => { ResultText = NameBox.Text ?? ""; Close(true); };
            CancelButton.Click += (_, _) => Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(SaveButton);
            buttons.Children.Add(CancelButton);
            Grid.SetRow(buttons, 2);
            grid.Children.Add(buttons);
            Content = grid;

            Opened += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
        }

        private IBrush Brush(string key, Color fallback)
            => Application.Current?.TryFindResource(key, ActualThemeVariant, out var v) == true && v is IBrush b
                ? b : new SolidColorBrush(fallback);
    }
}
