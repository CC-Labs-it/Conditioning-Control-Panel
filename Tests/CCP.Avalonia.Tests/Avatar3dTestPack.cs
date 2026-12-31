using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Companion;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The 3D companion's encrypted pack for a test: built with Core <see cref="Avatar3dPack.Build"/> from folders the test
/// writes (or, for the desk proof, her private source), and put where <see cref="Avatar3dShipped"/> looks until disposed.
/// The pack folder is process-wide, so a class that uses this runs in <see cref="RunsAloneCollection"/>.
/// </summary>
internal sealed class Avatar3dTestPack : IDisposable
{
    private readonly Func<string> _saved;
    private readonly bool _owned;

    public string Folder { get; }

    private Avatar3dTestPack(string folder, bool owned)
    {
        Folder = folder; _owned = owned;
        _saved = Avatar3dShipped.PackFolder;
        Avatar3dShipped.PackFolder = () => folder;
    }

    /// <summary>Encrypts <paramref name="emotes"/>, <paramref name="tube"/> and <paramref name="room"/> into a fresh pack.</summary>
    public static Avatar3dTestPack Build(string? emotes, string? tube = null, string? room = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ccp-avatar3d-pack-" + Guid.NewGuid().ToString("N"));
        Avatar3dPack.Build(folder, emotes, tube, room);
        return new Avatar3dTestPack(folder, owned: true);
    }

    /// <summary>An already built pack (the cut's, for the desk proof); left in place on dispose.</summary>
    public static Avatar3dTestPack Use(string folder) => new(folder, owned: false);

    public void Dispose()
    {
        Avatar3dShipped.PackFolder = _saved;
        if (_owned) try { Directory.Delete(Folder, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
