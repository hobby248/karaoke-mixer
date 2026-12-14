namespace KaraokeMixer.Audio;

/// <summary>In-place microphone gate. One audio-render thread owns its state.</summary>
public sealed class NoiseGate
{
    private readonly float envelopeRelease, attackStep, releaseStep;
    private readonly int holdFrames;
    private float envelope, gain, frameGain;
    private int holdRemaining, channel;
    public bool IsOpen { get; private set; }

    public NoiseGate(int sampleRate = AudioFormat.Rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        // A peak envelope bridges waveform zero crossings, including low notes.
        envelopeRelease = MathF.Exp(-1f / (sampleRate * 0.03f));
        attackStep = 1f / (sampleRate * 0.005f);
        releaseStep = 1f / (sampleRate * 0.1f);
        holdFrames = Math.Max(1, (int)Math.Round(sampleRate * 0.15));
    }

    public void Reset()
    {
        envelope = gain = frameGain = 0;
        holdRemaining = channel = 0;
        IsOpen = false;
    }

    public void Process(float[] buffer, int offset, int count, float thresholdDb)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (offset > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
        thresholdDb = float.IsFinite(thresholdDb) ? Math.Clamp(thresholdDb, -80, -10) : -45;
        float openThreshold = MathF.Pow(10, thresholdDb / 20);
        float closeThreshold = MathF.Pow(10, (thresholdDb - 3) / 20);
        int end = offset + count;
        for (int i = offset; i < end; i++)
        {
            if (channel == 0)
            {
                float peak = MathF.Abs(Finite(buffer[i]));
                if (i + 1 < end) peak = Math.Max(peak, MathF.Abs(Finite(buffer[i + 1])));
                envelope = Math.Max(peak, envelope * envelopeRelease);
                if (envelope >= openThreshold)
                {
                    IsOpen = true;
                    holdRemaining = holdFrames;
                }
                else if (IsOpen)
                {
                    if (envelope >= closeThreshold) holdRemaining = holdFrames;
                    else if (holdRemaining > 0) holdRemaining--;
                    else IsOpen = false;
                }
                gain = IsOpen ? Math.Min(1, gain + attackStep) : Math.Max(0, gain - releaseStep);
                frameGain = gain;
            }
            else
            {
                // If a read split the stereo frame, retain its right peak for
                // the next frame without changing this frame's shared gain.
                envelope = Math.Max(envelope, MathF.Abs(Finite(buffer[i])));
            }
            // Both channels always use the same gain, even across odd-size reads.
            buffer[i] = Finite(buffer[i]) * frameGain;
            channel ^= 1;
        }
    }

    private static float Finite(float sample) => float.IsFinite(sample) ? sample : 0;
}
