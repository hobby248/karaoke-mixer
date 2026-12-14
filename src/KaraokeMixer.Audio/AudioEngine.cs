using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace KaraokeMixer.Audio;

public sealed record StartOptions(string MicrophoneId, string OutputId, string? MonitorId, int? BrowserId, string? SongPath, ISampleProvider? BrowserPcm = null, bool UseRustPitch = false, bool UseRustMixer = false);
public sealed record AudioRuntimeDiagnostics(WaveFormat? Microphone,WaveFormat? Output,WaveFormat? Monitor,
    int? MicrophoneUnderruns,int? MicrophoneOverruns,int? MonitorUnderruns,int? MonitorOverruns,
    int? BrowserUnderruns,int? BrowserOverruns);

public sealed class AudioEngine : IDisposable
{
    private readonly List<MMDevice> devices = [];
    private WasapiCapture? microphone;
    private ProcessLoopbackCapture? browser;
    private WasapiOut? output, monitor;
    private LiveInput? microphoneInput, monitorInput;
    private BrowserPcmBuffer? browserInput;
    private WaveFormat? outputFormat, monitorFormat;
    private bool disposing;
    private readonly object recordGate = new();
    private DualTrackRecorder? recording;
    public DualTrackRecorder? Recording { get { lock (recordGate) return recording; } }
    public event Action<Exception>? RecordingFailed;
    private PitchSource? browserPitch;
    public bool? UsesRustPitch => Song?.UsesRustPitch ?? browserPitch?.UsesRust;
    public SongSource? Song { get; private set; }
    public MixProvider? Mixer { get; private set; }
    public MixControls Controls { get; } = new();
    public event Action<Exception>? Failed;
    public bool Running { get; private set; }

    public async Task StartAsync(StartOptions options)
    {
        if (Running || microphone != null) throw new InvalidOperationException("請先停止混音。");
        if (options.OutputId == options.MonitorId) throw new InvalidOperationException("耳機監聽與 Discord 輸出不可使用同一裝置。");
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice Device(string id) { var device = enumerator.GetDevice(id); devices.Add(device); return device; }
            var micDevice = Device(options.MicrophoneId);
            var outputDevice = Device(options.OutputId);
            microphone = new WasapiCapture(micDevice, false, 20);
            var micSource = new LiveInput(microphone.WaveFormat);
            microphoneInput = micSource;browserInput=options.BrowserPcm as BrowserPcmBuffer;
            try { using var metadata=outputDevice.AudioClient;outputFormat=metadata.MixFormat; } catch { outputFormat=null; }
            microphone.DataAvailable += (_, e) => micSource.Add(e.Buffer, e.BytesRecorded);
            microphone.RecordingStopped += (_, e) => { if (e.Exception != null) OnFailure(e.Exception); };

            ISampleProvider music;
            if (options.BrowserPcm != null) music = browserPitch = new PitchSource(options.BrowserPcm, () => Controls.Key, options.UseRustPitch);
            else if (options.BrowserId is int pid)
            {
                browser = new ProcessLoopbackCapture(pid);
                var source = new LiveInput(browser.WaveFormat);
                browser.DataAvailable += source.Add;
                browser.Failed += OnFailure;
                music = source;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.SongPath)) throw new InvalidOperationException("請先選擇歌曲。");
                Song = new SongSource(options.SongPath, () => Controls.Key, options.UseRustPitch);
                music = Song;
            }
            Mixer = new MixProvider(micSource, music, Controls, options.BrowserId == null || options.BrowserPcm != null, options.UseRustMixer);
            Mixer.RecordingSink = (mix, offset, dry, count) => { lock (recordGate) recording?.Enqueue(mix, offset, dry, count); };
            if (options.MonitorId != null)
            {
                var sink = new LiveInput(AudioFormat.Stereo);
                monitorInput=sink;
                byte[] bytes = [];
                Mixer.MonitorSink = (samples, count) =>
                {
                    if (bytes.Length < count * 4) bytes = new byte[count * 4];
                    Buffer.BlockCopy(samples, 0, bytes, 0, count * 4);
                    sink.Add(bytes, count * 4);
                };
                var monitorDevice=Device(options.MonitorId);
                try { using var metadata=monitorDevice.AudioClient;monitorFormat=metadata.MixFormat; } catch { monitorFormat=null; }
                monitor = new WasapiOut(monitorDevice, AudioClientShareMode.Shared, true, 40);
                monitor.PlaybackStopped += (_, e) => { if (e.Exception != null) OnFailure(e.Exception); };
                monitor.Init(sink.ToWaveProvider());
            }
            output = new WasapiOut(outputDevice, AudioClientShareMode.Shared, true, 40);
            output.PlaybackStopped += (_, e) => { if (e.Exception != null) OnFailure(e.Exception); };
            output.Init(Mixer.ToWaveProvider());
            microphone.StartRecording();
            if (browser != null) await browser.StartAsync();
            output.Play();
            monitor?.Play();
            Running = true;
        }
        catch { Dispose(); throw; }
    }

    private void OnFailure(Exception error) { if (!disposing) Failed?.Invoke(error); }
    public AudioRuntimeDiagnostics Diagnostics() => new(microphone?.WaveFormat,outputFormat,monitorFormat,
        microphoneInput?.UnderflowBlocks,microphoneInput?.DroppedBlocks,monitorInput?.UnderflowBlocks,
        monitorInput?.DroppedBlocks,browserInput?.Underruns,browserInput?.Overruns);
    public void StartRecording(string folder)
    {
        lock(recordGate) { if(!Running || disposing || recording != null) throw new InvalidOperationException("請先開始混音，並停止前一段錄音。"); }
        DualTrackRecorder? candidate = new DualTrackRecorder(folder);
        try
        {
            lock (recordGate)
            {
                if (!Running || disposing || recording != null) throw new InvalidOperationException("請先開始混音，並停止前一段錄音。");
                candidate.Failed += error => RecordingFailed?.Invoke(error);
                recording = candidate; candidate = null;
            }
        }
        finally { candidate?.Dispose(); }
    }
    public void StopRecording()
    {
        DualTrackRecorder? old;
        lock (recordGate) { old = recording; recording = null; }
        old?.Dispose();
    }

    public void Dispose()
    {
        if (disposing) return;
        disposing = true;
        Running = false;
        // Stop readers before releasing providers. Always attempt every resource.
        var actions = new Action[] { () => output?.Stop(), () => monitor?.Stop(), () => output?.Dispose(), () => monitor?.Dispose(),
            () => browser?.Dispose(), () => microphone?.Dispose(), () => Song?.Dispose() };
        foreach (var action in actions) { try { action?.Invoke(); } catch (Exception) { /* Continue releasing remaining devices. */ } }
        try { StopRecording(); } catch (Exception error) { RecordingFailed?.Invoke(error); }
        foreach (var device in devices) { try { device.Dispose(); } catch (Exception) { } }
        devices.Clear();
        output = null; monitor = null; browser = null; browserPitch = null; microphone = null; Song = null; Mixer = null;
    }
}
