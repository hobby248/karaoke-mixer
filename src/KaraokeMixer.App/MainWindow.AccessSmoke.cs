using System.Diagnostics;
using System.IO;
using KaraokeMixer.Audio;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    internal async Task RunAccessSmokeAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Assert(bool condition, string name)
        { if (!condition) throw new InvalidOperationException("Access smoke failed: " + name); checks.Add("PASS " + name); }
        string recordings = Path.Combine(directory, "synthetic-recordings");
        var recorder = new DualTrackRecorder(recordings);
        float[] mix = Enumerable.Repeat(.2f, 960).ToArray(), dry = Enumerable.Repeat(.1f, 960).ToArray();
        recorder.Enqueue(mix, 0, dry, mix.Length);
        string prefix = recorder.Prefix;
        engine = new AudioEngine(); // No StartAsync: this test never opens an audio device.
        var controls = engine.Controls;
        // Exercise the real in-flight recording guard without acquiring any microphone/device.
        finishingRecording = true;
        var elapsed = Stopwatch.StartNew();
        Task revoke = RevokeAccessAsync();
        await Task.Delay(150);
        Assert(accessBlocked && !closing && !revoke.IsCompleted, "revocation waits for in-flight recording finalization");
        Assert(!StartButton.IsEnabled && !RecordButton.IsEnabled && GetRemoteState().Busy, "desktop and remote controls cannot start new work after revocation");
        MasterGain.Value = 100; MusicMonitorGain.Value = 0;
        ApplyControls();
        Assert(controls.MasterGain == 0 && controls.MusicMonitorGain == 0 && controls.MicMuted && controls.MusicMuted,
            "local control changes cannot undo the revocation mute while a recording is being saved");
        await Task.Run(recorder.Dispose);
        finishingRecording = false;
        await revoke;
        Assert(closing && elapsed.Elapsed.TotalSeconds >= 9.9, "confirmed revocation closes after a ten-second notice");
        Assert(File.Exists(prefix + "-mix.wav") && File.Exists(prefix + "-mic.wav") && !File.Exists(prefix + ".recording.json"), "both synthetic recordings are finalized before exit");
        using var mixed = new NAudio.Wave.WaveFileReader(prefix + "-mix.wav");
        using var microphone = new NAudio.Wave.WaveFileReader(prefix + "-mic.wav");
        Assert(mixed.Length == microphone.Length && mixed.Length == 1920, "finalized recordings retain matching audio payloads");
        File.WriteAllLines(Path.Combine(directory, "access-checks.txt"), checks);
    }
}
