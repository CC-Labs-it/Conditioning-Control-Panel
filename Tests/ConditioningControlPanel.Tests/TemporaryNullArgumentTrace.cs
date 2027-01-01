using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Tests;

// Temporary probe for the unattributed xUnit errors in Windows job 164736164263.
// Remove after diagnosis. A first-chance throw can still be caught normally.
internal static class TemporaryNullArgumentTrace
{
    [ThreadStatic] private static bool _reporting;
    private static readonly HashSet<string> Throws = new();
    private static readonly HashSet<string> Unobserved = new();
    [ModuleInitializer]
    internal static void Install()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || Environment.GetEnvironmentVariable("CI") != "true") return;
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is ArgumentNullException { ParamName: null or "" } ex)
                Report(ex, Throws);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            foreach (var inner in e.Exception.Flatten().InnerExceptions)
                if (inner is ArgumentNullException ex) Report(ex, Unobserved);
        };
    }
    private static void Report(ArgumentNullException ex, HashSet<string> seen)
    {
        if (_reporting) return;
        _reporting = true;
        try
        {
            // At first chance the exception stack may not yet be populated.
            bool live = ReferenceEquals(seen, Throws);
            var trace = live ? new StackTrace(2, false) : new StackTrace(ex, false);
            var names = new List<string>();
            foreach (var frame in trace.GetFrames())
            {
                var method = frame.GetMethod();
                if (method?.DeclaringType is not { } type || type.Assembly.IsDynamic) continue;
                var name = type.Name + "." + method.Name;
                if (name.Length <= 120 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '<' or '>'))
                    names.Add(name);
                if (names.Count == 16) break;
            }
            if (names.Count == 0) return;
            var stack = string.Join(" > ", names);
            lock (seen)
                if (seen.Count >= 12 || !seen.Add(stack)) return;
            var line = (live ? "[ANE throw] " : "[ANE unobserved] ") + stack;
            try { Console.Error.WriteLine(line); } catch (IOException) { }
            // VSTest can capture stderr for passing tests. Keep the same safe line in the job summary.
            if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
                File.AppendAllText(summary, "    " + line + Environment.NewLine);
        }
        catch (Exception) { /* Only diagnostic failures. Never change the original exception. */ }
        finally { _reporting = false; }
    }
}
