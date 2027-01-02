using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Views.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal static class MacGameWebView
{
    // Called only for a game already served by WebAssetServer. Keep the existing
    // per-host profile choices and never enable the local bridge on a site.
    internal static void Prepare(WebHost host, string id, Uri page)
    {
        if (!page.IsAbsoluteUri || page.Scheme != Uri.UriSchemeHttp || page.Host != "127.0.0.1") return;
        host.MacLocalGame = true;

        // These two hosts choose a folder in their Windows/GTK environment callbacks
        // after WebKit has already been asked for a store. Select it before attachment.
        string? folder = id switch
        {
            GameWindow.PbpId => "browser_data_piecebypiece_avalonia",
            "loom" => "browser_data_loom",
            _ => null
        };
        if (folder != null) host.PersistentUserDataFolder ??= Path.Combine(CorePaths.UserData, folder);
    }
}
