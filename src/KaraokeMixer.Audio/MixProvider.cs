using NAudio.Wave;

namespace KaraokeMixer.Audio;

public sealed class MixControls
{
    public volatile float MicGain = 1;
    public volatile float MicBoostDb;
    public volatile bool MicGateEnabled;
    public volatile float MicGateThresholdDb = -45;
    public volatile float MusicGain = 0.7f;
    public volatile float MusicMonitorGain = 0.56f;
    public volatile int MusicOffsetMs;
    public volatile float MasterGain = 0.8f;
    public volatile float Echo = 0;
    public volatile int ReverbPreset;
    public volatile int ReverbStrength;
    public volatile int MusicReverbPreset;
    public volatile int MusicReverbStrength;
    public volatile bool MicMuted;
    public volatile bool MusicMuted;
    public volatile bool ChoirGuest;
    public volatile bool MonitorMic;
    public volatile int Key;
}

/// <summary>One render clock owns both sources; monitoring receives a copy.</summary>
public sealed class MixProvider(ISampleProvider mic, ISampleProvider music, MixControls controls, bool monitorMusic, bool useRust = false) : ISampleProvider
{
    private RustMixer? native = useRust && RustMixer.Available ? new RustMixer() : null;
    public static bool RustAvailable => RustMixer.Available;
    public bool UsesRust => Volatile.Read(ref native) != null;
    private float[] micBuffer = [], musicBuffer = [], dryBuffer = [];
    private readonly float[] delay = new float[AudioFormat.Rate / 5 * 2];
    private int delayPosition;
    private float micPeak, musicPeak, outputPeak;
    private float micInputPeak;
    private long maxTicks, slowBlocks;
    public double MaxRenderMs => Volatile.Read(ref maxTicks) * 1000d / System.Diagnostics.Stopwatch.Frequency;
    public long SlowBlocks => Volatile.Read(ref slowBlocks);
    private int micGateOpen = 1;
    private readonly NoiseGate micGate = new();
    private readonly StereoReverb vocalReverb = new();
    private readonly StereoReverb musicReverb = new();
    private bool previousGuest;
    private readonly AudienceMusicDelay musicDelay = new();
    private int? musicTimelineVersion;
    private float boostLimiterGain = 1;
    private static readonly float BoostRelease = MathF.Exp(-1f / (AudioFormat.Rate * 0.08f));
    private int micBoostLimited;
    public WaveFormat WaveFormat => AudioFormat.Stereo;
    public Action<float[], int>? MonitorSink { get; set; }
    public Action<float[], int, float[], int>? RecordingSink { get; set; }
    public float MicPeak => Volatile.Read(ref micPeak);
    public float MicInputPeak => Volatile.Read(ref micInputPeak);
    public bool MicGateOpen => Volatile.Read(ref micGateOpen) != 0;
    public float MusicPeak => Volatile.Read(ref musicPeak);
    public float OutputPeak => Volatile.Read(ref outputPeak);
    public bool Limited { get; private set; }
    public bool MicBoostLimited => Volatile.Read(ref micBoostLimited) != 0;
    public int Read(float[] buffer, int offset, int count)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (micBuffer.Length < count) { micBuffer = new float[count]; musicBuffer = new float[count]; dryBuffer = new float[count]; }
        int micRead = mic.Read(micBuffer, 0, count);
        bool guestAtRead = controls.ChoirGuest;
        var timeline = music as IAudioTimeline;
        int? before = timeline?.TimelineVersion;
        bool timelineChanged = before != musicTimelineVersion;
        if (timelineChanged) musicDelay.Reset();
        int musicRead = music.Read(musicBuffer, 0, count);
        int? after = timeline?.TimelineVersion;
        if (before != after)
        {
            musicDelay.Reset();
        }
        musicTimelineVersion = after;
        int musicOffsetMs = controls.MusicOffsetMs;
        musicDelay.Configure(musicOffsetMs);
        bool discardOldAudienceBlock = before != after && musicOffsetMs > 0;
        Array.Clear(micBuffer, micRead, count - micRead);
        Array.Clear(musicBuffer, musicRead, count - musicRead);
        float mg = controls.MicGain, bg = controls.MusicGain, monitorGain = controls.MusicMonitorGain, master = controls.MasterGain, echo = controls.Echo;
        bool micMute = controls.MicMuted, guest = guestAtRead || controls.ChoirGuest, musicMute = controls.MusicMuted || guest, monitorMic = controls.MonitorMic;
        if (guest) musicDelay.Reset();
        // A separate room before the audience delay keeps monitoring in sync with the source.
        // Both mixer backends receive the same processed music, independent of the mic.
        if (timelineChanged || before != after || previousGuest != guest)
            musicReverb.Configure(0, 0, true);
        previousGuest = guest;
        if (before == after && musicReverb.Configure(controls.MusicReverbPreset, controls.MusicReverbStrength, false))
        {
            for (int i = 0; i < count; i++)
            {
                float sample = Finite(musicBuffer[i]);
                musicBuffer[i] = sample + musicReverb.Process(sample);
            }
        }
        int preset = controls.ReverbPreset, strength = controls.ReverbStrength;
        float inputPeak = 0;
        for (int i = 0; i < count; i++) inputPeak = Math.Max(inputPeak, Math.Abs(Finite(micBuffer[i])));
        Volatile.Write(ref micInputPeak, inputPeak);
        bool gateEnabled = controls.MicGateEnabled;
        if (gateEnabled && !micMute) micGate.Process(micBuffer, 0, count, controls.MicGateThresholdDb);
        else micGate.Reset();
        Volatile.Write(ref micGateOpen, !micMute && (!gateEnabled || micGate.IsOpen) ? 1 : 0);
        float requestedBoost = controls.MicBoostDb;
        float boostDb = float.IsFinite(requestedBoost) ? Math.Clamp(requestedBoost, 0, 20) : 0;
        float boost = boostDb > 0 ? MathF.Pow(10, boostDb / 20) : 1;
        bool useBoost = boostDb > 0 && !micMute, boostLimited = false;
        if (!useBoost) boostLimiterGain = 1;
        float mp = 0, bp = 0, op = 0;
        bool limited = false;
        if (native != null)
        {
            // The managed delay owns timeline resets, guest suppression and offset fades.
            // Reuse the destination as scratch. Monitoring bypasses the audience delay.
            for (int i = 0; i < count; i++)
                buffer[offset + i] = guest ? 0 : musicDelay.Process(discardOldAudienceBlock ? 0 : Finite(musicBuffer[i]));
            var parameters = new RustMixer.Parameters
            {
                Mic = mg, Backing = bg, Monitor = monitorGain, Master = master, Echo = echo,
                Boost = boost, Release = BoostRelease, Limiter = boostLimiterGain,
                Preset = preset, Strength = strength,
                Flags = (micMute ? 1 : 0) | (musicMute ? 2 : 0) | (monitorMic ? 4 : 0) |
                    (monitorMusic ? 8 : 0) | (useBoost ? 16 : 0)
            };
            if (native.Process(ref parameters, micBuffer, musicBuffer, dryBuffer, buffer, offset, count))
            {
                mp = parameters.MicPeak;
                bp = parameters.MusicPeak;
                op = parameters.OutputPeak;
                boostLimiterGain = parameters.Limiter;
                limited = (parameters.Limited & 1) != 0;
                boostLimited = (parameters.Limited & 2) != 0;
            }
            else
            {
                // Do not forward partially rendered data or advance the sources twice.
                native = null;
                Array.Clear(buffer, offset, count);
                Array.Clear(micBuffer, 0, count);
                Array.Clear(dryBuffer, 0, count);
            }
        }
        else
        {
            bool useReverb = vocalReverb.Configure(preset, strength, micMute);
            for (int i = 0; i < count; i++)
            {
                float dry = Finite(micBuffer[i]) * mg;
                if (useBoost)
                {
                    // Linked stereo peak limiter acts on the microphone only, before
                    // echo/recording/mixing. No lookahead or music gain modulation.
                    if ((i & 1) == 0)
                    {
                        float peak = Math.Abs(dry * boost);
                        if (i + 1 < count) peak = Math.Max(peak, Math.Abs(Finite(micBuffer[i + 1]) * mg * boost));
                        float target = peak > 0.98f ? 0.98f / peak : 1;
                        boostLimiterGain = Math.Min(target, 1 - (1 - boostLimiterGain) * BoostRelease);
                        boostLimited |= boostLimiterGain < 0.999f;
                    }
                    dry *= boost * boostLimiterGain;
                }
                dryBuffer[i] = micMute ? 0 : Clamp(dry);
                float wet = delay[delayPosition];
                delay[delayPosition] = echo > 0 && !micMute ? dry + wet * 0.25f : 0;
                delayPosition = (delayPosition + 1) % delay.Length;
                float voice = micMute ? 0 : dry + wet * echo;
                if (useReverb) voice += vocalReverb.Process(dry);
                float sourceMusic = Finite(musicBuffer[i]);
                float audienceMusic = guest ? 0 : musicDelay.Process(discardOldAudienceBlock ? 0 : sourceMusic);
                float backing = musicMute ? 0 : audienceMusic * bg;
                float mixed = (voice + backing) * master;
                limited |= Math.Abs(mixed) > 1;
                buffer[offset + i] = Clamp(mixed);
                // Browser audio is already audible locally. Replaying it would double it.
                micBuffer[i] = Clamp((monitorMic ? voice * master : 0) + (monitorMusic ? sourceMusic * monitorGain : 0));
                mp = Math.Max(mp, Math.Abs(voice));
                bp = Math.Max(bp, Math.Abs(backing));
                op = Math.Max(op, Math.Abs(buffer[offset + i]));
            }
        }
        Volatile.Write(ref micPeak, mp);
        Volatile.Write(ref musicPeak, bp);
        Volatile.Write(ref outputPeak, op);
        Limited = limited;
        Volatile.Write(ref micBoostLimited, boostLimited ? 1 : 0);
        RecordingSink?.Invoke(buffer, offset, dryBuffer, count);
        MonitorSink?.Invoke(micBuffer, count);
        long ticks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
        if (ticks > maxTicks) Volatile.Write(ref maxTicks, ticks);
        if (count > 0 && ticks * (2d * AudioFormat.Rate) > count * (double)System.Diagnostics.Stopwatch.Frequency)
            Interlocked.Increment(ref slowBlocks);
        return count;
    }
    private static float Finite(float sample) => float.IsFinite(sample) ? sample : 0;
    private static float Clamp(float sample) => Math.Clamp(Finite(sample), -1, 1);
}
