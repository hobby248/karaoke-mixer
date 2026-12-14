using System.Windows;
using KaraokeMixer.Audio;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private ChoirWindow? choirWindow;
    private bool choirOwnsPlayback;

    private void Choir_Click(object sender, RoutedEventArgs e)
    {
        if (closing || accessBlocked || updating) return;
        if (choirWindow is not null) { choirWindow.Activate(); return; }
        var window = new ChoirWindow(
            () => engine is { Running: true, Song: { } song }
                && LocalMode.IsChecked == true && songPath is not null && !song.IsPlaying
                && !string.IsNullOrEmpty((MonitorBox.SelectedItem as AudioDevice)?.Id) && KeySlider.Value == 0
                && !starting && !closing && !accessBlocked && !updating
                    ? (song, songPath) : null,
            SetChoirRouting) { Owner = this };
        choirWindow = window;
        window.Closed += (_, _) => { if (choirWindow == window) choirWindow = null; };
        window.Show();
    }

    private void SetChoirRouting(bool owns, bool guest)
    {
        choirOwnsPlayback = owns;
        if (engine is { } active) active.Controls.ChoirGuest = guest;
        SetRunningUi(engine?.Running == true);
    }
}
