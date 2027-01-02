using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class Program
{
    private const string Repository = "CC-Labs-it/Conditioning-Control-Panel";

    private static bool TrustedEvent()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (Env("GITHUB_EVENT_NAME") is "workflow_dispatch" or "push")
            return Env("GITHUB_REF")?.StartsWith("refs/heads/", StringComparison.Ordinal) == true;
        if (Env("GITHUB_EVENT_NAME") != "pull_request" || Env("GITHUB_REF") != "refs/pull/6899/merge" ||
            Env("GITHUB_HEAD_REF") != "mac/ci-preflight" || Env("GITHUB_BASE_REF") != "port/macos" ||
            Env("GITHUB_EVENT_PATH") is not { Length: > 0 } path || !Path.IsPathFullyQualified(path))
            return false;

        try
        {
            if (new FileInfo(path).LinkTarget != null) return false;
            using var input = File.OpenRead(path);
            using var data = JsonDocument.Parse(input);
            var root = data.RootElement;
            var pr = root.GetProperty("pull_request");
            var head = pr.GetProperty("head");
            var target = pr.GetProperty("base");
            var repo = root.GetProperty("repository");
            long id = repo.GetProperty("id").GetInt64();
            bool Own(JsonElement r) => id > 0 && r.GetProperty("id").GetInt64() == id &&
                r.GetProperty("full_name").GetString() == Repository && !r.GetProperty("fork").GetBoolean();
            return root.GetProperty("number").GetInt32() == 6899 && pr.GetProperty("number").GetInt32() == 6899 &&
                pr.GetProperty("draft").GetBoolean() && pr.GetProperty("state").GetString() == "open" &&
                head.GetProperty("ref").GetString() == "mac/ci-preflight" &&
                target.GetProperty("ref").GetString() == "port/macos" &&
                Own(repo) && Own(head.GetProperty("repo")) && Own(target.GetProperty("repo"));
        }
        catch { return false; }
    }

    private static bool Hosted()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        return OperatingSystem.IsMacOSVersionAtLeast(15) &&
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
            Env("CI") == "true" && Env("GITHUB_ACTIONS") == "true" &&
            Env("GITHUB_REPOSITORY") == Repository &&
            Env("RUNNER_OS") == "macOS" && Env("RUNNER_ENVIRONMENT") == "github-hosted" &&
            Env("RUNNER_ARCH") == "ARM64" && Env("CCP_VOICE_LIBRARY_CHECK") == "exports-only" && TrustedEvent();
    }

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern uint _dyld_image_count();

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern nint _dyld_get_image_name(uint index);

    // Check dyld before asking for any explicit handle. An absolute-path load
    // must never rescue a binding that resolved to another copy or did not run.
    private static bool Images(string[] names)
    {
        var expected = names.Select(name => Path.Combine(AppContext.BaseDirectory, name))
            .Order(StringComparer.Ordinal).ToArray();
        var paths = new List<string>();
        var count = _dyld_image_count();
        for (uint i = 0; i < count; ++i)
        {
            if (Marshal.PtrToStringUTF8(_dyld_get_image_name(i)) is not { } image) return false;
            var name = Path.GetFileName(image);
            if (name.StartsWith("libvosk", StringComparison.Ordinal)
                || name.StartsWith("libsherpa-onnx-c-api", StringComparison.Ordinal)
                || name.StartsWith("libonnxruntime.", StringComparison.Ordinal))
                paths.Add(Path.GetFullPath(image));
        }
        return paths.Order(StringComparer.Ordinal).SequenceEqual(expected);
    }

    private static bool Exports(string file, params string[] symbols)
    {
        nint library = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, file));
        try { return symbols.All(name => NativeLibrary.TryGetExport(library, name, out _)); }
        finally { NativeLibrary.Free(library); }
    }

    // Use the ordinary .NET bindings. Never create a model, session or stream.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VoskCheck() => Vosk.Vosk.SetLogLevel(-1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string SherpaVersion() => SherpaOnnx.VersionInfo.Version;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string OrtVersion() => Microsoft.ML.OnnxRuntime.OrtEnv.Instance().GetVersionString();

    public static int Main(string[] args)
    {
        int failure = 2;
        try
        {
            if (!Hosted() || args.Length != 1 || args[0] is not ("vosk" or "sherpa-first" or "ort-first")
                || Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is not { Length: > 0 } profile
                || !Path.IsPathFullyQualified(profile) || Directory.EnumerateFileSystemEntries(profile).Any())
                return 2;

            if (args[0] == "vosk")
            {
                const string lib = "libvosk.dylib";
                failure = 10;
                VoskCheck();
                failure = 13;
                if (!Images([lib])) return failure;
                failure = 14;
                if (!Exports(lib, "vosk_model_new", "vosk_recognizer_new_grm",
                    "vosk_recognizer_accept_waveform", "vosk_recognizer_final_result")) return failure;
            }
            else
            {
                const string api = "libsherpa-onnx-c-api.dylib";
                const string pinned = "libonnxruntime.1.24.4.dylib";
                const string app = "libonnxruntime.dylib";
                string sherpa, ort;
                if (args[0] == "sherpa-first")
                {
                    failure = 11;
                    sherpa = SherpaVersion();
                    failure = 12;
                    ort = OrtVersion();
                }
                else
                {
                    failure = 12;
                    ort = OrtVersion();
                    failure = 11;
                    sherpa = SherpaVersion();
                }
                if (sherpa != "1.13.3" || ort != "1.32.0") return 15;
                failure = 13;
                if (!Images([api, pinned, app])) return failure;
                failure = 14;
                if (!Exports(api, "SherpaOnnxCreateKeywordSpotter", "SherpaOnnxCreateVoiceActivityDetector")
                    || !Exports(pinned, "OrtGetApiBase") || !Exports(app, "OrtGetApiBase")) return failure;
            }
            Console.WriteLine("validated");
            return 0;
        }
        catch { return failure; }
    }
}
