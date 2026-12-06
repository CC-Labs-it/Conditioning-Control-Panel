using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF LockdownExitShownTests.Dares_consent_never_promises_the_panic_key_ends_a_Lockdown: every key is
/// held while any Lockdown runs (VoicePanicReach.PanicKeyRuns), so the Dares consent never offers the
/// "the panic key still works" variants.
/// </summary>
public class LockdownExitShownTests
{
    [Fact]
    public void Dares_consent_never_promises_the_panic_key_ends_a_Lockdown()
    {
        var dir = Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Dialogs", "Dares");
        var files = Directory.GetFiles(dir, "*.cs");
        Assert.NotEmpty(files);
        foreach (var f in files)
        {
            var src = File.ReadAllText(f);
            Assert.DoesNotContain("dares_offer_consent_panic", src, System.StringComparison.Ordinal);
            Assert.DoesNotContain("dares_ld_length_panic", src, System.StringComparison.Ordinal);
        }
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
