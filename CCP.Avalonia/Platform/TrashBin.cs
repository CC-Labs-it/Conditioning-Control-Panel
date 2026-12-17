using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// WPF's FileSystem.DeleteFile(..., SendToRecycleBin) on this head: the freedesktop.org home
    /// trash ($XDG_DATA_HOME/Trash), so a deleted library file can be restored from the file
    /// manager. The .trashinfo is created first with CreateNew, which reserves the name atomically.
    /// </summary>
    internal static class TrashBin
    {
        /// <summary>Tests point this at a temp folder so they never touch the real trash.</summary>
        internal static string? RootOverride;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellOperation
        {
            public IntPtr Owner;
            public uint Operation;
            [MarshalAs(UnmanagedType.LPWStr)] public string From;
            public IntPtr To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
            public IntPtr Mappings;
            public IntPtr Title;
        }

        [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int ShellFileOperation(ref ShellOperation operation);

        private static bool Recycle(string full)
        {
            // FO_DELETE, FOF_ALLOWUNDO, FOF_WANTNUKEWARNING, FOF_SILENT, FOF_NOCONFIRMATION and FOF_NOERRORUI.
            var operation = new ShellOperation { Operation = 3, From = full + "\0\0", Flags = 0x40 | 0x4000 | 4 | 0x10 | 0x400 };
            return ShellFileOperation(ref operation) == 0 && !operation.Aborted;
        }

        internal static void RecycleLocal(string full, Func<string, DriveType> driveType, Func<string, bool> recycle)
        {
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || driveType(full) != DriveType.Fixed || !recycle(full))
                throw new IOException("Unable to move the file to the Recycle Bin.");
        }

        private static string Root
        {
            get
            {
                if (RootOverride != null) return RootOverride;
                var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                if (string.IsNullOrWhiteSpace(data) || !Path.IsPathRooted(data))
                    data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
                return Path.Combine(data, "Trash");
            }
        }

        /// <summary>Moves <paramref name="path"/> to the trash; returns the trashed file's path.</summary>
        internal static string Move(string path)
        {
            var full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows() && RootOverride == null)
            {
                RecycleLocal(full, file => new DriveInfo(Path.GetPathRoot(file)!).DriveType, Recycle);
                return full; // Windows owns the recycled name, undo is offered before this operation.
            }
            var files = Path.Combine(Root, "files");
            var info = Path.Combine(Root, "info");
            Directory.CreateDirectory(files);
            Directory.CreateDirectory(info);

            var stem = Path.GetFileName(full);
            for (var n = 1; ; n++)
            {
                var name = n == 1 ? stem : $"{stem}.{n}";
                if (File.Exists(Path.Combine(files, name))) continue;
                var infoPath = Path.Combine(info, name + ".trashinfo");
                try
                {
                    using var w = new StreamWriter(new FileStream(infoPath, FileMode.CreateNew));
                    w.Write("[Trash Info]\nPath=" + Uri.EscapeDataString(full).Replace("%2F", "/")
                            + "\nDeletionDate=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n");
                }
                catch (IOException) when (File.Exists(infoPath)) { continue; }

                var target = Path.Combine(files, name);
                try { File.Move(full, target); }
                catch { File.Delete(infoPath); throw; }
                return target;
            }
        }
    }
}
