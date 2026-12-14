using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KaraokeMixer.Audio;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private static UsageConfiguration SmokeConfig() => new("https://service.example.invalid/api/usage","Test","台灣",30,"https://service.example.invalid/privacy","Demo",90,true);
    internal void RunUiSmoke(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Assert(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("UI smoke failed: " + name);
            checks.Add("PASS " + name);
        }
        Title += " [UI smoke]";
        Assert(AccompanimentPanel.Visibility == Visibility.Visible && BrowserPanel.Visibility == Visibility.Collapsed && LocalPanel.Visibility == Visibility.Collapsed, "built-in accompaniment on launch");
        Assert(DriverButton.IsEnabled, "driver setup is reachable before mixing");
        Assert(!StopButton.IsEnabled && StartButton.IsEnabled, "safe idle buttons");
        Assert(!RecordButton.IsEnabled && RecordFolderButton.IsEnabled, "recording needs active mixer and folder is configurable");
        Assert(KeySlider.Minimum == -12 && KeySlider.Maximum == 12 && KeySlider.IsSnapToTickEnabled,"key range uses integer semitones");
        Assert(RustKey.IsChecked == false && RustKey.IsEnabled, "Rust pitch is opt-in");
        Assert(RustMix.IsChecked == false && RustMix.IsEnabled, "Rust mixer is opt-in");
        RustMix.IsChecked = true;
        Assert(RustMix.IsChecked == MixProvider.RustAvailable && RustKey.IsChecked == false, "Rust mixing independent of pitch");
        RustKey.IsChecked = true;
        Assert(RustKey.IsChecked == PitchSource.RustAvailable, "Rust checkbox reflects loaded module");
        SetRunningUi(true);
        Assert(!RustMix.IsEnabled && !RustKey.IsEnabled, "cannot change DSP midstream");
        SetRunningUi(false);
        RustMix.IsChecked = false;
        RustKey.IsChecked = false;
        Assert(VersionLabel.Text.Contains("阿Q x Codex"),"author and version visible");
        Assert(!settings.UsageConsent,"statistics default off");
        var policy = new PolicyWindow(new UserSettings(),false) { Owner=this,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-22000,Top=-22000 };
        policy.Show();policy.UpdateLayout();UiSnapshot.Save((FrameworkElement)policy.Content,policy.Background,Path.Combine(directory,"policy.png"));policy.Close();
        var privacyConfig=SmokeConfig();
        Assert(!privacyConfig.Notice.Contains(privacyConfig.Endpoint) && !privacyConfig.Notice.Contains(privacyConfig.PrivacyUrl),"privacy summary omits connection addresses");
        var privacy=new ServicePrivacyWindow(privacyConfig){Owner=this,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-22000,Top=-22000};
        privacy.Show();privacy.UpdateLayout();
        var privacyText=((System.Windows.Controls.TextBox)privacy.Content).Text;
        Assert(privacyText.Contains(privacyConfig.Operator) && privacyText.Contains(privacyConfig.Region) && !privacyText.Contains(new Uri(privacyConfig.Endpoint).Host),"complete privacy notice is readable inside app without NAS hostname");
        UiSnapshot.Save((FrameworkElement)privacy.Content,privacy.Background,Path.Combine(directory,"service-privacy.png"));privacy.Close();
        var feedback=new FeedbackWindow(configuration:SmokeConfig(),offline:true,storeFolder:Path.Combine(directory,"support")){Owner=this,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-22000,Top=-22000};
        feedback.Show();feedback.RunSmoke(directory);feedback.Close();Assert(true,"manual feedback requires content and independent consent; UI renders without network");
        MicGain.Value = 112;
        Assert(MicValue.Text == "112%", "gain labels follow sliders");
        MicGain.Value = 100;
        Assert(MicBoost.Value==0&&GetRemoteState().MicBoostDb==0,"extra microphone gain starts at zero");
        MicBoost.Value=12;ApplyControls();Assert(MicBoostValue.Text=="+298.11%"&&GetRemoteState().MicBoostDb==12,"desktop boost is reflected in phone state");
        long boostRevision=GetRemoteState().Revision;MicBoost.Value=20;ApplyControls();Assert(GetRemoteState().Revision>boostRevision&&MicBoostValue.Text=="+900%","boost changes advance remote revision within bounded range");
        Assert(MusicGain.Value==70,"microphone boost leaves accompaniment untouched");
        MicBoost.Value=0;ApplyControls();

        Assert(MusicOffset.Value == 0 && GetRemoteState().MusicOffsetMs == 0, "audience music offset defaults to zero");
        long offsetRevision = GetRemoteState().Revision;
        MusicOffsetInput.Text = "150";MusicOffsetInput.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)!.UpdateSource();
        Assert(MusicOffset.Value == 150 && MusicOffsetValue.Text == "150 ms" && GetRemoteState().MusicOffsetMs == 150 && GetRemoteState().Revision > offsetRevision, "direct millisecond input synchronizes phone state and revision");
        MusicOffsetInput.Text = "150.5";MusicOffsetInput.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)!.UpdateSource();
        Assert(MusicOffset.Value == 151 && GetRemoteState().MusicOffsetMs == 151, "fractional direct input normalizes to whole milliseconds");
        Assert(Math.Abs(MusicMonitorGain.Value - 56) < 1e-9 && MicBoost.Value == 0, "offset leaves monitor volume and microphone untouched");
        MusicOffsetReset_Click(this, new RoutedEventArgs());
        Assert(MusicOffset.Value == 0 && MusicOffsetValue.Text == "0 ms", "audience offset reset restores zero");

        Assert(!AdvancedTuning.IsExpanded, "advanced controls are collapsed on launch");
        NavDevices.IsChecked = true;UpdateLayout();
        Assert(DevicesPage.IsVisible && !MixerPage.IsVisible && DriverButton.IsVisible, "device setup is reachable through sidebar");
        NavRecordings.IsChecked = true;UpdateLayout();
        Assert(RecordingsPage.IsVisible && RecordFolderButton.IsVisible, "recording files and folder controls remain reachable");
        NavSettings.IsChecked = true;UpdateLayout();
        Assert(SettingsPage.IsVisible && UpdateButton.IsVisible && CloudTuningButton.IsVisible, "remote assistance and support remain reachable");
        NavMixer.IsChecked = true;UpdateLayout();
        Assert(MixerPage.IsVisible && MusicGain.Value == 70 && MusicMonitorGain.Value == 56, "navigation preserves mixer values");
        MusicGain.Value=.32;MusicMonitorGain.Value=.1;
        Assert(MusicValue.Text==MusicPercentLabel(.3) && MusicMonitorValue.Text==MusicPercentLabel(.1) &&
            GetRemoteState().MusicGain==.32 && GetRemoteState().MusicMonitorGain==.1, "one-decimal display preserves underlying gain");
        MusicGainInput.Text = "40.";
        MusicGainInput.Text = "40.2195";
        MusicMonitorInput.Text = "30.3185";
        Assert(MusicGain.Value==40.2195 && MusicMonitorGain.Value==30.3185 &&
            MusicValue.Text==MusicPercentLabel(40.2) && MusicMonitorValue.Text==MusicPercentLabel(30.3) &&
            MusicGainInput.Text=="40.2195", "both music inputs update live while preserving typed text");
        MusicMonitorInput.Text = "151";
        Assert(MusicMonitorGain.Value==30.3185, "invalid input leaves the latest valid gain in place");
        MusicInput_LostFocus(MusicGainInput, new RoutedEventArgs());
        MusicInput_LostFocus(MusicMonitorInput, new RoutedEventArgs());
        Assert(MusicGainInput.Text==40.2.ToString("0.#") && MusicMonitorInput.Text==30.3.ToString("0.#") &&
            MusicGain.Value==40.2195 && MusicMonitorGain.Value==30.3185, "leaving either field rounds the display only");
        MusicGain.Value=100;MusicMonitorGain.Value=0;
        Assert(GetRemoteState().MusicGain==100 && GetRemoteState().MusicMonitorGain==0 && MusicMonitorValue.Text=="0%", "100 percent means unity and zero means exact silence");
        engine = new AudioEngine();
        try
        {
            Assert(MusicReverbPreset.SelectedIndex == 0 && !MusicReverbStrength.IsEnabled, "music reverb defaults off");
            MusicReverbPreset.SelectedIndex = 1;
            MusicReverbStrength.Value = 24;
            Assert(engine.Controls.MusicReverbPreset == 1 && engine.Controls.MusicReverbStrength == 24 &&
                engine.Controls.ReverbPreset == 0 && MusicReverbStrength.IsEnabled, "music reverb applies live without changing voice");
            MusicReverbPreset.SelectedIndex = 0;
            MusicGain.Value=.32;MusicMonitorGain.Value=56;MicBoost.Value=12;ApplyControls();
            Assert(Math.Abs(engine.Controls.MusicGain-.0032f)<1e-8 && Math.Abs(engine.Controls.MusicMonitorGain-.56f)<1e-8 && engine.Controls.MicBoostDb==12, "percent sliders preserve exact engine gain units without opening audio devices");
        }
        finally { engine.Dispose();engine=null; }
        MusicGain.Value=70;MusicMonitorGain.Value=56;MicBoost.Value=0;
        Start_Click(this, new RoutedEventArgs());
        Assert(engine == null && StatusLabel.Text.Contains("麥克風"), "missing device blocks capture with a clear error");
        StateLabel.Text = "尚未啟動";
        StatusLabel.Text = "介面驗證畫面；裝置名稱為測試資料。";
        SetDevices(MicBox, [new AudioDevice("test-mic", "麥克風（介面驗證）")], null);
        SetDevices(OutputBox, [new AudioDevice("test-cable", "CABLE Input（介面驗證）")], null);
        SetDevices(MonitorBox, [new AudioDevice("test-headphones", "耳機（介面驗證）")], null);
        BrowserBox.ItemsSource = new[] { new BrowserProcess(1234, "瀏覽器（介面驗證）") };
        BrowserBox.SelectedIndex = 0;
        Snapshot(Path.Combine(directory, "browser.png"));
        ExternalMode.IsChecked = true;
        Assert(BrowserPanel.Visibility == Visibility.Visible && AccompanimentPanel.Visibility == Visibility.Collapsed, "external browser mode preserved");
        Assert(!MusicMonitorGain.IsEnabled && !GetRemoteState().CanMusicMonitor,"external browser direct playback does not advertise independent monitoring");
        BrowserMode.IsChecked = true;
        Assert(BrowserPitch.IsChecked==true && MusicMonitorGain.IsEnabled && GetRemoteState().CanMusicMonitor,"built-in separate-monitor compatibility mode is enabled by default");
        var browserToClose = new AccompanimentWindow(Path.Combine(directory, "stop-browser-profile"), "about:blank");
        bool browserClosed = false;
        browserToClose.Closed += (_, _) => { browserClosed = true; accompanimentWindow = null; };
        accompanimentWindow = browserToClose;
        engine = new AudioEngine();
        SetRunningUi(true);
        StopButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(browserClosed && accompanimentWindow == null && engine == null && StartButton.IsEnabled,
            "Stop Mixing ends the session and closes the built-in browser");
        var driver = new DriverSetupWindow { Owner = this, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000 };
        driver.Show();
        driver.UpdateLayout();
        UiSnapshot.Save((FrameworkElement)driver.Content, driver.Background, Path.Combine(directory, "driver-setup.png"));
        driver.Close();
        LocalMode.IsChecked = true;
        Assert(LocalPanel.Visibility == Visibility.Visible && BrowserPanel.Visibility == Visibility.Collapsed, "local mode switches panels");
        Assert(!PlayButton.IsEnabled, "playback disabled before a session");
        Snapshot(Path.Combine(directory, "local.png"));
        AdvancedTuning.IsExpanded=true;UpdateLayout();AdvancedTuning.BringIntoView();UpdateLayout();Snapshot(Path.Combine(directory,"monitor-controls.png"));AdvancedTuning.IsExpanded=false;MainScroll.ScrollToTop();
        Assert(ReverbPreset.SelectedIndex == 0 && !ReverbStrength.IsEnabled && ReverbStrength.Value == 30, "vocal reverb is off by default");
        ReverbPreset.SelectedIndex = 2;
        ReverbStrength.Value = 45;
        Assert(ReverbStrength.IsEnabled && ReverbPreset.Items.Count == 4, "space presets enable independent strength");
        AdvancedTuning.IsExpanded = true;
        MusicReverbPreset.SelectedIndex = 1;
        UpdateLayout();
        ReverbPreset.BringIntoView();
        UpdateLayout();
        Snapshot(Path.Combine(directory, "vocal-reverb.png"));
        MusicReverbPreset.SelectedIndex = 0;
        ReverbPreset.SelectedIndex = 0;
        MainScroll.ScrollToBottom();UpdateLayout();Snapshot(Path.Combine(directory,"recording-key.png"));MainScroll.ScrollToTop();
        Width = MinWidth;
        Height = MinHeight;
        UpdateLayout();
        Assert(StartButton.ActualWidth >= 100 && StopButton.ActualWidth > 0, "start and stop remain available at minimum size");
        Snapshot(Path.Combine(directory, "minimum.png"));
        File.WriteAllLines(Path.Combine(directory, "ui-checks.txt"), checks);
    }

    private void Snapshot(string path)
    {
        UpdateLayout();
        var visual = (FrameworkElement)Content;
        UiSnapshot.Save(visual, Background, path);
    }
}

internal static class UiSnapshot
{
    public static void Save(FrameworkElement visual, Brush background, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(0, 0, visual.ActualWidth, visual.ActualHeight);
            context.DrawRectangle(background, null, bounds);
            context.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.Fill }, null, bounds);
        }
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
