using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace KaraokeMixer.Audio;

public static class AudioFormat
{
    public const int Rate = 48000;
    public static WaveFormat Stereo => WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    public static ISampleProvider Normalize(ISampleProvider source)
    {
        if (source.WaveFormat.Channels != 2) source = new StereoAdapter(source);
        if (source.WaveFormat.SampleRate != Rate) source = new WdlResamplingSampleProvider(source, Rate);
        return source;
    }

    private sealed class StereoAdapter(ISampleProvider source) : ISampleProvider
    {
        private float[] scratch = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            int channels = source.WaveFormat.Channels;
            int needed = count / 2 * channels;
            if (scratch.Length < needed) scratch = new float[needed];
            int frames = source.Read(scratch, 0, needed) / channels;
            for (int i = 0; i < frames; i++)
            {
                buffer[offset + i * 2] = scratch[i * channels];
                buffer[offset + i * 2 + 1] = scratch[i * channels + (channels == 1 ? 0 : 1)];
            }
            return frames * 2;
        }
    }
}

/// <summary>Bounds live latency when capture and render device clocks drift.</summary>
public sealed class LiveInput : ISampleProvider, IAudioTimeline
{
    private readonly object gate = new();
    private readonly BufferedWaveProvider buffer;
    private readonly byte[] discard;
    private readonly int recoveryBytes;
    private readonly ISampleProvider normalized;
    public WaveFormat WaveFormat => AudioFormat.Stereo;
    private int droppedBlocks, underflowBlocks;
    private int timelineVersion;
    public int TimelineVersion => Volatile.Read(ref timelineVersion);
    public int DroppedBlocks => Volatile.Read(ref droppedBlocks);
    public int UnderflowBlocks => Volatile.Read(ref underflowBlocks);

    public LiveInput(WaveFormat format)
    {
        buffer = new BufferedWaveProvider(format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(300),
            ReadFully = true
        };
        recoveryBytes = format.SampleRate * 60 / 1000 * format.BlockAlign;
        discard = new byte[Math.Max(format.BlockAlign, recoveryBytes)];
        normalized = AudioFormat.Normalize(new ObservedInput(this).ToSampleProvider());
    }

    public void Add(byte[] data, int count)
    {
        lock (gate)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (count > data.Length) throw new ArgumentOutOfRangeException(nameof(count));
            int align = buffer.WaveFormat.BlockAlign;
            count -= count % align;
            if (count == 0) return;
            if (count > buffer.BufferLength - buffer.BufferedBytes)
            {
                // Keep a short tail for small packets, without retaining a full 300 ms backlog.
                int drop = buffer.BufferedBytes - Math.Max(0, recoveryBytes - count);
                while (drop > 0)
                {
                    int chunk = Math.Min(drop, discard.Length);
                    buffer.Read(discard, 0, chunk);
                    drop -= chunk;
                }
                Interlocked.Increment(ref timelineVersion);
                Interlocked.Increment(ref droppedBlocks);
            }
            // A single unexpected large packet keeps its most recent aligned frames.
            int length = Math.Min(count, buffer.BufferLength);
            length -= length % buffer.WaveFormat.BlockAlign;
            buffer.AddSamples(data, count - length, length);
        }
    }

    public int Read(float[] data, int offset, int count)
    {
        lock (gate) return normalized.Read(data, offset, count);
    }
    // Observe the existing native-format reads before their zero fill. This does
    // not change buffering, resampling, sample values, or timing policy.
    private sealed class ObservedInput(LiveInput owner) : IWaveProvider
    {
        public WaveFormat WaveFormat => owner.buffer.WaveFormat;
        public int Read(byte[] data,int offset,int count)
        {
            if(count>0 && owner.buffer.BufferedBytes<count)Interlocked.Increment(ref owner.underflowBlocks);
            return owner.buffer.Read(data,offset,count);
        }
    }
}

public sealed class SongSource : ISampleProvider, IDisposable, IAudioTimeline
{
    private readonly object gate = new();
    private readonly AudioFileReader reader;
    private PitchSource source;
    private readonly bool useRust;
    public double PitchLatency => source.ProcessingLatency;
    public bool UsesRustPitch => Volatile.Read(ref source).UsesRust;
    private readonly Func<int> key;
    private bool playing;
    private long roomFrames;
    private TimeSpan roomAnchor;
    private int timelineVersion;
    public int TimelineVersion => Volatile.Read(ref timelineVersion);
    public WaveFormat WaveFormat => AudioFormat.Stereo;
    public TimeSpan Duration => reader.TotalTime;
    public TimeSpan Position { get { lock (gate) return reader.CurrentTime; } }
    public bool IsPlaying { get { lock (gate) return playing; } }
    // Reader position can be ahead because the decoder and resampler buffer samples.
    public TimeSpan RoomPosition { get { lock (gate) return roomAnchor + TimeSpan.FromSeconds((double)roomFrames / AudioFormat.Rate); } }

    public SongSource(string path, Func<int>? key = null, bool useRust = false)
    {
        this.useRust = useRust;
        this.key = key ?? (() => 0);
        try { reader = new AudioFileReader(path); }
        catch (Exception error) { throw new NotSupportedException("無法解碼此媒體的音訊。請確認檔案未損壞，並使用 Windows 支援的編碼（例如 MP3、WAV、M4A 或 AAC 音訊的 MP4）。",error); }
        try { source = CreateSource(); } catch { reader.Dispose();throw; }
    }

    public void Play() { lock (gate) { if (reader.Position >= reader.Length) SeekCore(TimeSpan.Zero); if (!playing) Interlocked.Increment(ref timelineVersion); playing = true; } }
    public void Pause() { lock (gate) { Interlocked.Increment(ref timelineVersion); playing = false; } }
    public void Seek(TimeSpan position) { lock (gate) SeekCore(position); }
    public void SetRoomPlayback(TimeSpan position, bool play)
    {
        lock (gate)
        {
            SeekCore(position);
            playing = play && reader.Position < reader.Length;
        }
    }
    private void SeekCore(TimeSpan position)
    {
        reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(position.TotalSeconds, 0, Duration.TotalSeconds));
        roomAnchor = position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
        roomFrames = 0;
        source = CreateSource();
        Interlocked.Increment(ref timelineVersion);
    }
    private PitchSource CreateSource() => new(AudioFormat.Normalize(reader), key, useRust);
    public int Read(float[] buffer, int offset, int count)
    {
        lock (gate)
        {
            int read = playing ? source.Read(buffer, offset, count) : 0;
            roomFrames += read / WaveFormat.Channels;
            if (playing && read == 0) playing = false;
            Array.Clear(buffer, offset + read, count - read);
            return count;
        }
    }
    public void Dispose() { lock (gate) reader.Dispose(); }
}
