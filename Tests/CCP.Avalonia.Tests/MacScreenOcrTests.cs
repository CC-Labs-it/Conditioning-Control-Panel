using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.ScreenCapture;
using Xunit;
using Display = ConditioningControlPanel.Avalonia.Platform.MacScreenFrames.Display;

namespace CCP.Avalonia.Tests;

public sealed class MacScreenOcrTests
{
    private static readonly Display Left = new("left", new PixelRect(-10, 0, 10, 6), 2, false);
    private static readonly Display Main = new("main", new PixelRect(0, 0, 9, 7), 1, true);

    private sealed class Capture : IMacDisplayCapture
    {
        public bool Allowed { get; set; } = true;
        public int Opens, Copies, Closed;
        public Action? OnPoll;
        public readonly List<(uint Id, int Width, int Height, int Excluding)> Starts = [];

        public uint LeftId = 1;
        public IEnumerable<MacDisplay> Displays() =>
            [new(LeftId, -5, 0, 5, 3, false), new(2, 0, 0, 9, 7, true)];

        public IMacDisplayStream Start(uint display, int width, int height, int excludingProcess)
        {
            Starts.Add((display, width, height, excludingProcess));
            return new Stream(this);
        }

        private sealed class Stream(Capture owner) : IMacDisplayStream
        {
            public int Status
            {
                get
                {
                    if (owner.OnPoll == null) return 1;
                    owner.OnPoll();
                    return 0;
                }
            }

            public int Copy(byte[] output, int length)
            {
                owner.Copies++;
                output.AsSpan(0, length).Fill(17);
                return 1;
            }

            public void Dispose() => owner.Closed++;
        }

        internal MacScreenFrames Source(Func<IReadOnlyList<Display>>? selection = null) =>
            new(() => { Opens++; return new MacDesktopFrameSource(this); },
                _ => Task.FromResult<IReadOnlyList<Display>>(selection == null ? [Left, Main] : selection()), () => Allowed);
    }

