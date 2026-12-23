using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Serilog;
using ScreenPoint = Avalonia.Point;

namespace ConditioningControlPanel.Avalonia.Platform
{
    // A stalled dispatcher may skip intermediate positions, never gestures or face transitions.
    internal sealed class WebcamFrameQueue(Action<Action> post)
    {
        private readonly LinkedList<Action> _events = new();
        private readonly Dictionary<string, LinkedListNode<Action>> _latest = new();
        private bool _pending;
        private int _frames;

        internal void BeginFrame() { lock (_events) _frames++; }

        internal void EndFrame()
        {
            lock (_events)
            {
                _frames--;
                if (!Schedule()) return;
            }
            post(Drain);
        }

        internal void Enqueue(Action callback, string? channel = null)
        {
            lock (_events)
            {
                if (channel != null && _latest.Remove(channel, out var prior)) _events.Remove(prior);
                var node = _events.AddLast(callback);
                if (channel != null) _latest[channel] = node;
                if (!Schedule()) return;
            }
            post(Drain);
        }

        private bool Schedule()
        {
            if (_frames != 0 || _pending || _events.Count == 0) return false;
            return _pending = true;
        }

        private void Drain()
        {
            Action[] batch;
            lock (_events)
            {
                _pending = false;
                if (_frames != 0) return; // EndFrame will schedule the complete batch.
                batch = _events.ToArray();
                _events.Clear();
                _latest.Clear();
            }
            foreach (var callback in batch)
            {
                try { callback(); }
                catch (Exception ex) { Log.Warning(ex, "[Webcam] frame subscriber failed"); }
            }
        }
    }

    /// <summary>Where frames come from. The only seam in the webcam engine: tests hand in a fake,
    /// the app an OpenCV capture. Frames are written into the caller's Mat and never leave memory.</summary>
    internal interface IFrameSource : IDisposable
    {
        bool Open();
        bool Read(Mat bgr);
    }

    /// <summary>The Linux twin of WPF WebcamDeviceEnumerator: one entry per V4L2 capture node read from sysfs,
    /// never opening a camera. Nodes whose <c>index</c> is not 0 are the metadata twins a UVC camera also
    /// exposes; listing them would offer a "camera" that yields no frames.</summary>
    internal static class V4l2Cameras
    {
        /// <summary>sysfs root; tests point it at a fake tree.</summary>
        internal const string DefaultRoot = "/sys/class/video4linux";
        internal static string Root = DefaultRoot;

        public static IReadOnlyList<(int Index, string Name)> Enumerate()
        {
            return EnumerateForPlatform(OperatingSystem.IsWindows(), WindowsCameras.Enumerate);
        }

