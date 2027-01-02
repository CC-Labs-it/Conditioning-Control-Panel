using System.Text.RegularExpressions;

namespace ConditioningControlPanel.Services.Logging;

internal static class MacLogPaths
{
    // One named group (also group 1) supplies the non-identifying prefix kept in bug
    // reports. The log writer replaces the whole match. Only a local file URL can
    // precede these paths, so an HTTP route with a matching segment stays intact.
    private const string Boundary = @"(?<=^|[\s""'(\[=:,;])(?i:file://(?:localhost)?)?";
    private const string ExceptRoot = @"(?!root(?![^/\r\n""'\s,;)\]]))";
    private const string Segment = @"[^/\r\n""'\s,;)\]]+";
    private const string AppleSegment = @"(?:[^/\s"",;:=]+(?:(?:[,;] *| +)[^/\s"",;:=]+)*(?=/|[""]|$)|" + Segment + ")";

    internal static readonly Regex Paths = new(Boundary + "(?:" +
        @"(?<prefix>/(?:private/)?var/folders/)[A-Za-z0-9_-]+/[A-Za-z0-9_-]+" +
        @"|(?<prefix>/Users/|/System/Volumes/Data/Users/)" + ExceptRoot + AppleSegment +
        @"|(?<prefix>/Volumes/)" + AppleSegment + "(?:/Users/" + AppleSegment + ")?" +
        @"|(?<prefix>/home/)" + ExceptRoot + Segment + ")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
}
