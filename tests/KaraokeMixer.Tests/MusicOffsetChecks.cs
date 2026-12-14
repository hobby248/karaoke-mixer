using System.Text.Json;
using KaraokeMixer.App;
using KaraokeMixer.Audio;
using NAudio.Wave;

public static class MusicOffsetChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Zero music offset preserves exact samples, monitor, dry track and destination offset", () =>
        {
            var controls = Controls(0);
            controls.MicGain = .5f; controls.MusicGain = .25f; controls.MusicMonitorGain = .125f; controls.MasterGain = .5f; controls.MonitorMic = true;
            var mix = new MixProvider(new Constant(.2f), new Constant(.3f), controls, true);
            float[]? monitor = null, dry = null;
            mix.MonitorSink = (b, n) => monitor = b.Take(n).ToArray();
            mix.RecordingSink = (_, _, b, n) => dry = b.Take(n).ToArray();
            var output = Enumerable.Repeat(9f, 1030).ToArray();
            mix.Read(output, 3, 1024);
            Check(output.Take(3).Concat(output.Skip(1027)).All(x => x == 9), "Destination bounds changed");
            for (int i = 0; i < 1024; i++)
            {
                Exact(output[i + 3], (.2f * .5f + .3f * .25f) * .5f);
                Exact(monitor![i], .2f * .5f * .5f + .3f * .125f);
                Exact(dry![i], .2f * .5f);
            }
        });
        test("Audience stereo impulse delays exactly 1, 150 and 2000 ms while monitor and microphone stay immediate", () =>
        {
            foreach (int ms in new[] { 1, 150, 2000 })
            {
                int delay = ms * 48 * 2, count = delay + 1000;
                var music = new float[count]; music[0] = .4f; music[1] = -.3f;
                var mic = new float[count]; mic[0] = .1f; mic[1] = .2f;
                var mix = new MixProvider(new ArraySamples(mic, AudioFormat.Stereo), new ArraySamples(music, AudioFormat.Stereo), Controls(ms), true);
                var monitored = new List<float>(); var recorded = new List<float>(); var dry = new List<float>();
                mix.MonitorSink = (b, n) => monitored.AddRange(b.Take(n));
                mix.RecordingSink = (b, o, d, n) => { recorded.AddRange(b.Skip(o).Take(n)); dry.AddRange(d.Take(n)); };
                var output = Render(mix, count, [2, 382, 1024, 6, 960]);
                for (int i = 0; i < count; i++)
                {
                    float expected = mic[i] + (i >= delay ? music[i - delay] : 0);
                    Exact(output[i], expected); Exact(recorded[i], expected); Exact(dry[i], mic[i]); Exact(monitored[i], music[i]);
                }
            }
        });
        test("Audience delay remains exact across ring wrap and fragmented stereo callbacks", () =>
        {
            const int count = 48000 * 2 * 6;
            var input = Enumerable.Range(0, count).Select(i => (i % 199 - 99) / 500f).ToArray();
            float[] Run(int[] blocks) => Render(new MixProvider(new Constant(0), new ArraySamples(input, AudioFormat.Stereo), Controls(2000), true), count, blocks);
            var whole = Run([count]); var fragmented = Run([2, 318, 2048, 4, 962]);
            for (int i = 0; i < count; i++) { Exact(whole[i], i < 192000 ? 0 : input[i - 192000]); Exact(fragmented[i], whole[i]); }
        });
        test("Delay drains source EOF without truncating the last music frame", () =>
        {
            var mix = new MixProvider(new Constant(0), new ArraySamples([.3f, -.2f], AudioFormat.Stereo), Controls(10), true);
            var output = Render(mix, 1200, [128]);
            Check(output.Take(960).All(x => x == 0), "Music started early");
            Exact(output[960], .3f); Exact(output[961], -.2f);
            Check(output.Skip(962).All(x => x == 0), "EOF left stale music");
        });
        test("Mute and gain act immediately on queued audience music, leaving monitoring independent", () =>
        {
            var controls = Controls(10); var mix = new MixProvider(new Constant(0), new Constant(.4f), controls, true);
            Render(mix, 2000, [2000]);
            controls.MusicMuted = true;
            float[]? monitor = null; mix.MonitorSink = (b, n) => monitor = b.Take(n).ToArray();
            Check(Render(mix, 100, [100]).All(x => x == 0) && monitor!.All(x => x == .4f), "Muted queue or monitor leaked");
            controls.MusicMuted = false; controls.MusicGain = .25f; controls.MasterGain = .5f;
            Check(Render(mix, 100, [100]).All(x => x == .05f), "Queued music kept an old gain");
        });
        test("Live offset changes crossfade stereo taps without spikes and settle at exact zero", () =>
        {
            var controls = Controls(0); var mix = new MixProvider(new Constant(0), new Constant(.3f), controls, true);
            Render(mix, 1000, [1000]); controls.MusicOffsetMs = 2000;
            var fade = Render(mix, 600, [2, 18, 100]);
            for (int i = 0; i < fade.Length; i += 2)
            {
                Exact(fade[i], fade[i + 1]);
                Check(fade[i] >= 0 && fade[i] <= .3f && (i == 0 || Math.Abs(fade[i] - fade[i - 2]) < .002f), "Fade clicked or channels diverged");
            }
            Check(fade[^1] == 0, "Fade did not settle");
            controls.MusicOffsetMs = 150; Render(mix, 100, [100]); controls.MusicOffsetMs = 0;
            Check(Render(mix, 1400, [14, 206]).TakeLast(100).All(x => x == .3f), "Rapid requests failed to settle at zero");
        });
        test("Source timeline resets discard delayed history through the pitch wrapper", () =>
        {
            var source = new TimelinePattern { Value = .4f };
            var mix = new MixProvider(new Constant(0), new PitchSource(source, () => 0), Controls(10), true);
            Render(mix, 2000, [200]); source.Value = -.2f; source.Reset();
            var output = Render(mix, 1200, [200]);
            Check(output.Take(960).All(x => x == 0) && output.Skip(960).All(x => x == -.2f), "Previous timeline survived reset");
        });
        test("Timeline changes during a read preserve raw monitoring and zero-offset output", () =>
        {
            foreach (int ms in new[] { 0, 10 })
            {
                var source = new TimelinePattern { Value = .4f, ResetOnNextRead = true };
                var mix = new MixProvider(new Constant(0), source, Controls(ms), true);
                float[]? monitor = null; mix.MonitorSink = (b, n) => monitor = b.Take(n).ToArray();
                var first = Render(mix, 200, [200]);
                Check(monitor!.All(x => x == .4f), "Timeline race changed raw monitor");
                Check(first.All(x => x == (ms == 0 ? .4f : 0)), "Timeline race changed bypass or leaked old music");
                source.Value = -.2f;
                var next = Render(mix, 1200, [200]);
                if (ms > 0) Check(next.Take(960).All(x => x == 0) && next.Skip(960).All(x => x == -.2f), "Old block entered the reset delay");
            }
        });
        test("Source reset discards pitch processing history before a new delayed timeline", () =>
        {
            var source = new TimelinePattern { Value = .4f };
            var pitch = new PitchSource(source, () => 2);
            var before = new float[8192]; pitch.Read(before, 0, before.Length);
            source.Value = -.2f; source.Reset();
            var after = new float[8192]; pitch.Read(after, 0, after.Length);
            var fresh = new float[8192]; new PitchSource(new Constant(-.2f), () => 2).Read(fresh, 0, fresh.Length);
            for (int i = 0; i < after.Length; i++) Exact(after[i], fresh[i]);
        });
        test("Browser navigation reset clears queued audience music", () =>
        {
            var browser = new BrowserPcmBuffer();
            void Feed(float value)
            {
                var floats = Enumerable.Repeat(value, BrowserPcmBuffer.StartThresholdFrames * 2).ToArray();
                var bytes = new byte[floats.Length * 4]; Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length); browser.Add(bytes, bytes.Length);
            }
            Feed(.4f); var mix = new MixProvider(new Constant(0), new PitchSource(browser, () => 0), Controls(10), true);
            Render(mix, 2000, [200]); browser.Reset(); Feed(-.2f);
            var output = Render(mix, 1200, [200]);
            Check(output.Take(960).All(x => x == 0) && output.Skip(960).All(x => x == -.2f), "Navigation replayed old queued music");
        });
        test("Local seek, pause and resume invalidate delay while natural EOF drains it", () =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "karaoke-offset-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, "timeline.wav");
                using (var writer = new WaveFileWriter(path, AudioFormat.Stereo))
                {
                    var samples = Enumerable.Repeat(.3f, 4800).Concat(Enumerable.Repeat(-.2f, 4800)).ToArray(); writer.WriteSamples(samples, 0, samples.Length);
                }
                using var song = new SongSource(path); song.Play();
                var mix = new MixProvider(new Constant(0), song, Controls(10), true);
                Render(mix, 2000, [200]); song.Pause();
                Check(Render(mix, 1200, [200]).All(x => x == 0), "Pause leaked old music");
                song.Seek(TimeSpan.FromMilliseconds(60)); song.Play();
                var resumed = Render(mix, 1200, [200]);
                Check(resumed.Take(960).All(x => x == 0) && resumed.Skip(960).All(x => x == -.2f), "Seek/resume replayed old music");
                // Leave just one stereo frame: EOF must not reset the pending delay.
                song.Seek(song.Duration - TimeSpan.FromSeconds(1d / 48000));
                var end = Render(mix, 1200, [200]); Check(end.Skip(960).Any(x => x != 0), "Natural EOF discarded the delayed tail");
                song.Seek(song.Duration - TimeSpan.FromSeconds(1d / 48000)); song.Play();
                Render(mix, 400, [200]); Check(!song.IsPlaying, "EOF fixture was not exhausted");
                song.Pause();
                Check(Render(mix, 1200, [200]).All(x => x == 0), "Manual pause after EOF left delayed music playing");
            }
            finally { Directory.Delete(folder, true); }
        });
        test("Delay clamps extreme controls and allocates no steady render buffers", () =>
        {
            var controls = Controls(int.MinValue); var mix = new MixProvider(new Constant(0), new Constant(.3f), controls, false);
            var output = new float[960]; mix.Read(output, 0, output.Length); Check(output.All(x => x == .3f), "Negative delay was not clamped");
            controls.MusicOffsetMs = int.MaxValue;
            for (int i = 0; i < 500; i++) mix.Read(output, 0, output.Length);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++) mix.Read(output, 0, output.Length);
            Check(GC.GetAllocatedBytesForCurrentThread() == before, "Audio render allocated in steady state");
            Check(output.All(x => x == .3f), "Clamped delay failed to settle");
        });
        test("Legacy settings default zero offset and atomic saves preserve existing preferences", () =>
        {
            var old = JsonSerializer.Deserialize<UserSettings>("{\"MicGain\":83,\"MusicGain\":19,\"MusicMonitorGain\":31,\"Theme\":\"light\",\"MicrophoneId\":\"keep-device\"}")!;
            Check(old.MusicOffsetMs == 0, "Legacy profile enabled delay");
            string folder = Path.Combine(Path.GetTempPath(), "karaoke-offset-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                SettingsStore.Save(old, folder); old.MusicOffsetMs = 321; SettingsStore.Save(old, folder);
                var loaded = SettingsStore.Load(folder);
                Check(loaded.MusicOffsetMs == 321 && loaded.MicGain == 83 && loaded.MusicGain == 19 && loaded.MusicMonitorGain == 31 && loaded.Theme == "light" && loaded.MicrophoneId == "keep-device", "Offset save changed existing preferences");
                Check(File.Exists(Path.Combine(folder, "settings.json.bak")), "Profile backup missing");
            }
            finally { Directory.Delete(folder, true); }
        });
    }

    private static MixControls Controls(int ms) => new() { MusicOffsetMs = ms, MicGain = 1, MusicGain = 1, MusicMonitorGain = 1, MasterGain = 1 };
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Exact(float actual, float expected) => Check(BitConverter.SingleToInt32Bits(actual) == BitConverter.SingleToInt32Bits(expected), $"Expected {expected:R}, got {actual:R}");
    private static float[] Render(MixProvider mix, int count, int[] blocks)
    {
        var result = new float[count]; int position = 0, block = 0;
        while (position < count) { int n = Math.Min(blocks[block++ % blocks.Length], count - position); mix.Read(result, position, n); position += n; }
        return result;
    }
    private sealed class TimelinePattern : ISampleProvider, IAudioTimeline
    {
        public float Value;
        public bool ResetOnNextRead;
        public int TimelineVersion { get; private set; }
        public WaveFormat WaveFormat => AudioFormat.Stereo;
        public void Reset() => TimelineVersion++;
        public int Read(float[] b, int o, int n) { Array.Fill(b, Value, o, n); if (ResetOnNextRead) { Reset(); ResetOnNextRead = false; } return n; }
    }
}
