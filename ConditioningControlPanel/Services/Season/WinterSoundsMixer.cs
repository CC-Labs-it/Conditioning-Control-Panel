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
                    int b = Math.Min(a + 1, frames - 1);
                    float f = (float)(p - a);
                    dst[c][i] = src[c][a] * (1 - f) + src[c][b] * f;
                }
            }
            return new WinterClip(dst);
        }
    }

    /// <summary>
    /// The winter sounds' one mix: short one-shots, each with its own gain, pan, playback rate (a pitch
    /// shift by resampling) and group. No beds and no loops (handoff-1201/WINTER-SFX-DESIGN.md section 6).
    /// Every level is a SAMPLE gain (NAUDIO VOLUME TRAP: the device volume is the whole app's volume in the
    /// Windows mixer). <see cref="Muted"/> is read at the top of every buffer and clears every voice, so a
    /// mute silences what is already playing on the next buffer, with no fade. Read runs on NAudio's
    /// playback thread; every setter is safe from the UI thread. No WPF in here, so tests drive it directly.
    /// </summary>
    public sealed class WinterSoundsMixer : ISampleProvider
    {
        public const int Rate = 44100;

        /// <summary>All voices at once, every group together.</summary>
        public const int MaxVoices = 8;

        private sealed class Voice
        {
            public WinterClip Clip = null!;
            public double Pos;
            public double Step = 1;
            public float L, R;
            public int Group;
        }

        private readonly object _gate = new();
        private readonly List<Voice> _voices = new();
        private double _master;
        private volatile float _masterTarget;
        private volatile bool _muted;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

        /// <summary>Overall level (Gentle, the season gate), glides over about 30 ms.</summary>
        public float MasterTarget { get => _masterTarget; set => _masterTarget = Math.Max(0, value); }

        /// <summary>The one winter mute. True = the next buffer is silent and every voice is dropped.</summary>
        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                if (value) lock (_gate) { _voices.Clear(); _master = 0; }
            }
        }

        /// <summary>Anything still ringing.</summary>
        public bool IsSounding { get { lock (_gate) return _voices.Count > 0; } }

        /// <summary>Voices of one group still ringing.</summary>
        public int Voices(int group)
        {
            lock (_gate)
            {
                int n = 0;
                foreach (var v in _voices) if (v.Group == group) n++;
                return n;
            }
        }

        /// <summary>Play a one-shot at a linear gain, a pan from -1 (left) to 1 (right) and a playback rate
        /// (1 = as recorded; 2^(st/12) shifts the pitch by st semitones). A group at its cap drops its
        /// oldest voice. Muted: nothing starts.</summary>
        public void Play(WinterClip? clip, float gain, double pan, double rate = 1, int group = 0, int groupCap = MaxVoices)
        {
            if (clip == null || gain <= 0 || _muted) return;
            pan = Math.Clamp(pan, -1, 1);
            var a = (pan + 1) * Math.PI / 4;   // constant power
            var v = new Voice
            {
                Clip = clip,
                Step = Math.Clamp(rate, 0.25, 4),
                Group = group,
                L = (float)(Math.Cos(a) * Math.Sqrt(2) * gain),
                R = (float)(Math.Sin(a) * Math.Sqrt(2) * gain),
            };
            lock (_gate)
            {
                int inGroup = 0, oldest = -1;
                for (int i = 0; i < _voices.Count; i++)
                    if (_voices[i].Group == group) { if (oldest < 0) oldest = i; inGroup++; }
                if (inGroup >= Math.Max(1, groupCap) && oldest >= 0) _voices.RemoveAt(oldest);
                if (_voices.Count >= MaxVoices) _voices.RemoveAt(0);
                _voices.Add(v);
            }
        }

        /// <summary>Panic: every voice gone and the level at zero on the next buffer, no fade.</summary>
        public void Silence()
        {
            lock (_gate)
            {
                _voices.Clear();
                _masterTarget = 0; _master = 0;
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            int frames = count / 2;
            if (frames == 0) return count;
            if (_muted)
            {
                lock (_gate) { _voices.Clear(); _master = 0; }
                return count;
            }
            double dt = frames / (double)Rate;

            lock (_gate)
            {
                double m0 = _master, m1 = Glide(_master, _masterTarget, dt, 0.03);
                if (_masterTarget <= 0 && m1 < 1e-5) m1 = 0;
                _master = m1;

                for (int k = _voices.Count - 1; k >= 0; k--)
                {
                    var v = _voices[k];
                    var ch = v.Clip.Channels;
                    int len = v.Clip.Length;
                    for (int i = 0; i < frames; i++)
                    {
                        int a = (int)v.Pos;
                        if (a >= len) break;
                        int b = a + 1 < len ? a + 1 : a;
                        float f = (float)(v.Pos - a);
                        float m = (float)(m0 + (m1 - m0) * i / frames);
                        float l = ch[0][a] * (1 - f) + ch[0][b] * f;
                        float r = ch.Length > 1 ? ch[1][a] * (1 - f) + ch[1][b] * f : l;
                        buffer[offset + 2 * i] += l * v.L * m;
                        buffer[offset + 2 * i + 1] += r * v.R * m;
                        v.Pos += v.Step;
                    }
                    if (v.Pos >= len) _voices.RemoveAt(k);
                }
            }

            for (int i = offset; i < offset + count; i++)
                buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
            return count;
        }

        private static double Glide(double from, double to, double dt, double seconds)
            => to + (from - to) * Math.Exp(-dt / Math.Max(1e-3, seconds));
    }
}
