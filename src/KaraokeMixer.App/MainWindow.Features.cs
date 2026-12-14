using System.Diagnostics;
using System.IO;
using System.Windows;
using KaraokeMixer.Audio;
using Microsoft.Win32;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private LocalVideoWindow? localVideo;
    private UsageClient? usage;
    private bool updating, finishingRecording;
    private bool browserPcmMode, pcmWarningShown;
    private DateTime pcmStarted;
    private readonly CancellationTokenSource lifetime = new();
    private string RecordingFolder => settings.RecordingFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "KaraokeMixer Recordings");
    private void InitializeFeatures()
    {
        KeySlider.Value = Math.Clamp(settings.Key, -12, 12);
        RecordingPath.Text = RecordingFolder;
        string displayVersion = UpdateService.CurrentVersion == "2.99.1" ? "3.0 RC2" : "v" + UpdateService.CurrentVersion;
        VersionLabel.Text = $"{displayVersion} · {PolicyWindow.Author}";
        if (smoke) return;
        InitializeAccess();
        CreateUsageClient(true);
        Loaded += async (_, _) =>
        {
            try { int recovered = await Task.Run(() => DualTrackRecorder.Recover(RecordingFolder)); if (recovered > 0) StatusLabel.Text = $"已復原 {recovered} 組中斷的錄音；原檔另存 .recovery-backup。"; }
            catch (Exception error) { StatusLabel.Text = "錄音復原未完成，原檔保留：" + error.Message; }
            if(usage != null) await usage.SendAsync();
            if (settings.CheckUpdates && !closing) await CheckUpdateAsync(false);
        };
    }
    private void About_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PolicyWindow(settings, false) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try { usage?.Save(); } catch(Exception) { }
        usage?.Dispose(); CreateUsageClient(false);
    }
    private void Feedback_Click(object sender,RoutedEventArgs e)
    {
        if (accessBlocked) return;
        if (feedbackWindow != null) { feedbackWindow.Activate(); return; }
        var window = new FeedbackWindow(identity: clientIdentity,diagnosticCapture:CaptureDiagnosticAsync) { Owner = this };
        feedbackWindow = window; window.Closed += (_, _) => feedbackWindow = null; window.Show();
    }
    private void CreateUsageClient(bool countSession)
    {
        try { usage = new UsageClient(settings,countSession); }
        catch(Exception error) { usage=null;settings.UsageConsent=false;StatusLabel.Text="使用統計已停用，無法存取本機佇列："+error.Message; }
    }
    private void Key_Changed(object sender, RoutedEventArgs e)
    {
        if (!initialized || KeyValue == null) return;
        KeyValue.Text = $"{KeySlider.Value:+0;-0;0} 半音";
        if(engine?.Running == true) usage?.Count("key");
        if (engine == null && BrowserMode.IsChecked == true && KeySlider.Value != 0) BrowserPitch.IsChecked = true;
        ApplyControls();
    }
    private void KeyReset_Click(object sender, RoutedEventArgs e) => KeySlider.Value = 0;
    private void LocalVideo_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(songPath)) { ShowError("請先選擇本機影片。"); return; }
        if (localVideo != null) { localVideo.Activate(); return; }
        var window = new LocalVideoWindow(songPath, () => engine?.Song, () => (int)KeySlider.Value) { Owner = this };
        localVideo = window; window.Closed += (_, _) => { if (localVideo == window) localVideo = null; }; window.Show();
    }
    private void RecordingFolder_Click(object sender, RoutedEventArgs e)
    {
        if (engine?.Recording != null || finishingRecording) return;
        var dialog = new OpenFolderDialog { Title = L.T("選擇錄音保存資料夾"), Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        settings.RecordingFolder = dialog.FolderName; RecordingPath.Text = RecordingFolder; SaveSettings();
        try { int recovered = DualTrackRecorder.Recover(RecordingFolder); if (recovered > 0) StatusLabel.Text = $"已復原 {recovered} 組錄音。"; }
        catch (Exception error) { ShowError("無法復原此資料夾的錄音：" + error.Message); }
    }
    private void OpenRecordings_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(RecordingFolder); Process.Start(new ProcessStartInfo(RecordingFolder) { UseShellExecute = true }); }
        catch (Exception error) { ShowError("無法開啟錄音資料夾：" + error.Message); }
    }
    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        await RecordAsync();
    }
    private async Task RecordAsync(bool reportFailure=true)
    {
        if (engine is not { Running: true } session || finishingRecording || updating || accessBlocked) return;
        try
        {
            if (session.Recording == null)
            {
                finishingRecording=true;RecordButton.IsEnabled=false;
                string folder=RecordingFolder;await Task.Run(()=>session.StartRecording(folder)); usage?.Count("record");
                RecordButton.Content = "停止並保存兩軌"; RecordFolderButton.IsEnabled = false;
                StatusLabel.Text = "正在錄音：完整混音＋乾麥克風。麥克風靜音同時套用至兩軌。";
            }
            else
            {
                string prefix = session.Recording.Prefix; finishingRecording = true; RecordButton.IsEnabled = false;
                await Task.Run(session.StopRecording);
                StatusLabel.Text = "兩軌已保存：" + prefix + "-mix.wav / -mic.wav";
            }
        }
        catch (Exception error) { usage?.Count("record_error"); RecordDiagnosticError("record_error"); if(reportFailure)ShowError(error.GetBaseException().Message);else throw; }
        finally { finishingRecording = false; UpdateRecordingUi(); }
    }
    private void UpdateRecordingUi()
    {
        RecordButton.IsEnabled = engine?.Running == true && !finishingRecording && !accessBlocked;
        bool recording = engine?.Recording != null;
        RecordButton.Content = recording ? "停止並保存兩軌" : "開始錄音（兩軌）";
        RecordFolderButton.IsEnabled = !recording && !finishingRecording;
        RecordTime.Text = recording ? "錄音 " + TimeLabel(engine!.Recording!.Duration) : "未錄音";
    }
    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (updating || closing || accessBlocked || starting || engine != null || finishingRecording) return;
        if (new UpdateChannelWindow(settings) { Owner = this }.ShowDialog() != true) return;
        SaveSettings();
        await CheckUpdateAsync(true);
    }
    private async Task CheckUpdateAsync(bool manual)
    {
        if (updating || closing || smoke || accessBlocked) return;
        if (starting || engine != null || finishingRecording) { if (manual) StatusLabel.Text = "請先停止混音及錄音，再檢查更新。"; return; }
        updating = true; UpdateButton.IsEnabled = false;
        try
        {
            StatusLabel.Text = "正在檢查 GitHub 官方版本…";
            var update = await UpdateService.CheckAsync(settings.UpdateChannel, lifetime.Token);
            if (closing || accessBlocked) return;
            if (update == null) { if (manual) StatusLabel.Text = "目前已是最新版本。"; return; }
            if (starting || engine != null || finishingRecording) { StatusLabel.Text = "發現新版本 v" + update.Version + "；停止混音後可再按檢查更新。"; return; }
            if (UiMessage.Show(this, $"發現 v{update.Version}。是否下載？下載後會再次詢問安裝。\n設定、瀏覽器資料與錄音會保留。", "軟體更新", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            StatusLabel.Text = "正在下載並驗證更新…";
            string stage = await UpdateService.DownloadAsync(update, lifetime.Token);
            if (closing || accessBlocked || starting || engine != null || finishingRecording) { StatusLabel.Text = "更新已下載。停止混音後可重新檢查並安裝。"; return; }
            if (UiMessage.Show(this, "更新驗證完成。是否立即安裝並重新開啟？", "準備安裝", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            // The UI thread owns both session startup and this final idle check.
            if (starting || accessBlocked || engine != null || finishingRecording) return;
            StartButton.IsEnabled = false; SaveSettings(); UpdateService.Launch(stage); Close();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { usage?.Count("update_error");RecordDiagnosticError("update_error"); if (!closing) ShowError("更新未完成，現有版本保留：" + error.GetBaseException().Message); }
        finally { updating = false; if (!closing) { UpdateButton.IsEnabled = !accessBlocked; StartButton.IsEnabled = !accessBlocked && engine == null && !starting; } }
    }
}
