using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

internal sealed class ChoirYoutubeWindow : Window
{
    internal const string PlaybackError = "YouTube 無法嵌入或播放這部影片，請另選影片。";
    private const string Page = "https://karaokemixer.example/choir-player";
    private readonly WebView2 browser = new();
    private readonly TaskCompletionSource<int?> preparation = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
    private readonly Button prepare = new() { Content = L.T("正片已可播放"), IsEnabled = false };
    private readonly Button catchUp = new() { Content = L.T("重新跟上房主"), Visibility = Visibility.Collapsed };
    private readonly string videoId;
    private bool closed;
    private int state = -1, duration, mediaPosition;
    private int targetMs;
    private bool targetPlaying;
    private bool blocked, failed;

    internal ChoirYoutubeWindow(string videoId)
    {
        this.videoId = videoId;
        Title = L.T("YouTube 合唱播放器"); Width = 680; Height = 540; MinWidth = 340; MinHeight = 410;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel(); Content = root;
        var bottom = new StackPanel();
        bottom.Children.Add(status);
        var buttons = new WrapPanel();
        buttons.Children.Add(prepare); buttons.Children.Add(catchUp); bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom); root.Children.Add(browser);
        status.Text = L.T("請在官方播放器按播放，確認看到正片後，再按「正片已可播放」。");
        prepare.Click += (_, _) =>
        {
            if (failed || state != 1 || duration is <= 0 or > ChoirRules.MaxDurationMs) return;
            Send(new { action = "pause" });
            prepare.Visibility = Visibility.Collapsed;
            catchUp.Visibility = Visibility.Visible;
            preparation.TrySetResult(duration);
            ShowPlaybackStatus();
        };
        catchUp.Click += (_, _) => Apply(targetMs, targetPlaying);
        Closed += (_, _) => { closed = true; preparation.TrySetCanceled(); browser.Dispose(); };
    }

    internal async Task<int?> PrepareAsync(CancellationToken token)
    {
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(SettingsStore.Folder, "ChoirYoutube"));
        token.ThrowIfCancellationRequested();
        await browser.EnsureCoreWebView2Async(env);
        token.ThrowIfCancellationRequested();
        var core = browser.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.AddWebResourceRequestedFilter(Page, CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri != Page) return;
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(Html.Replace("__VIDEO_ID__", videoId, StringComparison.Ordinal))), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nReferrer-Policy: strict-origin-when-cross-origin\r\nCache-Control: no-store");
        };
        core.WebMessageReceived += Receive;
        core.NavigationCompleted += (_, e) => { if (!e.IsSuccess) FailPlayback(); };
        core.ProcessFailed += (_, _) => { if (!closed) Close(); };
        core.Navigate(Page);
        return await preparation.Task.WaitAsync(token);
    }

    internal void UpdateTarget(int ms, bool playing)
    {
        targetMs = ms; targetPlaying = playing;
        if (preparation.Task.IsCompletedSuccessfully) ShowPlaybackStatus();
    }

    internal void Apply(int ms, bool playing)
    {
        UpdateTarget(ms, playing);
        Send(new { action = "cue", seconds = ms / 1000.0, playing });
    }

    private void Send(object message)
    {
        if (!closed && browser.CoreWebView2 is { Source: Page } core)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closed || e.Source != Page) return;
        string message = e.WebMessageAsJson;
        if (message.Length > 512) return;
        try
        {
            using var document = JsonDocument.Parse(message);
            var json = document.RootElement;
            switch (json.GetProperty("kind").GetString())
            {
                case "state":
                    state = json.GetProperty("state").GetInt32();
                    if (state == 1) blocked = false;
                    duration = json.GetProperty("durationMs").GetInt32();
                    mediaPosition = json.GetProperty("positionMs").GetInt32();
                    prepare.IsEnabled = !failed && state == 1 && duration is > 0 and <= ChoirRules.MaxDurationMs;
                    if (preparation.Task.IsCompletedSuccessfully) ShowPlaybackStatus();
                    break;
                case "blocked":
                    blocked = true;
                    ShowPlaybackStatus();
                    break;
                case "error":
                    FailPlayback();
                    break;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
    }

    private void FailPlayback()
    {
        if (closed) return;
        failed = true;
        prepare.IsEnabled = catchUp.IsEnabled = false;
        ShowPlaybackStatus();
        preparation.TrySetResult(null);
    }

    private void ShowPlaybackStatus()
    {
        string text = failed ? PlaybackError
            : blocked ? "播放器阻擋自動播放。請在播放器按播放，再按「重新跟上房主」。"
            : state == 3 ? "YouTube 正在緩衝；請通知房主暫停，準備好後重新跟上。"
            : targetPlaying && (state != 1 || Math.Abs((long)mediaPosition - targetMs) > 1800) ? "播放與房間進度不同，可按「重新跟上房主」。"
            : "此播放器只供本機聽伴奏，不會將音軌送到 Discord。";
        string localized = L.T(text);
        if (status.Text != localized) status.Text = localized;
    }

    private const string Html = """
        <!doctype html><html><head><meta charset="utf-8">
        <meta name="referrer" content="strict-origin-when-cross-origin">
        <style>html,body,#video{margin:0;width:100%;height:100%;background:#10151f}iframe{border:0}</style></head>
        <body><iframe id="video" title="YouTube" allow="autoplay; encrypted-media; fullscreen" allowfullscreen
          src="https://www.youtube.com/embed/__VIDEO_ID__?enablejsapi=1&amp;origin=https%3A%2F%2Fkaraokemixer.example"></iframe>
        <script>
        let player, ready = false;
        const tell = data => chrome.webview.postMessage(data);
        function onYouTubeIframeAPIReady() {
          player = new YT.Player('video', {events: {
            onReady: () => { ready = true; },
            onAutoplayBlocked: () => tell({kind:'blocked'}),
            onError: () => { ready = false; tell({kind:'error'}); }
          }});
        }
        function ms(value) { return Number.isFinite(value) ? Math.max(0, Math.min(14400001, Math.round(value * 1000))) : 0; }
        setInterval(() => {
          if (!ready) return;
          tell({kind:'state', state:player.getPlayerState(), durationMs:ms(player.getDuration()), positionMs:ms(player.getCurrentTime())});
        }, 300);
        chrome.webview.addEventListener('message', ({data}) => {
          if (!ready) return;
          if (data.action === 'pause') { player.pauseVideo(); return; }
          if (data.action !== 'cue' || !Number.isFinite(data.seconds) || data.seconds < 0 || data.seconds > 14400) return;
          if (!data.playing) player.pauseVideo();
          player.seekTo(data.seconds, true);
          if (data.playing) player.playVideo(); else player.pauseVideo();
        });
        </script><script src="https://www.youtube.com/iframe_api" onerror="tell({kind:'error'})"></script></body></html>
        """;
}
