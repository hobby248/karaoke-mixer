using System.Windows;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private void TuningPreset_Click(object sender, RoutedEventArgs e)
    {
        if (closing || accessBlocked || updating) return;
        new TuningPresetWindow(CaptureTuningPreset, ApplyTuningPreset) { Owner = this }.ShowDialog();
    }

    private TuningPreset CaptureTuningPreset() => new(MicGain.Value, MicBoost.Value, MicGateEnabled.IsChecked == true,
        MicGateThreshold.Value, MusicGain.Value, MusicMonitorGain.Value, MasterGain.Value, EchoAmount.Value,
        (int)KeySlider.Value, (int)MusicOffset.Value);

    private string? ApplyTuningPreset(TuningPreset preset)
    {
        if (engine is not null || starting || finishingRecording || updating || closing || accessBlocked)
            return "請先停止混音及錄音，再套用調音碼。";
        if (preset.Key != 0 && ExternalMode.IsChecked == true)
            return "這組調音碼有升降 Key。請先選擇內建瀏覽器或本機歌曲。";

        MicGain.Value = preset.Mic;
        MicBoost.Value = preset.BoostDb;
        MicGateEnabled.IsChecked = preset.Gate;
        MicGateThreshold.Value = preset.GateDb;
        MusicGain.Value = preset.Music;
        MusicMonitorGain.Value = preset.Monitor;
        MasterGain.Value = preset.Master;
        EchoAmount.Value = preset.Echo;
        KeySlider.Value = preset.Key;
        MusicOffset.Value = preset.Offset;
        ApplyControls();
        StatusLabel.Text = L.T("已套用離線調音碼。");
        SaveSettings();
        return null;
    }
}
