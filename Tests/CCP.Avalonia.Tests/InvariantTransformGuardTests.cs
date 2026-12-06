using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Tests;
using Xunit;

namespace CCP.Avalonia.Tests;

// An interpolated transform string prints doubles in the user's culture ("2,5px" under de-DE),
// and TransformOperations.Parse then throws. Every such line must format with Invariant.
public class InvariantTransformGuardTests
{
    [Fact]
    public void InterpolatedTransformParseIsInvariant()
    {
        var head = Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia");
        var hits = Directory.EnumerateFiles(head, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => x.line.Contains("TransformOperations.Parse($\"", StringComparison.Ordinal)
                     && !x.line.Contains("Invariant", StringComparison.Ordinal))
            .Select(x => $"{Path.GetRelativePath(head, x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.True(hits.Count == 0, "culture-sensitive transform strings:\n" + string.Join("\n", hits));
        Assert.True(Directory.EnumerateFiles(head, "*.cs", SearchOption.AllDirectories).Any(), "scanned nothing under " + head);
    }
}
