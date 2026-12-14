namespace KaraokeMixer.Audio;

/// <summary>A discontinuous source timeline invalidates queued audience music.</summary>
public interface IAudioTimeline
{
    int TimelineVersion { get; }
}

/// <summary>Stereo delay owned by the render thread; monitoring bypasses it.</summary>
internal sealed class AudienceMusicDelay
{
    private const int FadeFrames = 240;
    private readonly float[] history = new float[(AudioFormat.Rate * 2 + 1) * 2];
    private int position, available, current, target, requested, fadeFrame;
    private bool configured, fading;

    public void Reset()
    {
        position = available = 0;
        configured = fading = false;
    }

    public void Configure(int milliseconds)
    {
        requested = Math.Clamp(milliseconds, 0, 2000) * (AudioFormat.Rate / 1000) * 2;
        if (!configured)
        {
            current = target = requested;
            configured = true;
        }
    }

    public float Process(float sample)
    {
        // Start transitions at a stereo frame boundary. Finish an active fade
        // before applying a newer request, so rapid slider changes stay bounded.
        if ((position & 1) == 0 && !fading && current != requested)
        {
            target = requested;
            fadeFrame = 0;
            fading = true;
        }
        float result = Tap(current, sample);
        if (fading)
        {
            float blend = (fadeFrame + 1f) / FadeFrames;
            result += (Tap(target, sample) - result) * blend;
        }
        history[position] = sample;
        if ((position & 1) != 0 && fading && ++fadeFrame == FadeFrames)
        {
            current = target;
            fading = false;
        }
        position = (position + 1) % history.Length;
        available = Math.Min(available + 1, history.Length);
        return result;
    }

    private float Tap(int samples, float input)
    {
        if (samples == 0) return input;
        if (available < samples) return 0;
        int index = position - samples;
        if (index < 0) index += history.Length;
        return history[index];
    }
}
