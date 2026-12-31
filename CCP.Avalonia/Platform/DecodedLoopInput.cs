using System;
using System.IO;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using NAudio.Wave;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF LayeredAudioService.LoopingSampleProvider (LayeredAudioService.cs:252-274): the decoded track rewinds at its end
/// and keeps filling the same buffer, so one player plays pass after pass with no gap and no overlap, fed to LibVLC as
/// raw float samples. The decoders are the ones WPF's AudioFileReader picks: WAV and MP3 everywhere, Media Foundation
/// for the other formats on Windows. Null from <see cref="TryOpen"/> means no in-process decoder: the caller keeps
/// LibVLC's own decoder and its overlapping passes (on Linux for OGG, FLAC, M4A, AAC and WMA).
/// </summary>
internal sealed class DecodedLoopInput : MediaInput
{
    private readonly Func<ISampleProvider> _rewind;   // rewinds the source, returns the provider to read next
    private readonly IDisposable _owner;
    private ISampleProvider _samples;
    private float[] _buffer = [];

    internal int SampleRate { get; }
    internal int Channels { get; }

    private DecodedLoopInput(Func<ISampleProvider> rewind, IDisposable owner)
    {
        _rewind = rewind;
        _owner = owner;
        _samples = rewind();   // throws now for a format the decoder cannot read
        SampleRate = _samples.WaveFormat.SampleRate;
        Channels = _samples.WaveFormat.Channels;
    }

    /// <summary>Test seam: false = no Media Foundation (as on Linux).</summary>
    internal static Func<bool> MediaFoundationAvailable = OperatingSystem.IsWindows;

    internal static DecodedLoopInput? TryOpen(string path)
    {
        IDisposable? owner = null;
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".wav")
            {
                var wave = new WaveFileReader(path);
                owner = wave;
                // A fresh converter per pass, as QuizDroneInput: a converter may hold part of a frame.
                return new DecodedLoopInput(() => { wave.Position = 0; return wave.ToSampleProvider(); }, wave);
            }
            if (ext == ".mp3")
            {
                var mp3 = new NLayer.MpegFile(path);
                owner = mp3;
                var samples = new MpegSamples(mp3);
                return new DecodedLoopInput(() => { mp3.Position = 0; return samples; }, mp3);
            }
            if (MediaFoundationAvailable() && OperatingSystem.IsWindows()) return OpenMediaFoundation(path);
        }
        catch (Exception ex)
        {
            owner?.Dispose();
            Serilog.Log.Debug("LayeredAudio: no in-process decoder for {Path}: {Error}", path, ex.Message);
        }
        return null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DecodedLoopInput? OpenMediaFoundation(string path)
    {
        var reader = new MediaFoundationReader(path);
        try
        {
            var samples = reader.ToSampleProvider();
            return new DecodedLoopInput(() => { reader.Position = 0; return samples; }, reader);
        }
        catch (Exception ex)
        {
            reader.Dispose();
            Serilog.Log.Debug("LayeredAudio: Media Foundation cannot read {Path}: {Error}", path, ex.Message);
            return null;
        }
    }

    public override bool Open(out ulong size)
    {
        size = ulong.MaxValue;   // endless: the stream never ends on its own
        _samples = _rewind();
        return true;
    }

    public override int Read(IntPtr buffer, uint length)
    {
        try
        {
            var count = (int)Math.Min(length / sizeof(float), TailedClipInput.MaxSamplesPerRead);
            count -= count % Channels;   // whole interleaved frames only
            if (_buffer.Length < count) _buffer = new float[count];
            int total = 0;
            bool rewound = false;
            while (total < count)
            {
                var read = _samples.Read(_buffer, total, count - total);
                if (read == 0)
                {
                    if (rewound) break;   // an empty source: WPF's loop stops filling too (LayeredAudioService.cs:266)
                    _samples = _rewind();
                    rewound = true;
                }
                else { total += read; rewound = false; }
            }
            Marshal.Copy(_buffer, 0, buffer, total);
            return total * sizeof(float);
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "LayeredAudio: decode failed"); return -1; }
    }

    public override bool Seek(ulong offset) => false;
    public override void Close() { }
    protected override void Dispose(bool disposing) { if (disposing) { _owner.Dispose(); _buffer = []; } base.Dispose(disposing); }

    /// <summary>The raw-audio demux options that tell LibVLC what <see cref="Read"/> hands it.</summary>
    internal string[] MediaOptions() => [LibVlcAudio.NoVideo, ":demux=rawaud", ":rawaud-fourcc=f32l",
        $":rawaud-samplerate={SampleRate}", $":rawaud-channels={Channels}"];

    private sealed class MpegSamples(NLayer.MpegFile file) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(file.SampleRate, file.Channels);
        public int Read(float[] buffer, int offset, int count) => file.ReadSamples(buffer, offset, count);
    }
}
