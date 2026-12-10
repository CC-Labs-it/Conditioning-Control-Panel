using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// WPF Windows/FeatureSettingsPopup.xaml.cs:628-709 (PhraseInputDialog): the small tool window the session
    /// editor's segment popup opens for "+ Add" on a subliminal or bouncing-text segment. 350 wide, the
    /// window title (no in-body heading), the prompt, a text box framed in the mod's accent, then "Add" in the
    /// accent (the default button, so Enter adds) and "Cancel" in grey (the cancel button, so Escape cancels).
    /// The two button words come from the existing <c>btn_add</c> / <c>btn_cancel</c> keys, whose English is
    /// WPF's literal; the title and prompt are English literals in WPF too.
    /// </summary>
    internal sealed class PhraseInputDialog : Window
    {
        internal TextBox Input { get; }
        internal Button AddButton { get; }
        internal Button CancelButton { get; }

        /// <summary>The text typed when Add (or Enter) closed the window.</summary>
        internal string InputText { get; private set; } = "";

        /// <summary>--render-all (RenderProof): the dialog as the segment popup's "+ Add" opens it (FeatureSettingsPopup.AddPhrase).</summary>
        internal PhraseInputDialog() : this("Add Phrase", "Enter a new phrase:") { }

        internal PhraseInputDialog(string title, string prompt)
        {
            Title = title;
            Width = 350;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            CanResize = false;
            ShowInTaskbar = false;   // WPF WindowStyle.ToolWindow
            Background = Brush("SurfaceBgBrush", Color.FromRgb(30, 30, 58));

            CoreMods.TryParseHexColor(CoreMods.AccentColorHex, out var a);   // a miss is hot pink, as WPF's "#FF69B4"
            var accent = new SolidColorBrush(Color.FromRgb(a.R, a.G, a.B));
            var grid = new Grid { Margin = new Thickness(15), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
            grid.Children.Add(new TextBlock { Text = prompt, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) });

            Input = new TextBox
            {
                Background = Brush("PanelBgBrush", Color.FromRgb(37, 37, 66)),
                Foreground = Brushes.White,
                BorderBrush = accent,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 15),
            };
            Grid.SetRow(Input, 1);
            grid.Children.Add(Input);

            AddButton = new Button
            {
                Content = new TextBlock { Text = Loc.Get("btn_add") },
                Width = 70, Padding = new Thickness(0, 5, 0, 5), Margin = new Thickness(0, 0, 8, 0),
                Background = accent, Foreground = Brushes.White, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsDefault = true,
            };
            CancelButton = new Button
            {
                Content = new TextBlock { Text = Loc.Get("btn_cancel") },
                Width = 70, Padding = new Thickness(0, 5, 0, 5),
                Background = new SolidColorBrush(Color.FromRgb(100, 100, 100)), Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsCancel = true,
            };
            AddButton.Click += (_, _) => { InputText = Input.Text ?? ""; Close(true); };
            CancelButton.Click += (_, _) => Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(AddButton);
            buttons.Children.Add(CancelButton);
            Grid.SetRow(buttons, 2);
            grid.Children.Add(buttons);
            Content = grid;

            Opened += (_, _) => Input.Focus();
        }

        private IBrush Brush(string key, Color fallback)
            => Application.Current?.TryFindResource(key, ActualThemeVariant, out var v) == true && v is IBrush b
                ? b : new SolidColorBrush(fallback);
    }
}
