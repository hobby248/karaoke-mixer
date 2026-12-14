// See https://aka.ms/new-console-template for more information
using System.Text.Json;
using KaraokeMixer.Audio;
using KaraokeMixer.App;
using NAudio.CoreAudioApi;
using NAudio.Wave;

if (args.Contains("--mix-bench"))
{
    MixBench.Run(args.Contains("--include-pcm"));
    return;
}
if (args.Contains("--pitch-bench"))
{
    PitchChecks.Run(true);
    return;
}
if (args.Length > 0 && args[0] == "--diagnose")
{
    var report = new
    {
        Windows = Environment.OSVersion.VersionString,
        ProcessCaptureSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348),
        CaptureDevices = DeviceCatalog.List(DataFlow.Capture),
        RenderDevices = DeviceCatalog.List(DataFlow.Render),
        BrowserCount = DeviceCatalog.Browsers().Count
    };
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    return;
}
if (args.Length == 3 && args[0] == "--package-tests")
{
    string setup = VbCablePackage.Prepare(args[1], args[2]);
    if (!File.Exists(setup) || !File.Exists(Path.Combine(Path.GetDirectoryName(setup)!, "readme.txt")))
        throw new Exception("Original installer files were not fully extracted.");
    Console.WriteLine("PASS original VB-CABLE archive and executable hashes; full extraction (installer not executed)");
    return;
}
if (args.Length > 0 && args[0] == "--process-smoke")
{
    using var capture = new ProcessLoopbackCapture(Environment.ProcessId);
    Exception? failure = null;
    int capturedBytes = 0;
    capture.Failed += error => failure = error;
    capture.DataAvailable += (_, count) => Interlocked.Add(ref capturedBytes, count);
    await capture.StartAsync();
    using var render = new WasapiOut();
    render.Init(new SilenceProvider(new WaveFormat(48000, 16, 2)));
    render.Play();
    await Task.Delay(800);
    render.Stop();
    if (failure != null) throw failure;
    if (capturedBytes == 0) throw new Exception("Process loopback received no packets from the silent test stream.");
    Console.WriteLine($"PASS native process-loopback activation, start, packet reads and stop ({capturedBytes} bytes, silent test stream)");
    return;
}

