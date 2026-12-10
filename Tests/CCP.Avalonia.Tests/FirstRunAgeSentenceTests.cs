using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The 18+ sentence on the first-run Welcome step toggles its box on the LEFT button only, as WPF's
/// MouseLeftButtonUp="AgeConfirmLabel_Click" (FirstRunWizard.xaml:188, .xaml.cs:802-806). A right or
/// middle click on the sentence must never tick the age gate.
/// </summary>
public sealed class FirstRunAgeSentenceTests
{
    [Fact]
    public Task OnlyTheLeftButtonTogglesTheAgeBox() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var wizard = new FirstRunWizard();
        try
        {
            wizard.Show();
            Dispatcher.UIThread.RunJobs();
            var box = wizard.FindControl<CheckBox>("ChkAgeConfirm")!;
            var sentence = wizard.FindControl<TextBlock>("TxtAgeConfirm")!;
            sentence.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            var at = sentence.TranslatePoint(new Point(8, sentence.Bounds.Height / 2), wizard)!.Value;
            Assert.NotEqual(true, box.IsChecked);

            Click(wizard, at, MouseButton.Right);
            Assert.NotEqual(true, box.IsChecked);
            Click(wizard, at, MouseButton.Middle);
            Assert.NotEqual(true, box.IsChecked);

            Click(wizard, at, MouseButton.Left);
            Assert.True(box.IsChecked);
            Click(wizard, at, MouseButton.Right);
            Assert.True(box.IsChecked);
            Click(wizard, at, MouseButton.Left);
            Assert.NotEqual(true, box.IsChecked);
        }
        finally { wizard.Close(); }
        return Task.CompletedTask;
    });

    private static void Click(Window window, Point at, MouseButton button)
    {
        window.MouseDown(at, button);
        window.MouseUp(at, button);
        Dispatcher.UIThread.RunJobs();
    }

    private static void EnsureAvalonia()
    {
        if (Application.Current is not null) return;
        AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }
}
