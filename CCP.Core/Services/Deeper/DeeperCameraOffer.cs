namespace ConditioningControlPanel.Services.Deeper
{
    /// <summary>What the Deeper player knows when a video or clip starts, for <see cref="DeeperCameraOffer"/>.</summary>
    /// <param name="NeedsWebcam">The loaded enhancement has gaze, blink, attention or mouth rules.</param>
    /// <param name="CameraOn">The tracker is running or starting.</param>
    /// <param name="ConsentCurrent">The webcam consent is granted at the current version.</param>
    /// <param name="CameraHeldOff">The user stopped the camera by hand (Settings, the hotkey, the Blink Trainer).</param>
    /// <param name="ChromeHidden">The player's controls are out of sight: its own fullscreen window, a Lockdown,
    /// or a Takeover web video holding the screen.</param>
    public readonly record struct DeeperCameraOfferContext(
        bool NeedsWebcam, bool CameraOn, bool ConsentCurrent, bool CameraHeldOff, bool ChromeHidden);

    /// <summary>
    /// The Deeper player's camera banner memory (preview bugs 12 and 27). The first start of a loaded
    /// enhancement offers the banner once, as WPF does (EnhancementPlayerWindow.MaybePromptForWebcamBeforePlay,
    /// remembered per loaded enhancement), and that rule is unchanged. What is new: when the camera stops after
    /// that offer for any reason the player did not choose itself (the panic key, a camera error, the hotkey),
    /// the next start of a video or clip may offer the banner once more, so a reactive enhancement after a panic
    /// no longer plays with a dead camera and no word. The second offer only shows the banner: the camera starts
    /// only on the user's click, and nothing here starts it. It is held back while the player's controls are
    /// hidden, and never shown without current consent or while the user holds the camera off.
    /// </summary>
    public sealed class DeeperCameraOffer
    {
        private object? _enhancement;
        private bool _asked, _cameraLost;

        /// <summary>A different enhancement became the loaded one: the first-offer rule starts over.</summary>
        public void Loaded(object? enhancement)
        {
            if (ReferenceEquals(enhancement, _enhancement)) return;
            _enhancement = enhancement;
            _asked = false;
            _cameraLost = false;
        }

        /// <summary>The camera went from on to off. <paramref name="byThisPlayer"/>: the player's own eye tracking
        /// button stopped it, which is the user's choice and earns no new offer.</summary>
        public void CameraStopped(bool byThisPlayer)
        {
            if (_asked && !byThisPlayer) _cameraLost = true;
        }

        /// <summary>True while a second offer is owed (tests and logs).</summary>
        public bool ReofferPending => _cameraLost;

        /// <summary>A video or clip starts. True means: show the banner now. At most one true per start.</summary>
        public bool ShouldOffer(DeeperCameraOfferContext c)
        {
            if (!c.NeedsWebcam) return false;
            if (!_asked)
            {
                // WPF rule, unchanged: the first start asks once, and a running camera counts as asked.
                _asked = true;
                return !c.CameraOn;
            }
            if (!_cameraLost) return false;
            if (c.CameraOn) { _cameraLost = false; return false; }
            // Kept for a later start: a hidden player, a Lockdown or a Takeover, no consent, a camera held off.
            if (c.ChromeHidden || !c.ConsentCurrent || c.CameraHeldOff) return false;
            _cameraLost = false;
            return true;
        }
    }
}
