using System;
using System.IO;
using RapidOcrNet;

namespace ConditioningControlPanel.Avalonia.Platform;

internal static class MacOcrModels
{
    internal static string Folder(string baseDirectory)
    {
        var root = new DirectoryInfo(baseDirectory);
        if (root.Name == "MacOS" && root.Parent is { Name: "Contents" } contents &&
            contents.Parent?.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) == true)
            root = new DirectoryInfo(Path.Combine(contents.FullName, "Resources"));
        return Path.Combine(root.FullName, RapidOcr.ModelsFolderName, RapidOcr.ModelsVersion);
    }

    // A Git LFS pointer must never be treated as a model or a dictionary. Check
    // before acquiring a screen and again before initializing the recognizer.
    internal static bool Materialized(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length == 0 || (file.Length <= 1024 && path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)))
                return false;
            Span<byte> header = stackalloc byte[(int)Math.Min(64, file.Length)];
            file.ReadExactly(header);
            if (header.StartsWith("\uFEFF"u8)) header = header[3..];
            return !header.StartsWith("version https://git-lfs.github.com/spec/v1"u8)
                && !header.StartsWith("version https://hawser.github.com/spec/v1"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
