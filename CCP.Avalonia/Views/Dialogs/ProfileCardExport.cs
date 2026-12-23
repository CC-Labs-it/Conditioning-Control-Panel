using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs;

/// <summary>Local export is independent of publication. No network request or Discord
/// portrait is used to build this preview. Copy and save consume the same pixels.</summary>
internal sealed class ProfileCardExport : Window
{
    private readonly ProfileCosmetics _look;
    private readonly string _name, _level;
    private readonly int _days;
    private readonly CheckBox _identity = Choice("plate_name");
    private readonly CheckBox _showLevel = Choice("label_level_2");
    private readonly CheckBox _showDays = Choice("plate_days");
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly Canvas _stage = new() { Width = 0, Height = 0, ClipToBounds = true, IsHitTestVisible = false };
    private RenderTargetBitmap? _output;
    private int _format;
    private static readonly PixelSize[] Formats = { new(1200, 630), new(1080, 1080), new(1080, 1350), new(1080, 1920) };

    internal ProfileCardExport(ProfileCosmetics cosmetics, string displayName, string level, int days)
    {
        _look = cosmetics.Clone();
        _name = displayName;
        _level = level;
        _days = days;
        Title = Loc.Get("profile_studio_share");
        Width = 854; Height = 662; MinWidth = 590; MinHeight = 440;
        Background = Brush.Parse("#100F1E");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var choice = new ComboBox
        {
            ItemsSource = Array.ConvertAll(Formats, p => $"{p.Width} × {p.Height}"),
            SelectedIndex = 0, MinWidth = 155, HorizontalAlignment = HorizontalAlignment.Right
        };
        choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) { _format = choice.SelectedIndex; Refresh(); } };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto"), Margin = new Thickness(22) };
        var heading = new Grid
        {
            Children =
            {
                new TextBlock { Text = Title, FontSize = 25, FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                choice
            }
        };
        body.Children.Add(heading);
        body.Children.Add(_stage);
        var backdrop = new Border
        {
            Background = Brush.Parse("#080710"), CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 14), Child = _preview
        };
        Grid.SetRow(backdrop, 1);
        body.Children.Add(backdrop);
        var toggles = new WrapPanel();
        _showDays.IsVisible = days >= 0;
        _identity.IsVisible = !string.IsNullOrWhiteSpace(_name);
        foreach (var toggle in new[] { _identity, _showLevel, _showDays })
        {
            toggles.Children.Add(toggle);
            toggle.IsCheckedChanged += (_, _) => Refresh();
        }
        Grid.SetRow(toggles, 2);
        body.Children.Add(toggles);
        Grid.SetRow(_status, 3);
        body.Children.Add(_status);
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        void Add(string key, Action action)
        {
            var button = new Button
            {
                Content = Loc.Get(key), Padding = new Thickness(16, 10), Margin = new Thickness(0, 4, 8, 0),
                Foreground = Brushes.White, Background = Brush.Parse(key == "plate_copy" ? "#A62563" : "#332A46"),
                CornerRadius = new CornerRadius(9)
            };
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
        }
        Add("plate_copy", () => _ = WriteAsync(true));
        Add("plate_save", () => _ = WriteAsync(false));
        Add("plate_public", () => Close(true));
        Add("btn_close", () => Close(false));
        Grid.SetRow(buttons, 4);
        body.Children.Add(buttons);
        Content = body;
        Opened += (_, _) => Refresh();
        Closed += (_, _) => { _preview.Source = null; _output?.Dispose(); _output = null; };
    }

    private static CheckBox Choice(string key) => new()
    {
        Content = Loc.Get(key), IsChecked = false, Margin = new Thickness(0, 0, 18, 0), Foreground = Brushes.White
    };

    internal Bitmap? Output => _output;

    private void Refresh()
    {
        _preview.Source = null;
        _output?.Dispose();
        _output = null;
        var px = Formats[_format];
        var plate = new ProfilePlate { Width = px.Width, Height = px.Height };
        _stage.Children.Add(plate);
        try
        {
            var name = _identity.IsChecked == true ? _name : ProfilePlate.AnonymousMark;
            var level = _showLevel.IsChecked == true ? _level : "";
            var days = _showDays.IsChecked == true && _days >= 0 ? $"{Loc.Get("plate_days")}   {_days}" : null;
            plate.Compose(_look, name, level, null, false, true, days, px);
            var size = new Size(px.Width, px.Height);
            plate.Measure(size);
            plate.Arrange(new Rect(size));
            var bitmap = new RenderTargetBitmap(px, new Vector(96, 96));
            try { bitmap.Render(plate); }
            catch { bitmap.Dispose(); throw; }
            _preview.Source = _output = bitmap;
            _status.Text = Loc.Get("plate_local");
        }
        catch (Exception ex) { Failed(ex); }
        finally { _stage.Children.Remove(plate); }
    }

    private async Task WriteAsync(bool copy)
    {
        if (_output == null) return;
        try
        {
            using var png = new MemoryStream();
            _output.Save(png);
            png.Position = 0;
            if (copy)
            {
                if (Clipboard == null) throw new InvalidOperationException("No clipboard");
                await Clipboard.SetBitmapAsync(new Bitmap(png));
            }
            else
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = Loc.Get("plate_save"), SuggestedFileName = "ccp-card.png", DefaultExtension = "png",
                    FileTypeChoices = new[] { FilePickerFileTypes.ImagePng }
                });
                if (file == null) return;
                await using var target = await file.OpenWriteAsync();
                if (target.CanSeek) target.SetLength(0);
                await png.CopyToAsync(target);
            }
            _status.Text = Loc.Get(copy ? "plate_copied" : "plate_saved");
        }
        catch (Exception ex) { Failed(ex); }
    }

    private void Failed(Exception ex)
    {
        Log.Warning(ex, "Local profile export failed");
        _status.Text = Loc.Get("plate_failed");
    }
}
