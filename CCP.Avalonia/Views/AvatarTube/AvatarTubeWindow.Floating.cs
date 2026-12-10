using System;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Helpers;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        private BeatLoop? _floatLoop;
        private readonly TranslateTransform _avatarFloat = new();
        internal Action<double>? FloatingFrame { get; private set; }

        // WPF Windowing.cs:733-755,804-808: legacy avatar bob. Keep this on the image,
        // separate from AvatarBounceHost so a reply's double bounce cannot replace it.
        // Portrait breathing, wobble, the speaking shimmer and mist ride the same frame (Portrait.cs
        // PortraitMotion), as WPF's one float timer drives all of them. WPF bobs on every renderer and
        // every motion level, so this does too; only a Rain clip (which carries its own motion) pauses it.
        private void StartFloatingAnimation()
        {
            StopFloatingAnimation();
            _floatWanted = true;
            if (_floatPausedForRain) return;
            BeatLoop? loop = null;
            FloatingFrame = seconds =>
            {
                if (_floatLoop != loop) return;
                // WPF Windowing.cs:740-751: +0.05 radians per 16 ms. Sample the same
                // nominal speed on the existing shared 30 Hz beat, without a private timer.
                _avatarFloat.Y = Math.Sin(seconds * (0.05 / 0.016)) * 4;
                if (IsPortraitMode) PortraitMotion(seconds);
            };
            _floatLoop = loop = new BeatLoop(this, FloatingFrame);
            loop.Start();
        }

        private void StopFloatingAnimation()
        {
            _floatWanted = false;
            _floatLoop?.Stop();
            _floatLoop = null;
            FloatingFrame = null;
            _avatarFloat.Y = 0;
            ResetPortraitMotion(); // WPF Windowing.cs:809-817
        }

        /// <summary>The bob was asked for (shown and attached), whether or not it is moving right now.</summary>
        private bool _floatWanted;
        private bool _floatPausedForRain;

        /// <summary>True while the idle bob is actually moving (tests).</summary>
        internal bool IsFloating => _floatLoop != null;

        internal void PauseFloatingForRain()
        {
            _floatPausedForRain = true;
            if (_floatLoop == null) return;
            _floatLoop.Stop();
            _floatLoop = null;
            FloatingFrame = null;
            _avatarFloat.Y = 0;
        }

        internal void ResumeFloatingAfterRain()
        {
            if (!_floatPausedForRain) return;
            _floatPausedForRain = false;
            if (_floatWanted && _floatLoop == null) StartFloatingAnimation();
        }
    }
}
