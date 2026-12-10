namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// THE Rain V2 switch (owner 2026-10-30): the 3D avatar "V2", its dressing room and the Rain shop
    /// items are postponed out of 7.2.0. Release-only on purpose (no remote switch): to ship V2, flip
    /// <see cref="Enabled"/> to true. Every player-facing V2 door reads <see cref="On"/>: the tube's
    /// V1 | V2 pill, the effective generation (a saved "v2" plays V1 and is kept), the wardrobe doors
    /// (tube menu, companion hero card, <c>RainWardrobeHostService.Open</c>, the asset install card),
    /// the Prize Counter's Rain tabs, buys and Wear, the Help row and the EMI book page. All Rain code,
    /// clips and tests stay in the build; GameSurfaces keeps its panic registration.
    /// <para>Owner 2026-12-08: the V2 slot now holds a new avatar (<c>avatar3d_emotes</c>), not Rain. The
    /// pill and the generation still read <see cref="On"/>; what is Rain's own (her dressing room, looks
    /// and baked packs, wear and prices, her Help row and book page) reads <see cref="RainDoorsOn"/> or
    /// <see cref="IsRainFolder"/>, so it stays shut while the V2 set is not hers, even with the gate on.</para>
    /// </summary>
    public static class RainV2Gate
    {
        /// <summary>On since the 1210 preview (owner 2026-12-10, "Into 1210 for everyone"): the V2 slot holds the bought 3D
        /// companion, shipped only inside her encrypted pack (<see cref="Avatar3dPack"/>). A build without that pack has
        /// no V2 slot on the Avalonia head (the tube's PlayableV2Folder). The WPF head ships only Rain's clips, so every
        /// WPF door reads <see cref="RainDoorsOn"/> and stays shut while the slot is not Rain's.</summary>
        public const bool Enabled = true;

        /// <summary>The gate as code reads it (a property, so a false constant leaves no unreachable code).</summary>
        public static bool On => Enabled;

        /// <summary>The embedded folder of Rain's clips.</summary>
        public const string RainFolder = "rain_emotes";

        /// <summary>
        /// True while the registry's V2 rows point at <see cref="RainFolder"/>. A release fact like
        /// <see cref="Enabled"/>; a test keeps it in step with <c>Assets/avatar_emotes_registry.json</c>.
        /// </summary>
        public const bool RainHoldsV2 = false;

        /// <summary>Rain's own doors outside the tube: the gate on and Rain in the V2 slot.</summary>
        public static bool RainDoorsOn => On && RainHoldsV2;

        /// <summary>True for Rain's clip folder: the embedded name, or an absolute path ending in it (WPF IsRainFolder).</summary>
        public static bool IsRainFolder(string? folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            var trimmed = folder.TrimEnd('/', '\\');
            if (trimmed.Length == 0) return false;
            var sep = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            var name = sep >= 0 ? trimmed.Substring(sep + 1) : trimmed;
            return string.Equals(name, RainFolder, System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
