using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosStoryInputTests
{
    [Fact]
    public Task Only_left_press_advances_and_is_handled_before_the_story_child()
    {
        return AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var window = ChaosOverlayWindow.ForRun();
            try
            {
                window.ShowConversation(new ChaosConversation
                {
                    Lines = new()
                    {
                        new ChaosConversationLine { Text = "First line" },
                        new ChaosConversationLine { Text = "Second line" },
                    },
                }, null, null);

                var storyText = window.FindControl<TextBlock>("StoryText")!;
                int childPresses = 0;
                storyText.PointerPressed += (_, _) => childPresses++;
                bool Press(RawInputModifiers buttons, PointerUpdateKind kind)
                {
                    var press = new PointerPressedEventArgs(storyText,
                        new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), window, new Point(), 0,
                        new PointerPointProperties(buttons, kind), KeyModifiers.None, 1);
                    storyText.RaiseEvent(press);
                    return press.Handled;
                }

                bool rightHandled = Press(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
                Assert.Equal("First line", storyText.Text);
                Assert.False(rightHandled);
                Assert.False(Press(RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed));
                Assert.False(Press(RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
                    PointerUpdateKind.RightButtonPressed));
                Assert.Equal("First line", storyText.Text);
                Assert.Equal(3, childPresses);

                Assert.True(Press(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed));
                Assert.Equal("Second line", storyText.Text);
                Assert.Equal(3, childPresses);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });
    }
}
