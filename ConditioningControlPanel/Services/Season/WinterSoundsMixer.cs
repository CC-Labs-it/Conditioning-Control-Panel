using System;
using System.Collections.Generic;
using NAudio.Wave;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>A decoded clip: one or two channels of float samples at <see cref="WinterSoundsMixer.Rate"/>.</summary>
    public sealed class WinterClip
    {
        public WinterClip(float[][] channels) { Channels = channels; }
        public float[][] Channels { get; }
        public int Length => Channels[0].Length;
        public double Seconds => Length / (double)WinterSoundsMixer.Rate;

        /// <summary>Interleaved samples at <paramref name="rate"/> to a clip at the mixer rate (linear resample).</summary>
        public static WinterClip FromInterleaved(float[] data, int channels, int rate)
        {
            channels = Math.Max(1, channels);
            int frames = data.Length / channels, keep = Math.Min(channels, 2);
            var src = new float[keep][];
            for (int c = 0; c < keep; c++)
            {
                src[c] = new float[frames];
                for (int i = 0; i < frames; i++) src[c][i] = data[i * channels + c];
            }
            if (rate == WinterSoundsMixer.Rate || frames < 2) return new WinterClip(src);

            int outFrames = (int)((long)frames * WinterSoundsMixer.Rate / rate);
            var dst = new float[keep][];
            double step = rate / (double)WinterSoundsMixer.Rate;
            for (int c = 0; c < keep; c++)
            {
                dst[c] = new float[outFrames];
                for (int i = 0; i < outFrames; i++)
                {
                    double p = i * step;
                    int a = (int)p;
                    // The last frame wraps to the first: beds loop, and a one-shot ends in silence anyway.
                    int b = a + 1 < frames ? a + 1 : 0;
                    float f = (float)(p - a);
                    dst[c][i] = src[c][a] * (1 - f) + src[c][b] * f;
                }
            }
            return new WinterClip(dst);
        }
    }

    /// <summary>
    /// The winter sounds' one mix: two looping beds (wind, fire) whose levels glide to a target, plus short
    /// one-shots with their own gain and pan. Every level is a SAMPLE gain (NAUDIO VOLUME TRAP: the device
    /// volume is the whole app's volume in the Windows mixer). Read runs on NAudio's playback thread; every
    /// setter is safe from the UI thread. No WPF in here, so the tests drive it directly.
    /// </summary>
    public sealed class WinterSoundsMixer : ISampleProvider
    {
        public const int Rate = 44100;

        /// <summary>Voices left ringing at once. A fast sweep over a snowy row must not pile up.</summary>
        public const int MaxVoices = 6;

        private sealed class Bed
        {
            public WinterClip? Clip;
            public int Pos;
            public double Gain;           // current, linear
            public volatile float Target; // linear
            public double GlideSeconds;
        }

        private sealed class Voice
        {
            public WinterClip Clip = null!;
            public int Pos;
            public float L, R;
        }

        private readonly object _gate = new();
        private readonly List<Voice> _voices = new();
        private readonly Bed _wind = new() { GlideSeconds = 0.6 };
        private readonly Bed _fire = new() { GlideSeconds = 1.2 };
        private double _master;
        private volatile float _masterTarget;
        private double _gust;                 // decays on the playback clock
        private volatile float _gustIn = -1;  // newest Gust cue, consumed by Read

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

        /// <summary>Wind level with no gust and the swell a full gust adds, linear (set by the service).</summary>
        public float WindBase { get; set; }
        public float WindSwell { get; set; }
        public bool WindOn { get; set; }

        public void SetBeds(WinterClip? wind, WinterClip? fire)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_wind.Clip, wind)) { _wind.Clip = wind; _wind.Pos = 0; }
                if (!ReferenceEquals(_fire.Clip, fire)) { _fire.Clip = fire; _fire.Pos = 0; }
            }
        }

        public float FireTarget { get => _fire.Target; set => _fire.Target = Math.Max(0, value); }

        /// <summary>Overall level (master volume x Gentle x mute), glides over about 60 ms.</summary>
        public float MasterTarget { get => _masterTarget; set => _masterTarget = Math.Max(0, value); }

        /// <summary>A gust of the given strength 0..1. The wind swells to it and settles over a few seconds.</summary>
        public void Gust(double strength01) => _gustIn = (float)Math.Clamp(strength01, 0, 1);

        /// <summary>Anything still audible (a bed above silence or a voice ringing).</summary>
        public bool IsSounding
        {
            get
            {
                lock (_gate)
                    return _voices.Count > 0 || _wind.Gain > 1e-5 || _fire.Gain > 1e-5
                        || (WindOn && WindBase > 0) || _fire.Target > 0;
            }
        }

        /// <summary>Play a one-shot at a linear gain and a pan from -1 (left) to 1 (right).</summary>
        public void Play(WinterClip? clip, float gain, double pan)
        {
            if (clip == null || gain <= 0) return;
            pan = Math.Clamp(pan, -1, 1);
            var a = (pan + 1) * Math.PI / 4;   // constant power
            var v = new Voice { Clip = clip, L = (float)(Math.Cos(a) * Math.Sqrt(2) * gain), R = (float)(Math.Sin(a) * Math.Sqrt(2) * gain) };
            lock (_gate)
            {
                if (_voices.Count >= MaxVoices) _voices.RemoveAt(0);
                _voices.Add(v);
            }
        }

        /// <summary>Panic: every voice gone and every level at zero on the next buffer, no fade.</summary>
        public void Silence()
        {
            lock (_gate)
            {
                _voices.Clear();
                _wind.Target = 0; _wind.Gain = 0;
                _fire.Target = 0; _fire.Gain = 0;
                _masterTarget = 0; _master = 0;
                _gust = 0; _gustIn = -1;
                WindOn = false;
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            int frames = count / 2;
            if (frames == 0) return count;
            double dt = frames / (double)Rate;

            lock (_gate)
            {
                var g = _gustIn;
                if (g >= 0) { _gust = Math.Max(_gust, g); _gustIn = -1; }
                _gust *= Math.Exp(-dt / 2.0);
                _wind.Target = WindOn ? (float)(WindBase + WindSwell * _gust) : 0f;

                double m0 = _master, m1 = Glide(_master, _masterTarget, dt, 0.06);
                _master = m1;

                MixBed(_wind, buffer, offset, frames, dt, m0, m1);
                MixBed(_fire, buffer, offset, frames, dt, m0, m1);

                for (int k = _voices.Count - 1; k >= 0; k--)
                {
                    var v = _voices[k];
                    var ch = v.Clip.Channels;
                    int n = Math.Min(frames, v.Clip.Length - v.Pos);
                    for (int i = 0; i < n; i++)
                    {
                        float m = (float)(m0 + (m1 - m0) * i / frames);
                        float l = ch[0][v.Pos + i], r = ch.Length > 1 ? ch[1][v.Pos + i] : l;
                        buffer[offset + 2 * i] += l * v.L * m;
                        buffer[offset + 2 * i + 1] += r * v.R * m;
                    }
                    v.Pos += n;
                    if (v.Pos >= v.Clip.Length) _voices.RemoveAt(k);
                }
            }

            for (int i = offset; i < offset + count; i++)
                buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
            return count;
        }

        private static double Glide(double from, double to, double dt, double seconds)
            => to + (from - to) * Math.Exp(-dt / Math.Max(1e-3, seconds));

        private static void MixBed(Bed b, float[] buffer, int offset, int frames, double dt, double m0, double m1)
        {
            double g0 = b.Gain, g1 = Glide(b.Gain, b.Target, dt, b.GlideSeconds);
            if (b.Target <= 0 && g1 < 1e-5) g1 = 0;
            b.Gain = g1;
            var clip = b.Clip;
            if (clip == null || (g0 <= 0 && g1 <= 0)) return;
            var ch = clip.Channels;
            int len = clip.Length, pos = b.Pos;
            for (int i = 0; i < frames; i++)
            {
                float g = (float)((g0 + (g1 - g0) * i / frames) * (m0 + (m1 - m0) * i / frames));
                float l = ch[0][pos], r = ch.Length > 1 ? ch[1][pos] : l;
                buffer[offset + 2 * i] += l * g;
                buffer[offset + 2 * i + 1] += r * g;
                if (++pos >= len) pos = 0;
            }
            b.Pos = pos;
        }
    }
}