if (args.Length == 2 && args[0] == "--media-tests")
{
    string folder = args[1]; Directory.CreateDirectory(folder);
    string wav=Path.Combine(folder,"fixture.wav");
    using(var writer=new WaveFileWriter(wav,new WaveFormat(48000,16,2)))
    {
        byte[] data=new byte[48000*4];
        for(int i=0;i<48000;i++){short sample=(short)(6000*Math.Sin(2*Math.PI*440*i/48000)); for(int channel=0;channel<2;channel++){int p=i*4+channel*2;data[p]=(byte)sample;data[p+1]=(byte)(sample>>8);}}
        writer.Write(data,0,data.Length);
    }
    using(var reader=new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToMp3(reader,Path.Combine(folder,"fixture.mp3"),128000);
    using(var reader=new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToAac(reader,Path.Combine(folder,"fixture.m4a"),128000);
    foreach(string path in Directory.EnumerateFiles(folder).Where(x=>new[]{".wav",".mp3",".m4a",".mp4"}.Contains(Path.GetExtension(x))))
    {
        using var song=new SongSource(path); song.Play(); float[] samples=new float[96000]; int count=song.Read(samples,0,samples.Length);
        if(count!=samples.Length || samples.Max(Math.Abs)<.001 || song.Duration.TotalSeconds<.5) throw new Exception("Decode failed: "+path);
        song.Seek(TimeSpan.FromSeconds(.25)); if(Math.Abs(song.Position.TotalSeconds-.25)>.1) throw new Exception("Seek failed: "+path);
        Console.WriteLine("PASS decode/play/seek "+Path.GetFileName(path)+" duration="+song.Duration);
    }
    return;
}

int passed = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
void Near(float actual, float expected) => Check(Math.Abs(actual - expected) < 0.0001f, $"Expected {expected}, got {actual}");
void Test(string name, Action run) { run(); passed++; Console.WriteLine("PASS " + name); }
MixControls Unity() => new() { MicGain = 1, MusicGain = 1, MusicMonitorGain = 1, MasterGain = 1 };
MixProvider Mixer(float mic, float music, MixControls? controls = null, bool local = false) => new(new Constant(mic), new Constant(music), controls ?? Unity(), local);

Test("Windows 10 client releases receive advisory warnings, including LTSC and 22H2", () =>
{
    foreach (uint build in new uint[] { 10240, 14393, 17763, 19041, 19044, 19045, 21999 })
        Check(WindowsStartupPolicy.ShouldWarn(new(10, 0, build, 1)), "Windows 10 warning missing: " + build);
});
Test("Native Windows version detection returns a complete version and product type", () =>
{
    var version = WindowsStartupPolicy.Detect();
    Check(version.Major >= 6 && version.Build > 0 && version.ProductType is 1 or 2 or 3, "Native Windows version structure incomplete");
});
Test("Early and current Windows 11 are not mistaken for Windows 10", () =>
{
    foreach (uint build in new uint[] { 22000, 22621, 22631, 26100, 26200 })
        Check(!WindowsStartupPolicy.ShouldWarn(new(10, 0, build, 1)), "Windows 11 incorrectly warned: " + build);
    Check(!WindowsStartupPolicy.ShouldWarn(new(12, 0, 10000, 1)), "Unrelated future version incorrectly identified as Windows 10");
});
Test("The Windows 10 policy does not classify Server or older OS versions as Windows 10", () =>
{
    foreach (byte product in new byte[] { 2, 3 })
        Check(!WindowsStartupPolicy.ShouldWarn(new(10, 0, 20348, product)), "Server mistaken for Windows 10 client");
    Check(!WindowsStartupPolicy.ShouldWarn(new(6, 3, 9600, 1)), "Windows 8.1 mistaken for Windows 10");
});
Test("Compatibility warnings skip updater recovery and verification, while normal startup checks remain", () =>
{
    foreach (string mode in new[] { "--apply-update", "--recover-update", "--update-smoke" })
    {
        Check(WindowsStartupPolicy.IsMaintenance(new[] { mode, "stage", "install", "123" }), "Maintenance denied: " + mode);
        Check(!WindowsStartupPolicy.ShouldCheckCompatibility(new[] { mode, "stage", "install", "123" }), "Maintenance should not show warnings: " + mode);
        Check(!WindowsStartupPolicy.IsMaintenance(new[] { mode }), "Malformed maintenance arguments bypassed policy");
    }
    foreach (string mode in new[] { "--update-verify", "--ui-smoke", "--browser-smoke", "--generation-smoke", "--access-smoke" })
        Check(!WindowsStartupPolicy.IsMaintenance(new[] { mode, "fixture" }), "Normal/verification path bypassed policy: " + mode);
    Check(WindowsStartupPolicy.IsVerification(new[] { "--update-verify", "verified.txt" }), "Verification not recognized");
    Check(!WindowsStartupPolicy.IsVerification(new[] { "--update-verify" }), "Malformed verification recognized");
    Check(!WindowsStartupPolicy.ShouldCheckCompatibility(new[] { "--update-verify", "verified.txt" }), "Verification must never show a modal warning");
    Check(WindowsStartupPolicy.ShouldCheckCompatibility([]) && WindowsStartupPolicy.ShouldCheckCompatibility(new[] { "--ui-smoke", "fixture" }), "Normal startup no longer checks advisory compatibility");
});

Test("Independent source gains and master preserve sample offsets", () =>
{
    var mix = Mixer(0.25f, 0.5f, new MixControls { MicGain = 0.8f, MusicGain = 0.4f, MasterGain = 0.5f });
    float[] samples = Enumerable.Repeat(9f, 24).ToArray();
    Check(mix.Read(samples, 4, 16) == 16, "short live read");
    Near(samples[0], 9); Near(samples[23], 9);
    foreach (float sample in samples.Skip(4).Take(16)) Near(sample, 0.2f);
});
Test("Each mute acts immediately without muting the other source", () =>
{
    var controls = Unity(); var mix = Mixer(0.25f, 0.5f, controls); float[] samples = new float[16];
    controls.MicMuted = true; mix.Read(samples, 0, 16); Near(samples[0], 0.5f);
    controls.MicMuted = false; controls.MusicMuted = true; mix.Read(samples, 0, 16); Near(samples[0], 0.25f);
    controls.MicMuted = true; mix.Read(samples, 0, 16); Check(samples.All(s => s == 0), "mute leaked audio");
});
Test("Browser monitoring excludes backing and can include only voice", () =>
{
    var controls = Unity(); var mix = Mixer(0.25f, 0.5f, controls); float[] samples = new float[16];
    float monitored = 9; mix.MonitorSink = (data, _) => monitored = data[0];
    mix.Read(samples, 0, 16); Near(samples[0], 0.75f); Near(monitored, 0);
    controls.MonitorMic = true; mix.Read(samples, 0, 16); Near(monitored, 0.25f);
});
Test("Local monitoring plays backing once and optionally voice", () =>
{
    var controls = Unity(); var mix = Mixer(0.25f, 0.5f, controls, true); float[] samples = new float[16];
    float monitored = 9; mix.MonitorSink = (data, _) => monitored = data[0];
    mix.Read(samples, 0, 16); Near(monitored, 0.5f);
    controls.MonitorMic = true; mix.Read(samples, 0, 16); Near(monitored, 0.75f);
});
Test("Personal music and audience levels are independent, including 1% and 0.1%", () =>
{
    var controls = Unity(); controls.MusicMonitorGain = 0.1f;
    var mix = Mixer(0, 0.5f, controls, true); float[] samples = new float[16];
    float monitored = 9; mix.MonitorSink = (data, _) => monitored = data[0];
    foreach (float level in new[] { 1f, 0.01f, 0.001f, 0f })
    {
        controls.MusicGain = level; mix.Read(samples, 0, samples.Length);
        Near(samples[0], 0.5f * level); Near(monitored, 0.05f);
    }
    controls.MusicGain = 1;
    foreach (float level in new[] { 1f, 0.01f, 0.001f, 0f })
    {
        controls.MusicMonitorGain = level; mix.Read(samples, 0, samples.Length);
        Near(samples[0], 0.5f); Near(monitored, 0.5f * level);
    }
});
Test("Audience master and music mute do not change personal music monitoring", () =>
{
    var controls = Unity(); controls.MusicMonitorGain = 0.2f;
    var mix = Mixer(0.25f, 0.5f, controls, true); float[] samples = new float[16];
    float monitored = 9; mix.MonitorSink = (data, _) => monitored = data[0];
    controls.MasterGain = 0; mix.Read(samples, 0, samples.Length); Near(samples[0], 0); Near(monitored, 0.1f);
    controls.MasterGain = 0.8f; controls.MusicMuted = true;
    mix.Read(samples, 0, samples.Length); Near(samples[0], 0.2f); Near(monitored, 0.1f);
    controls.MusicMuted = false; controls.MusicGain = 0; controls.MonitorMic = true;
    mix.Read(samples, 0, samples.Length); Near(samples[0], 0.2f); Near(monitored, 0.3f);
});
Test("Personal music level never changes recorded mix or dry microphone", () =>
{
    var controls = Unity(); controls.MusicGain = 0.4f; controls.MasterGain = 0.8f;
    var mix = Mixer(0.25f, 0.5f, controls, true); float[] samples = new float[16];
    float recorded = 9, dry = 9; mix.RecordingSink = (data, offset, mic, _) => { recorded = data[offset]; dry = mic[0]; };
    foreach (float level in new[] { 0f, 0.001f, 1.5f })
    {
        controls.MusicMonitorGain = level; mix.Read(samples, 0, samples.Length);
        Near(samples[0], 0.36f); Near(recorded, 0.36f); Near(dry, 0.25f);
    }
});
Test("Independent monitoring retains backward-compatible mic monitoring and clipping guards", () =>
{
    var controls = Unity(); controls.MonitorMic = true; controls.MusicMonitorGain = 1.5f;
    var mix = Mixer(0.8f, 0.8f, controls, true); float[] samples = new float[16];
    float monitored = 9; mix.MonitorSink = (data, _) => monitored = data[0];
    mix.Read(samples, 0, samples.Length); Near(monitored, 1); Check(samples.All(float.IsFinite), "monitor overload poisoned output");
    controls.MicMuted = true; controls.MusicMonitorGain = 0;
    mix.Read(samples, 0, samples.Length); Near(monitored, 0); Near(samples[0], 0.8f);
});
Test("Overload stays within full scale and reports clipping", () =>
{
    var mix = Mixer(0.9f, 0.9f); float[] samples = new float[20]; mix.Read(samples, 0, 20);
    Check(mix.Limited && samples.All(s => s == 1), "positive clipping guard failed");
    mix = Mixer(-0.9f, -0.9f); mix.Read(samples, 0, 20);
    Check(mix.Limited && samples.All(s => s == -1), "negative clipping guard failed");
});
Test("Invalid source samples cannot poison output", () =>
{
    var mix = Mixer(float.NaN, float.PositiveInfinity); float[] samples = new float[16]; mix.Read(samples, 0, 16);
    Check(samples.All(s => s == 0), "invalid float leaked");
});
Test("Echo keeps stereo impulse timing and decays", () =>
{
    float[] impulse = new float[60000]; impulse[0] = impulse[1] = 0.5f;
    var controls = Unity(); controls.Echo = 0.4f;
    var mix = new MixProvider(new ArraySamples(impulse, AudioFormat.Stereo), new Constant(0), controls, false);
    float[] samples = new float[60000]; mix.Read(samples, 0, samples.Length);
    Near(samples[0], 0.5f); Near(samples[1], 0.5f);
    Near(samples[19200], 0.2f); Near(samples[19201], 0.2f); Near(samples[38400], 0.05f);
    Near(samples[19199], 0);
    controls.MicMuted = true; mix.Read(samples, 0, samples.Length);
    Check(samples.All(s => s == 0), "muted echo leaked");
});
Test("44.1 kHz mono converts to 48 kHz stereo without channel mismatch", () =>
{
    var mono = new ArraySamples(Enumerable.Repeat(0.25f, 44100).ToArray(), WaveFormat.CreateIeeeFloatWaveFormat(44100, 1));
    var source = AudioFormat.Normalize(mono); float[] data = new float[96000]; int count = source.Read(data, 0, data.Length);
    Check(source.WaveFormat.SampleRate == 48000 && source.WaveFormat.Channels == 2, "wrong normalized format");
    Check(count > 95000, "resampling lost duration");
    for (int i = 500; i < count - 500; i += 2) { Near(data[i], data[i + 1]); Near(data[i], 0.25f); }
});
Test("One missing browser packet keeps clock, stereo and buffered audio across wrap", () =>
{
    const int n = BrowserPcmBuffer.PacketFrames * 2;
    var source = new BrowserPcmBuffer();
    float[] signal = new float[n];
    for (int i = 0; i < n; i += 2) { signal[i] = .25f; signal[i + 1] = -.5f; }
    byte[] packet = new byte[n * 4];
    Buffer.BlockCopy(signal, 0, packet, 0, packet.Length);
    for (int i = 0; i < 4; i++) source.AddPacket(packet, 0);
    float[] data = new float[5 * n];
    for (int i = 0; i < 8; i++)
    {
        source.Read(data, 0, n);
        if (i < 7) source.AddPacket(packet, 0);
    }
    int version = source.TimelineVersion;
    source.AddPacket(packet, BrowserPcmBuffer.PacketFrames);
    Array.Clear(packet);
    source.Read(data, 0, data.Length);
    Near(data[0], .25f); Near(data[1], -.5f);
    Near(data[3*n-2], 0); Near(data[4*n], 0);
    Check(data.AsSpan(3*n, n).IndexOfAnyExcept(0f) < 0, "missing time was not silent");
    Near(data[^2], .25f); Near(data[^1], -.5f);
    Check(source.TimelineVersion == version && source.Underruns == 0 && source.BufferedFrames == 0, "unexpected re-prime");
});
Test("Long browser gap resets stale audio and re-primes", () =>
{
    var source = new BrowserPcmBuffer();
    var packet = new byte[BrowserPcmBuffer.PacketFrames * 8];
    for (int i = 0; i < 4; i++) source.AddPacket(packet, 0);
    source.Read(new float[2], 0, 2);
    int version = source.TimelineVersion;
    source.AddPacket(packet, 2 * BrowserPcmBuffer.PacketFrames);
    Check(source.TimelineVersion != version && source.BufferedFrames == BrowserPcmBuffer.PacketFrames, "stale browser data");
    source.Reset();
    Check(source.BufferedFrames == 0, "navigation retained samples");
});
Test("Small live packet after overflow retains only the recent aligned tail", () =>
{
    var input = new LiveInput(AudioFormat.Stereo);
    float[] data = Enumerable.Repeat(.25f, 28800).ToArray();
    byte[] bytes = new byte[data.Length * 4];
    Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
    input.Add(bytes, bytes.Length);
    Array.Fill(data, .75f);
    Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
    input.Add(bytes, 1920 * 4 + 1);
    input.Read(data, 0, 5760);
    Near(data[0], .25f); Near(data[3839], .25f); Near(data[3840], .75f); Near(data[5759], .75f);
    Check(input.DroppedBlocks == 1 && input.UnderflowBlocks == 0, "overflow recovery unbounded");
    input.Read(data, 0, 2); Near(data[0], 0);
});
Test("Mix timing counts an over-budget callback", () =>
{
    var mixer = new MixProvider(new LiveInput(AudioFormat.Stereo), new LiveInput(AudioFormat.Stereo), new MixControls(), false);
    mixer.MonitorSink = (_, _) => Thread.Sleep(10);
    mixer.Read(new float[96], 0, 96);
    Check(mixer.MaxRenderMs >= 1 && mixer.SlowBlocks == 1, "slow render missed");
});
Test("Live buffer drops stale blocks and recovers current signal", () =>
{
    var input = new LiveInput(AudioFormat.Stereo);
    float[] block = Enumerable.Repeat(0.25f, 24000).ToArray(); byte[] bytes = new byte[block.Length * 4]; Buffer.BlockCopy(block, 0, bytes, 0, bytes.Length);
    input.Add(bytes, bytes.Length);
    Array.Fill(block, 0.75f); Buffer.BlockCopy(block, 0, bytes, 0, bytes.Length); input.Add(bytes, bytes.Length);
    float[] read = new float[100]; input.Read(read, 0, read.Length);
    Check(input.DroppedBlocks == 1, "latency was not bounded"); Near(read[0], 0.75f);
});
Test("Concurrent live capture and rendering remain finite", () =>
{
    var input = new LiveInput(AudioFormat.Stereo); byte[] bytes = new byte[3840];
    Parallel.Invoke(() => { for (int i = 0; i < 300; i++) input.Add(bytes, bytes.Length); },
        () => { float[] data = new float[960]; for (int i = 0; i < 300; i++) { input.Read(data, 0, data.Length); Check(data.All(float.IsFinite), "nonfinite read"); } });
});
Test("Local WAV pause, play, seek, EOF and replay preserve live mixer", () =>
{
    string path = Path.Combine(Path.GetTempPath(), "karaoke-test-" + Guid.NewGuid().ToString("N") + ".wav");
    try
    {
        using (var writer = new WaveFileWriter(path, AudioFormat.Stereo))
        { float[] data = Enumerable.Repeat(0.25f, 96000).ToArray(); writer.WriteSamples(data, 0, data.Length); }
        using var song = new SongSource(path); float[] samples = new float[960];
        song.Read(samples, 0, samples.Length); Check(samples.All(s => s == 0), "song auto-played");
        song.Play(); song.Read(samples, 0, samples.Length); Near(samples[0], 0.25f);
        song.Pause(); var position = song.Position; song.Read(samples, 0, samples.Length);
        Check(song.Position == position && samples.All(s => s == 0), "pause moved position");
        song.Seek(TimeSpan.FromSeconds(0.5)); Check(Math.Abs(song.Position.TotalSeconds - 0.5) < 0.01, "seek inaccurate");
        song.Seek(TimeSpan.FromSeconds(99)); song.Play(); song.Read(samples, 0, samples.Length); Near(samples[0], 0.25f);
        song.Seek(song.Duration); song.Read(samples, 0, samples.Length);
        Check(!song.IsPlaying && samples.All(s => s == 0), "EOF failed");
    }
    finally { File.Delete(path); }
});
Test("Song searches preserve Chinese and query punctuation", () =>
{
    string query = "月亮 伴奏 歌詞 & karaoke";
    Check(AccompanimentAddress.Resolve(query) == "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query), "search encoding changed");
});
Test("YouTube links normalize to HTTPS without losing video or time", () =>
{
    Check(AccompanimentAddress.Resolve(" youtu.be/abc?t=20 ") == "https://youtu.be/abc?t=20", "short link broken");
    Check(AccompanimentAddress.Resolve("youtube.com/watch?v=abc") == "https://youtube.com/watch?v=abc", "bare YouTube URL broken");
    Check(AccompanimentAddress.Resolve("http://www.youtube.com/watch?v=abc") == "https://www.youtube.com/watch?v=abc", "HTTPS normalization failed");
});
Test("Other HTTPS sites are supported; executable schemes and credentials rejected", () =>
{
    Check(AccompanimentAddress.Resolve("https://vimeo.com/123") == "https://vimeo.com/123", "general HTTPS rejected");
    foreach (string value in new[] { "javascript:alert(1)", "file:///C:/Windows/test.txt", "https://user@youtube.com/" })
    {
        bool rejected = false; try { AccompanimentAddress.Resolve(value); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "unexpectedly allowed: " + value);
    }
});
Test("Modified driver package is rejected before extraction", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "karaoke-package-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(Path.Combine(folder, "prerequisites"));
        File.WriteAllText(Path.Combine(folder, "prerequisites", VbCablePackage.ArchiveName), "modified payload");
        string extraction = Path.Combine(folder, "extracted"); bool rejected = false;
        try { VbCablePackage.Prepare(folder, extraction); } catch (InvalidDataException) { rejected = true; }
        Check(rejected && !Directory.Exists(extraction), "modified driver was extracted");
    }
    finally { Directory.Delete(folder, true); }
});
Test("Backing reverb routes independently and clears on seek", MusicReverbChecks.Run);
Test("Vocal reverb leaves backing, monitor and both WAVs unchanged", ReverbIsolation.Run);
Test("Engine combinations preserve local playback, monitor and both WAV files", EngineIntegration.Run);
Test("Optional Rust mix matches output, monitor, dry recording and meters", MixParity.Run);
Test("Optional Rust pitch, offset, reset, bypass and fallback", () => PitchChecks.Run(false));
Test("Pitch shifts stereo frequency by octaves and preserves frame count", () =>
{
    foreach (int key in new[] { -12, 0, 12 })
    {
        float[] input = new float[AudioFormat.Rate * 4];
        for (int i = 0; i < input.Length / 2; i++) input[i * 2] = (float)(.2 * Math.Sin(2 * Math.PI * 440 * i / AudioFormat.Rate));
        var source = new PitchSource(new ArraySamples(input, AudioFormat.Stereo), () => key);
        float[] output = new float[input.Length]; int position = 0;
        while (position < output.Length) { int read = source.Read(output, position, Math.Min(960, output.Length - position)); if (read == 0) break; position += read; }
        Check(position == input.Length && output.All(float.IsFinite), "pitch changed duration or produced invalid values");
        int crossings = 0;
        for (int i = 48002; i < 144000; i += 2) { if (output[i - 2] <= 0 && output[i] > 0) crossings++; Near(output[i+1], 0); }
        double expected = 440 * Math.Pow(2, key / 12d);
        Check(Math.Abs(crossings - expected) < expected * .05, $"wrong pitch {key}: {crossings} vs {expected}");
    }
});
Test("Recording taps preserve offsets, echo-free mic and mute on both aligned WAVs", () =>
{
    string dir = Path.Combine(Path.GetTempPath(), "karaoke-record-" + Guid.NewGuid().ToString("N"));
    try
    {
        var recorder = new DualTrackRecorder(dir); string prefix = recorder.Prefix;
        var controls = Unity(); controls.Echo = .4f;
        float[] impulse = new float[48000]; impulse[0] = impulse[1] = .5f;
        var mix = new MixProvider(new ArraySamples(impulse, AudioFormat.Stereo), new Constant(0), controls, false) { RecordingSink = recorder.Enqueue };
        float[] output = new float[48008]; mix.Read(output, 4, 48000); controls.MicMuted = true; mix.Read(output, 4, 48000); recorder.Dispose();
        using var full = new WaveFileReader(prefix + "-mix.wav"); using var dry = new WaveFileReader(prefix + "-mic.wav");
        Check(full.Length == dry.Length && full.Length == 192000, "tracks differ in duration");
        byte[] a = File.ReadAllBytes(prefix + "-mix.wav"), b = File.ReadAllBytes(prefix + "-mic.wav");
        Check(Math.Abs(BitConverter.ToInt16(a,44+19200*2) / 32767f - .2f) < .001, "mixed echo absent");
        Check(BitConverter.ToInt16(b,44+19200*2) == 0, "dry mic contains echo");
        Check(a.Skip(44+96000).All(x=>x==0) && b.Skip(44+96000).All(x=>x==0), "muted mic leaked into recording");
        Check(!Directory.EnumerateFiles(dir,"*.recording.json").Any(), "completed recording left pending marker");
    }
    finally { if(Directory.Exists(dir)) Directory.Delete(dir,true); }
});
Test("Interrupted recording recovery isolates bad markers, aligns tracks and retains tails", () =>
{
    string dir = Path.Combine(Path.GetTempPath(), "karaoke-recover-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
    try
    {
        File.WriteAllText(Path.Combine(dir,"broken.recording.json"),"{broken");
        var recording = new DualTrackRecorder(dir); string prefix = recording.Prefix;
        recording.Enqueue(new float[500],0,new float[500],500); recording.Dispose();
        using(var stream = new FileStream(prefix+"-mix.wav",FileMode.Append)) stream.Write(new byte[100]);
        File.WriteAllText(prefix+".recording.json","{\"Format\":1}");
        bool warned=false;try{DualTrackRecorder.Recover(dir);}catch(IOException){warned=true;}
        Check(warned && File.Exists(Path.Combine(dir,"broken.recording.json")) && !File.Exists(prefix+".recording.json"),"bad marker blocked recovery or was discarded");
        Check(new FileInfo(prefix+"-mix.wav").Length==1044 && new FileInfo(prefix+"-mix.wav.recovery-backup").Length==1144,"tail was not preserved");
        using var reader = new WaveFileReader(prefix+"-mix.wav"); Check(reader.Length==1000,"repaired header invalid");
    }
    finally { Directory.Delete(dir,true); }
});
Test("Corrupt primary settings recover backup and retain consent, paths and identifiers", () =>
{
    string dir=Path.Combine(Path.GetTempPath(),"karaoke-settings-"+Guid.NewGuid().ToString("N"));
    try
    {
        var saved=new UserSettings { MicrophoneId="stable-id",DisclaimerVersion=1, UsageConsent=true, UsagePolicyId="policy",RecordingFolder="user-recordings", CheckUpdates=true };
        SettingsStore.Save(saved,dir); SettingsStore.Save(saved,dir); File.WriteAllText(Path.Combine(dir,"settings.json"),"broken");
        var read=SettingsStore.Load(dir);
        Check(read.MicrophoneId=="stable-id" && read.DisclaimerVersion==1 && read.UsageConsent && read.RecordingFolder=="user-recordings" && read.CheckUpdates,"settings fields lost");
        Check(Directory.EnumerateFiles(dir,"*.corrupt-*").Count()==1,"corrupt evidence missing");
    }
    finally { Directory.Delete(dir,true); }
});
Test("Update paths reject traversal, ADS, reserved names and Windows aliases", () =>
{
    foreach(string path in new[]{"../escape","/absolute","C:/escape","a\\b","x:stream","con.txt","a./b","a /b","a//b"})
    { bool rejected=false; try { UpdatePackage.Resolve(Path.GetTempPath(),path); } catch(InvalidDataException) { rejected=true; } Check(rejected,"allowed unsafe path "+path); }
});
Test("Failed update restores old binaries and preserves recordings plus settings", () =>
{
    string root=Path.Combine(Path.GetTempPath(),"karaoke-update-"+Guid.NewGuid().ToString("N")); string old=Path.Combine(root,"install"), stage=Path.Combine(root,"stage");
    void Package(string folder,string text) { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder,UpdatePackage.Executable),text); File.WriteAllText(Path.Combine(folder,UpdatePackage.ManifestName),JsonSerializer.Serialize(new PackageManifest(1,text=="old"?"0.3.0":"0.4.0",[new(UpdatePackage.Executable,UpdatePackage.Digest(Path.Combine(folder,UpdatePackage.Executable)))]))); }
    try
    {
        Package(old,"old"); Package(stage,"new"); File.WriteAllText(Path.Combine(old,"settings.json"),"keep"); File.WriteAllText(Path.Combine(old,"my-song.mp4"),"keep-media");
        bool failed=false; try { UpdateInstaller.Replace(stage,old,_=>throw new IOException("injected disk failure")); } catch(IOException) { failed=true; }
        Check(failed && File.ReadAllText(Path.Combine(old,UpdatePackage.Executable))=="old","rollback failed");
        Check(File.ReadAllText(Path.Combine(old,"settings.json"))=="keep" && File.ReadAllText(Path.Combine(old,"my-song.mp4"))=="keep-media","user files changed");
        Check(UpdatePackage.Validate(old,strict:false).Version=="0.3.0","old manifest not restored");
        var staged=UpdatePackage.Validate(stage);File.WriteAllText(Path.Combine(stage,"settings.json"),"package collision");
        staged.Files.Add(new("settings.json",UpdatePackage.Digest(Path.Combine(stage,"settings.json"))));File.WriteAllText(Path.Combine(stage,UpdatePackage.ManifestName),JsonSerializer.Serialize(staged));
        bool conflict=false;try{UpdateInstaller.Replace(stage,old);}catch(IOException){conflict=true;}
        Check(conflict && File.ReadAllText(Path.Combine(old,"settings.json"))=="keep","new package overwrote an unowned personal file");
        File.WriteAllText(Path.Combine(stage,UpdatePackage.Executable),"tampered"); bool rejected=false; try{UpdatePackage.Validate(stage);}catch(InvalidDataException){rejected=true;} Check(rejected,"modified update accepted");
    }
    finally { Directory.Delete(root,true); }
});
Test("Update rollback accepts equivalent Windows directory spelling but rejects a different install", () =>
{
    string root=Path.Combine(Path.GetTempPath(),"karaoke-update-path-"+Guid.NewGuid().ToString("N"));
    string install=Path.Combine(root,"Install"),stage=Path.Combine(root,"stage"),other=Path.Combine(root,"other");
    void Package(string directory,string version,string text)
    {
        Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory,UpdatePackage.Executable),text);
        File.WriteAllText(Path.Combine(directory,UpdatePackage.ManifestName),JsonSerializer.Serialize(new PackageManifest(1,version,
            [new(UpdatePackage.Executable,UpdatePackage.Digest(Path.Combine(directory,UpdatePackage.Executable)))])));
    }
    try
    {
        Package(install,"1.0.0","old"); Package(stage,"1.0.5","new");
        Directory.CreateDirectory(other); File.WriteAllText(Path.Combine(other,"sentinel.txt"),"untouched");
        File.WriteAllText(Path.Combine(install,"settings.json"),"keep-settings");
        File.WriteAllText(Path.Combine(install,"recording.wav"),"keep-recording");
        UpdateInstaller.Replace(stage,install);
        bool rejected=false; try{UpdateInstaller.Rollback(stage,other);}catch(InvalidDataException){rejected=true;}
        Check(rejected && File.ReadAllText(Path.Combine(install,UpdatePackage.Executable))=="new" &&
            File.ReadAllText(Path.Combine(other,"sentinel.txt"))=="untouched","different directory accepted or mutated");
        UpdateInstaller.Rollback(stage,install+Path.DirectorySeparatorChar);
        Check(File.ReadAllText(Path.Combine(install,UpdatePackage.Executable))=="old","trailing separator prevents recovery");
        UpdateInstaller.Rollback(stage,install.ToUpperInvariant()+Path.DirectorySeparatorChar);
        Check(UpdatePackage.Validate(install,strict:false).Version=="1.0.0" &&
            File.ReadAllText(Path.Combine(install,"settings.json"))=="keep-settings" &&
            File.ReadAllText(Path.Combine(install,"recording.wav"))=="keep-recording","equivalent path lost old package or user files");
    }
    finally { Directory.Delete(root,true); }
});
Test("Update and rollback leave identical in-use runtime files untouched", () =>
{
    string root=Path.Combine(Path.GetTempPath(),"karaoke-update-lock-"+Guid.NewGuid().ToString("N"));
    string install=Path.Combine(root,"install"),stage=Path.Combine(root,"stage");
    void Package(string directory,string version,string text)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,UpdatePackage.Executable),text);
        File.WriteAllText(Path.Combine(directory,"runtime.dll"),"identical-runtime");
        File.WriteAllText(Path.Combine(directory,UpdatePackage.ManifestName),JsonSerializer.Serialize(new PackageManifest(1,version,
            new[]{UpdatePackage.Executable,"runtime.dll"}.Select(name=>new PackageFile(name,UpdatePackage.Digest(Path.Combine(directory,name)))).ToList())));
    }
    try
    {
        Package(install,"1.0.0","old"); Package(stage,"1.0.5","new");
        string runtime=Path.Combine(install,"runtime.dll"); DateTime original=File.GetLastWriteTimeUtc(runtime);
        using(var inUse=new FileStream(runtime,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            UpdateInstaller.Replace(stage,install);
            Check(UpdatePackage.Validate(install).Version=="1.0.5","unchanged locked runtime blocked update");
            UpdateInstaller.Rollback(stage,install+Path.DirectorySeparatorChar);
            Check(UpdatePackage.Validate(install).Version=="1.0.0","unchanged locked runtime blocked rollback");
        }
        Check(File.GetLastWriteTimeUtc(runtime)==original,"identical runtime was rewritten");
    }
    finally { Directory.Delete(root,true); }
});
Test("Statistics require independent consent, clear on withdrawal and never include raw content", () =>
{
    string dir=Path.Combine(Path.GetTempPath(),"karaoke-usage-"+Guid.NewGuid().ToString("N"));
    try
    {
        var config=new UsageConfiguration("https://stats.example/api/usage","test operator","test region",30,"https://stats.example/privacy","test contact");
        var settings=new UserSettings {DisclaimerVersion=1,UsagePolicyId=config.PolicyId};
        using var client=new UsageClient(settings,true,dir,config);
        client.Count("record");client.Save(); Check(!Directory.Exists(dir),"disclaimer alone enabled collection");
        settings.UsageConsent=true;
        using(var opted=new UsageClient(settings,true,dir,config)) {opted.Count("record");opted.Count("https://private/song");opted.Save();}
        string file=Directory.EnumerateFiles(dir,"*.json").Single();string json=File.ReadAllText(file);
        Check(json.Contains("record") && !json.Contains("private") && !json.Contains("MicrophoneId"),"content entered allowlisted queue");
        settings.UsageConsent=false;client.Save();Check(!Directory.EnumerateFiles(dir,"*.json").Any(),"withdrawal left unsent statistics");
        string configuration=Path.Combine(dir,"config.json");File.WriteAllText(configuration,JsonSerializer.Serialize(config with{Region=""}));Check(UsageConfiguration.Load(configuration)==null,"incomplete privacy config allowed");
    }
    finally {if(Directory.Exists(dir))Directory.Delete(dir,true);}
});
Test("Manual feedback is independent of statistics and posts only explicit form fields", () =>
{
    var config=new UsageConfiguration("https://stats.example:8443/api/usage","test","test",30,"https://stats.example/privacy","test",90,true);
    var settings=new UserSettings();Check(!settings.UsageConsent,"statistics default changed");
    var handler=new FeedbackHandler();var client=new FeedbackClient(config,handler);
    var request=new FeedbackRequest(Guid.NewGuid(),"bug","test subject","test message",null,"0.4.0",true);
    Check(client.SendAsync(request,CancellationToken.None).GetAwaiter().GetResult()==request.Id,"feedback receipt lost");
    Check(handler.Address=="https://stats.example:8443/api/feedback","feedback endpoint did not preserve HTTPS port");
    using var doc=JsonDocument.Parse(handler.Body!);var names=doc.RootElement.EnumerateObject().Select(x=>x.Name).Order().ToArray();
    Check(names.SequenceEqual(new[]{"category","consent","contact","id","message","subject","version"}),"unexpected data sent with feedback");
    bool rejected=false;try{client.SendAsync(request with{Consent=false},CancellationToken.None).GetAwaiter().GetResult();}catch(ArgumentException){rejected=true;}
    Check(rejected && handler.Calls==1,"unconsented feedback sent");
    handler.Fail=true;rejected=false;try{client.SendAsync(request,CancellationToken.None).GetAwaiter().GetResult();}catch(System.Net.Http.HttpRequestException){rejected=true;}
    Check(rejected,"network failure reported as successful feedback");
    Check(!settings.UsageConsent,"manual feedback enabled statistics");
});
Test("Bundled service works without setup, preserves explicit overrides and rejects HTTP", () =>
{
    var bundled=UsageConfiguration.Load();
    Check(bundled!=null && bundled.Endpoint=="https://service.example.invalid/api/usage" && bundled.PrivacyUrl=="https://service.example.invalid/privacy" && bundled.FeedbackEndpoint.AbsoluteUri=="https://service.example.invalid/api/feedback" && bundled.FeedbackEnabled,"bundled HTTPS service unavailable");
    Check(bundled!.Region=="台灣" && bundled.RetentionDays==30 && bundled.FeedbackRetentionDays==90,"bundled privacy metadata incorrect");
    Check(!new UserSettings().UsageConsent,"bundled service enabled statistics without consent");
    string dir=Path.Combine(Path.GetTempPath(),"karaoke-service-"+Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(dir);string path=Path.Combine(dir,"usage-service.json");
        Check(UsageConfiguration.Load(path)==null,"explicit missing configuration fell back to another service");
        var custom=bundled with{Endpoint="https://custom.example:9443/api/usage",Region="test region"};
        File.WriteAllText(path,JsonSerializer.Serialize(custom));
        Check(UsageConfiguration.Load(path)==custom,"explicit custom service was replaced");
        File.WriteAllText(path,JsonSerializer.Serialize(custom with{Endpoint="http://custom.example/api/usage"}));
        Check(UsageConfiguration.Load(path)==null,"HTTP service accepted or silently replaced");
        File.WriteAllText(path,"broken json");Check(UsageConfiguration.Load(path)==null,"invalid explicit configuration silently replaced");
    }
    finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
});
Test("Negative decibels reduce amplitude without phase inversion and bottom mutes exactly", () =>
{
    foreach (double db in new[] { 0d, -20, -40, -50, -60, -70, MusicLevel.MinimumDb })
    {
        double expected = db <= MusicLevel.MinimumDb ? 0 : Math.Pow(10, db / 20);
        var controls = Unity(); controls.MusicGain = (float)(MusicLevel.ToPercent(db) / 100); controls.MusicMonitorGain = .25f;
        var mix = Mixer(0, .5f, controls, true); float[] samples = new float[16]; float own = 9;
        mix.MonitorSink = (data, _) => own = data[0]; mix.Read(samples, 0, samples.Length);
        Check(samples.All(x => x >= 0 && float.IsFinite(x)), "negative decibels inverted or poisoned audio");
        Check(Math.Abs(samples[0] - .5 * expected) < 1e-8, "decibel transfer function incorrect"); Near(own, .125f);
    }
    Check(MusicLevel.ToPercent(double.NaN) == 0 && MusicLevel.ToPercent(double.PositiveInfinity) == 0, "invalid decibel leaked gain");
    Check(MusicLevel.ToPercent(99) <= 150 && MusicLevel.ToPercent(-999) == 0, "decibel limits bypassed existing gain range");
});
Test("Decibel display converts legacy percentages without changing normal saved levels", () =>
{
    foreach (double percent in new[] { 0d, .1, .31622776601683794, 1, 56, 70, 100, 150 })
    {
        double converted = MusicLevel.ToPercent(MusicLevel.FromPercent(percent));
        Check(Math.Abs(converted - percent) < 1e-10, "legacy percentage level changed");
    }
    Check(MusicLevel.FromPercent(0) == MusicLevel.MinimumDb && MusicLevel.FromPercent(100) == 0, "mute or unity migration failed");
    Check(Math.Abs(MusicLevel.ToPercent(-50) - .31622776601683794) < 1e-12, "-50 dB is not the requested attenuation");
});
Test("Independent monitor settings preserve old gain, device IDs, consent and recordings", () =>
{
    string dir = Path.Combine(Path.GetTempPath(), "karaoke-monitor-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"MicrophoneId\":\"keep-mic\",\"OutputId\":\"keep-output\",\"MonitorId\":\"keep-headphones\",\"RecordingFolder\":\"keep-recordings\",\"SongPath\":\"keep.mp4\",\"MusicGain\":1,\"MasterGain\":80,\"UsageConsent\":false}");
        var saved = SettingsStore.Load(dir);
        Check(saved.MusicMonitorGain == null && saved.MusicGain == 1 && saved.MasterGain == 80, "legacy gain settings changed");
        saved.MusicMonitorGain = 0.1; SettingsStore.Save(saved, dir);
        var read = SettingsStore.Load(dir);
        Check(read.MusicMonitorGain == 0.1 && read.MusicGain == 1 && read.MasterGain == 80, "independent decimal gain did not persist");
        Check(read.MicrophoneId == "keep-mic" && read.OutputId == "keep-output" && read.MonitorId == "keep-headphones" && read.RecordingFolder == "keep-recordings" && read.SongPath == "keep.mp4" && !read.UsageConsent, "monitor preference changed unrelated user data");
    }
    finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
});
Test("Language and appearance preserve old settings and translate complete notices", () =>
{
    string dir=Path.Combine(Path.GetTempPath(),"karaoke-generation-"+Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(dir);File.WriteAllText(Path.Combine(dir,"settings.json"),"{\"MicrophoneId\":\"keep-id\",\"RecordingFolder\":\"keep-recordings\",\"UsageConsent\":false}");
        var settings=SettingsStore.Load(dir);Check(settings.MicrophoneId=="keep-id"&&settings.Theme=="dark","legacy defaults changed");
        settings.Language="en";settings.Theme="light";SettingsStore.Save(settings,dir);var read=SettingsStore.Load(dir);
        Check(read.Language=="en"&&read.Theme=="light"&&read.MicrophoneId=="keep-id"&&read.RecordingFolder=="keep-recordings"&&!read.UsageConsent,"appearance update lost existing fields");
        L.SetLanguage("en");Check(L.T("開始混音")=="Start mixing","English unavailable");Check(L.T("0 半音").Contains("semitone",StringComparison.OrdinalIgnoreCase),"formatted live status not translated");
        var config=UsageConfiguration.Load()!;string notice=L.T(config.Notice);
        Check(notice.Contains("operator",StringComparison.OrdinalIgnoreCase)&&!notice.Contains("統計營運者")&&!notice.Contains(new Uri(config.Endpoint).Host),"complete privacy summary missing or exposes backend");
        L.SetLanguage("zh-CN");Check(L.T("開始混音")=="开始混音","Simplified Chinese unavailable");
        L.SetLanguage("zh-TW");Check(L.T("開始混音")=="開始混音","Traditional Chinese restoration failed");
    }
    finally{L.SetLanguage("zh-TW");if(Directory.Exists(dir))Directory.Delete(dir,true);}
});
Test("Application identity survives upgrades, concurrent reads and corrupted primary recovery", () =>
{
    string dir=Path.Combine(Path.GetTempPath(),"karaoke-identity-"+Guid.NewGuid().ToString("N"));
    try
    {
        var identities=new ClientIdentity[8];
        Parallel.For(0,identities.Length,index=>identities[index]=ClientIdentityStore.LoadOrCreate(dir));
        var identity=identities[0];
        Check(identities.All(x=>x==identity)&&identity.ClientId!=Guid.Empty&&identity.Secret.Length==64,"identity race or malformed secret");
        File.WriteAllText(Path.Combine(dir,"recording.wav"),"recording sentinel");
        var settings=new UserSettings{MicrophoneId="preserve",RecordingFolder="recordings",MusicMonitorGain=.1};
        Check(settings.UpdateChannel=="stable"&&!settings.CheckUpdates,"new channel enabled checks or altered old defaults");
        settings.UpdateChannel="preview";SettingsStore.Save(settings,dir);
        Check(SettingsStore.Load(dir).UpdateChannel=="preview"&&ClientIdentityStore.LoadOrCreate(dir)==identity,"settings changed identity/channel");
        File.WriteAllText(Path.Combine(dir,"client-identity.json"),"{corrupt");
        Check(ClientIdentityStore.LoadOrCreate(dir)==identity,"corrupt identity silently changed ID");
        Check(File.ReadAllText(Path.Combine(dir,"recording.wav"))=="recording sentinel","identity recovery modified recordings");
    }
    finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
});
Test("Only an authenticated service response for this identity can trigger access revocation", () =>
{
    var identity=new ClientIdentity(Guid.NewGuid(),new string('A',64));
    var configuration=new UsageConfiguration("https://service.invalid/api/usage","operator","region",30,"https://service.invalid/privacy","contact");
    var handler=new AccessHandler(identity);
    using var access=new ClientAccess(configuration,identity,"1.1.0",handler);
    Check(access.RegisterAsync(default).GetAwaiter().GetResult() is {Banned:false,Unread:2},"registration receipt missing");
    Check(handler.Authenticated&&handler.Registered,"status request leaked/missed authorization");
    handler.Mode="ban";
    Check(access.GetStatusAsync(default).GetAwaiter().GetResult() is {Banned:true},"owned explicit ban ignored");
    foreach(string mode in new[]{"foreign","missing","wrong-type","invalid","offline","unauthorized","redirect","cancel"})
    {
        handler.Mode=mode;
        Check(access.GetStatusAsync(default).GetAwaiter().GetResult()==null,"ambiguous "+mode+" response treated as an owned ban");
    }
});
Test("A stalled status response body times out and does not block later service checks", () =>
{
    var identity=new ClientIdentity(Guid.NewGuid(),new string('B',64));
    var configuration=new UsageConfiguration("https://service.invalid/api/usage","operator","region",30,"https://service.invalid/privacy","contact");
    var handler=new AccessHandler(identity){Mode="stall"};
    using var access=new ClientAccess(configuration,identity,"1.1.0",handler);
    Check(access.GetStatusAsync(default).WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult()==null,"stalled response became a revocation");
    handler.Mode="ban";
    Check(access.GetStatusAsync(default).GetAwaiter().GetResult() is {Banned:true},"status checking did not recover after timeout");
});
Test("Extra microphone decibels boost voice, monitor and dry recording without changing music", () =>
{
    foreach(float db in new[]{6f,12f,20f})
    {
        var controls=Unity();controls.MicBoostDb=db;controls.MasterGain=.5f;controls.MonitorMic=true;
        var mix=Mixer(.01f,.2f,controls,true);float[] output=new float[12],monitor=[],dry=[];
        mix.MonitorSink=(v,n)=>monitor=v[..n];mix.RecordingSink=(_,_,v,n)=>dry=v[..n];
        mix.Read(output,2,8);float voice=.01f*MathF.Pow(10,db/20);
        Near(output[2],(voice+.2f)*.5f);Near(dry[0],voice);Near(monitor[0],voice*.5f+.2f);
        Near(mix.MusicPeak,.2f);Check(output[0]==0&&output[1]==0&&output[10]==0,"Offset boundaries overwritten");
        Check(!mix.MicBoostLimited,"Quiet input unexpectedly limited");
        controls.MicMuted=true;mix.Read(output,0,8);Near(output[0],.1f);Near(dry[0],0);Near(monitor[0],.2f);
    }
});
Test("Microphone boost limiter links stereo and never ducks the backing track", () =>
{
    var controls=Unity();controls.MicBoostDb=20;
    var mic=new ArraySamples([.8f,.2f,-.8f,-.2f],AudioFormat.Stereo);
    var mix=new MixProvider(mic,new Constant(.01f),controls,true);float[] result=new float[4],dry=[];
    mix.RecordingSink=(_,_,v,n)=>dry=v[..n];mix.Read(result,0,4);
    Near(dry[0],.98f);Near(dry[1],.245f);Near(dry[2],-.98f);Near(dry[3],-.245f);
    for(int i=0;i<4;i++)Near(result[i]-dry[i],.01f);
    Near(mix.MusicPeak,.01f);Check(mix.MicBoostLimited&&!mix.Limited,"Mic limiter did not protect its own signal");
});
Test("Microphone boost limiting is continuous across render callbacks and recovers without overshoot", () =>
{
    var wave=new float[48000];for(int i=0;i<wave.Length;i++)wave[i]=i<128?.8f:.001f;
    MixProvider New()=>new(new ArraySamples(wave,AudioFormat.Stereo),new Constant(0),new MixControls{MicGain=1,MicBoostDb=20,MasterGain=1},false);
    var whole=New();float[] expected=new float[wave.Length];whole.Read(expected,0,expected.Length);
    var split=New();float[] actual=new float[wave.Length];for(int i=0;i<actual.Length;i+=64)split.Read(actual,i,Math.Min(64,actual.Length-i));
    Check(expected.SequenceEqual(actual),"Block size changed limiter envelope");
    Check(actual.All(x=>float.IsFinite(x)&&Math.Abs(x)<=.98001f),"Limiter overshot full scale");
    Check(actual[128]<.002f&&actual[^1]>.0099f,"Limiter release did not recover predictably");
});
Test("Zero extra gain bypasses limiting and invalid boost values cannot create nonfinite output", () =>
{
    var controls=Unity();controls.MicBoostDb=20;var mix=Mixer(.8f,0,controls);float[] result=new float[8];mix.Read(result,0,8);
    Check(mix.MicBoostLimited,"Fixture did not limit");controls.MicBoostDb=0;mix.Read(result,0,8);
    Check(!mix.MicBoostLimited&&result.All(x=>x==.8f),"Zero gain retained attenuation");
    foreach(float db in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity,-20f,200f})
    {
        var test=Mixer(.001f,0,new MixControls{MicGain=1,MicBoostDb=db,MasterGain=1});test.Read(result,0,8);
        Near(result[0],db==200?.01f:.001f);Check(result.All(float.IsFinite),"Invalid setting escaped normalization");
    }
});
Test("Microphone boost defaults off for legacy settings and persists without replacing existing fields", () =>
{
    string folder=Path.Combine(Path.GetTempPath(),"KaraokeBoost-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
    try
    {
        File.WriteAllText(Path.Combine(folder,"settings.json"),"{\"MicGain\":73,\"MusicGain\":19,\"MicrophoneId\":\"existing-device\",\"EnvironmentConsent\":true}");
        var settings=SettingsStore.Load(folder);Check(settings.MicBoostDb==0,"Old settings unexpectedly boosted");settings.MicBoostDb=12;SettingsStore.Save(settings,folder);
        var saved=SettingsStore.Load(folder);Check(saved.MicBoostDb==12&&saved.MicGain==73&&saved.MusicGain==19&&saved.MicrophoneId=="existing-device"&&saved.EnvironmentConsent,"Saved fields changed");
        Check(File.Exists(Path.Combine(folder,"settings.json.bak")),"Atomic backup missing");
    }
    finally{Directory.Delete(folder,true);}
});

Test("Legacy gate settings default off and new values preserve existing preferences", () =>
{
    var old = JsonSerializer.Deserialize<UserSettings>("{\"MicGain\":83,\"MicBoostDb\":6,\"Theme\":\"light\"}")!;
    Check(!old.MicGateEnabled && old.MicGateThresholdDb == -45, "Legacy settings enabled gate or lost default threshold");
    var folder = Path.Combine(Path.GetTempPath(), "karaoke-gate-settings-" + Guid.NewGuid().ToString("N"));
    old.MicGateEnabled = true; old.MicGateThresholdDb = -53;
    SettingsStore.Save(old, folder);
    var loaded = SettingsStore.Load(folder);
    Check(loaded.MicGateEnabled && loaded.MicGateThresholdDb == -53 && loaded.MicGain == 83 && loaded.MicBoostDb == 6 && loaded.Theme == "light", "Gate save replaced an existing preference");
});
NoiseGateChecks.Run(Test);
MusicOffsetChecks.Run(Test);
Test("Vocal reverb preserves the dry track, has distinct tails, and clears on mute", () =>
{
    float[] impulse = new float[96000];
    impulse[0] = impulse[1] = .4f;
    double previousEnergy = 0;
    for (int preset = 0; preset <= 3; preset++)
    {
        var controls = Unity();
        controls.ReverbPreset = preset;
        controls.ReverbStrength = 100;
        controls.MonitorMic = true;
        float[] output = new float[impulse.Length], dry = new float[impulse.Length], monitor = new float[impulse.Length];
        int position = 0;
        var mixer = new MixProvider(new ArraySamples(impulse, AudioFormat.Stereo), new Constant(.1f), controls, true)
        {
            RecordingSink = (_, offset, input, count) => Array.Copy(input, 0, dry, offset, count),
            MonitorSink = (input, count) => Array.Copy(input, 0, monitor, position, count)
        };
        for (; position < output.Length; position += 480)
            mixer.Read(output, position, 480);

        Check(dry.SequenceEqual(impulse), "Reverb changed the dry recording");
        Check(monitor.SequenceEqual(output), "Vocal monitoring did not receive the same effects");
        Near(output[0], .5f);
        double energy = output.Skip(24000).Sum(value => Math.Pow(value - .1f, 2));
        if (preset == 0) Check(energy == 0, "Off altered the original mix");
        else Check(energy > previousEnergy && output.Skip(2000).Chunk(2).Any(frame => Math.Abs(frame[0] - frame[1]) > .001f), "Preset did not produce a distinct stereo tail");
        previousEnergy = energy;
        controls.MicMuted = true;
        float[] tail = new float[6000];
        mixer.MonitorSink = null;
        mixer.RecordingSink = null;
        mixer.Read(tail, 0, tail.Length);
        controls.MicMuted = false;
        mixer.Read(tail, 0, tail.Length);
        Check(tail.All(value => value == .1f), "A muted mic left old reverb when unmuted");
    }
});
Test("Percentage presentation preserves quiet levels and the existing boost dB contract", () =>
{
    var previous=System.Globalization.CultureInfo.CurrentCulture;
    try
    {
        System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
        Check(GainPresentation.PercentLabel(0)=="0%" && GainPresentation.PercentLabel(.01)=="0.01%" && GainPresentation.PercentLabel(70)=="70%" && GainPresentation.PercentLabel(150)=="150%", "Percent labels changed gain meaning");
        Check(GainPresentation.BoostLabel(0)=="+0%" && GainPresentation.BoostLabel(20)=="+900%", "Boost percentage endpoints changed");
        foreach(double db in new[]{0d,1,6,12,20}) Check(Math.Abs(GainPresentation.BoostDb(GainPresentation.ExtraPercent(db))-db)<1e-10,"Boost editor changed its wire value");
    }
    finally{System.Globalization.CultureInfo.CurrentCulture=previous;}
});
Console.WriteLine($"{passed}/{passed} tests passed");

sealed class Constant(float value) : ISampleProvider
{
    public WaveFormat WaveFormat => AudioFormat.Stereo;
    public int Read(float[] buffer, int offset, int count) { Array.Fill(buffer, value, offset, count); return count; }
}
sealed class ArraySamples(float[] samples, WaveFormat format) : ISampleProvider
{
    private int position;
    public WaveFormat WaveFormat => format;
    public int Read(float[] buffer, int offset, int count)
    { int read = Math.Min(count, samples.Length - position); Array.Copy(samples, position, buffer, offset, read); position += read; return read; }
}
sealed class FeedbackHandler : System.Net.Http.HttpMessageHandler
{
    public string? Body,Address;public int Calls;public bool Fail;
    protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken cancellationToken)
    {
        Calls++;Body=await request.Content!.ReadAsStringAsync(cancellationToken);Address=request.RequestUri!.AbsoluteUri;
        if(Fail)return new(System.Net.HttpStatusCode.ServiceUnavailable);
        using var doc=JsonDocument.Parse(Body);return new(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(JsonSerializer.Serialize(new{ticket=doc.RootElement.GetProperty("id").GetGuid()}),System.Text.Encoding.UTF8,"application/json")};
    }
}