        // WPF WebcamDeviceEnumerator.cs:79. Keep DirectShow order and indices, including duplicate names.
        internal static IReadOnlyList<(int Index, string Name)> EnumerateForPlatform(bool windows,
            Func<IReadOnlyList<WindowsCameras.WebcamDevice>> enumerateWindows)
        {
            var list = new List<(int, string)>();
            if (windows && Root == DefaultRoot)
            {
                foreach (var camera in enumerateWindows()) list.Add((camera.Index, camera.Name));
                return list;
            }
            try
            {
                if (!Directory.Exists(Root)) return list;
                foreach (var dir in Directory.GetDirectories(Root, "video*"))
                {
                    if (!int.TryParse(Path.GetFileName(dir)["video".Length..], out int n)) continue;
                    var idx = Path.Combine(dir, "index");
                    if (File.Exists(idx) && File.ReadAllText(idx).Trim() != "0") continue;
                    var nameFile = Path.Combine(dir, "name");
                    var name = File.Exists(nameFile) ? File.ReadAllText(nameFile).Trim() : "";
                    list.Add((n, name.Length > 0 ? name : $"video{n}"));
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Webcam: camera enumeration failed"); }
            list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return list;
        }
    }

    /// <summary>V4L2 capture through OpenCV. <c>CCP_WEBCAM_DEVICE</c> (an index) overrides the saved camera
    /// index; live checks point it at one with no /dev/videoN so no real camera is opened.</summary>
    internal sealed class OpenCvFrameSource : IFrameSource
    {
        internal interface ICapture : IDisposable
        {
            bool IsOpened();
            bool Read(Mat frame);
            void Set(VideoCaptureProperties property, double value);
        }
        private sealed class NativeCapture(int index, VideoCaptureAPIs api) : ICapture
        {
            private readonly VideoCapture _capture = new(index, api);
            public bool IsOpened() => _capture.IsOpened();
            public bool Read(Mat frame) => _capture.Read(frame);
            public void Set(VideoCaptureProperties property, double value) => _capture.Set(property, value);
            public void Dispose() => _capture.Dispose();
        }
        private ICapture? _cap;
        internal Func<int, VideoCaptureAPIs, ICapture> Create = (index, api) => new NativeCapture(index, api);
        internal Func<DateTime> Now = () => DateTime.UtcNow;
        internal Action<int> Delay = Thread.Sleep;
        internal Func<bool> Abandoned = () => false;
        /// <summary>WPF WebcamTrackingService.cs:1512-1516: each attempt after the first reports (attempt, total).</summary>
        internal Action<int, int>? Retrying;

        // WPF WebcamTrackingService.cs:260-266. Keep the default format first for each backend.
        internal static (VideoCaptureAPIs Api, string? Fourcc)[] Attempts(bool linux, bool windows) =>
            windows ? new[] { (VideoCaptureAPIs.DSHOW, (string?)null), (VideoCaptureAPIs.DSHOW, "MJPG"),
                (VideoCaptureAPIs.MSMF, (string?)null), (VideoCaptureAPIs.MSMF, "MJPG") }
            : linux ? new[] { (VideoCaptureAPIs.V4L2, (string?)null), (VideoCaptureAPIs.V4L2, "MJPG") }
            : new[] { (VideoCaptureAPIs.ANY, (string?)null) };

        public bool Open()
        {
            return Open(WantedIndex(), OperatingSystem.IsLinux(), OperatingSystem.IsWindows());
        }

        internal static int WantedIndex() => int.TryParse(Environment.GetEnvironmentVariable("CCP_WEBCAM_DEVICE"), out var i)
            ? Math.Max(0, i) : ResolveSavedIndex();

        /// <summary>A backend opened the device during the last Open but no usable frame arrived.
        /// WPF WebcamTrackingService.cs:1540-1556 reads that as CameraInUse, not CameraDenied.</summary>
        internal bool AnyOpened { get; private set; }

        internal bool Open(int index, bool linux, bool windows)
        {
            AnyOpened = false;
            var attempts = Attempts(linux, windows);
            int tried = 0;
            foreach (var attempt in attempts)
            {
                if (Abandoned()) return false;
                if (++tried > 1) Retrying?.Invoke(tried, attempts.Length);
                ICapture? candidate = null;
                try
                {
                    candidate = Create(index, attempt.Api);
                    if (!candidate.IsOpened()) continue;
                    if (Abandoned()) return false;
                    AnyOpened = true;
                    if (attempt.Fourcc is { } f)
                        candidate.Set(VideoCaptureProperties.FourCC, VideoWriter.FourCC(f[0], f[1], f[2], f[3]));
                    candidate.Set(VideoCaptureProperties.FrameWidth, 640);
                    candidate.Set(VideoCaptureProperties.FrameHeight, 480);
                    candidate.Set(VideoCaptureProperties.Fps, 30);
                    candidate.Set(VideoCaptureProperties.BufferSize, 1);
                    if (!Probe(candidate)) continue;
                    if (Abandoned()) return false;
                    _cap = candidate;
                    candidate = null; // The source owns only the adopted handle.
                    return true;
                }
                catch (Exception ex) when (ex is not DllNotFoundException && ex is not TypeInitializationException)
                {
                    Log.Warning(ex, "Webcam: {Api}/{Format} attempt failed", attempt.Api, attempt.Fourcc);
                }
                finally
                {
                    try { candidate?.Dispose(); }
                    catch (Exception ex) { Log.Debug(ex, "Webcam: rejected capture disposal failed"); }
                }
            }
            return false;
        }

        // WPF :1410-1458: 3 s warm-up, 200 ms between reads; spatial contrast OR temporal motion.
        private bool Probe(ICapture capture)
        {
            using var frame = new Mat();
            using var previous = new Mat();
            using var diff = new Mat();
            bool havePrevious = false;
            var deadline = Now().AddMilliseconds(3000);
            while (Now() < deadline && !Abandoned())
            {
                if (capture.Read(frame) && !frame.Empty())
                {
                    Cv2.MeanStdDev(frame, out _, out var std);
                    double spatial = Math.Max(std.Val0, Math.Max(std.Val1, std.Val2)), temporal = 0;
                    if (havePrevious && previous.Size() == frame.Size() && previous.Type() == frame.Type())
                    {
                        Cv2.Absdiff(frame, previous, diff);
                        var mean = Cv2.Mean(diff);
                        temporal = Math.Max(mean.Val0, Math.Max(mean.Val1, mean.Val2));
                    }
                    if (spatial >= 3.0 || temporal >= 2.0) return !Abandoned();
                    frame.CopyTo(previous);
                    havePrevious = true;
                }
                if (Abandoned()) return false;
                Delay(200);
            }
            return false;
        }

        /// <summary>The saved /dev/videoN when it is listed, else the first listed camera - the one the
        /// Settings picker shows in that case (V4L2 numbers have gaps, so "0" may not exist).</summary>
        internal static int ResolveSavedIndex()
        {
            int saved = CoreSettings.Current.WebcamDeviceIndex;
            var cams = V4l2Cameras.Enumerate();
            foreach (var c in cams) if (c.Index == saved) return saved;
            return cams.Count > 0 ? cams[0].Index : Math.Max(0, saved);
        }

        public bool Read(Mat bgr) => _cap != null && _cap.Read(bgr) && !bgr.Empty();

        public void Dispose() { _cap?.Dispose(); _cap = null; }
    }

    /// <summary>
    /// The Linux webcam engine: frame source -> Core BlazeFace/FaceMesh/Iris detectors -> Core
    /// BlinkDetector + GazeEngine, the same pipeline WebcamTrackingService.ProcessFrame runs on WPF:
    /// blinks, face lost/found, head pose, raw iris, gaze side and the projected gaze point. Camera
    /// open only between Start and Stop, only with current consent.
    /// Mouth MAR and tongue timing are shared with Core. Gaze lock-on (Core GazeLock) and long
    /// stare (Core LongStareDetector) run as WPF EmitGazeEvents does.
    /// </summary>
    internal sealed partial class WebcamTracker
    {
        internal static WebcamTracker Instance { get; } = new();

        /// <summary>Tests swap in a fake; the app captures through OpenCV.</summary>
        internal static Func<IFrameSource> SourceFactory = () => new OpenCvFrameSource();

        /// <summary>WPF WebcamTrackingService.cs:1540-1556: a device that opened but gave no usable
        /// frame reads as in use; Open false on every backend reads as denied.</summary>
        internal static WebcamTrackingState FailedOpenState(IFrameSource source) =>
            source is OpenCvFrameSource { AnyOpened: true } ? WebcamTrackingState.CameraInUse : WebcamTrackingState.CameraDenied;

        internal static string ModelDir = Path.Combine(AppContext.BaseDirectory, "Resources", "Models");

        /// <summary>WPF ResolveModelPaths (WebcamTrackingService.cs:856): all four files are there before the camera opens.</summary>
        private static bool ModelFilesPresent() =>
            new[] { "face_detection_short_range.onnx", "blazeface_anchors.json", "face_landmark.onnx", "iris_landmark.onnx" }
                .All(f => ModelFileExists(Path.Combine(ModelDir, f)));

        /// <summary>Tests let a missing file through so the model load itself fails (the ETW latch test).</summary>
        internal static Func<string, bool> ModelFileExists = File.Exists;

        public event Action? OnBlink;
        public event Action? OnMouthOpen;
        /// <summary>Eyes held shut past BlinkDetector.EyesClosedLongMs (WPF OnEyesClosedLong).</summary>
        public event Action? OnEyesClosedLong;
        public event Action? StateChanged;
        public event Action<WebcamTrackingState>? OnTrackingStateChanged;
        private volatile WebcamTrackingState _state = WebcamTrackingState.Stopped;
        public WebcamTrackingState State => _state;

        private bool TrySetTrackingState(WebcamTrackingState state)
        {
            lock (_gate)
            {
                // A frame finishing after Stop must not relight any capture indicator.
                if (WebcamStatus.IsLive(state) && !IsRunning) return false;
                if (!WebcamStatus.IsLive(state) && IsRunning) return false;
                if (_state == state) return false;
                _state = state;
                return true;
            }
        }

        internal void SetTrackingState(WebcamTrackingState state)
        {
            if (TrySetTrackingState(state))
                Dispatcher.UIThread.Post(() => { OnTrackingStateChanged?.Invoke(state); StateChanged?.Invoke(); });
        }
        public event Action? OnFaceLost;
        public event Action? OnFaceFound;
        /// <summary>Median-filtered iris vector, what calibration samples (WPF OnRawIris).</summary>
        public event Action<double, double>? OnRawIris;
        public event Action<double, double>? OnHeadPose;
        public event Action<GazeSide>? OnGazeSide;
        /// <summary>Tests: what a classified frame publishes, without a face in front of a camera.</summary>
        internal void RaiseGazeSideForTest(GazeSide side) => OnGazeSide?.Invoke(side);
        internal void RaiseMouthForTest() => OnMouthOpen?.Invoke();
        internal void RaiseTongueForTest() => OnTongueOut?.Invoke();
        internal void RaiseLongStareForTest() => OnLongStare?.Invoke(default);
        internal void RaiseFaceLostForTest() => OnFaceLost?.Invoke();
        internal void RaiseFaceFoundForTest() => OnFaceFound?.Invoke();
        internal void RaiseStateForTest() => OnTrackingStateChanged?.Invoke(State);
        internal void RaiseBlinkForTest() => OnBlink?.Invoke();
        internal void RaiseGazeForTest(double x, double y) => OnGazeMove?.Invoke(new ScreenPoint(x, y));
        /// <summary>Gaze in DIPs of the calibrated monitor; fires only with a calibration.</summary>
        public event Action<ScreenPoint>? OnGazeMove;
        public event Action<ScreenPoint>? OnLongStare;
        private sealed record GazeSnapshot(double X, double Y);
        private volatile GazeSnapshot? _lastPreLockGaze;
        public ScreenPoint? LastPreLockGaze => _lastPreLockGaze is { } p ? new ScreenPoint(p.X, p.Y) : null;
        public void SetGazeAttractor(double x, double y, double radius) => _gazeLock.SetTarget(x, y, radius);
        public void ClearGazeAttractor() => _gazeLock.Clear();
        /// <summary>Start's stage and status text, 1.0 when tracking is up (WPF OnStartupProgress, same
        /// texts); drives the loading splash. A failed start ends with StateChanged and LastError.</summary>
        public event Action<double, string>? OnStartupProgress;
        /// <summary>The last start failed only because a Stop (panic, revoke) overtook it: WPF's Stopped
        /// state, which closes the splash instead of showing an error.</summary>
        internal bool StartWasStopped { get; private set; }
        private void Progress(double p, string status) => Dispatcher.UIThread.Post(() => OnStartupProgress?.Invoke(p, status));

        /// <summary>The saved calibration (WPF's file in the profile folder), read once on first use
        /// as WPF reads it in the service constructor; revoke clears it with the file.</summary>
        public WebcamCalibrationData? Calibration
        {
            get { if (!_calibrationLoaded) { _calibration = WebcamCalibrationData.Load(); _calibrationLoaded = true; } return _calibration; }
            internal set { _calibration = value; _calibrationLoaded = true; }   // internal: tests
        }
        private volatile WebcamCalibrationData? _calibration;
        private volatile bool _calibrationLoaded;

        /// <summary>Face found/lost from the capture thread: only while this run is still current, so a
        /// Stop (panic) that overtakes the frame is never followed by a green Tracking/Face lost.</summary>
        private void PublishIfCurrent(Run? run, WebcamTrackingState state)
        {
            lock (_gate) { if (_run == run) SetTrackingState(state); }
        }

        public bool IsRunning => _run != null;
        /// <summary>Why the last start failed, for the user; null after a good start.</summary>
        public string? LastError { get; private set; }
        /// <summary>Frames whose processing threw (the loop logs and carries on); tests assert zero.</summary>
        internal int FrameErrors;

        /// <summary>One camera session. The loop owns it and releases it when it exits, so a loop
        /// abandoned by a timed-out Stop still closes its own camera when the driver lets go.</summary>
        private sealed class Run
        {
            public object? Owner;
            public volatile bool Stop;
            public IFrameSource? Source;
            public BlazeFaceDetector? Face;
            public FaceMeshDetector? Mesh;
            public IrisDetector? Iris;
            public readonly float[] Depth = new float[468];   // of the face points, for the head
            public bool RememberedFailed;
            public Thread? Thread;
            public void Release()
            {
                try { Source?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
                Face?.Dispose(); Mesh?.Dispose(); Iris?.Dispose();
                Source = null; Face = null; Mesh = null; Iris = null;
            }
        }

        private Run? _run;
        private Thread? _closing;
        private Thread? _wedged;
        private volatile Task? _openCleanup;
        private CancellationTokenSource? _openCts;
        private TaskCompletionSource<bool>? _startDone; // guarded by _gate
        /// <summary>WPF WebcamTrackingService.cs:617-629 (CameraOpenTimeoutSeconds): a native open that never
        /// returns is abandoned after this long and reads as CameraInUse. 20 s covers slow USB cameras
        /// (V4L2 probe is 2x3 s, DirectShow+MSMF is 4x3 s) without appearing permanently frozen.</summary>
        internal TimeSpan CameraOpenTimeout = TimeSpan.FromSeconds(20);
        /// <summary>A previous capture thread or abandoned open still holds the camera; Start waits for a
        /// normal stop and refuses a wedged one until it exits.</summary>
        internal bool IsClosing => _closing is { IsAlive: true } || _wedged is { IsAlive: true } || _openCleanup is { IsCompleted: false };
        private bool HasWedgedClose => _wedged is { IsAlive: true } || _openCleanup is { IsCompleted: false };
        private readonly BlinkDetector _blink = new();
        private readonly MouthOpenDetector _mouth = new();
        private readonly GazeEngine _gaze = new();
        private readonly GazeLock _gazeLock = new();
        private readonly LongStareDetector _longStare = new();
        private int _busy;
        /// <summary>Bumped by every Stop (and so by panic). A start that began before it never publishes
        /// its camera: it releases it instead. Guarded by <see cref="_gate"/> with the publish.</summary>
        private int _gen;
        private bool _disposed; // guarded by _gate
        private readonly object _gate = new();

        /// <summary>Off the UI thread, as WPF StartWebcamOffUiThreadAsync: model load and camera
        /// negotiation can take seconds.</summary>
        public Task<bool> StartAsync() => QueueStart(null);

        // Owned starts never treat somebody else's running camera as their success.
        internal Task<bool> StartOwnedAsync(object owner) => QueueStart(owner);

        private Task<bool> QueueStart(object? owner)
        {
            if (owner != null && (IsRunning || IsStarting)) return Task.FromResult(false);
            int gen = Volatile.Read(ref _gen);
            Interlocked.Increment(ref _queued);   // counts as starting before the pool picks it up
            return Task.Run(() =>
            {
                bool ownsQueued = true;
                try
                {
                    StartHopForTest?.Invoke();
                    ownsQueued = false;
                    return Start(gen, hasQueuedToken: true, owner: owner);
                }
                finally
                {
                    if (ownsQueued) Interlocked.Decrement(ref _queued);
                }
            });
        }
        private int _queued;
        /// <summary>Tests: runs where the pool picks up a start, so a stop can be forced in before it.</summary>
        internal static Action? StartHopForTest;
        /// <summary>Detaches the active run and bumps generation synchronously so IsRunning flips false
        /// and any in-flight open cancels at once, then joins the capture thread off the UI thread.</summary>
        public async Task StopAsync()
        {
            Task? startTask;
            lock (_gate) { startTask = _startDone?.Task; }
            var run = DetachForStop(shutdown: false);
            if (run != null) await Task.Run(() => JoinDetached(run));
            if (startTask != null && !startTask.IsCompleted)
                await Task.WhenAny(startTask, Task.Delay(1000));
        }

        // The run identity is checked under the same gate as detachment. A stop
        // followed by another feature's start cannot give the old caller ownership.
        internal Task StopOwnedAsync(object owner)
        {
            var run = DetachForStop(shutdown: false, owner: owner);
            return run == null ? Task.CompletedTask : Task.Run(() => JoinDetached(run));
        }

        internal static void HoldCameraOff(bool held)
        {
            if (CoreSettings.Current.CameraHeldOff == held) return;
            CoreSettings.Current.CameraHeldOff = held;
            CoreSettings.Save();
        }

        /// <summary>A Start is between its consent check and publishing (camera open / model load).</summary>
        internal bool IsStarting => Volatile.Read(ref _busy) != 0 || Volatile.Read(ref _queued) != 0;

        public bool Start() { int gen = Volatile.Read(ref _gen); StartHopForTest?.Invoke(); return Start(gen); }

        /// <summary>Set for the session once ONNX Runtime failed on ETW (WPF _modelInitPermanentlyFailed); internal: tests.</summary>
        internal volatile bool ModelInitPermanentlyFailed;

        /// <summary>WPF matches "ETW" anywhere, which also hits "network" and "between"; whole word or etw_sink here
        /// (decisions 2026-12-07). Inner exceptions count: OrtEnv can fail inside a type initializer.</summary>
        internal static bool IsEtwFailure(Exception? ex)
        {
            for (; ex != null; ex = ex.InnerException)
                if (System.Text.RegularExpressions.Regex.IsMatch(ex.Message ?? "", @"\bETW\b|etw_sink", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return true;
            return false;
        }

        private bool Start(int gen, bool hasQueuedToken = false, object? owner = null)
        {
            try
            {
                lock (_gate)
                {
                    if (_disposed) return false;
                    if (IsRunning) return owner == null;
                    if (Interlocked.Exchange(ref _busy, 1) != 0) return false;
                }
            }
            finally
            {
                if (hasQueuedToken) Interlocked.Decrement(ref _queued);
            }
            var startDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) { _startDone = startDone; }
            var run = new Run { Owner = owner };
            bool began = false, published = false;
            var failureState = WebcamTrackingState.Error;
            try
            {
                LastError = null;
                StartWasStopped = false;
                // WPF WebcamTrackingService.cs:838-843 refuses before any state change: no consent stays Stopped.
                if (!WebcamConsent.IsCurrent(CoreSettings.Current)) { LastError = "Webcam consent is not current."; return false; }
                // WPF WebcamTrackingService.cs:1039-1045: ONNX Runtime cannot start on this machine this session;
                // straight to Error, never through Starting.
                if (ModelInitPermanentlyFailed)
                {
                    Log.Information("[Webcam] Start() refused: the ONNX model load failed earlier in a way that will not recover this session");
                    LastError = Loc.Get("webcam_etw_unavailable_detail");
                    SetTrackingState(WebcamTrackingState.Error);
                    return false;
                }
                SetTrackingState(WebcamTrackingState.Starting);
                began = true;
                // If a normal StopAsync is still joining its capture thread, wait briefly for V4L2/DirectShow
                // to finish releasing the device instead of racing two handles on the same camera.
                if (!HasWedgedClose && _closing is { IsAlive: true } closingThread)
                {
                    var waitDeadline = DateTime.UtcNow.AddMilliseconds(2500);
                    while (closingThread.IsAlive && DateTime.UtcNow < waitDeadline)
                    {
                        if (Volatile.Read(ref _gen) != gen || _disposed) break;
                        Thread.Sleep(25);
                    }
                }
                if (Volatile.Read(ref _gen) != gen || _disposed)
                {
                    LastError = "Webcam tracking was stopped before the camera finished opening.";
                    StartWasStopped = true;
                    return false;
                }
                // WPF #743: a loop a timed-out Stop gave up on may still hold the camera.
                if (IsClosing)
                {
                    LastError = "The previous camera session is still closing. Try again in a moment, or restart the app.";
                    return false;
                }
                Progress(0.08, "Preparing eye-tracking engine…");
                try { Cv2.GetVersionString(); }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[Webcam] OpenCV native library failed to load");
                    LastError = "Webcam tracking is unavailable: the OpenCV library could not be loaded on this system.";
                    return false;
                }
                // WPF WebcamTrackingService.cs:856-862: the model files are found before the camera opens.
                if (!ModelFilesPresent())
                {
                    Log.Warning("[Webcam] model files missing in {Dir}", ModelDir);
                    LastError = "Webcam tracking is unavailable: the eye-tracking models could not be loaded.";
                    return false;
                }
                // WPF :865 and :1311-1315: the camera opens first, at 0.25; a slow camera's retries step to 0.45.
                Progress(0.25, "Opening camera…");
                run.Source = SourceFactory();
                int timedOut = 0; // apart from Stop: a timeout must not read as StartWasStopped
                if (run.Source is OpenCvFrameSource capture)
                {
                    capture.Abandoned = () => gen != Volatile.Read(ref _gen) || Volatile.Read(ref timedOut) != 0;
                    capture.Retrying = (attempt, total) =>
                    {
                        if (!capture.Abandoned())
                            Progress(0.25 + 0.20 * (attempt - 1) / total, Loc.GetF("webcam_capture_retry_fmt", attempt, total));
                    };
                }
                bool opened;
                using var openCts = new CancellationTokenSource();
                lock (_gate)
                {
                    if (_disposed || gen != _gen) openCts.Cancel();
                    else _openCts = openCts;
                }
                try
                {
                    // WPF WebcamTrackingService.cs:617-645: a native open can wedge in the driver. Past the
                    // timeout (or if Stop cancels it), this start gives up; the opener keeps its source and
                    // disposes it only after the driver returns, and IsClosing holds the next Start until then.
                    var source = run.Source;
                    var opening = Task.Run(source.Open);
                    int waitMs = (int)Math.Min(int.MaxValue, Math.Max(1, CameraOpenTimeout.TotalMilliseconds));
                    int waitIndex;
                    bool stoppedWhileOpening = false;
                    try
                    {
                        waitIndex = Task.WaitAny(new Task[] { opening }, waitMs, openCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        stoppedWhileOpening = true;
                        waitIndex = Task.WaitAny(new Task[] { opening }, 250);
                    }
                    if (waitIndex < 0)
                    {
                        Interlocked.Exchange(ref timedOut, 1);
                        run.Source = null;
                        _openCleanup = opening.ContinueWith(t =>
                        {
                            _ = t.Exception; // observe a late fault
                            try { source.Dispose(); } catch (Exception ex) { Log.Warning(ex, "[Webcam] late open cleanup failed"); }
                        }, TaskScheduler.Default);
                        if (stoppedWhileOpening)
                        {
                            Log.Information("[Webcam] camera open cancelled by Stop; cleanup deferred until driver returns");
                        }
                        else
                        {
                            Log.Warning("[Webcam] camera open did not return within {Seconds}s; abandoned", CameraOpenTimeout.TotalSeconds);
                            failureState = WebcamTrackingState.CameraInUse;
                        }
                        opened = false;
                    }
                    else
                    {
                        opened = opening.GetAwaiter().GetResult();
                        if (!opened) failureState = FailedOpenState(source);
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    Log.Warning(ex, "[Webcam] access denied");
                    failureState = WebcamTrackingState.CameraDenied;
                    opened = false;
                }
                catch (Exception ex) { Log.Warning(ex, "[Webcam] open threw"); opened = false; }
                finally
                {
                    lock (_gate) { if (ReferenceEquals(_openCts, openCts)) _openCts = null; }
                }
                if (Volatile.Read(ref _gen) != gen || _disposed)
                {
                    LastError = "Webcam tracking was stopped before the camera finished opening.";
                    StartWasStopped = true;
                    run.Release();
                    return false;
                }
                if (!opened)
                {
                    LastError = failureState == WebcamTrackingState.CameraInUse
                        ? Loc.Get("webcam_camera_unavailable_detail")
                        : "No camera could be opened. Check that a webcam is connected, camera access is allowed, and it is not in use by another app.";
                    run.Release();
                    return false;
                }
                // WPF :871-877: the models load once the camera is open; a failure lets the camera go again.
                Progress(0.55, "Loading AI models…");
                try
                {
                    run.Face = new BlazeFaceDetector(Path.Combine(ModelDir, "face_detection_short_range.onnx"), Path.Combine(ModelDir, "blazeface_anchors.json"));
                    run.Mesh = new FaceMeshDetector(Path.Combine(ModelDir, "face_landmark.onnx"));
                    run.Iris = new IrisDetector(Path.Combine(ModelDir, "iris_landmark.onnx"));
                }
                catch (Exception ex)
                {
                    // WPF :1770-1789: an ETW registration failure will not recover this session, so later
                    // starts refuse at once instead of loading the models again.
                    if (IsEtwFailure(ex))
                    {
                        ModelInitPermanentlyFailed = true;
                        Log.Warning("[Webcam] ONNX Runtime cannot initialize because Windows Event Tracing (ETW) is restricted on this machine");
                        LastError = Loc.Get("webcam_etw_unavailable_detail");
                    }
                    else
                    {
                        Log.Warning(ex, "[Webcam] eye-tracking models failed to load");
                        LastError = "Webcam tracking is unavailable: the eye-tracking models could not be loaded.";
                    }
                    run.Release();
                    return false;
                }
                _blink.Reset();
                _mouth.Reset();
                _tongue.FaceMissing();
                _gaze.Reset();
                _longStare.Clear();
                RememberThisCamera();
                Progress(0.92, "Starting capture…");   // WPF :889, before the capture thread starts
                run.Thread = new Thread(() => Loop(run)) { IsBackground = true, Name = "WebcamCapture", Priority = ThreadPriority.BelowNormal };
                bool stale;
                lock (_gate)
                {
                    stale = _disposed || gen != _gen;
                    if (!stale) { _run = run; published = true; run.Thread.Start(); }
                }
                if (stale)
                {
                    LastError = "Webcam tracking was stopped before the camera finished opening.";
                    StartWasStopped = true;
                    run.Release();   // outside _gate: a slow driver close must not block Stop/StopAsync
                    return false;
                }
                SetTrackingState(WebcamTrackingState.Tracking);
                Progress(1.0, "Ready");
                Log.Information("[Webcam] tracking started");
                return true;
            }
            finally
            {
                var terminal = StartWasStopped ? WebcamTrackingState.Stopped : failureState;
                bool changed = began && !published && !IsRunning && TrySetTrackingState(terminal);
                lock (_gate) { if (ReferenceEquals(_startDone, startDone)) _startDone = null; }
                Interlocked.Exchange(ref _busy, 0);
                if (changed) Dispatcher.UIThread.Post(() => { OnTrackingStateChanged?.Invoke(terminal); StateChanged?.Invoke(); });
                else Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
                startDone.TrySetResult(published);
            }
        }

        /// <summary>WPF WebcamTrackingService.RevokeConsent, all four promises: stop everything using the
        /// camera, drop the calibration (and what the gaze dot remembers), clear the consent record, turn the
        /// webcam features off. Seeded as CoreWebcam.RevokeConsentAction; UI thread (it closes the Blink Trainer
        /// overlays).</summary>
        internal static void RevokeConsent()
        {
            Views.Overlays.BlinkTrainerSession.Stop();
            Views.Overlays.GazeDebugCursor.CloseActive();
            // Detach synchronously so IsRunning flips false at once, and join the capture thread off the UI thread.
            _ = Instance.StopAsync();
            // The record first: from here on nothing may be stored, whatever happens to the files.
            var s = CoreSettings.Current;
            s.WebcamConsentGiven = false;
            s.WebcamConsentVersion = "";
            s.WebcamConsentDate = null;
            s.WebcamCalibrated = false;
            s.WebcamCalibrationMode = "";
            s.WebcamTriggersEnabled = false;
            s.FocusGameEnabled = false;
            CoreSettings.Save();
            WebcamCalibrationData.DeleteIfExists();   // WPF ClearCalibration (WebcamTrackingService.cs:1112)
            Instance.Calibration = null;
            Instance.Remembered.Forget();
        }

        public void Stop() => StopCore(false);

        // WPF WebcamTrackingService.Dispose: invalidate a pending open and reject later starts.
        internal void Shutdown()
        {
            StopCore(true);
            Remembered.WaitUntilIdle(TimeSpan.FromSeconds(2));   // the last known looks are on their way to the file
        }

        private Run? DetachForStop(bool shutdown, object? owner = null)
        {
            Run? run;
            CancellationTokenSource? openCts;
            lock (_gate)
            {
                if (owner != null && !ReferenceEquals(_run?.Owner, owner)) return null;
                if (shutdown) _disposed = true;
                _gen++;
                openCts = _openCts;
                run = Interlocked.Exchange(ref _run, null);
                if (run != null)
                {
                    run.Stop = true;
                    _closing = run.Thread;
                }
            }
            try { openCts?.Cancel(); } catch (ObjectDisposedException) { }
            SetTrackingState(WebcamTrackingState.Stopped);
            return run;
        }

        private void JoinDetached(Run? run)
        {
            if (run == null) return;
            // WPF Stop: bounded join; a wedged driver must not hang the caller forever. The loop
            // releases its own camera whenever it does exit; until then Start refuses.
            bool exited = run.Thread == null || run.Thread.Join(TimeSpan.FromSeconds(5));
            lock (_gate)
            {
                if (ReferenceEquals(_closing, run.Thread)) _closing = null;
                if (!exited) _wedged = run.Thread;
            }
            if (!exited)
            {
                SetTrackingState(WebcamTrackingState.Error);
                Log.Warning("[Webcam] capture thread did not exit in 5s; abandoned, it closes the camera when it exits");
            }
            Log.Information("[Webcam] tracking stopped");
            Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
        }

        private void StopCore(bool shutdown)
        {
            var run = DetachForStop(shutdown);
            JoinDetached(run);
        }

        private void Loop(Run run)
        {
            const string cameraReadError = "The camera stopped delivering frames.";
            string? error = null;
            try
            {
                using var frame = new Mat();
                int fails = 0;
                while (!run.Stop)
                {
                    // Consent revoked mid-session (or during Start): close the camera now.
                    if (!WebcamConsent.IsCurrent(CoreSettings.Current)) { error = "Webcam consent was revoked."; break; }
                    if (!run.Source!.Read(frame))
                    {
                        // WPF MaxConsecutiveReadFails: a camera that stopped delivering ends tracking.
                        if (++fails >= 30) { error = cameraReadError; break; }
                        Thread.Sleep(20);
                        continue;
                    }
                    fails = 0;
                    if (run.Stop) break;
                    _events.BeginFrame();
                    try { ProcessFrame(run, frame); }
                    catch (Exception ex) { Interlocked.Increment(ref FrameErrors); Log.Warning(ex, "[Webcam] frame processing threw"); Thread.Sleep(50); }
                    finally { _events.EndFrame(); }
                }
            }
            catch (Exception ex)
            {
                error = cameraReadError;
                Log.Warning(ex, "[Webcam] capture loop terminated by exception");
            }
            finally
            {
                run.Release();
                Remembered.Flush();
                lock (_gate)
                {
                    // A Stop that already detached this run owns the terminal state.
                    if (_run == run)
                    {
                        LastError = error;
                        _run = null;
                        SetTrackingState(error == null ? WebcamTrackingState.Stopped : WebcamTrackingState.Error);
                        Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
                    }
                }
            }
        }

        /// <summary>WPF ApplyCalibration: save to the profile file, then use it. False (nothing
        /// changed) when the save failed.</summary>
        public bool ApplyCalibration(WebcamCalibrationData data)
        {
            if (!data.Save()) return false;
            SetCalibrationLive(data);
            Log.Information("[Webcam] calibration applied (mode={Mode})", data.Mode);
            return true;
        }

        /// <summary>WPF SetCalibrationLive: in memory only (calibration's verify phase); null clears.</summary>
        public void SetCalibrationLive(WebcamCalibrationData? data)
        {
            Calibration = data;
            _gaze.ResetSideHysteresis();
            RememberOn(data?.MonitorBounds);
            Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
        }

        /// <summary>WPF Quick Recal's SetRuntimeOffset: swap the whole calibration (the capture thread
        /// reads it every frame), optionally saving it. Null clears the offset.</summary>
        public void SetRuntimeOffset(RuntimeOffsetData? offset, bool persist)
        {
            lock (_gate)
            {
                if (Calibration is not { } current) return;
                var updated = current.WithRuntimeOffset(offset);
                if (persist) updated.Save();
                Calibration = updated;
            }
            Log.Information("[Webcam] runtime offset {State} (persist={Persist})", offset == null ? "cleared" : "set", persist);
        }

        /// <summary>WPF ApplyGazeTrim: fold a bubble-test correction into the calibration's GazeTrim
        /// (Core GazeTrimData.Compose), optionally saving it.</summary>
        public void ApplyGazeTrim(double x0, double x1, double y0, double y1, double centerX, double centerY, bool persist)
        {
            GazeTrimData composed;
            lock (_gate)
            {
                if (Calibration is not { } current) return;
                composed = GazeTrimData.Compose(current.GazeTrim, x0, x1, y0, y1, centerX, centerY, DateTime.UtcNow);
                var updated = current.WithGazeTrim(composed);
                if (persist) updated.Save();
                Calibration = updated;
            }
            Log.Information("[Webcam] gaze trim applied: total x0={X0:F0} x1={X1:F3} y0={Y0:F0} y1={Y1:F3} (persist={Persist})",
                composed.X0, composed.X1, composed.Y0, composed.Y1, persist);
        }

        private readonly WebcamFrameQueue _events = new(callback => Dispatcher.UIThread.Post(callback));
        internal DateTime? BlinkAt { get; private set; }

        /// <summary>WPF ProcessFrame with mouth and tongue: face, mesh, face lost/found, head pose,
        /// iris, EAR blink, mouth MAR, then the shared gaze lock, follower and long-stare chain.</summary>
        private void ProcessFrame(Run run, Mat bgr)
        {
            double at = Seconds;
            var found = run.Face!.Detect(bgr);
            if (found is not { } f0) { NoFace(run); return; }
            int x = Math.Clamp(f0.X, 0, bgr.Width - 1), y = Math.Clamp(f0.Y, 0, bgr.Height - 1);
            var r = new Rect(x, y, Math.Clamp(f0.Width, 0, bgr.Width - x), Math.Clamp(f0.Height, 0, bgr.Height - y));
            if (r.Width < 16 || r.Height < 16) { NoFace(run); return; }
            var lm = run.Mesh!.Detect(bgr, r, run.Depth);
            if (lm == null) { NoFace(run); return; }
            if (_gaze.FaceSeen())
            {
                PublishIfCurrent(run, WebcamTrackingState.Tracking);
                _events.Enqueue(() => OnFaceFound?.Invoke());
            }
            if (HeadPose(_gaze, lm, bgr.Width, bgr.Height) is { } pose)
                _events.Enqueue(() => OnHeadPose?.Invoke(pose.Yaw, pose.Pitch), nameof(OnHeadPose));
            var left = run.Iris!.Detect(bgr, lm[FaceMeshDetector.LeftEyeOuterIdx], lm[FaceMeshDetector.LeftEyeInnerIdx], isRightEye: false);
            var right = run.Iris.Detect(bgr, lm[FaceMeshDetector.RightEyeOuterIdx], lm[FaceMeshDetector.RightEyeInnerIdx], isRightEye: true);
            if (left == null && right == null) return;
            double? open = null;
            if (left != null && right != null)
            {
                var observed = DateTime.UtcNow;
                double openLeft = BlinkDetector.ComputeEar(left.Contour, BlinkDetector.IrisContourEarIndices),
                       openRight = BlinkDetector.ComputeEar(right.Contour, BlinkDetector.IrisContourEarIndices);
                open = (openLeft + openRight) / 2;
                var ev = _blink.Update(openLeft, openRight, observed);
                if (ev == BlinkEvent.Blink) _events.Enqueue(() =>
                {
                    BlinkAt = observed;
                    try { OnBlink?.Invoke(); }
                    finally { BlinkAt = null; }
                });
                else if (ev == BlinkEvent.EyesClosedLong) _events.Enqueue(() => OnEyesClosedLong?.Invoke());
            }
            ProcessMouthLandmarks(lm, DateTime.UtcNow, run);   // WPF :1740 order: after blink, skipped when both irises are missing
            ProcessTongue(bgr, lm, DateTime.UtcNow, run);
            (double Dx, double Dy)? vl = left == null ? null
                : _gaze.NormalizeIris(left.IrisCenter, lm[FaceMeshDetector.LeftEyeOuterIdx], lm[FaceMeshDetector.LeftEyeInnerIdx], rightEye: false);
            (double Dx, double Dy)? vr = right == null ? null
                : _gaze.NormalizeIris(right.IrisCenter, lm[FaceMeshDetector.RightEyeOuterIdx], lm[FaceMeshDetector.RightEyeInnerIdx], rightEye: true);
            (double X, double Y)? mapped = null;
            if (_gaze.CombineEyes(vl, vr) is { } v && !_blink.EyesClosed)   // eyes closed: hold, as WPF
            {
                var (dx, dy) = _gaze.PreFilter(v.Dx, v.Dy);
                _events.Enqueue(() => OnRawIris?.Invoke(dx, dy), nameof(OnRawIris));
                mapped = _gaze.Step(Calibration, dx, dy, GazeEngine.Now(), out var side);
                _events.Enqueue(() => OnGazeSide?.Invoke(side), nameof(OnGazeSide));
            }
            var remembered = open is { } o ? SeeRemembered(run, bgr, lm, o, at, mapped) : null;
            if (Calibration != null) EmitGaze(remembered: remembered, calibrated: mapped, run.RememberedFailed, DateTime.UtcNow);
        }

        /// <summary>One frame's gaze dot: the remembering way's while it is trusted, else the calibrated way's. Known
        /// eyes that say nothing in this frame (a blink): the dot rests, it does not jump to the other way.</summary>
        internal void EmitGaze((double X, double Y)? remembered, (double X, double Y)? calibrated, bool rememberedFailed, DateTime now)
        {
            if (remembered is { } r) EmitRememberedGaze(r.X, r.Y, now);
            else if (calibrated is { } c && (rememberedFailed || !Remembered.Trusted)) EmitProjectedGaze(c.X, c.Y, now);
        }

        /// <summary>WPF EmitGazeEvents' final stages. Also feeds synthetic projected points in tests.</summary>
        internal void EmitProjectedGaze(double x, double y, DateTime now)
        {
            _lastPreLockGaze = new GazeSnapshot(x, y); // accuracy uses the uncontracted projection
            var locked = _gazeLock.Apply(x, y);
            var p = _gaze.Follow(locked.X, locked.Y);
            PublishGaze(p.X, p.Y, now);
        }

        private void PublishGaze(double x, double y, DateTime now)
        {
            _events.Enqueue(() => OnGazeMove?.Invoke(new ScreenPoint(x, y)), nameof(OnGazeMove));
            if (_longStare.Push(now, x, y) is { } stare)
                _events.Enqueue(() => OnLongStare?.Invoke(new ScreenPoint(stare.X, stare.Y)));
        }

        /// <summary>WPF UpdateHeadPose: solvePnP here (OpenCvSharp 4.13 takes SolvePnPMethod, see
        /// GazeEngine), model, Euler extraction and smoothing in Core.</summary>
        internal static (double Yaw, double Pitch)? HeadPose(GazeEngine gaze, float[][] lm, int w, int h)
        {
            try
            {
                var pts = gaze.HeadPoseImagePoints(lm);
                if (pts == null) return null;
                using var cam = new Mat(3, 3, MatType.CV_64FC1);
                var k = GazeEngine.HeadPoseCameraMatrix(w, h);
                for (int i = 0; i < 9; i++) cam.Set(i / 3, i % 3, k[i]);
                using var dist = new Mat(4, 1, MatType.CV_64FC1, Scalar.All(0));
                using var obj = InputArray.Create(GazeEngine.HeadPoseModelPoints);
                using var img = InputArray.Create(pts);
                using var rvec = new Mat();
                using var tvec = new Mat();
                Cv2.SolvePnP(obj, img, cam, dist, rvec, tvec, useExtrinsicGuess: false, flags: SolvePnPMethod.Iterative);
                if (rvec.Empty() || rvec.Total() < 3) { gaze.HeadPoseFailed(); return null; }
                using var rot = new Mat();
                Cv2.Rodrigues(rvec, rot);
                return gaze.UpdateHeadPose(rot.At<double>(2, 0), rot.At<double>(2, 1), rot.At<double>(2, 2));
            }
            catch (Exception ex) { gaze.HeadPoseFailed(); Log.Debug("[Webcam] head pose failed: {Error}", ex.Message); return null; }
        }

        internal bool ProcessMouthLandmarks(float[][] landmarks, DateTime now) => ProcessMouthLandmarks(landmarks, now, _run);

        /// <summary>The frame's own capture run tags the event, so a stop drops it before delivery.</summary>
        private bool ProcessMouthLandmarks(float[][] landmarks, DateTime now, Run? run)
        {
            bool fired = _mouth.Update(MouthOpenDetector.ComputeMar(landmarks), now, CoreSettings.Current.WebcamSensitivity);
            if (fired) _events.Enqueue(() => { if (run != null && ReferenceEquals(_run, run)) OnMouthOpen?.Invoke(); });
            return fired;
        }

        /// <summary>Tests call it bare; the capture thread passes its run so a stale run never publishes.</summary>
        internal void NoFace() => NoFace(null);

        private void NoFace(Run? run)
        {
            if (_gaze.FaceMissing())
            {
                PublishIfCurrent(run, WebcamTrackingState.FaceLost);
                _events.Enqueue(() => OnFaceLost?.Invoke());
            }
            _blink.CancelClosure();
            Remembered.NoFace();
            _mouth.FaceMissing();
            _tongue.FaceMissing();
            if (_gaze.NoFaceFrames > GazeEngine.FaceLostFramesThreshold * 2) _longStare.Clear();
        }
    }
}
