using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The eleven main-window templates whose WPF ControlTemplate.Triggers were dropped in the port (MainWindow.xaml 7.4.5,
/// and for the three controls 7.4.5 retired, the last WPF markup that carried them). Each test sets the pseudo-class the
/// WPF trigger reads and checks the brush or opacity WPF's setter writes. Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
public sealed class MainShellTemplateStatesTests
{
    // ---- header ----

    /// <summary>WPF MainWindow.xaml:949-954: the mod chip fills TransparentPink20Brush under the pointer.</summary>
    [Fact]
    public void ModChip_hover_fills_transparent_pink_20() => Shell(shell =>
    {
        var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
        var toggle = Part<ToggleButton>(combo, "ToggleButton");
        var chip = Part<Border>(toggle, "chip");
        AssertBrush(shell, "SurfaceBgBrush", chip.Background);
        Hover(toggle, true);
        AssertBrush(shell, "TransparentPink20Brush", chip.Background);
        Hover(toggle, false);
        AssertBrush(shell, "SurfaceBgBrush", chip.Background);
    });

    /// <summary>The last WPF MainWindow.xaml with BtnManageMods (3ee5134553^): the capsule goes TransparentPink40Brush.</summary>
    [Fact]
    public void ManageMods_capsule_hover_fills_transparent_pink_40() => Shell(shell =>
    {
        var button = shell.FindControl<Button>("BtnManageMods")!;
        var capsule = Part<Border>(button, "capsule");
        AssertBrush(shell, "TransparentPink20Brush", capsule.Background);
        Hover(button, true);
        AssertBrush(shell, "TransparentPink40Brush", capsule.Background);
    });

    /// <summary>WPF MainWindow.xaml:1326-1328: the "Preset" watermark shows while nothing is selected.</summary>
    [Fact]
    public void Presets_watermark_shows_only_with_no_selection() => Shell(shell =>
    {
        var theme = shell.FindControl<ComboBox>("CmbPresets")!.Theme!;
        var combo = new ComboBox { Theme = theme, ItemsSource = new[] { "one", "two" }, Width = 160 };
        Host(shell, combo, c =>
        {
            var watermark = Part<TextBlock>(c, "Watermark");
            Assert.True(watermark.IsVisible);
            c.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.False(watermark.IsVisible);
            c.SelectedIndex = -1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(watermark.IsVisible);
        });
    });

    /// <summary>WPF MainWindow.xaml:1348-1355: preset rows tint TransparentPinkBrush on hover, PinkBrush + white selected.</summary>
    [Fact]
    public void Presets_item_hover_and_selected() => Shell(shell =>
        AssertItemStates(shell, shell.FindControl<ComboBox>("CmbPresets")!.ItemContainerTheme!));

    /// <summary>The last WPF MainWindow.xaml with CmbLanguagePill (3ee5134553^): the same two item triggers.</summary>
    [Fact]
    public void LanguagePill_item_hover_and_selected() => Shell(shell =>
        AssertItemStates(shell, shell.FindControl<ComboBox>("CmbLanguagePill")!.ItemContainerTheme!));

    /// <summary>WPF MainWindow.xaml:1480-1484: the help "?" drops to 0.85 opacity under the pointer.</summary>
    [Fact]
    public void Help_button_hover_dims_to_0_85() => Shell(shell =>
    {
        var help = shell.FindControl<Button>("BtnMainHelp")!;
        Assert.Equal(1, help.Opacity);
        Hover(help, true);
        Assert.Equal(0.85, help.Opacity, 3);
        Hover(help, false);
        Assert.Equal(1, help.Opacity);
    });

    /// <summary>WPF MainWindow.xaml:1573-1578: the account chip fills TransparentPink20Brush, over whatever tier
    /// colour the refresh painted on the Button.</summary>
    [Fact]
    public void Account_chip_hover_fills_transparent_pink_20() => Shell(shell =>
    {
        var button = shell.FindControl<Button>("BtnAccountChip")!;
        var chip = Part<Border>(button, "chip");
        button.Classes.Set("signedOut", false);
        button.Background = new SolidColorBrush(Color.Parse("#2A1F3D"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Color.Parse("#2A1F3D"), ((ISolidColorBrush)chip.Background!).Color);
        Hover(button, true);
        AssertBrush(shell, "TransparentPink20Brush", chip.Background);
        Save(shell, "header-hover-account-chip.png");
        Hover(button, false);
        Assert.Equal(Color.Parse("#2A1F3D"), ((ISolidColorBrush)chip.Background!).Color);
    });

    /// <summary>Signed out, the chip is solid green with dark letters, hovered or not, so it is found at a glance
    /// (owner 2026-12-24). Signed in it goes back to the quiet chip.</summary>
    [Fact]
    public void Account_chip_is_green_only_while_signed_out() => Shell(shell =>
    {
        var signedIn = CoreAccount.IsLoggedInProvider;
        try
        {
            var button = shell.FindControl<Button>("BtnAccountChip")!;
            var chip = Part<Border>(button, "chip");
            var name = shell.FindControl<TextBlock>("TxtAccountChipName")!;
            CoreAccount.IsLoggedInProvider = () => false;
            shell.UpdateXPBarLoginState();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.Parse("#3EE87A"), ((ISolidColorBrush)chip.Background!).Color);
            Assert.Equal(Color.Parse("#0B2415"), ((ISolidColorBrush)name.Foreground!).Color);
            Save(shell, "header-sign-in.png");
            Hover(button, true);
            Assert.Equal(Color.Parse("#8CF5B2"), ((ISolidColorBrush)chip.Background!).Color);
            Hover(button, false);
            CoreAccount.IsLoggedInProvider = () => true;
            shell.UpdateXPBarLoginState();
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(Color.Parse("#3EE87A"), ((ISolidColorBrush)chip.Background!).Color);
            AssertBrush(shell, "TextLightBrush", name.Foreground);
        }
        finally { CoreAccount.IsLoggedInProvider = signedIn; }
    });

    /// <summary>WPF MainWindow.xaml:1679-1684 ProfileMenuItemStyle: #2D2D50 row and TextLightBrush text on hover.</summary>
    [Fact]
    public void Profile_menu_row_hover() => Shell(shell =>
        AssertMenuRow(shell, shell.FindControl<Button>("ProfileMenuAccountBtn")!));

    /// <summary>WPF MainWindow.xaml:1707-1712 ProfileMenuWideItemStyle: the same hover on the stretched row.</summary>
    [Fact]
    public void Profile_menu_wide_row_hover() => Shell(shell =>
        AssertMenuRow(shell, shell.FindControl<Button>("ProfileMenuSpiralRow")!));

    /// <summary>WPF MainWindow.xaml:2629-2635: End Session is #CC3333, #FF4444 on hover, #AA2222 pressed.</summary>
    [Fact]
    public void End_remote_session_hover_and_press() => Shell(shell =>
    {
        var button = shell.FindControl<Button>("BtnEndRemoteSession")!;
        var border = Part<Border>(button, "BtnBorder");
        Assert.Equal(Color.Parse("#CC3333"), ((ISolidColorBrush)border.Background!).Color);
        Hover(button, true);
        Assert.Equal(Color.Parse("#FF4444"), ((ISolidColorBrush)border.Background!).Color);
        Press(button, true);
        Assert.Equal(Color.Parse("#AA2222"), ((ISolidColorBrush)border.Background!).Color);   // pressed wins, as in WPF order
        Press(button, false);
        Hover(button, false);
        Assert.Equal(Color.Parse("#CC3333"), ((ISolidColorBrush)border.Background!).Color);
    });

    /// <summary>The last WPF MainWindow.xaml with Start Tutorial (8637659d19, 6.10.3): the outline button fills TransparentPink20Brush.</summary>
    [Fact]
    public void Start_tutorial_hover_fills_transparent_pink_20() => Shell(shell =>
    {
        var button = shell.FindControl<Button>("BtnStartTutorial")!;
        var border = Part<Border>(button, "border");
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)border.Background!).Color);
        Hover(button, true);
        AssertBrush(shell, "TransparentPink20Brush", border.Background);
    });

    /// <summary>The header with the help button, the mod chip and the account chip all under a pointer, for the eye.</summary>
    [Fact]
    public void Header_hover_still() => Shell(shell =>
    {
        Hover(shell.FindControl<Button>("BtnMainHelp")!, true);
        Hover(Part<ToggleButton>(shell.FindControl<ComboBox>("ModSelectorCombo")!, "ToggleButton"), true);
        Hover(shell.FindControl<Button>("BtnAccountChip")!, true);
        Save(shell, "header-hover.png");
    });

    private static void AssertItemStates(MainShellWindow shell, ControlTheme theme)
    {
        var item = new ComboBoxItem { Theme = theme, Content = "row" };
        Host(shell, item, i =>
        {
            AssertBrush(shell, "SurfaceBgBrush", i.Background);
            Hover(i, true);
            AssertBrush(shell, "TransparentPinkBrush", i.Background);
            ((IPseudoClasses)i.Classes).Set(":selected", true);
            Dispatcher.UIThread.RunJobs();
            AssertBrush(shell, "PinkBrush", i.Background);          // IsSelected is the later WPF trigger: it wins
            Assert.Equal(Colors.White, ((ISolidColorBrush)i.Foreground!).Color);
            Hover(i, false);
            AssertBrush(shell, "PinkBrush", i.Background);
            ((IPseudoClasses)i.Classes).Set(":selected", false);
            Dispatcher.UIThread.RunJobs();
            AssertBrush(shell, "SurfaceBgBrush", i.Background);
        });
    }

    private static void AssertMenuRow(MainShellWindow shell, Button row)
    {
        var bg = Part<Border>(row, "bg");
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)bg.Background!).Color);
        AssertBrush(shell, "TextMutedBrush", row.Foreground);
        Hover(row, true);
        Assert.Equal(Color.Parse("#2D2D50"), ((ISolidColorBrush)bg.Background!).Color);
        AssertBrush(shell, "TextLightBrush", row.Foreground);
        Hover(row, false);
        AssertBrush(shell, "TextMutedBrush", row.Foreground);
    }

    private static T Part<T>(TemplatedControl owner, string name) where T : Control
    {
        owner.ApplyTemplate();
        Dispatcher.UIThread.RunJobs();
        var found = owner.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);
        Assert.NotNull(found);
        if (found is TemplatedControl t) t.ApplyTemplate();
        return found!;
    }

    private static void Hover(Control c, bool on)
    {
        ((IPseudoClasses)c.Classes).Set(":pointerover", on);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Control c, bool on)
    {
        ((IPseudoClasses)c.Classes).Set(":pressed", on);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertBrush(MainShellWindow shell, string key, IBrush? actual)
    {
        Assert.True(shell.TryFindResource(key, out var expected), key);
        Assert.NotNull(actual);
        Assert.Equal(((ISolidColorBrush)expected!).Color, ((ISolidColorBrush)actual!).Color);
    }

    private static void Host<T>(MainShellWindow shell, T control, Action<T> body) where T : Control
    {
        // A small owned window under the shell, so DynamicResources resolve through the app and the mod accent.
        var w = new Window { Width = 220, Height = 80, Content = control };
        try
        {
            w.Show(shell);
            Dispatcher.UIThread.RunJobs();
            if (control is TemplatedControl t) t.ApplyTemplate();
            body(control);
        }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static void Shell(Action<MainShellWindow> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            body(shell);
        }
        finally { shell?.Close(); Dispatcher.UIThread.RunJobs(); }
    });
}
