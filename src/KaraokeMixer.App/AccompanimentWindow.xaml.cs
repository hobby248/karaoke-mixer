using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace KaraokeMixer.App;

public partial class AccompanimentWindow : Window
{
    private readonly string profileFolder;
    private readonly string initialAddress;
    private Task? initialization;
    private Exception? browserFailure;
    private bool closed, fullscreen;
    private WindowState previousState;
    private WindowStyle previousStyle;
    public event Action? AudioProcessFailed;
    public int AudioProcessId
    {
        get
        {
            if (browserFailure != null) throw new InvalidOperationException("伴奏視窗的播放程序已中斷。請關閉此視窗後重新開啟。", browserFailure);
            return Browser.CoreWebView2 is { } core ? checked((int)core.BrowserProcessId) : throw new InvalidOperationException("伴奏視窗尚未就緒。");
        }
    }

    public AccompanimentWindow(string? profileFolder = null, string initialAddress = "https://www.youtube.com/")
    {
        this.profileFolder = profileFolder ?? Path.Combine(SettingsStore.Folder, "AccompanimentProfile");
        this.initialAddress = initialAddress;
        InitializeComponent();
    }

    public async Task EnsureReadyAsync()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        await (initialization ??= InitializeBrowserAsync());
        if (browserFailure != null) throw browserFailure;
    }
    private async Task InitializeBrowserAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profileFolder);
            if (closed) throw new ObjectDisposedException(nameof(AccompanimentWindow));
            await Browser.EnsureCoreWebView2Async(environment);
            if (closed) throw new ObjectDisposedException(nameof(AccompanimentWindow));
            var core = Browser.CoreWebView2;
            core.WebMessageReceived += OnPcmMessage;
            RegisterPcmModule(core);
            core.IsMutedChanged += (_, _) =>
            {
                if (pcmMuteOwner != null && !core.IsMuted) core.IsMuted = true;
            };
            core.NavigationCompleted += async (_, e) =>
            {
                if (!e.IsSuccess || pcmToken == null || closed) return;
                Task injection = StartDocumentPcmAsync();
                string? generation = pcmToken;
                try { await injection; }
                catch (Exception) { if (!closed && pcmToken == generation && browserFailure == null) PcmFailed?.Invoke("網頁音訊擷取中斷，請停止後重新開始，或改用本機歌曲。"); }
            };
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme == "https") core.Navigate(uri.AbsoluteUri);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri == "about:blank") { SuspendDocumentPcm(); return; }
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https")
                { e.Cancel = true; BrowserStatus.Text = "伴奏視窗僅開啟 HTTPS 網頁。"; }
                else SuspendDocumentPcm();
            };
            core.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera)
                    e.State = CoreWebView2PermissionState.Deny;
            };
            core.SourceChanged += (_, _) => { if (!AddressBox.IsKeyboardFocusWithin) AddressBox.Text = core.Source; };
            core.DocumentTitleChanged += (_, _) => Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "伴奏畫面與歌詞" : core.DocumentTitle + " — 伴奏畫面與歌詞";
            core.NavigationCompleted += (_, e) => BrowserStatus.Text = e.IsSuccess
                ? pcmToken != null ? "獨立伴奏監聽已啟用；請在混音台分別調整聽眾與自己的伴奏音量。" : "影片聲音會送到原本播放裝置；回混音台按「開始混音」即可送往 Discord。"
                : "網頁載入失敗：" + e.WebErrorStatus + "。請確認網路後重新整理。";
            core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement);
            core.ProcessFailed += (_, e) =>
            {
                BrowserStatus.Text = "伴奏瀏覽器程序中斷。請關閉此視窗後重新開啟。";
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                {
                    browserFailure = new InvalidOperationException($"伴奏播放程序中斷：{e.ProcessFailedKind} / {e.Reason} ({e.ExitCode})。請關閉伴奏視窗後重新開啟。");
                    RuntimeMessage.Text = browserFailure.Message;
                    RuntimePanel.Visibility = Visibility.Visible;
                    AudioProcessFailed?.Invoke();
                }
            };
            RuntimePanel.Visibility = Visibility.Collapsed;
            core.Navigate(initialAddress);
        }
        catch (Exception error)
        {
            if (!closed)
            {
                RuntimeMessage.Text = "若電腦沒有 WebView2 Runtime，請先從 Microsoft 官方網站安裝，再按重新嘗試。\n\n" + error.GetBaseException().Message;
                RuntimePanel.Visibility = Visibility.Visible;
                BrowserStatus.Text = "伴奏視窗尚未就緒。外部瀏覽器與本機歌曲仍可使用。";
            }
            throw;
        }
    }
    private async void Navigate_Click(object sender, RoutedEventArgs e)
    {
        try { await EnsureReadyAsync(); Browser.CoreWebView2.Navigate(AccompanimentAddress.Resolve(AddressBox.Text)); }
        catch (Exception error) { BrowserStatus.Text = error.GetBaseException().Message; }
    }
    private void Address_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Navigate_Click(sender, e); e.Handled = true; } }
    private void Back_Click(object sender, RoutedEventArgs e) { if (Browser.CoreWebView2?.CanGoBack == true) Browser.CoreWebView2.GoBack(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => Browser.CoreWebView2?.Reload();
    private void Pin_Click(object sender, RoutedEventArgs e) => Topmost = PinBox.IsChecked == true;
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!fullscreen);
    private void SetFullscreen(bool enabled)
    {
        if (fullscreen == enabled) return;
        fullscreen = enabled;
        if (enabled)
        {
            previousState = WindowState; previousStyle = WindowStyle;
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized;
        }
        else { WindowState = WindowState.Normal; WindowStyle = previousStyle; WindowState = previousState; }
        Toolbar.Visibility = Footer.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
    }
    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11) { SetFullscreen(!fullscreen); e.Handled = true; }
        else if (e.Key == Key.Escape && fullscreen)
        {
            SetFullscreen(false);
            try { if (Browser.CoreWebView2 != null) await Browser.CoreWebView2.ExecuteScriptAsync("if(document.fullscreenElement) document.exitFullscreen();"); }
            catch (Exception error) { if (!closed) BrowserStatus.Text = error.Message; }
            e.Handled = true;
        }
    }
    private void Runtime_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true }); }
        catch (Exception error) { BrowserStatus.Text = error.Message; }
    }
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (browserFailure != null) { BrowserStatus.Text = "播放程序已中斷，請關閉伴奏視窗後重新開啟。"; return; }
        if (initialization?.IsCompleted == false) return;
        initialization = null;
        try { await EnsureReadyAsync(); } catch (Exception) { /* Initialization already displays the recovery guidance. */ }
    }
    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        Browser.Dispose();
        base.OnClosed(e);
    }
}
