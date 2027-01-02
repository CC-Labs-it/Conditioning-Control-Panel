using System.IO;
using System.Runtime.Versioning;

namespace ConditioningControlPanel;

internal static class MacProfilePaths
{
    internal static string Default(Environment.SpecialFolder previous, string folder) =>
        Resolve(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(previous, Environment.SpecialFolderOption.DoNotVerify), folder);

    // Keep an existing profile at the exact location used by the prior runtime. A new
    // profile always goes under Application Support, even when it does not exist yet.
    internal static string Resolve(string home, string previousRoot, string folder)
    {
        if (!Path.IsPathFullyQualified(home) || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home))) is null)
            throw new InvalidOperationException("Cannot locate the current user's home directory.");

        var target = Path.Combine(home, "Library", "Application Support", folder);
        if (Path.IsPathFullyQualified(previousRoot))
        {
            var previous = Path.Combine(previousRoot, folder);
            if (previous != target && Directory.Exists(previous)) return previous;
        }
        return target;
    }

    [SupportedOSPlatform("macos")]
    internal static void CreateLogFolder(string userData)
    {
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        // The mode applies only to new directories. Existing folders keep the owner's permissions.
        Directory.CreateDirectory(userData, ownerOnly);
        Directory.CreateDirectory(Path.Combine(userData, "logs"), ownerOnly);
    }
}
