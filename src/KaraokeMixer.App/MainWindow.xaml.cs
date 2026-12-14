using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KaraokeMixer.Audio;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace KaraokeMixer.App;

/// <summary>Interaction logic for MainWindow.xaml.</summary>
public partial class MainWindow : Window
{
    private AudioEngine? engine;
    private AccompanimentWindow? accompanimentWindow;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly bool smoke;
    private bool initialized, closing, starting;
    private bool applyingMusicInput;
    private int sessionGeneration;
    private string? songPath;
    private int? browserId;
    private DateTime lastProcessCheck;
    private DateTime micBoostLimitedUntil;
    private UserSettings settings = new();

    public MainWindow(bool smoke = false)
    {
        this.smoke = smoke;
        InitializeComponent();
        initialized = true;
        if (!smoke)
        {
            try { settings = SettingsStore.Load(); }
            catch (Exception error) { StatusLabel.Text = "設定讀取失敗，改用預設值：" + error.Message; }
            MicGain.Value = SafeValue(settings.MicGain, 150, 100);
            MicBoost.Value = SafeValue(settings.MicBoostDb, 20, 0);
            MicGateThreshold.Value = double.IsFinite(settings.MicGateThresholdDb) ? Math.Clamp(settings.MicGateThresholdDb, -80, -10) : -45;
            MicGateEnabled.IsChecked = settings.MicGateEnabled;
            double musicPercent = SafeValue(settings.MusicGain, 150, 70);
            MusicGain.Value = musicPercent;
            MusicOffset.Value = Math.Clamp(settings.MusicOffsetMs, 0, 2000);
            MasterGain.Value = SafeValue(settings.MasterGain, 100, 80);
            // Match the previous local-monitor level when opening settings from v1.0.0.
            MusicMonitorGain.Value = SafeValue(settings.MusicMonitorGain ?? musicPercent * MasterGain.Value / 100, 150, 56);
            EchoAmount.Value = SafeValue(settings.Echo, 40, 0);
            ReverbStrength.Value = Math.Clamp(settings.ReverbStrength, 0, 100);
            ReverbPreset.SelectedIndex = Math.Clamp(settings.ReverbPreset, 0, 3);
            MusicReverbStrength.Value = Math.Clamp(settings.MusicReverbStrength, 0, 100);
            MusicReverbPreset.SelectedIndex = Math.Clamp(settings.MusicReverbPreset, 0, 3);
            MonitorMic.IsChecked = settings.MonitorMic;
            songPath = settings.SongPath;
            if (songPath != null) SongLabel.Text = Path.GetFileName(songPath);
            LocalMode.IsChecked = settings.LocalSource;
            BrowserMode.IsChecked = !settings.LocalSource && settings.UseAccompanimentWindow;
            ExternalMode.IsChecked = !settings.LocalSource && !settings.UseAccompanimentWindow;
            Loaded += (_, _) => RefreshDevices();
        }
        ShowPage("mixer");
        ApplyControls();
        UpdateMusicMonitorUi();
        InitializeFeatures();
        timer.Tick += (_, _) => UpdateMeters();
        timer.Start();
    }

