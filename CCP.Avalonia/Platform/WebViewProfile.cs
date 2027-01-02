using System;
using System.IO;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Where WebView2 keeps its profile on Windows. Left alone it lands in
    /// <c>&lt;exe&gt;.WebView2</c> next to the exe (seen on Win11: <c>CCP.Avalonia.exe.WebView2\EBWebView</c>),
    /// which a normal user cannot write under Program Files. WPF keeps its profiles in
    /// <c>%LOCALAPPDATA%\ConditioningControlPanel\browser_data*</c> (App.UserDataPath); this head uses one
    /// folder of its own there, so it never opens a WPF profile with different browser arguments.
    /// Every web view of this head is a <see cref="Views.Controls.WebHost"/> and they all share this
    /// folder with the same (default) options, as WebView2 requires per user-data folder.
    /// Linux (WebKitGTK / WPE) keeps the engine's own per-user location.
    /// </summary>
    internal static class WebViewProfile
    {
        internal const string FolderName = "browser_data_avalonia";
        /// <summary>Home's own folder (it needs WPF's WebView2 arguments); Home used <see cref="FolderName"/> before.</summary>
        internal const string HomeFolderName = "browser_data_avalonia_home";

        /// <summary>The WebView2 user-data folder: under <see cref="CorePaths.UserData"/>, so a
        /// CCP_USERDATA_DIR sandbox keeps its own profile too.</summary>
        internal static string Folder => Path.Combine(CorePaths.UserData, FolderName);

        // WebKit selects a persistent store by UUID at creation. Keep only the identity
        // in the profile directory so a replacement directory starts with a new store.
        internal static bool ApplyApple(AppleWKWebViewEnvironmentRequestedEventArgs apple, string folder)
        {
            apple.NonPersistentDataStore = true;
            try
            {
                var id = AppleStoreId(folder);
                if (id == Guid.Empty) return false;
                apple.DataStoreIdentifier = id;
                apple.NonPersistentDataStore = false;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // A broken profile must never fall back to another profile's persistent store.
                return false;
            }
        }

        // Mac rename can replace a competing marker between an existence test and
        // the rename. Publish the entire file with a no-replace hard link, then have
        // every caller read the winning ID, including across simultaneous launches.
        private static readonly object AppleStoreGate = new();

        [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "link", SetLastError = true)]
        private static extern int PublishAppleStore(string source, string destination);

        internal static Guid AppleStoreId(string folder)
        {
            lock (AppleStoreGate) return ReadOrCreateAppleStore(folder);
        }

        private static Guid ReadOrCreateAppleStore(string folder)
        {
            Directory.CreateDirectory(folder);
            var marker = Path.Combine(folder, "webkit-store.id");
            if (!File.Exists(marker))
            {
                var id = Guid.NewGuid();
                var temp = Path.Combine(folder, $".webkit-{id:N}.tmp");
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(System.Text.Encoding.ASCII.GetBytes(id.ToString("N")));
                    if (OperatingSystem.IsMacOS())
                    {
                        if (PublishAppleStore(temp, marker) != 0 && !File.Exists(marker))
                            throw new IOException("Unable to publish the WebKit store identity.");
                    }
                    else
                    {
                        try { File.Move(temp, marker); }
                        catch (IOException) when (File.Exists(marker)) { }
                    }
                }
                finally { File.Delete(temp); }
            }
            var info = new FileInfo(marker);
            if (info.LinkTarget != null || info.Length != 32) return Guid.Empty;
            return Guid.TryParseExact(File.ReadAllText(marker), "N", out var value) ? value : Guid.Empty;
        }

        /// <summary>NativeWebView.EnvironmentRequested: points a WebView2 environment at <see cref="Folder"/>.
        /// True when it did (Windows only).</summary>
        internal static bool Apply(object? args)
        {
            if (args is not WindowsWebView2EnvironmentRequestedEventArgs windows) return false;
            try { Directory.CreateDirectory(Folder); } catch { /* WebView2 creates it itself */ }
            windows.UserDataFolder = Folder;
            return true;
        }
    }
}
