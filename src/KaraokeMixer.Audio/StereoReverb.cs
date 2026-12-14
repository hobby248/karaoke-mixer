namespace KaraokeMixer.Audio;

// Four damped delay lines with an orthogonal feedback matrix. The dry signal
// stays on the direct path; only the reflections run through this network.
internal sealed class StereoReverb
{
    private readonly DelayLine first = new(1429);
    private readonly DelayLine second = new(1789);
    private readonly DelayLine third = new(2131);
    private readonly DelayLine fourth = new(2593);
    private int preset;
    private float feedback, damping, target, level;
    private float leftInput, leftWet, rightWet;
    private bool rightChannel;

    public bool Configure(int mode, int percent, bool muted)
    {
        int next = !muted && mode is >= 1 and <= 3 && percent > 0 ? mode : 0;
        if (next != preset)
        {
            first.Reset();
            second.Reset();
            third.Reset();
            fourth.Reset();
            level = leftInput = leftWet = rightWet = 0;
            rightChannel = false;
            (feedback, damping) = next switch
            {
                1 => (0.48f, 0.45f),
                2 => (0.70f, 0.34f),
                3 => (0.86f, 0.27f),
                _ => (0f, 0f)
            };
            preset = next;
        }
        target = Math.Clamp(percent, 0, 100) * 0.004f;
        return preset != 0;
    }

    public float Process(float dry)
    {
        float input = float.IsFinite(dry) ? Math.Clamp(dry, -1, 1) : 0;
        if (!rightChannel)
        {
            leftInput = input;
            rightChannel = true;
            level += (target - level) * 0.002f;
            return leftWet * level;
        }

        float output = rightWet * level;
        rightChannel = false;
        float a = first.Read(damping), b = second.Read(damping);
        float c = third.Read(damping), d = fourth.Read(damping);
        float sum = a + b, difference = a - b, lowerSum = c + d, lowerDifference = c - d;
        float center = (leftInput + input) * 0.25f;
        float side = (leftInput - input) * 0.25f;
        float gain = feedback * 0.5f;
        first.Write(center + gain * (sum + lowerSum));
        second.Write(side + gain * (difference + lowerDifference));
        third.Write(center + gain * (sum - lowerSum));
        fourth.Write(-side + gain * (difference - lowerDifference));
        leftWet = (a + b - c + d) * 0.5f;
        rightWet = (a - b + c - d) * 0.5f;
        return output;
    }

    private sealed class DelayLine(int length)
    {
        private readonly float[] samples = new float[length];
        private int position;
        private float filtered;

        public float Read(float damping)
        {
            float value = samples[position] * (1 - damping) + filtered * damping;
            filtered = Math.Abs(value) < 1e-12f ? 0 : value;
            return filtered;
        }

        public void Write(float value)
        {
            samples[position++] = value;
            if (position == samples.Length) position = 0;
        }

        public void Reset()
        {
            Array.Clear(samples);
            position = 0;
            filtered = 0;
        }
    }
}
