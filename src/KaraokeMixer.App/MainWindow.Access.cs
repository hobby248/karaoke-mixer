using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private bool accessBlocked;
    private ClientIdentity? clientIdentity;
    private Task? accessTask;
    private FeedbackWindow? feedbackWindow;

    private void InitializeAccess()
    {
        AutomaticErrorsBox.IsEnabled = AutomaticErrors.Current != null;
        AutomaticErrorsBox.IsChecked = AutomaticErrors.Current?.Enabled == true;
        Loaded += (_, _) => { accessTask ??= MonitorAccessAsync(); };
    }
    private void AutomaticErrors_Click(object sender, RoutedEventArgs e)
    {
        if (AutomaticErrors.Current is not { } reports) return;
        try { reports.SetEnabled(AutomaticErrorsBox.IsChecked == true); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            AutomaticErrorsBox.IsChecked = reports.Enabled;
            UiMessage.Show(this, L.T("無法儲存自動錯誤回報設定。"), L.T("自動錯誤回報"));
        }
    }
    private async Task MonitorAccessAsync()
    {
        var configuration = UsageConfiguration.Load();
        if (configuration == null) return;
        try
        {
            clientIdentity = ClientIdentityStore.LoadOrCreate();
            using var access = new ClientAccess(configuration, clientIdentity, UpdateService.CurrentVersion);
            ClientStatus? status = await access.RegisterAsync(lifetime.Token);
            while (!closing && !lifetime.IsCancellationRequested)
            {
                if (status?.ClientId == clientIdentity.ClientId)
                {
                    if (status.Banned) { await RevokeAccessAsync(); return; }
                    if (AutomaticErrors.Current is { Enabled: true } reports) _ = reports.FlushAsync(access.UploadErrorAsync, lifetime.Token);
                    if(!environmentStartupQueued){environmentStartupQueued=true;QueueEnvironmentRefresh();}
                    FeedbackButton.Content = status.Unread > 0 ? L.F("回報對話（{0} 則未讀）", status.Unread) : L.T("問題回報／功能建議");
                }
                await Task.Delay(TimeSpan.FromSeconds(60), lifetime.Token);
                status = await access.GetStatusAsync(lifetime.Token);
                // A restarted/older backend can lose registration; retry without treating it as a ban.
                if (status == null) status = await access.RegisterAsync(lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // Identity/transport failures are not an explicit revocation. Do not expose private service details.
            if (!closing) StatusLabel.Text = L.T("服務狀態暫時無法確認；混音仍可使用，回報可稍後重試。");
        }
    }
    private async Task RevokeAccessAsync()
    {
        if (accessBlocked || closing) return;
        accessBlocked = true; sessionGeneration++;
        cloudTuningWindow?.StopLocally();
        cloudTuningWindow?.Close();
        StartButton.IsEnabled = false; RecordButton.IsEnabled = false; UpdateButton.IsEnabled = false;
        if (engine is { } current)
        {
            current.Controls.MasterGain = current.Controls.MusicMonitorGain = 0;
            current.Controls.MicMuted = current.Controls.MusicMuted = true;
        }
        // A recording start/stop already in flight owns finalization until it completes.
        while (finishingRecording && !closing) await Task.Delay(50);
        if (closing) return;
        bool preserved = true;
        finishingRecording = true;
        try
        {
            if (engine is { } session) await Task.Run(session.StopRecording);
        }
        catch (Exception) { preserved = false; /* Recorder leaves its recovery marker and original files. */ }
        finally { finishingRecording = false; }
        StopSession();
        try { await StopRemoteAsync(); } catch (Exception) { /* A remote listener failure must not cancel a confirmed revocation. */ }
        if (closing) return;
        IsEnabled = false;
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24), FontSize = 17 };
        var notice = new Window { Owner = this, Title = L.T("使用授權"), Width = 490, Height = 240,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowActivated = !smoke, ShowInTaskbar = !smoke,
            ResizeMode = ResizeMode.NoResize, Content = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        notice.Show();
        try
        {
            for (int seconds = 10; seconds > 0 && !closing; seconds--)
            {
                text.Text = L.F("此裝置目前缺少使用授權，請聯絡作者。\n{0} 秒後關閉程式。", seconds) + "\n" + PolicyWindow.Contact + "\n" +
                    L.T(preserved ? "錄音已完成保存；個人設定與檔案會保留。" : "錄音保存未完成；原檔與復原資料已保留，請聯絡作者。");
                await Task.Delay(1000, lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (notice.IsVisible) notice.Close(); }
        if (!closing) Close();
    }
}
