"""Compile the Home scripts and message gate verbatim without building either product project."""
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[3]
head = root / 'CCP.Avalonia'
core = root / 'CCP.Core'


def packages(project):
    return {p.get('Include'): p.get('Version') for p in ET.parse(project).iter('PackageReference')}


def part(path, first, after):
    text = path.read_text(encoding='utf-8-sig')
    start = text.index(first)
    return text[start:text.index(after, start)]


def generate():
    pins = packages(core / 'CCP.Core.csproj') | packages(head / 'CCP.Avalonia.csproj')
    for name, version in packages(Path(__file__).with_name('Probe.csproj')).items():
        if pins.get(name) != version:
            raise ValueError(f'Check probe package {name} against the product')
    host = head / 'Views/Controls/WebHost.axaml.cs'
    media = head / 'Views/Windows/MainShellWindow.BrowserMedia.cs'
    gentle = core / 'Services/Safety/GentleVisuals.cs'
    return '\n'.join([
        '#nullable enable', 'using Avalonia;', 'using Avalonia.Controls;', 'using Avalonia.Platform;',
        'internal sealed class Home {',
        'private string? TrustedKeyPrefix => null;',
        'internal string? Receive(string body) => UnwrapTopFrame(body);',
        'internal string Wrap() => TopFrameWrapper(TopFrameToken);',
        'private string TopFrameToken { get; } = Guid.NewGuid().ToString("N");',
        part(host, 'internal static string TopFrameWrapper(', '/// <summary>The seam the engine\'s WebMessageReceived'),
        part(host, 'private static IReadOnlyList<DetailedWebViewAdapterInfo> ScanAdapters()', '/// <summary>The audioSink'),
        part(host, 'internal const string LinuxOffReason', '\n    }\n}'),
        'internal static bool Available => DecideUnavailableReason(ScanAdapters(), false, false) == null;',
        part(media, 'internal const string BrowserMediaReporterScript', '\n\n'),
        part(gentle, 'public const double DefaultSpeed', '\n'), '}'])


if __name__ == '__main__':
    Path(sys.argv[1]).write_text(generate(), encoding='utf-8')
