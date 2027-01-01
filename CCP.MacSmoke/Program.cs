using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace ConditioningControlPanel.MacSmoke;

internal static class Program
{
    private const string Output = "CCP.Avalonia/bin/Release/net10.0/osx-arm64";
    private const string Image = "main-window.png";
    private sealed class Failure(string message) : Exception(message) { }
    private sealed record Window(int OwnerPid, uint WindowId, int Width, int Height, string PngSha256);

    private sealed class Evidence
    {
        public string? SmokeSha { get; set; }
        public string? BuildSha { get; set; }
        public string Platform => RuntimeInformation.RuntimeIdentifier;
        public string OSVersion => Environment.OSVersion.Version.ToString();
        public string Runtime => RuntimeInformation.FrameworkDescription;
        public string Stage { get; set; } = "preflight";
        public string? AvaloniaDllSha256 { get; set; }
        public int? Pid { get; set; }
        public bool Ready { get; set; }
        public long? ReadyObservedAfterMs { get; set; }
        public int? CaptureExitCode { get; set; }
        public string CaptureMethod { get; set; } = "ScreenCaptureKit";
        public string? PrimaryFailure { get; set; }
        public List<string> CaptureDiagnostics { get; } = new();
        public Window? Capture { get; set; }
        public string? Screenshot { get; set; }
        public string? Error { get; set; }
    }

