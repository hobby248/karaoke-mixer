using NAudio.Wave;

namespace KaraokeMixer.Audio;

/// <summary>
/// Preserves the browser PCM clock while absorbing bounded packet-delivery jitter.
/// A reserve delays playback; it cannot replace missing packets or correct clock drift.
/// </summary>
public sealed class BrowserPcmBuffer : ISampleProvider, IAudioTimeline
{
    public const int PacketFrames = 2048;
    public const int StartThresholdFrames = PacketFrames * 4;
    public const int CapacityFrames = PacketFrames * 12;
    private const int Channels = 2;
    private const int FadeFrames = 64;
    private readonly object gate = new();
    private readonly float[] ring = new float[CapacityFrames * Channels];
    private int head, buffered, underruns, overruns, transitionFrames;
    private int timelineVersion;
    public int TimelineVersion => Volatile.Read(ref timelineVersion);
    private bool primed;
    private float lastLeft, lastRight, transitionLeft, transitionRight;

    public WaveFormat WaveFormat => AudioFormat.Stereo;
    public int BufferedFrames { get { lock (gate) return buffered / Channels; } }
    public int Underruns { get { lock (gate) return underruns; } }
    public int Overruns { get { lock (gate) return overruns; } }

    // One missing packet preserves the playback clock. Longer gaps start a new timeline.
    public void AddPacket(byte[] data, long missingFrames)
    {
        if (data.Length != PacketFrames * Channels * sizeof(float)) throw new ArgumentException(nameof(data));
        if (missingFrames == 0) { Add(data, data.Length); return; }
        lock (gate)
        {
            const int packet = PacketFrames * Channels;
            if (missingFrames != PacketFrames || !primed || buffered < FadeFrames * Channels ||
                buffered + 2 * packet > ring.Length)
            {
                Reset();
                Add(data, data.Length);
                return;
            }

            int tail = (head + buffered) % ring.Length;
            int first = Math.Min(packet, ring.Length - tail);
            Array.Clear(ring, tail, first);
            Array.Clear(ring, 0, packet - first);
            buffered += packet;
            Add(data, data.Length);
            for (int i = 0; i < FadeFrames; i++)
            {
                float gain = (float)i / FadeFrames;
                int before = (tail + ring.Length - (i + 1) * Channels) % ring.Length;
                int after = (tail + packet + i * Channels) % ring.Length;
                ring[before] *= gain;
                ring[before + 1] *= gain;
                ring[after] *= gain;
                ring[after + 1] *= gain;
            }
        }
    }

    public void Add(byte[] data, int count)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count > data.Length) throw new ArgumentOutOfRangeException(nameof(count));
        // Ignore an incomplete stereo frame rather than swapping channels on the next packet.
        int incoming = count / (sizeof(float) * Channels) * Channels;
        if (incoming == 0) return;
        int sourceOffset = 0;
        lock (gate)
        {
            if (incoming > ring.Length)
            {
                sourceOffset = (incoming - StartThresholdFrames * Channels) * sizeof(float);
                incoming = StartThresholdFrames * Channels;
                head = 0;
                buffered = 0;
                RegisterOverrun();
            }
            else if (buffered + incoming > ring.Length)
            {
                int keep = Math.Max(0, StartThresholdFrames * Channels - incoming);
                int discard = buffered - keep;
                head = (head + discard) % ring.Length;
                buffered = keep;
                RegisterOverrun();
            }
            int tail = (head + buffered) % ring.Length;
            int first = Math.Min(incoming, ring.Length - tail);
            Buffer.BlockCopy(data, sourceOffset, ring, tail * sizeof(float), first * sizeof(float));
            if (first < incoming)
                Buffer.BlockCopy(data, sourceOffset + first * sizeof(float), ring, 0, (incoming - first) * sizeof(float));
            for (int i = 0; i < incoming; i++)
            {
                int position = (tail + i) % ring.Length;
                float value = ring[position];
                ring[position] = float.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
            }
            buffered += incoming;
        }
    }

    private void RegisterOverrun()
    {
        overruns++;
        Interlocked.Increment(ref timelineVersion);
        if (!primed) return;
        transitionLeft = lastLeft;
        transitionRight = lastRight;
        transitionFrames = FadeFrames;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (offset > buffer.Length || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        if (count % Channels != 0) throw new ArgumentException("Stereo reads require complete frames.", nameof(count));
        if (count == 0) return 0;
        lock (gate)
        {
            Array.Clear(buffer, offset, count);
            if (!primed)
            {
                if (buffered < StartThresholdFrames * Channels) return count;
                primed = true;
            }
            int available = Math.Min(count, buffered);
            for (int i = 0; i < available; i += Channels)
            {
                float left = ring[head], right = ring[head + 1];
                head = (head + Channels) % ring.Length;
                if (transitionFrames > 0)
                {
                    float fraction = (FadeFrames - transitionFrames + 1f) / FadeFrames;
                    left = transitionLeft * (1 - fraction) + left * fraction;
                    right = transitionRight * (1 - fraction) + right * fraction;
                    transitionFrames--;
                }
                buffer[offset + i] = lastLeft = left;
                buffer[offset + i + 1] = lastRight = right;
            }
            buffered -= available;
            if (available < count)
            {
                int frames = Math.Min(FadeFrames, (count - available) / Channels);
                for (int frame = 0; frame < frames; frame++)
                {
                    float gain = 1 - (frame + 1f) / frames;
                    buffer[offset + available + frame * Channels] = lastLeft * gain;
                    buffer[offset + available + frame * Channels + 1] = lastRight * gain;
                }
                lastLeft = lastRight = 0;
                transitionFrames = 0;
                primed = false;
                underruns++;
            }
            return count;
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            head = buffered = transitionFrames = 0;
            Interlocked.Increment(ref timelineVersion);
            primed = false;
            lastLeft = lastRight = transitionLeft = transitionRight = 0;
        }
    }
}
