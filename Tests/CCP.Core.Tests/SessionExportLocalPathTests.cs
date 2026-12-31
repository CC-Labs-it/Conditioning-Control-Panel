using System;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Row B53 (files review FL5, N4): a session exported or shared carried the corner GIF's full local path,
/// Windows account name included. Export and share drop a rooted path; the member's own saved session keeps it.</summary>
public sealed class SessionExportLocalPathTests
{
    private static readonly string Rooted = OperatingSystem.IsWindows()
        ? @"C:\Users\SomeMember\Pictures\corner.gif" : "/home/somemember/Pictures/corner.gif";

    private static Session WithCornerGif(string path)
    {
        var def = new SessionDefinition
        {
            Id = "corner-session",
            Name = "Corner",
            Settings = new SessionSettings { CornerGifEnabled = true, CornerGifPath = path },
        };
        var evt = new TimelineEvent { FeatureId = "corner_gif", Minute = 0, EventType = TimelineEventType.Start };
        evt.SetSetting("filePath", path);
        def.TimelineEvents.Add(evt);
        return def.ToSession();
    }

    private static string Folder() => Directory.CreateTempSubdirectory("ccp-session-export-").FullName;

    [Fact]
    public void An_exported_session_carries_no_rooted_corner_gif_path()
    {
        var dir = Folder();
        try
        {
            var path = Path.Combine(dir, "out.session.json");
            new SessionFileService().ExportSession(WithCornerGif(Rooted), path);
            var json = File.ReadAllText(path);
            Assert.DoesNotContain("omemember", json, StringComparison.OrdinalIgnoreCase);
            var back = new SessionFileService().ImportSession(path)!;
            Assert.Equal("", back.Settings.CornerGifPath);
            Assert.Equal("corner-session", back.Id);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_relative_corner_gif_name_survives_the_export()
    {
        var dir = Folder();
        try
        {
            var path = Path.Combine(dir, "out.session.json");
            new SessionFileService().ExportSession(WithCornerGif("gifs/corner.gif"), path);
            Assert.Equal("gifs/corner.gif", new SessionFileService().ImportSession(path)!.Settings.CornerGifPath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_members_own_saved_session_keeps_its_corner_gif_path()
    {
        var dir = Folder();
        try
        {
            var service = new SessionFileService(Path.Combine(dir, "custom"), Path.Combine(dir, "builtin"));
            var saved = service.SaveCustomSession(SessionDefinition.FromSession(WithCornerGif(Rooted)));
            Assert.Contains("omemember", File.ReadAllText(saved), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Rooted, service.ImportSession(saved)!.Settings.CornerGifPath);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A session from somebody else that names a file on their computer would make Windows call there.</summary>
    [Theory]
    [InlineData(@"\\evil.example\share\corner.gif", true)]
    [InlineData("//evil.example/share/corner.gif", true)]
    [InlineData(@" \\?\UNC\evil.example\share\corner.gif", true)]
    [InlineData(@"\??\UNC\evil.example\share\corner.gif", true)]
    [InlineData(@"C:\Pictures\corner.gif", false)]
    [InlineData("/home/me/corner.gif", false)]
    [InlineData("gifs/corner.gif", false)]
    [InlineData("", false)]
    public void An_imported_session_never_names_another_computer(string path, bool dropped)
    {
        var dir = Folder();
        try
        {
            // A saved session's own file keeps every path as it is, which is what a stranger could hand over.
            var service = new SessionFileService(Path.Combine(dir, "custom"), Path.Combine(dir, "builtin"));
            var session = service.ImportSession(service.SaveCustomSession(SessionDefinition.FromSession(WithCornerGif(path))))!;
            Assert.Equal(path, session.TimelineEvents[0].GetSetting("filePath", "?"));
            SessionFileService.DropNetworkPaths(session);
            Assert.Equal(dropped ? "" : path, session.Settings.CornerGifPath);
            Assert.Equal(dropped ? "" : path, session.TimelineEvents[0].GetSetting("filePath", "?"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Broken_json_passes_through_unchanged() =>
        Assert.Equal("{not json", SessionFileService.WithoutLocalPaths("{not json"));

    // The catalogue share sends a saved session's own file when it has one: that read goes through the same filter.
    [Fact]
    public void The_catalogue_share_filters_the_members_own_file()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Windows", "MainShellWindow.PresetIO.cs"));
        var share = src[src.IndexOf("ShareSessionToCatalogueAsync(Session session)", StringComparison.Ordinal)..];
        share = share[..share.IndexOf("ShareAssetAsync(", StringComparison.Ordinal)];
        Assert.Contains("SessionFileService.WithoutLocalPaths(File.ReadAllText(session.SourceFilePath))", share);
        Assert.DoesNotContain("JToken.Parse(File.ReadAllText(session.SourceFilePath))", share);
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
