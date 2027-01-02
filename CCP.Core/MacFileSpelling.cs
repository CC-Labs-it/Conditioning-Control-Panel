using System;
using System.IO;

namespace ConditioningControlPanel
{
    // A successful File.Exists on default APFS does not tell us how an asset is named.
    // Keep the caller's root (including any symlinks) and the actual relative spelling.
    internal static class MacFileSpelling
    {
        internal static string FromRoot(string root, string existingPath)
        {
            if (string.IsNullOrEmpty(root)) return existingPath;
            try
            {
                string current = root;
                foreach (string part in Path.GetRelativePath(root, existingPath).Split('/'))
                {
                    if (part is "" or "." or ".." || Path.IsPathRooted(part)) return existingPath;
                    string? found = null;
                    foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                    {
                        string name = Path.GetFileName(entry);
                        // On a case-sensitive volume, prefer the exact name even if a sibling
                        // with different casing appeared first in directory order.
                        if (name == part)
                        {
                            found = entry;
                            break;
                        }
                        if (string.Equals(name, part, StringComparison.OrdinalIgnoreCase)) found = entry;
                    }
                    if (found is null) return existingPath;
                    current = found;
                }
                return current;
            }
            catch (IOException) { return existingPath; }
            catch (UnauthorizedAccessException) { return existingPath; }
        }
    }
}