    public static int Main(string[] args)
    {
        if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]))
        {
            Console.Error.WriteLine("Usage: CCP.MacSmoke <evidence-directory>");
            return 2;
        }

        var report = new Evidence();
        try
        {
            var dir = Directory.CreateDirectory(args[0]);
            if (dir.LinkTarget != null) throw new Failure("Evidence directory is a link.");
            using var file = new FileStream(Path.Combine(dir.FullName, "smoke-window.json"),
                FileMode.CreateNew, FileAccess.Write);
            try
            {
                Run(report, Path.Combine(dir.FullName, Image));
            }
            catch (Failure e) { report.Error = e.Message; }
            catch (OperationCanceledException)
            {
                report.Error = report.Ready ? "Interrupted or timed out capturing the shell."
                    : "Interrupted or timed out waiting for the app ready marker.";
            }
            catch (Exception e) { report.Error = $"Smoke run failed ({e.GetType().Name})."; }
            JsonSerializer.Serialize(file, report, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Cannot create fresh smoke evidence ({e.GetType().Name}).");
            return 1;
        }

        if (report.Error == null)
        {
            Console.WriteLine($"Captured window {report.Capture!.WindowId} for PID {report.Pid} at {report.BuildSha}.");
            return 0;
        }
        Console.Error.WriteLine(report.Error);
        return 1;
    }

    private static void Run(Evidence report, string destination)
    {
        string? revision = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').Last();
        if (revision is not { Length: 40 } || !revision.All(Uri.IsHexDigit))
            throw new Failure("Missing SDK source revision. Build the runner from a Git checkout.");
        report.SmokeSha = revision;

        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            throw new Failure("Requires macOS 15 or later and native Apple silicon.");
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
            throw new Failure("Requires an isolated GitHub-hosted runner.");
        if (File.Exists(destination)) throw new Failure("Refusing to reuse a screenshot.");

        // dotnet run can set the working directory to the project. Anchor to our own build.
        var repo = Path.GetFullPath("../../../..", AppContext.BaseDirectory);
        var host = Path.Combine(repo, Output, "CCP.Avalonia");
        var dll = host + ".dll";
        if (!File.Exists(host) || !File.Exists(dll))
            throw new Failure($"Build CCP.Avalonia in {Output} before running from the repository root.");
        Span<byte> header = stackalloc byte[8];
        using (var executable = File.OpenRead(host))
            executable.ReadExactly(header);
        // Little-endian MH_MAGIC_64 and CPU_TYPE_ARM64 in the RID-specific .NET apphost.
        if (!header.SequenceEqual(new byte[] { 0xcf, 0xfa, 0xed, 0xfe, 12, 0, 0, 1 }))
            throw new Failure("Expected a native osx-arm64 apphost.");
        report.AvaloniaDllSha256 = Hash(dll);
        VerifyBuild(dll, revision, report);

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        void Cancel(PosixSignalContext context) { context.Cancel = true; limit.Cancel(); }
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Cancel);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Cancel);
        var sandbox = Directory.CreateTempSubdirectory("ccp-mac-smoke-");
        try
        {
            string root = sandbox.FullName;
            string image = Path.Combine(root, Image);
            var profile = Directory.CreateDirectory(Path.Combine(root, "profile"));
            // SettingsService reads this before constructing the shell. Leave all first-run gates intact.
            File.WriteAllText(Path.Combine(profile.FullName, "settings.json"),
                """{"OfflineMode":true,"GentleVisuals":true,"MotionLevel":"Off"}""");

            var start = Isolated(host, root);
            start.Environment["CCP_USERDATA_DIR"] = profile.FullName; // CorePaths installs SandboxNet
            start.Environment["DOTNET_ROOT_ARM64"] = Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory());
            start.ArgumentList.Add("--panel");
            report.Stage = "launch";
            var elapsed = Stopwatch.StartNew();
            using var app = Process.Start(start) ?? throw new Failure("Could not launch CCP.Avalonia.");
            try
            {
                report.Pid = app.Id;
                // Program.DesktopStartupCompleted posts LogPipeline.LogAppReady at first idle.
                // Discard both streams. No child logs or environment values enter the artifact.
                _ = app.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                app.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data?.Contains("[Information] App ready in ", StringComparison.Ordinal) == true)
                        ready.TrySetResult();
                };
                app.BeginErrorReadLine();
                while (!ready.Task.IsCompleted)
                {
                    CheckRunning(app, limit.Token);
                    if (app.WaitForExit(100)) throw Exited(app);
                }
                report.Ready = true;
                report.ReadyObservedAfterMs = elapsed.ElapsedMilliseconds;
                report.Stage = "capture";
                using var first = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                first.CancelAfter(TimeSpan.FromSeconds(25));
                try { report.Capture = Capture(app, root, image, report, first.Token); }
                catch (Exception e) when ((e is Failure or OperationCanceledException) &&
                    report.CaptureExitCode is not (10 or 12 or 14 or 18))
                {
                    CheckRunning(app, limit.Token);
                    report.PrimaryFailure = e is Failure ? e.Message : "ScreenCaptureKit timed out.";
                    report.CaptureExitCode = null;
                    report.CaptureMethod = "window-only";
                    image = Path.Combine(root, "fallback.png");
                    report.Capture = Capture(app, root, image, report, limit.Token);
                }
            }
            finally { Stop(app); }

            limit.Token.ThrowIfCancellationRequested();
            File.Move(image, destination);
            report.Screenshot = Image;
        }
        finally { sandbox.Delete(recursive: true); }
        report.Stage = "complete";
    }

    // The head disables the revision suffix in its product version. Check the Source Link
    // entry in the portable PDB matched to this exact DLL, without fetching any source.
    private static void VerifyBuild(string dll, string revision, Evidence report)
    {
        using var stream = File.OpenRead(dll);
        using var pe = new PEReader(stream);
        var pdb = Path.ChangeExtension(dll, ".pdb");
        if (!pe.TryOpenAssociatedPortablePdb(dll, path => path == pdb ? File.OpenRead(path) : null,
                out var symbols, out _) || symbols == null)
            throw new Failure("Missing matching CCP.Avalonia portable PDB.");
        using (symbols)
        {
            var reader = symbols.GetMetadataReader();
            var sourceLink = new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A");
            foreach (var handle in reader.CustomDebugInformation)
            {
                var info = reader.GetCustomDebugInformation(handle);
                if (reader.GetGuid(info.Kind) != sourceLink) continue;
                using var json = JsonDocument.Parse(reader.GetBlobBytes(info.Value));
                foreach (var mapping in json.RootElement.GetProperty("documents").EnumerateObject())
                    if (mapping.Value.GetString()?.Contains($"/{revision}/", StringComparison.Ordinal) == true)
                        report.BuildSha = revision;
            }
        }
        if (report.BuildSha == null)
            throw new Failure("Avalonia Source Link does not match the smoke build revision.");
    }

    private static ProcessStartInfo Isolated(string executable, string root)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin";
        start.Environment["HOME"] = start.Environment["CFFIXED_USER_HOME"] = root;
        start.Environment["TMPDIR"] = root + "/";
        return start;
    }

    private static Window Capture(Process app, string root, string image, Evidence report, CancellationToken token)
    {
        CheckRunning(app, token);
        var start = Isolated(Path.Combine(AppContext.BaseDirectory, "CaptureWindow"), root);
        start.ArgumentList.Add(app.Id.ToString());
        start.ArgumentList.Add(image);
        start.ArgumentList.Add(report.CaptureMethod);
        using var capture = Process.Start(start) ?? throw new Failure("Could not start ScreenCaptureKit probe.");
        try
        {
            var errors = capture.StandardError.ReadToEndAsync(token);
            var result = capture.StandardOutput.ReadToEndAsync(token);
            while (!capture.WaitForExit(100)) CheckRunning(app, token);
            CheckRunning(app, token);
            report.CaptureExitCode = capture.ExitCode;
            // Keep only known stderr markers. Framework diagnostics can contain paths and names.
            var stderr = errors.GetAwaiter().GetResult();
            foreach (var marker in new[] { "capture-stage=preflight", "capture-stage=shareable-content",
                "capture-stage=screenshot-manager", "capture-stage=window-command", "NSInternalInconsistencyException",
                "NSInvalidArgumentException", "main thread", "uncaught exception", "could not create image" })
                if (stderr.Contains(marker, StringComparison.OrdinalIgnoreCase))
                    report.CaptureDiagnostics.Add(report.CaptureMethod + " " + marker);
            if (capture.ExitCode != 0)
                throw new Failure(capture.ExitCode switch
                {
                    10 => "Screenshot failed because macOS screen capture access is unavailable.",
                    11 => "ScreenCaptureKit could not enumerate visible windows.",
                    12 => "Multiple matching shell windows.",
                    13 => "ScreenCaptureKit could not capture the selected window.",
                    14 => "Window identity or visibility changed during capture.",
                    15 => "PNG failed decode, dimensions or content checks.",
                    16 => "Could not write the private capture.",
                    17 => "Timed out waiting for a visible sandbox main window.",
                    18 => "App PID no longer belongs to the smoke runner.",
                    19 => "Window-only screencapture command failed.",
                    _ => $"Window probe exited with code {capture.ExitCode}."
                });

            var fields = result.GetAwaiter().GetResult().Trim().Split(' ');
            if (fields.Length != 4 || !int.TryParse(fields[0], out int owner) || owner != app.Id ||
                !uint.TryParse(fields[1], out uint id) || id == 0 ||
                !int.TryParse(fields[2], out int width) || width < 640 ||
                !int.TryParse(fields[3], out int height) || height < 360)
                throw new Failure("Invalid window evidence or mismatched owner.");
            var window = new Window(owner, id, width, height, Hash(image));
            CheckRunning(app, token);
            return window;
        }
        finally { Stop(capture); }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static Failure Exited(Process app) => new($"CCP.Avalonia exited early with code {app.ExitCode}.");

    private static void CheckRunning(Process app, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (app.HasExited) throw Exited(app);
    }

    private static void Stop(Process child)
    {
        if (!child.HasExited)
        {
            try { child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (child.HasExited) { }
            catch
            {
                // A failed process-tree enumeration must not leave the direct child running.
                if (!child.HasExited) child.Kill();
                throw;
            }
        }
        if (!child.WaitForExit(5000)) throw new Failure("Child process did not stop.");
    }
}
