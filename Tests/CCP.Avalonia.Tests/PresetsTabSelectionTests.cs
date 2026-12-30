using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c38 items 1, 2, 4, 5 and 6 on the Presets tab (WPF MainWindow.SessionIO.cs, MainWindow.Presets.cs).</summary>
public sealed class PresetsTabSelectionTests
{
    private static readonly FieldInfo SelectedField =
        typeof(PresetsTabView).GetField("_selectedSession", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo SelectedPresetField =
        typeof(PresetsTabView).GetField("_selectedPreset", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static Task Run(Action<PresetsTabView, Window, SessionManager, SessionFileService, string> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            BubbleMotionPickerTests.Setup();
            var root = Path.Combine(Path.GetTempPath(), "ccp-y40-presets-" + Guid.NewGuid().ToString("N"));
            var custom = Path.Combine(root, "custom");
            Directory.CreateDirectory(custom);
            Directory.CreateDirectory(Path.Combine(root, "builtin"));
            var settings = ConditioningControlPanel.CoreSettings.Current;
            var saved = settings.SessionRackSourceFilter;
            settings.SessionRackSourceFilter = "all";
            Window? host = null;
            try
            {
                var files = new SessionFileService(custom, Path.Combine(root, "builtin"));
                var manager = new SessionManager(files);
                manager.LoadAllSessions();
                var view = new PresetsTabView();
                view.Unfold(view.FindControl<WrapPanel>("PresetCardsPanel")!);   // Presets starts folded
                host = new Window { Content = view, Width = 1100, Height = 760 };
                host.Show();
                view.UseSessionManager(manager);
                Dispatcher.UIThread.RunJobs();
                body(view, host, manager, files, custom);
            }
            finally
            {
                settings.SessionRackSourceFilter = saved;
                host?.Close();
                try { Directory.Delete(root, true); } catch { }
            }
            return Task.CompletedTask;
        });

    private static Session NewSession(string name, string icon)
    {
        var s = SessionDefinition.FromSession(Session.MorningDrift).ToSession();
        s.Id = Guid.NewGuid().ToString();
        s.Name = name;
        s.Icon = icon;
        return s;
    }

    private static Border Row(PresetsTabView view, string id) =>
        view.FindControl<StackPanel>("SessionRackPanel")!.Children.OfType<Border>().Single(b => (b.Tag as Session)?.Id == id);

    private static Point Centre(Control c, Window host) =>
        c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), host)!.Value;

    /// <summary>Item 4, WPF SessionIO.cs:927: the title is "{Icon} {Name}"; a session with no icon shows no clapper.</summary>
    [Fact]
    public Task ASessionWithNoIconShowsNoClapper() => Run((view, host, manager, files, custom) =>
    {
        var session = NewSession("Plain Title", "");
        view.RegisterExternallySavedSession(session, Path.Combine(custom, "plain.session.json"));
        Dispatcher.UIThread.RunJobs();
        var title = view.FindControl<TextBlock>("TxtDetailTitle")!.Text ?? "";
        Assert.DoesNotContain("🎬", title);
        Assert.EndsWith("Plain Title", title);
    });

    /// <summary>Items 1 and 2: a session the library already knows only repaints (the selection and its revealed
    /// spoilers stay); a delete of another session keeps them too (WPF SessionIO.cs:1855-1883).</summary>
    [Fact]
    public Task ALibraryChangeKeepsTheSelectedSessionAndItsRevealedSpoilers() => Run((view, host, manager, files, custom) =>
    {
        var picked = NewSession("Picked", "⭐");
        var other = NewSession("Other", "⭐");
        view.RegisterExternallySavedSession(other, Path.Combine(custom, "other.session.json"));
        view.RegisterExternallySavedSession(picked, Path.Combine(custom, "picked.session.json"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(picked.Id, ((Session)SelectedField.GetValue(view)!).Id);
        var spoilers = view.FindControl<StackPanel>("SessionSpoilerPanel")!;
        spoilers.IsVisible = true;   // revealed (the three warnings are PresetsTabSessionDetailTests')

        view.RegisterExternallySavedSession(picked, Path.Combine(custom, "picked.session.json"));   // already known
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(picked.Id, ((Session)SelectedField.GetValue(view)!).Id);
        Assert.True(spoilers.IsVisible);

        view.DeleteSession(manager.GetSession(other.Id)!);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(manager.GetSession(other.Id));
        Assert.Equal(picked.Id, ((Session)SelectedField.GetValue(view)!).Id);
        Assert.True(spoilers.IsVisible);
        Assert.Contains("Picked", view.FindControl<TextBlock>("TxtDetailTitle")!.Text);
    });

    /// <summary>Item 6, WPF SessionIO.cs:311 MouseLeftButtonUp: a rack row selects when the left button is let go,
    /// not when it goes down; the right button never selects.</summary>
    [Fact]
    public Task ARackRowSelectsOnTheLeftButtonsRelease() => Run((view, host, manager, files, custom) =>
    {
        var target = manager.AllSessions.First();
        var row = Row(view, target.Id);
        row.BringIntoView();
        for (int i = 0; i < 3; i++) { host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        var at = Centre(row, host);

        host.MouseDown(at, MouseButton.Right);
        host.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(SelectedField.GetValue(view));

        host.MouseDown(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(SelectedField.GetValue(view));
        host.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(target.Id, ((Session?)SelectedField.GetValue(view))?.Id);
    });

    /// <summary>Item 5, WPF MainWindow.Presets.cs:386 MouseLeftButtonDown: a preset chip selects on the left button only.</summary>
    [Fact]
    public Task APresetChipIgnoresTheRightButton() => Run((view, host, manager, files, custom) =>
    {
        var chip = view.FindControl<WrapPanel>("PresetCardsPanel")!.Children.OfType<Border>().First(b => b.Tag is string);
        chip.BringIntoView();
        for (int i = 0; i < 3; i++) { host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        var at = Centre(chip, host);
        SelectedPresetField.SetValue(view, null);

        host.MouseDown(at, MouseButton.Right);
        host.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(SelectedPresetField.GetValue(view));

        host.MouseDown(at, MouseButton.Left);
        host.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(chip.Tag as string, (SelectedPresetField.GetValue(view) as Preset)?.Id);
    });
}