sealed class AccessHandler(ClientIdentity identity) : System.Net.Http.HttpMessageHandler
{
    public string Mode="allowed";public bool Authenticated,Registered;
    protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken cancellationToken)
    {
        Authenticated=request.Headers.Authorization?.Parameter==identity.Secret && request.Headers.GetValues("X-Karaoke-Client").Single()==identity.ClientId.ToString() && request.RequestUri!.Scheme=="https" && !request.RequestUri.AbsoluteUri.Contains(identity.Secret);
        if(request.Method==System.Net.Http.HttpMethod.Post)
        {
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Registered=body.RootElement.GetProperty("clientId").GetGuid()==identity.ClientId&&body.RootElement.GetProperty("secret").GetString()==identity.Secret;
        }
        if(Mode=="cancel")throw new OperationCanceledException();
        if(Mode=="stall")return new(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StreamContent(new StalledStatusStream())};
        var status=Mode switch{"offline"=>System.Net.HttpStatusCode.ServiceUnavailable,"unauthorized"=>System.Net.HttpStatusCode.Unauthorized,"redirect"=>System.Net.HttpStatusCode.Redirect,_=>System.Net.HttpStatusCode.OK};
        string json=Mode switch
        {
            "foreign"=>JsonSerializer.Serialize(new{clientId=Guid.NewGuid(),banned=true}),
            "missing"=>"{\"banned\":true}",
            "wrong-type"=>JsonSerializer.Serialize(new{clientId=identity.ClientId,banned="true"}),
            "invalid"=>"not JSON",
            _=>JsonSerializer.Serialize(new{clientId=identity.ClientId,banned=Mode=="ban",unread=2})
        };
        return new(status){Content=new System.Net.Http.StringContent(json,System.Text.Encoding.UTF8,"application/json")};
    }
}

sealed class StalledStatusStream : Stream
{
    public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush() { }
    public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
    {await Task.Delay(Timeout.Infinite,cancellationToken);return 0;}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
}
