using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace KaraokeMixer.Audio;

/// <summary>Pitch only; source frame count and playback clock remain unchanged.</summary>
public sealed class PitchSource(ISampleProvider source, Func<int> key, bool useRust = false) : ISampleProvider, IAudioTimeline
{
    private SmbPitchShiftingSampleProvider? shifter;
    private RustPitch? native = useRust && source.WaveFormat.Channels == 2 &&
        source.WaveFormat.SampleRate == AudioFormat.Rate && RustPitch.Available ? new RustPitch() : null;
    public bool UsesRust => Volatile.Read(ref native) != null;
    public static bool RustAvailable => RustPitch.Available;
    public double ProcessingLatency => UsesRust ? 2048d / AudioFormat.Rate : LatencySeconds;
    private int lastKey;
    private int sourceTimelineVersion;
    public WaveFormat WaveFormat => source.WaveFormat;
    public int TimelineVersion => (source as IAudioTimeline)?.TimelineVersion ?? 0;
    public const double LatencySeconds = (2048d - 512) / AudioFormat.Rate;
    public void Reset()
    {
        if (lastKey != 0) native?.Reset();
        shifter = null;
        lastKey = 0;
    }
    public int Read(float[] buffer, int offset, int count)
    {
        int version = TimelineVersion;
        if (version != sourceTimelineVersion) { Reset(); sourceTimelineVersion = version; }
        int semitones = Math.Clamp(key(), -12, 12);
        if (semitones == 0) { Reset(); return source.Read(buffer, offset, count); }
        if (native != null)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if ((uint)offset > buffer.Length || (uint)count > buffer.Length - offset || (count & 1) != 0)
                throw new ArgumentOutOfRangeException(nameof(count));
            int read = source.Read(buffer, offset, count);
            lastKey = semitones;
            if (!native.Process(buffer, offset, read, semitones))
            {
                // Never read the same block twice. Silence a failed block, then use managed DSP.
                Array.Clear(buffer, offset, read);
                native = null;
            }
            return read;
        }
        if (shifter == null || lastKey != semitones)
        {
            shifter = new SmbPitchShiftingSampleProvider(source, 2048, 4, (float)Math.Pow(2, semitones / 12d));
            lastKey = semitones;
        }
        return shifter.Read(buffer, offset, count);
    }
}
