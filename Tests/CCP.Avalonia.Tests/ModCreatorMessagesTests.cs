using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Mod Creator Messages section (WPF ModCreatorWindow.xaml.cs:46-56, 1505-1569, 2213-2228, 2302-2318,
/// 2763-2767): all eleven fields are on the form, a load + export keeps every one of them and any field
/// the form does not carry, and Reset clears them and the loaded block.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ModCreatorMessagesTests
{
    private static readonly (string Json, string Label, string Value)[] Fields =
    {
        ("attentionCheckFail", "Attention Check Fail", "fail text"),
        ("attentionCheckMercy", "Attention Check Mercy", "mercy text"),
        ("bubbleCountRetry", "Bubble Count Retry", "retry text"),
        ("attentionCheckTroll", "Attention Check Troll (passed, but watch it again)", "troll text"),
        ("gazeCorrect", "Gaze Correct (praise card after a correct gaze round)", "gaze text"),
        ("quizPraise", "Quiz Praise (a sentence, e.g. \"Good girl.\")", "Good pet."),
        ("quizObedienceQuestion", "Quiz Obedience Question (needs Quiz Praise)", "What do pets do?"),
        ("quizPraiseHeardQuestion", "Quiz Praise-Heard Question (needs Quiz Praise)", "When I hear it I feel..."),
        ("quizTrickQuestion", "Quiz Trick Question (only used with its answer)", "Trick?"),
        ("quizTrickAnswer", "Quiz Trick Answer (shown on all four buttons)", "Obey"),
        ("marqueeBanner", "Marquee Banner (default scrolling banner for this mod)", "banner text"),
    };

    /// <summary>A Messages block carrying a field this form has never heard of.</summary>
    private sealed class FutureMessages : ModMessages
    {
        [JsonProperty("futureField")] public string? FutureField { get; set; }
    }

    private static Task Run(Func<ModCreatorWindow, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var dir = Path.Combine(Path.GetTempPath(), "ccp-creator-msg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var w = new ModCreatorWindow();
        try { await body(w, dir); }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); Directory.Delete(dir, true); }
    });

    private static StackPanel MessagesStack(ModCreatorWindow w) =>
        (StackPanel)w.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text == "Messages" && t.FontSize == 16).Parent!;

    [Fact]
    public Task AllElevenFieldsSitOnTheFormInWpfOrder() => Run((w, _) =>
    {
        var stack = MessagesStack(w);
        var labels = stack.Children.OfType<TextBlock>().Skip(2).Select(t => t.Text).ToArray();
        Assert.Equal(Fields.Select(f => f.Label).ToArray(), labels);
        var boxes = stack.Children.OfType<TextBox>().ToArray();
        Assert.Equal(11, boxes.Length);
        Assert.All(boxes, b => Assert.Equal(400, b.Width));
        // Fail, Retry and Troll are the three 50 px multi-line boxes (WPF :1516, :1526, :1531).
        Assert.Equal(new[] { 0, 2, 3 }, boxes.Select((b, i) => (b, i)).Where(p => p.b.AcceptsReturn).Select(p => p.i).ToArray());
        Assert.All(boxes.Where(b => b.AcceptsReturn), b => Assert.Equal(50, b.Height));
        return Task.CompletedTask;
    });

    [Fact]
    public Task LoadThenExportKeepsEveryMessageAndAFieldTheFormDoesNotCarry() => Run(async (w, dir) =>
    {
        // Load the way BtnLoad_Click does: mod.json through Newtonsoft into Core's ModManifest.
        var json = new JObject
        {
            ["id"] = "roundtrip", ["name"] = "Round Trip", ["author"] = "Tester", ["version"] = "1.0.0",
            ["messages"] = new JObject(Fields.Select(f => new JProperty(f.Json, f.Value))),
        };
        var manifest = JsonConvert.DeserializeObject<ModManifest>(json.ToString())!;
        foreach (var f in Fields)
            Assert.NotNull(typeof(ModMessages).GetProperties().Single(p =>
                p.GetCustomAttribute<JsonPropertyAttribute>()?.PropertyName == f.Json).GetValue(manifest.Messages));
        // The same block, plus one field the form has no box for.
        var future = JsonConvert.DeserializeObject<FutureMessages>(((JObject)json["messages"]!).ToString())!;
        future.FutureField = "kept from a later release";
        manifest.Messages = future;
        w.PopulateFromManifest(manifest);

        var boxes = MessagesStack(w).Children.OfType<TextBox>().ToArray();
        Assert.Equal(Fields.Select(f => f.Value).ToArray(), boxes.Select(b => b.Text).ToArray());

        var path = Path.Combine(dir, "roundtrip.ccpmod");
        Assert.True(await w.ExportToFileAsync(path));
        var unpacked = Path.Combine(dir, "unpacked");
        CcpmodArchive.Extract(path, unpacked);
        var written = (JObject)JObject.Parse(File.ReadAllText(Path.Combine(unpacked, "mod.json")))["messages"]!;
        foreach (var f in Fields)
            Assert.Equal(f.Value, (string?)written[f.Json]);
        Assert.Equal("kept from a later release", (string?)written["futureField"]);
        Assert.Equal(12, written.Properties().Count());

        // An edit on the form lands in the same block; clearing a box drops only that field.
        boxes[4].Text = "edited gaze";
        boxes[10].Text = "";
        var rebuilt = w.BuildManifestFromForm().Messages!;
        Assert.Same(future, rebuilt);
        Assert.Equal("edited gaze", rebuilt.GazeCorrect);
        Assert.Null(rebuilt.MarqueeBanner);
        Assert.Equal("kept from a later release", ((FutureMessages)rebuilt).FutureField);
    });

    [Fact]
    public Task OnlyANewFieldSetStillWritesTheBlock() => Run((w, _) =>
    {
        Assert.Null(w.BuildManifestFromForm().Messages);
        var boxes = MessagesStack(w).Children.OfType<TextBox>().ToArray();
        boxes[10].Text = "just the banner";
        var messages = w.BuildManifestFromForm().Messages!;
        Assert.Equal("just the banner", messages.MarqueeBanner);
        Assert.Null(messages.AttentionCheckFail);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ResetClearsAllElevenAndForgetsTheLoadedBlock() => Run((w, _) =>
    {
        var loaded = new FutureMessages { FutureField = "x" };
        foreach (var f in Fields)
            typeof(ModMessages).GetProperties().Single(p => p.GetCustomAttribute<JsonPropertyAttribute>()?.PropertyName == f.Json)
                .SetValue(loaded, f.Value);
        w.PopulateFromManifest(new ModManifest { Name = "n", Author = "a", Messages = loaded });
        typeof(ModCreatorWindow).GetMethod("ResetForm", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
        Assert.All(MessagesStack(w).Children.OfType<TextBox>(), b => Assert.Equal("", b.Text));
        Assert.Null(typeof(ModCreatorWindow).GetField("_loadedMessages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w));
        Assert.Null(w.BuildManifestFromForm().Messages);
        return Task.CompletedTask;
    });
}
