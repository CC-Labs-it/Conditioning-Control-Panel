using System;
using System.IO;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using NAudio.Wave;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// A one-shot clip decoded in process (mp3 by NLayer, wav by NAudio, the decoders of <see cref="DecodedLoopInput"/>) and
/// handed to LibVLC as raw float samples, followed by <see cref="TailMs"/> of silence.
/// <para>Why (preview 1215, a whisper kept only its first word): on Windows the one-shots play through LibVLC 3's
/// DirectSound output, whose drain at the end of a file only waits when its play cursor has moved since its last read
/// ("loosy drain emulation", directsound.c OutputFlush), which right after the last block it usually has not. The
/// input then ends and LibVLC's decoder teardown flushes everything the output still holds: the last ~1.1 s of a file
/// read from disk, most of a short one. Fed this way, what is still queued at that flush is the silent tail.</para>
/// Null from <see cref="TryOpen(string)"/> means no in-process decoder (other formats, an unreadable or very long
/// file): the caller keeps LibVLC's own decoder.
/// </summary>
internal sealed class TailedClipInput : MediaInput
{
    /// <summary>LibVLC's raw-audio demux runs about 420-440 ms ahead of what is heard and tears the output down about
    /// 340 ms before the last queued sample (measured on 3.0.24); 750 ms keeps the clip itself clear of that flush.</summary>
    internal const int TailMs = 750;

    /// <summary>Past this size the clip keeps LibVLC's decoder: the length scan runs on the caller's thread.</summary>
    internal const long MaxSourceBytes = 8L * 1024 * 1024;

    /// <summary>Most samples decoded per read. LibVLC's prefetch asks for 16 MB at a time when the size is unknown, and
    /// a buffer that big was kept for every finished clip (LibVLCSharp keeps a disposed player reachable, and its
    /// EndReached handler reaches this input): 20 GB in 35 minutes with the engine on (soak of 7.4.9, 2026-12-16).</summary>
    internal const int MaxSamplesPerRead = 16 * 1024;

    private ISampleProvider? _samples;   // dropped with the buffer on dispose, for the same reason
    private IDisposable? _owner;
    private long _tailLeft;   // silent samples still owed after the clip
    private float[] _buffer = [];

    internal int SampleRate { get; }
    internal int Channels { get; }

    /// <summary>The clip's own length, without the tail: what the caller is told the clip lasts.</summary>
    internal TimeSpan ClipLength { get; }

    private TailedClipInput(ISampleProvider samples, IDisposable owner, TimeSpan clipLength)
    {
        _samples = samples;
        _owner = owner;
        SampleRate = samples.WaveFormat.SampleRate;
        Channels = Math.Max(1, samples.WaveFormat.Channels);
        ClipLength = clipLength;
        _tailLeft = (long)TailMs * SampleRate / 1000 * Channels;
    }

    internal static TailedClipInput? TryOpen(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxSourceBytes) return null;
            return TryOpen(Path.GetExtension(path), File.OpenRead(path), path);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug("[Audio] no in-process decoder for {Path}: {Error}", path, ex.Message);
            return null;
        }
    }

    /// <summary>A clip held in memory (a pack file decrypted into memory); <paramref name="name"/> gives its type.</summary>
    internal static TailedClipInput? TryOpen(byte[] data, string name) =>
        data.Length > MaxSourceBytes ? null : TryOpen(Path.GetExtension(name), new MemoryStream(data, writable: false), name);

    private static TailedClipInput? TryOpen(string extension, Stream source, string name)
    {
        IDisposable? decoder = null;
        try
        {
            switch (extension.ToLowerInvariant())
            {
                case ".mp3":
                {
                    var mp3 = new NLayer.MpegFile(source);
                    decoder = mp3;
                    var length = mp3.Duration;   // a header scan; rewind before decoding
                    mp3.Position = 0;
                    return new TailedClipInput(new MpegSamples(mp3), new Owner(mp3, source), length);
                }
                case ".wav":
                {
                    var wav = new WaveFileReader(source);
                    decoder = wav;
                    return new TailedClipInput(wav.ToSampleProvider(), new Owner(wav, source), wav.TotalTime);
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug("[Audio] no in-process decoder for {Path}: {Error}", name, ex.Message);
        }
        decoder?.Dispose();
        source.Dispose();
        return null;
    }

    /// <summary>The raw-audio demux options that tell LibVLC what <see cref="Read"/> hands it.</summary>
    internal string[] MediaOptions() => [LibVlcAudio.NoVideo, ":demux=rawaud", ":rawaud-fourcc=f32l",
        $":rawaud-samplerate={SampleRate}", $":rawaud-channels={Channels}"];

    public override bool Open(out ulong size)
    {
        size = ulong.MaxValue;   // unknown: the stream ends when Read returns 0
        return true;
    }

    public override int Read(IntPtr buffer, uint length)
    {
        try
        {
            if (_samples is not { } samples) return -1;
            var count = (int)Math.Min(length / sizeof(float), MaxSamplesPerRead);
            count -= count % Channels;   // whole interleaved frames only
            if (_buffer.Length < count) _buffer = new float[count];
            var total = 0;
            while (total < count)
            {
                var read = samples.Read(_buffer, total, count - total);
                if (read <= 0) break;
                total += read;
            }
            if (total < count && _tailLeft > 0)
            {
                var silent = (int)Math.Min(count - total, _tailLeft);
                Array.Clear(_buffer, total, silent);
                total += silent;
                _tailLeft -= silent;
            }
            Marshal.Copy(_buffer, 0, buffer, total);
            return total * sizeof(float);
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[Audio] one-shot decode failed"); return -1; }
    }

    public override bool Seek(ulong offset) => false;
    public override void Close() { }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _owner?.Dispose(); _owner = null; _samples = null; _buffer = []; }
        base.Dispose(disposing);
    }

    private sealed class Owner(IDisposable decoder, Stream source) : IDisposable
    {
        public void Dispose() { decoder.Dispose(); source.Dispose(); }
    }

    private sealed class MpegSamples(NLayer.MpegFile file) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(file.SampleRate, file.Channels);
        public int Read(float[] buffer, int offset, int count) => file.ReadSamples(buffer, offset, count);
    }
}