    private static double SafeValue(double value, double maximum, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, maximum) : fallback;
    private void RefreshDevices()
    {
        try
        {
            string? mic = (MicBox.SelectedItem as AudioDevice)?.Id ?? settings.MicrophoneId;
            string? output = (OutputBox.SelectedItem as AudioDevice)?.Id ?? settings.OutputId;
            string? monitor = (MonitorBox.SelectedItem as AudioDevice)?.Id ?? settings.MonitorId;
            int? process = (BrowserBox.SelectedItem as BrowserProcess)?.Id;
            var renders = DeviceCatalog.List(DataFlow.Render);
            bool Cable(AudioDevice device) => device.Name.Contains("CABLE", StringComparison.OrdinalIgnoreCase);
            var cables = renders.Where(d => Cable(d) && d.Name.Contains("Input", StringComparison.OrdinalIgnoreCase)).ToArray();
            SetDevices(MicBox, DeviceCatalog.List(DataFlow.Capture)
                .Where(d => !Cable(d) && !d.Name.Contains("Sonar - Stream", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.Name.Contains("Virtual Audio", StringComparison.OrdinalIgnoreCase)).ToArray(), mic);
            SetDevices(OutputBox, cables, output);
            SetDevices(MonitorBox, new[] { new AudioDevice("", "不使用監聽") }.Concat(renders.Where(d => !Cable(d))).ToArray(), monitor);
            BrowserBox.ItemsSource = DeviceCatalog.Browsers();
            BrowserBox.SelectedItem = BrowserBox.Items.OfType<BrowserProcess>().FirstOrDefault(p => p.Id == process);
            if (BrowserBox.SelectedIndex < 0 && BrowserBox.Items.Count > 0) BrowserBox.SelectedIndex = 0;
            StatusLabel.Text = cables.Length == 0 ? "未偵測到 VB-CABLE。按「安裝音訊驅動」啟動隨附的官方安裝程式。" : "裝置已更新。確認 Discord 輸入為 CABLE Output。";
        }
        catch (Exception error) { ShowError("音訊裝置偵測失敗：" + error.Message); }
    }
    private static void SetDevices(ComboBox box, IReadOnlyList<AudioDevice> devices, string? selected)
    {
        box.ItemsSource = devices;
        box.SelectedItem = devices.FirstOrDefault(d => d.Id == selected) ?? devices.FirstOrDefault();
    }
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshDevices();
    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        bool local = LocalMode.IsChecked == true;
        LocalPanel.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        BrowserPanel.Visibility = ExternalMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AccompanimentPanel.Visibility = BrowserMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RustKey.IsEnabled = ExternalMode.IsChecked != true && engine == null;
        if (KeySlider != null) { KeySlider.IsEnabled = ExternalMode.IsChecked != true; if (!KeySlider.IsEnabled) KeySlider.Value = 0; }
        UpdateMusicMonitorUi();
    }
    private void RustMix_Checked(object sender, RoutedEventArgs e)
    {
        if (MixProvider.RustAvailable) return;
        RustMix.IsChecked = false;
        StatusLabel.Text = L.T("Rust 混音模組無法載入，已改用 C# 混音。");
    }
    private void RustKey_Checked(object sender, RoutedEventArgs e)
    {
        if (PitchSource.RustAvailable) return;
        RustKey.IsChecked = false;
        StatusLabel.Text = L.T("Rust 模組無法載入，已改用 C# 升降 Key。");
    }
    private void BrowserOptions_Changed(object sender, RoutedEventArgs e) => UpdateMusicMonitorUi();
    private void UpdateMusicReverbHint()
    {
        bool direct = ExternalMode.IsChecked == true || (BrowserMode.IsChecked == true && BrowserPitch.IsChecked != true);
        MusicReverbHint.Visibility = direct && MusicReverbPreset.SelectedIndex > 0 && MusicReverbStrength.Value > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }
    private void UpdateMusicMonitorUi()
    {
        UpdateMusicReverbHint();
        bool separate = LocalMode.IsChecked == true || BrowserMode.IsChecked == true && BrowserPitch.IsChecked == true;
        bool noHeadphones = engine?.Running == true && string.IsNullOrEmpty((MonitorBox.SelectedItem as AudioDevice)?.Id);
        MusicMonitorGain.IsEnabled = MusicMonitorInput.IsEnabled = separate && !noHeadphones;
        RefreshMixSummary();
        MusicMonitorHint.Text = noHeadphones ? "未選擇耳機，個人伴奏監聽未啟用。" : separate
            ? "自己的伴奏音量不影響聽眾或錄音。"
            : "此模式由瀏覽器直接出聲。請改用內建相容模式或本機歌曲，才能分開調整自己與聽眾音量。";
    }
    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("音訊與影片|*.mp3;*.wav;*.m4a;*.mp4;*.aac;*.wma;*.aiff;*.aif;*.flac;*.wmv;*.mov;*.avi|所有檔案|*.*"), CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) { localVideo?.Close(); songPath = dialog.FileName; SongLabel.Text = Path.GetFileName(songPath); }
    }
    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (starting || engine != null || finishingRecording || accessBlocked) return;
        starting = true;
        int generation = ++sessionGeneration;
        AudioEngine? session = null;
        try
        {
            if (MicBox.SelectedItem is not AudioDevice mic) throw new InvalidOperationException("請選擇實體麥克風。");
            if (OutputBox.SelectedItem is not AudioDevice output) throw new InvalidOperationException("請先安裝 VB-CABLE，再按重新偵測。");
            bool local = LocalMode.IsChecked == true;
            bool builtIn = BrowserMode.IsChecked == true;
            bool pcmMode = builtIn && (BrowserPitch.IsChecked == true || KeySlider.Value != 0 || RustKey.IsChecked == true);
            if (pcmMode) BrowserPitch.IsChecked = true;
            BrowserPcmBuffer? browserPcm = null;
            int? pid = local ? null : (BrowserBox.SelectedItem as BrowserProcess)?.Id;
            if (!local && !builtIn && pid == null) throw new InvalidOperationException("請開啟瀏覽器，重新偵測並選擇伴奏來源。");
            if (local && !File.Exists(songPath)) throw new FileNotFoundException("請選擇存在的本機歌曲。");
            string? monitor = (MonitorBox.SelectedItem as AudioDevice)?.Id;
            if (string.IsNullOrEmpty(monitor)) monitor = null;
            if (MonitorMic.IsChecked == true && monitor == null) throw new InvalidOperationException("監聽人聲前，請先選擇耳機裝置。");
            if (pcmMode && monitor == null) throw new InvalidOperationException("獨立伴奏監聽／升降 Key 模式需選擇耳機。若不使用，請取消相容模式。");
            SetRunningUi(true);
            StopButton.IsEnabled = false;
            if (builtIn)
            {
                StateLabel.Text = "準備伴奏視窗";
                var accompaniment = await EnsureAccompanimentWindowAsync();
                if (closing || accessBlocked || generation != sessionGeneration) return;
                pid = accompaniment.AudioProcessId;
                if (pcmMode) browserPcm = await accompaniment.StartPcmAsync();
                if (closing || accessBlocked || generation != sessionGeneration) return;
            }
            session = new AudioEngine();
            engine = session;
            ApplyControls();
            session.Failed += error => Dispatcher.BeginInvoke(() =>
            {
                if (engine != session || closing) return;
                usage?.Count("audio_error");RecordDiagnosticError("audio_error");
                StopSession();
                ShowError("音訊中斷，已停止混音：" + error.Message);
            });
            session.RecordingFailed += error => Dispatcher.BeginInvoke(() => { usage?.Count("record_error");RecordDiagnosticError("record_error"); if (!closing) ShowError("錄音發生問題，請停止並保存後檢查檔案：" + error.GetBaseException().Message); });
            SetRunningUi(true);
            StopButton.IsEnabled = false;
            StateLabel.Text = "啟動中";
            StatusLabel.Text = "正在開啟音訊裝置…";
            await session.StartAsync(new StartOptions(mic.Id, output.Id, monitor, pid, local ? songPath : null, browserPcm, RustKey.IsChecked == true, RustMix.IsChecked == true));
            if (engine != session || closing || accessBlocked) { session.Dispose(); return; }
            browserId = pid;
            browserPcmMode=pcmMode;pcmWarningShown=false;pcmStarted=DateTime.UtcNow;
            UpdateMusicMonitorUi();
            StateLabel.Text = "混音中";
            StopButton.IsEnabled = true;
            UpdateRecordingUi(); usage?.Count("mix"); usage?.Count(local ? "local" : builtIn ? "browser" : "external");
            if (KeySlider.Value != 0) usage?.Count("key");
            if (session.Song != null)
            {
                SeekBar.Maximum = Math.Max(1, session.Song.Duration.TotalSeconds);
                StatusLabel.Text = "混音已開始。按「播放」送出本機伴奏。";
            }
            else StatusLabel.Text = builtIn ? "混音已開始。請在伴奏視窗播放歌曲，畫面可放大或全螢幕。" : "混音已開始。請在所選瀏覽器播放伴奏；Discord 請使用桌面版。";
            SaveSettings();
        }
        catch (Exception error)
        {
            if (session == null || engine == session) StopSession();
            if (!closing) { RecordDiagnosticError(error is NotSupportedException ? "media_error" : "audio_error"); ShowError("無法開始：" + (error is NotSupportedException ? error.Message : error.GetBaseException().Message)); }
        }
        finally { starting = false; }
    }
    private void SetRunningUi(bool running)
    {
        StartButton.IsEnabled = !running && !accessBlocked;
        StopButton.IsEnabled = running;
        DevicePanel.IsEnabled = !running;
        SourceButtons.IsEnabled = !running;
        BrowserBox.IsEnabled = !running;
        RefreshButton.IsEnabled = !running;
        DriverButton.IsEnabled = !running;
        BrowseButton.IsEnabled = !running;
        PlayButton.IsEnabled = running && LocalMode.IsChecked == true && !choirOwnsPlayback;
        PauseButton.IsEnabled = RewindButton.IsEnabled = SeekBar.IsEnabled = PlayButton.IsEnabled;
        MonitorMic.IsEnabled = !running || !string.IsNullOrEmpty((MonitorBox.SelectedItem as AudioDevice)?.Id);
        BrowserPitch.IsEnabled = !running;
        RustMix.IsEnabled = !running;
        RustKey.IsEnabled = !running && ExternalMode.IsChecked != true;
        KeySlider.IsEnabled = !choirOwnsPlayback && ExternalMode.IsChecked != true && (!running || LocalMode.IsChecked == true || BrowserPitch.IsChecked == true);
        UpdateButton.IsEnabled = !running && !updating && !accessBlocked;
        UpdateMusicMonitorUi();
    }
    private void StopSession()
    {
        choirWindow?.Close();
        sessionGeneration++;
        var session = engine;
        engine = null;
        browserId = null;
        browserPcmMode=false;
        session?.Dispose();
        if (accompanimentWindow != null) _ = accompanimentWindow.StopPcmAsync();
        SetRunningUi(false);
        UpdateRecordingUi();
        StateLabel.Text = "已停止";
        StatusLabel.Text = "混音已停止，Discord 不會再收到本程式的聲音。";
        MicMeter.Value = MusicMeter.Value = MasterMeter.Value = 0;
        MasterMeter.ToolTip = null;
        micBoostLimitedUntil = default;
        MicBoostStatus.Text = "+0% 不加強；提高增益也會放大底噪。";
        MicGateStatus.Text = L.T(MicGateEnabled.IsChecked == true ? "開始混音後顯示收音狀態" : "噪音門已關閉");
    }
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopSession();
        accompanimentWindow?.Close();
    }
    private void Controls_Changed(object sender, RoutedEventArgs e) { if (initialized) ApplyControls(); }

    private Slider MusicSliderFor(TextBox input) => input == MusicGainInput ? MusicGain : MusicMonitorGain;

    private void MusicInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (!initialized || applyingMusicInput || sender is not TextBox input) return;
        const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        if (!double.TryParse(input.Text, style, CultureInfo.CurrentCulture, out double value) &&
            !double.TryParse(input.Text, style, CultureInfo.InvariantCulture, out value)) return;
        if (!double.IsFinite(value) || value is < 0 or > 150) return;

        applyingMusicInput = true;
        try { MusicSliderFor(input).Value = value; }
        finally { applyingMusicInput = false; }
    }

    private void MusicSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!initialized) return;
        if (!applyingMusicInput)
            FormatMusicInput(sender == MusicGain ? MusicGainInput : MusicMonitorInput);
        ApplyControls();
    }

    private void MusicInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox input) return;
        FormatMusicInput(input);
        input.SelectAll();
        e.Handled = true;
    }

    private void MusicInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (initialized && sender is TextBox input) FormatMusicInput(input);
    }

    private void FormatMusicInput(TextBox input)
    {
        applyingMusicInput = true;
        try { input.Text = MusicSliderFor(input).Value.ToString("0.#", CultureInfo.CurrentCulture); }
        finally { applyingMusicInput = false; }
    }

    private static string MusicPercentLabel(double value) => value is > 0 and < 0.05
        ? $"<{0.1:0.0}%" : $"{value:0.#}%";
    private void MusicOffsetReset_Click(object sender, RoutedEventArgs e) => MusicOffset.Value = 0;
    private void MusicOffset_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        double milliseconds = Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
        if (e.NewValue != milliseconds) { MusicOffset.Value = milliseconds; return; }
        if (initialized) ApplyControls();
    }
    private void ApplyControls()
    {
        ReverbStrength.IsEnabled = ReverbPreset.SelectedIndex > 0;
        MusicReverbStrength.IsEnabled = MusicReverbPreset.SelectedIndex > 0;
        UpdateMusicReverbHint();
        MicValue.Text = $"{MicGain.Value:0}%";
        MicBoostValue.Text = GainPresentation.BoostLabel(MicBoost.Value);
        MicGateValue.Text = $"{MicGateThreshold.Value:0} dB";
        MicGateStatus.Text = L.T(MicGateEnabled.IsChecked != true ? "噪音門已關閉" : engine?.Running != true ? "開始混音後顯示收音狀態" : engine.Mixer?.MicGateOpen == true ? "收音開啟" : "低於門檻，收音關閉");
        MusicValue.Text = MusicPercentLabel(MusicGain.Value);
        MusicOffsetValue.Text = $"{MusicOffset.Value:0} ms";
        MusicMonitorValue.Text = MusicPercentLabel(MusicMonitorGain.Value);
        MasterValue.Text = $"{MasterGain.Value:0}%";
        RefreshMixSummary();
        if (engine == null || accessBlocked) return;
        var controls = engine.Controls;
        controls.MicGain = (float)MicGain.Value / 100;
        controls.MicBoostDb = (float)MicBoost.Value;
        controls.MicGateEnabled = MicGateEnabled.IsChecked == true;
        controls.MicGateThresholdDb = (float)MicGateThreshold.Value;
        controls.MusicGain = (float)(MusicGain.Value / 100);
        controls.MusicMonitorGain = (float)(MusicMonitorGain.Value / 100);
        controls.MusicOffsetMs = (int)MusicOffset.Value;
        controls.MasterGain = (float)MasterGain.Value / 100;
        controls.Echo = (float)EchoAmount.Value / 100;
        controls.ReverbStrength = (int)ReverbStrength.Value;
        controls.ReverbPreset = ReverbPreset.SelectedIndex;
        controls.MusicReverbStrength = (int)MusicReverbStrength.Value;
        controls.MusicReverbPreset = MusicReverbPreset.SelectedIndex;
        controls.MicMuted = MicMute.IsChecked == true;
        controls.MusicMuted = MusicMute.IsChecked == true;
        controls.MonitorMic = MonitorMic.IsChecked == true;
        controls.Key = (int)KeySlider.Value;
    }
    private long nextRenderStats;
    private void UpdateMeters()
    {
        UpdateRecordingUi();
        if (engine?.Mixer is not { } mixer) return;
        MicGateStatus.Text = L.T(MicGateEnabled.IsChecked != true ? "噪音門已關閉" : mixer.MicGateOpen ? "收音開啟" : "低於門檻，收音關閉") + " · " + L.F("原始收音 {0} dB", InputDb(mixer.MicInputPeak).ToString("0"));
        if(browserPcmMode && !pcmWarningShown && accompanimentWindow?.PcmHasPackets != true && DateTime.UtcNow-pcmStarted>TimeSpan.FromSeconds(8))
        {pcmWarningShown=true;StatusLabel.Text="尚未取得網頁伴奏。請點選影片播放；若仍無聲，請改用本機媒體，或停止後歸零 Key 並取消相容模式（瀏覽器直出無法分開調整監聽）。";}
        MicMeter.Value = Math.Max(mixer.MicPeak, MicMeter.Value * 0.75);
        MusicMeter.Value = Math.Max(mixer.MusicPeak, MusicMeter.Value * 0.75);
        MasterMeter.Value = Math.Max(mixer.OutputPeak, MasterMeter.Value * 0.75);
        if (Environment.TickCount64 >= nextRenderStats || MasterMeter.ToolTip == null)
        {
            nextRenderStats = Environment.TickCount64 + 1000;
            string pitch = engine.Controls.Key == 0 || engine.UsesRustPitch == null
                ? L.T("未變調") : engine.UsesRustPitch == true ? "Rust" : "C#";
            MasterMeter.ToolTip = L.F("混音 {0} · 升降 Key {1}", mixer.UsesRust ? "Rust" : "C#", pitch)
                + Environment.NewLine + L.F("單次混音最久 {0:0.00} ms，超過音訊區塊時長 {1} 次", mixer.MaxRenderMs, mixer.SlowBlocks);
        }
        if (mixer.MicBoostLimited) micBoostLimitedUntil = DateTime.UtcNow.AddSeconds(1);
        MicBoostStatus.Text = MicBoost.Value > 0 && DateTime.UtcNow < micBoostLimitedUntil
            ? "人聲增益限幅中，請降低麥克風音量或額外增益。"
            : "+0% 不加強；提高增益也會放大底噪。";
        PeakLabel.Text = mixer.Limited ? "音量過高！請降低人聲或伴奏。" : "降低音量可避免失真。";
        if (engine.Song is { } song)
        {
            SongTimeLabel.Text = $"{TimeLabel(song.Position)} / {TimeLabel(song.Duration)}";
            if (!SeekBar.IsMouseCaptureWithin && !SeekBar.IsKeyboardFocusWithin) SeekBar.Value = song.Position.TotalSeconds;
        }
        if (browserId is int pid && DateTime.UtcNow - lastProcessCheck > TimeSpan.FromSeconds(1))
        {
            lastProcessCheck = DateTime.UtcNow;
            try { using var process = Process.GetProcessById(pid); if (!process.HasExited) return; }
            catch (ArgumentException) { }
            StopSession();
            StatusLabel.Text = "所選瀏覽器已關閉。重新偵測後再開始混音。";
        }
    }
    private static string TimeLabel(TimeSpan time) => $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
    private void Play_Click(object sender, RoutedEventArgs e) { if (!choirOwnsPlayback) engine?.Song?.Play(); }
    private void Pause_Click(object sender, RoutedEventArgs e) { if (!choirOwnsPlayback) engine?.Song?.Pause(); }
    private void Rewind_Click(object sender, RoutedEventArgs e) { if (choirOwnsPlayback) return; engine?.Song?.Seek(TimeSpan.Zero); SeekBar.Value = 0; remoteSignature=null; }
    private void Seek_Released(object sender, MouseButtonEventArgs e) => Seek();
    private void Seek_KeyUp(object sender, KeyEventArgs e) => Seek();
    private void Seek() {if(choirOwnsPlayback)return;engine?.Song?.Seek(TimeSpan.FromSeconds(SeekBar.Value));remoteSignature=null;}
    private void YouTube_Click(object sender, RoutedEventArgs e) => OpenUrl("https://www.youtube.com/");
    private void Driver_Click(object sender, RoutedEventArgs e) => new DriverSetupWindow { Owner = this }.ShowDialog();
    private async void Accompaniment_Click(object sender, RoutedEventArgs e)
    {
        try { await EnsureAccompanimentWindowAsync(); }
        catch (Exception error) { RecordDiagnosticError("media_error"); ShowError("伴奏視窗未就緒：" + error.GetBaseException().Message); }
    }
    private async Task<AccompanimentWindow> EnsureAccompanimentWindowAsync()
    {
        if (accompanimentWindow == null)
        {
            var window = new AccompanimentWindow { Owner = this };
            accompanimentWindow = window;
            window.Closing += (_, _) =>
            {
                if (BrowserMode.IsChecked == true && engine != null)
                { StopSession(); StatusLabel.Text = "伴奏視窗已關閉，混音已停止。"; }
            };
            window.Closed += (_, _) => { if (accompanimentWindow == window) accompanimentWindow = null; };
            window.AudioProcessFailed += () =>
            {
                if (BrowserMode.IsChecked == true && engine != null)
                { StopSession(); RecordDiagnosticError("media_error"); ShowError("伴奏視窗的音訊程序中斷。請關閉伴奏視窗後重新開啟。"); }
            };
            window.PcmFailed += message => { if (!closing && (starting || engine != null)) { StopSession(); RecordDiagnosticError("media_error"); ShowError(message); } };
            window.Show();
        }
        var current = accompanimentWindow;
        if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
        current.Activate();
        await current.EnsureReadyAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return current;
    }
    private void Cable_Click(object sender, RoutedEventArgs e) => OpenUrl("https://vb-audio.com/Cable/");
    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception error) { ShowError("無法開啟瀏覽器：" + error.Message); }
    }
    private void ShowError(string message) { StateLabel.Text = "需要處理"; StatusLabel.Text = message; }
    private void SaveSettings()
    {
        if (smoke) return;
        settings.MicrophoneId = (MicBox.SelectedItem as AudioDevice)?.Id;
        settings.OutputId = (OutputBox.SelectedItem as AudioDevice)?.Id;
        settings.MonitorId = (MonitorBox.SelectedItem as AudioDevice)?.Id;
        settings.SongPath = songPath; settings.LocalSource = LocalMode.IsChecked == true; settings.UseAccompanimentWindow = BrowserMode.IsChecked == true;
        settings.MicGain = MicGain.Value; settings.MusicGain = MusicGain.Value; settings.MasterGain = MasterGain.Value;
        settings.MicBoostDb = MicBoost.Value;
        settings.MicGateEnabled = MicGateEnabled.IsChecked == true;
        settings.MicGateThresholdDb = MicGateThreshold.Value;
        settings.MusicMonitorGain = MusicMonitorGain.Value;
        settings.MusicOffsetMs = (int)MusicOffset.Value;
        settings.Echo = EchoAmount.Value; settings.MonitorMic = MonitorMic.IsChecked == true; settings.Key = (int)KeySlider.Value;
        settings.ReverbPreset = ReverbPreset.SelectedIndex;
        settings.ReverbStrength = (int)ReverbStrength.Value;
        settings.MusicReverbPreset = MusicReverbPreset.SelectedIndex;
        settings.MusicReverbStrength = (int)MusicReverbStrength.Value;
        try { SettingsStore.Save(settings); }
        catch (Exception error) { StatusLabel.Text = "設定未儲存：" + error.Message; }
    }
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (finishingRecording) { e.Cancel = true; StatusLabel.Text = "正在完成兩軌保存，請稍候再關閉。"; return; }
        if (feedbackWindow?.PrepareOwnerClose() == false) { e.Cancel = true; return; }
        if (environmentWindow?.PrepareOwnerClose() == false) { e.Cancel = true; return; }
        closing = true;
        cloudTuningWindow?.StopLocally();
        cloudTuningWindow?.Close();
        _ = StopRemoteAsync();
        remoteWindow?.Close();
        lifetime.Cancel();
        timer.Stop();
        StopSession();
        accompanimentWindow?.Close();
        localVideo?.Close();
        SaveSettings();
        try { usage?.Save(); } catch (Exception) { /* Optional statistics must never prevent shutdown. */ }
        usage?.Dispose();
    }
}
