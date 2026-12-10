// The game windows' title bar and taskbar names, as WPF 7.4.5 gives them: each WPF host hard-codes an English
// product name in its ChaosWebViewHost WindowTitle, untranslated in every language. The launcher tiles keep their
// translated TitleKey names (WPF translates those).
using System;
using System.Collections.Generic;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        /// <summary>Game id to the WPF WindowTitle of the host that opens it.</summary>
        internal static readonly IReadOnlyDictionary<string, string> WpfWindowTitles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["breakout"] = "Breakout",                 // BackRoomHostService.cs:374 (_breakoutPage)
                [BreakoutDemoId] = "Breakout",             // the demo rides the same Breakout page door
                [FypId] = "For You",                       // FypHostService.cs:103
                [JustDropId] = "Just Drop",                // JustDropHostService.cs:128
                [PbpId] = "Piece by Piece",                // PieceByPieceHostService.cs:80,215
                ["loom"] = "The Loom",                     // LoomHostService.cs:62
                ["raceclassic"] = "Racing Thoughts",       // CaucusHostService.cs:204
                [GlassroadId] = "Racing Thoughts",         // GlassroadHostService.cs:31,119
                [DtrhId] = "Down the Rabbit Hole",         // DtrhHostService.cs:211
                [PrizeCounterId] = "Prize Counter",        // PrizeCounterHostService.cs:27,389
                [TcId] = "Terms & Conditioning",           // TcHostService.cs:28,129
                [GoonId] = "Goon Game",                    // GoonHostService.cs:60,302
                [BackRoomId] = "The Back Room",            // BackRoomHostService.cs:25,374
                ["arcademy"] = "The Arcademy",             // ArcademyHostService.cs:45,315
            };

        /// <summary>WPF's title for this game window; a game WPF never hosted falls back to its tile name.</summary>
        internal static string WindowTitleFor(Game spec) =>
            WpfWindowTitles.TryGetValue(spec.Id, out var title) ? title : Loc.Get(spec.TitleKey);
    }
}
