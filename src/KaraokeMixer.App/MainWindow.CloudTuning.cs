using System.Windows;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private CloudTuningWindow? cloudTuningWindow;
    private void CloudTuning_Click(object sender, RoutedEventArgs e)
    {
        if (closing || accessBlocked) return;
        if (cloudTuningWindow is not null) { cloudTuningWindow.Activate(); return; }
        cloudTuningWindow = new CloudTuningWindow(GetTuningState, ApplyTuningAsync) { Owner = this };
        cloudTuningWindow.Closed += (_, _) => cloudTuningWindow = null;
        cloudTuningWindow.Show();
    }
    private TuningState GetTuningState()
    {
        var s = GetRemoteState();
        return new TuningState { Revision = s.Revision, MicGain = s.MicGain, MicBoostDb = s.MicBoostDb, MicGateEnabled = s.MicGateEnabled, MicGateThresholdDb = s.MicGateThresholdDb, MicGateOpen = s.MicGateOpen, MicInputDb = s.MicInputDb, MusicGain = s.MusicGain, MusicMonitorGain = s.MusicMonitorGain, MasterGain = s.MasterGain, Echo = s.Echo, Key = s.Key, MicMute = s.MicMute, MusicMute = s.MusicMute, MonitorMic = s.MonitorMic, CanMonitor = s.CanMonitor, CanMusicMonitor = s.CanMusicMonitor, CanChangeKey = s.CanChangeKey, Busy = s.Busy, Running = s.Running };
    }
    private async Task<TuningState> ApplyTuningAsync(TuningCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (closing || accessBlocked || !TuningRules.ValidCommand(command)) throw new RemoteConflictException();
        await ApplyRemoteAsync(new RemoteCommand(command.Id, command.ExpectedRevision, command.Action, command.Value));
        return GetTuningState();
    }
}