    private sealed class Engine(Capture capture) : IScreenOcrEngine
    {
        public bool IsAvailable { get; set; } = true;
        public readonly List<ScreenFrame> Frames = [];
        internal Action? DuringRead;
        public IReadOnlyList<OcrWord> Recognize(ScreenFrame frame, CancellationToken cancellationToken = default)
        {
            Assert.Equal(capture.Starts.Count, capture.Closed);
            Assert.Equal(ScreenPixelFormat.Bgra32, frame.Format);
            Assert.Equal(frame.Width * 4, frame.Stride);
            Assert.Equal(frame.Stride * frame.Height, frame.Pixels.Length);
            Assert.Equal(17, frame.Pixels.Span[0]);
            Assert.Equal(255, frame.Pixels.Span[3]);
            Frames.Add(frame);
            DuringRead?.Invoke();
            return [new OcrWord("sample", new Rectangle(0, 0, frame.Width, frame.Height))];
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task MapsRetinaAndOddBoundsStopsBeforeRecognitionAndClearsPixels()
    {
        var capture = new Capture();
        using var engine = new Engine(capture);
        var scan = ScreenOcrService.CreateSource(capture.Source(), engine);
        Assert.NotNull(scan);
        var words = await scan(TestContext.Current.CancellationToken);
        Assert.Collection(capture.Starts,
            start => Assert.Equal((1u, 10, 6, Environment.ProcessId), start),
            start => Assert.Equal((2u, 8, 6, Environment.ProcessId), start));
        Assert.Collection(words,
            word => Assert.Equal(new ScreenOcrService.Word("sample", new Rectangle(-10, 0, 10, 6), "left"), word),
            word => Assert.Equal(new ScreenOcrService.Word("sample", new Rectangle(0, 0, 9, 7), "main"), word));
        Assert.Equal(2d, engine.Frames[0].Scale);
        Assert.All(engine.Frames, f => Assert.All(f.Pixels.ToArray(), b => Assert.Equal(0, b)));
    }

    [Fact]
    public async Task RevokedAccessBetweenDisplaysDiscardsTheWholeScan()
    {
        var capture = new Capture();
        using var engine = new Engine(capture);
        var source = capture.Source(() => capture.Copies == 0 ? [Left, Main] : []);
        var words = await ScreenOcrService.Scan(source, engine)(TestContext.Current.CancellationToken);
        Assert.Empty(words);
        Assert.Empty(engine.Frames);
        Assert.Single(capture.Starts);
        Assert.Equal(1, capture.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopDetachesRecognizedTextEvenWhenAReadFinishesLate(bool duringRead)
    {
        var capture = new Capture();
        var source = capture.Source(() => [Main]);
        using var engine = new Engine(capture);
        int delivered = 0;
        using var service = new ScreenOcrService(ScreenOcrService.Scan(source, engine),
            () => true, (_, _) => { delivered++; return Task.FromResult(false); });
        service.Sync(true, true, 60000);
        if (duringRead) engine.DuringRead = service.Stop;
        await service.TickAsync();
        Assert.Single(engine.Frames);
        if (!duringRead)
        {
            Assert.Equal("sample", Assert.Single(source.CurrentHistory!.Words["main"]).Text);
            service.Stop();
        }
        Assert.Null(source.CurrentHistory);
        Assert.Equal(duringRead ? 0 : 1, delivered);
    }

    [Fact]
    public async Task RevocationAfterTheFinalCopyDiscardsTheScanAndItsEarlierText()
    {
        var capture = new Capture();
        var source = capture.Source(() =>
        {
            if (capture.Copies == 2) capture.Allowed = false;
            return [Main];
        });
        using var engine = new Engine(capture);
        var scan = ScreenOcrService.Scan(source, engine);
        var token = TestContext.Current.CancellationToken;
        Assert.Single(await scan(token));
        Assert.NotNull(source.CurrentHistory);
        Assert.Empty(await scan(token));
        Assert.Null(source.CurrentHistory);
        Assert.Single(engine.Frames);
        Assert.Equal(2, capture.Closed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGrantLostDuringRecognitionOrBeforeDispatchDropsTheWords(bool duringRead)
    {
        var capture = new Capture();
        var source = capture.Source(() => [Main]);
        using var engine = new Engine(capture);
        if (duringRead) engine.DuringRead = () => capture.Allowed = false;
        var words = await ScreenOcrService.Scan(source, engine)(TestContext.Current.CancellationToken);
        if (duringRead) Assert.Empty(words);
        else
        {
            var batch = Assert.IsType<MacScreenFrames.Recognition>(words);
            Assert.True(batch.CanDeliver());
            capture.Allowed = false;
            Assert.False(batch.CanDeliver());
            capture.Allowed = true;
            Assert.False(batch.CanDeliver());
        }
        Assert.Null(source.CurrentHistory);
        Assert.All(Assert.Single(engine.Frames).Pixels.ToArray(), b => Assert.Equal(0, b));
        Assert.Equal(1, capture.Opens);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SameGeometrySwapDropsTheEntireBatch(int phase)
    {
        var capture = new Capture();
        var source = capture.Source(() =>
        {
            if (phase == 0 && capture.Copies == 1) capture.LeftId = 3;
            return [Left, Main];
        });
        using var engine = new Engine(capture);
        if (phase == 1) engine.DuringRead = () => capture.LeftId = 3;
        var words = await ScreenOcrService.Scan(source, engine)(TestContext.Current.CancellationToken);
        if (phase != 2) Assert.Empty(words);
        else
        {
            var batch = Assert.IsType<MacScreenFrames.Recognition>(words);
            Assert.True(batch.CanDeliver());
            capture.LeftId = 3;
            Assert.False(batch.CanDeliver());
            capture.LeftId = 1;
            Assert.False(batch.CanDeliver());
        }
        Assert.Null(source.CurrentHistory);
        Assert.Equal(phase == 0 ? 1 : 2, capture.Closed);
        Assert.All(engine.Frames, frame => Assert.All(frame.Pixels.ToArray(), b => Assert.Equal(0, b)));
    }

    [Fact]
    public async Task DeniedGrantDoesNotRetryDuringPolling()
    {
        var capture = new Capture { Allowed = false };
        var source = capture.Source();
        var token = TestContext.Current.CancellationToken;
        Assert.Same(ScreenFrameResult.Unavailable, await source.CaptureAsync(token));
        Assert.Same(ScreenFrameResult.Unavailable, await source.CaptureAsync(token));
        Assert.Equal(1, capture.Opens);
        Assert.Empty(capture.Starts);
    }

    [Fact]
    public async Task MissingModelsBlockedScopeAndSandboxNeverOpenStreams()
    {
        Assert.True(SandboxNet.Active);
        Assert.IsType<UnavailableScreenFrames>(MacScreenFrames.Create());
        var capture = new Capture();
        using var engine = new Engine(capture);
        var scan = ScreenOcrService.CreateSource(capture.Source(), engine);
        Assert.NotNull(scan);
        engine.IsAvailable = false;
        Assert.Empty(await scan(TestContext.Current.CancellationToken));
        Assert.Same(ScreenFrameResult.Unavailable, await capture.Source(() => []).CaptureAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, capture.Opens);
    }

    [Fact]
    public async Task CancellationWhileWaitingForFirstSampleDisposesWithoutCopying()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var capture = new Capture { OnPoll = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.Source().CaptureAsync(stop.Token));
        Assert.Single(capture.Starts);
        Assert.Equal(1, capture.Closed);
        Assert.Equal(0, capture.Copies);
    }

    [Fact]
    public void BundleAndLooseBuildUseTheirOwnModelTrees()
    {
        var root = Path.Combine(Path.GetTempPath(), "example");
        var contents = Path.Combine(root, "CCP.app", "Contents");
        Assert.Equal(Path.Combine(root, "models", "v5"), MacOcrModels.Folder(root));
        Assert.Equal(Path.Combine(contents, "Resources", "models", "v5"),
            MacOcrModels.Folder(Path.Combine(contents, "MacOS") + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ModelAndDictionaryPointersAreUnavailable()
    {
        var dir = Directory.CreateTempSubdirectory("mac-ocr-");
        try
        {
            foreach (var name in new[] { "dictionary.txt", "model.onnx" })
            {
                var path = Path.Combine(dir.FullName, name);
                Assert.False(MacOcrModels.Materialized(path));
                File.WriteAllBytes(path, []);
                Assert.False(MacOcrModels.Materialized(path));
                File.WriteAllText(path, "version https://git-lfs.github.com/spec/v1\n");
                Assert.False(MacOcrModels.Materialized(path));
                File.WriteAllText(path, "version https://hawser.github.com/spec/v1\n" + new string(' ', 1024), Encoding.UTF8);
                Assert.False(MacOcrModels.Materialized(path));
                File.WriteAllBytes(path, new byte[2048]);
                Assert.True(MacOcrModels.Materialized(path));
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
