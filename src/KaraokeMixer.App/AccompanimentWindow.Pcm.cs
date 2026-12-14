using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using KaraokeMixer.Audio;
using Microsoft.Web.WebView2.Core;

namespace KaraokeMixer.App;

public partial class AccompanimentWindow
{
    private string? pcmToken;
    private PcmSession? pcmSession, pcmMuteOwner;
    private string? pcmScript;
    private volatile bool pcmHasPackets;
    public bool PcmHasPackets => pcmHasPackets;
    public event Action<string>? PcmFailed;

    private sealed class PcmSession
    {
        public readonly object Gate = new();
        public readonly BrowserPcmBuffer Input = new();
        public readonly Channel<string> Messages = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
        public string Token = "";
        public Task Worker = Task.CompletedTask;
        public bool Stopped;
        public bool OriginalBrowserMuted;
        public int Failed;
        public long MissingFrames;
    }

    public async Task<BrowserPcmBuffer> StartPcmAsync()
    {
        await StopPcmAsync();
        await EnsureReadyAsync();
        var session = new PcmSession { OriginalBrowserMuted = Browser.CoreWebView2.IsMuted };
        pcmMuteOwner = session;
        // Keep all original page audio out of the device, including new documents and iframes.
        Browser.CoreWebView2.IsMuted = true;
        pcmSession = session;
        pcmHasPackets = false;
        session.Worker = Task.Run(() => ConsumePcmAsync(session));
        try { await StartDocumentPcmAsync(); }
        catch { await StopPcmAsync(); throw; }
        BrowserStatus.Text = "獨立伴奏監聽模式：請播放影片，再分別調整聽眾輸出與自己的監聽。部分跨來源、受保護或 iframe 播放器無法擷取。";
        return session.Input;
    }

    private async Task StartDocumentPcmAsync()
    {
        var session = pcmSession;
        if (session == null || Browser.CoreWebView2 == null) return;
        if (pcmScript == null)
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("KaraokeMixer.App.BrowserPcm.js")!;
            using var reader = new StreamReader(resource); pcmScript = reader.ReadToEnd();
        }
        // Navigation gets a fresh token so queued packets from the previous document cannot leak through.
        string token = Guid.NewGuid().ToString("N");
        lock (session.Gate)
        {
            Volatile.Write(ref session.Token, token);
            session.Failed = 0;
            pcmToken = token;
            session.Input.Reset(); pcmHasPackets = false;
        }
        if (!Uri.TryCreate(Browser.CoreWebView2.Source, UriKind.Absolute, out var page) || page.Scheme != "https") return;
        await Browser.CoreWebView2.ExecuteScriptAsync(pcmScript + "\nwindow.karaokePcm.start(" +
            JsonSerializer.Serialize(token) + "," + JsonSerializer.Serialize(PcmModuleUrl(token)) + ");");
    }

    private void OnPcmMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var session = pcmSession;
        if (session == null || e.Source != Browser.CoreWebView2.Source) return;
        string json = e.WebMessageAsJson;
        if (json.Length > 40000) return;
        // Decode on a single ordered worker, keeping allocation and numeric conversion off the WPF thread.
        if (!session.Messages.Writer.TryWrite(json)) FailPcm(session, Volatile.Read(ref session.Token), "busy");
    }

    private async Task ConsumePcmAsync(PcmSession session)
    {
        string? stream = null, documentToken = null;
        long nextFrame = 0;
        // Single consumer. AddPacket copies the samples before returning.
        byte[] bytes = new byte[BrowserPcmBuffer.PacketFrames * 2 * sizeof(float)];
        await foreach (string json in session.Messages.Reader.ReadAllAsync())
        {
            if (Volatile.Read(ref session.Stopped)) break;
            try
            {
                using var doc = JsonDocument.Parse(json); var data = doc.RootElement;
                string currentToken = Volatile.Read(ref session.Token);
                if (!data.TryGetProperty("karaokePcm", out var token) || token.GetString() != currentToken) continue;
                if (documentToken != currentToken) { documentToken = currentToken; stream = null; nextFrame = 0; }
                if (data.TryGetProperty("error", out _))
                {
                    string? code = data.TryGetProperty("code", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
                    FailPcm(session, currentToken, code); continue;
                }
                if (!data.TryGetProperty("stream", out var streamValue)) continue;
                string? incoming = streamValue.GetString();
                if (string.IsNullOrEmpty(incoming) || incoming.Length > 96) continue;
                if (!data.TryGetProperty("sampleRate", out var rate) || rate.GetInt32() != AudioFormat.Rate) continue;
                if (data.TryGetProperty("state", out var state) && state.GetString() == "stream")
                {
                    lock (session.Gate)
                    {
                        if (currentToken == session.Token && !session.Stopped)
                        { stream = incoming; nextFrame = 0; session.Input.Reset(); }
                    }
                    continue;
                }
                if (stream != incoming || !data.TryGetProperty("frame", out var position) ||
                    !position.TryGetInt64(out long frame) || frame < 0 || frame % 2048 != 0 || frame < nextFrame) continue;
                if (!data.TryGetProperty("encoding", out var encoding) || encoding.GetString() != "f32le" ||
                    !data.TryGetProperty("pcm", out var payload) || payload.ValueKind != JsonValueKind.String) continue;
                string encoded = payload.GetString()!;
                if (encoded.Length != 21848) continue;
                if (!Convert.TryFromBase64String(encoded, bytes, out int written) || written != bytes.Length) continue;
                // Publishing and navigation/stop resets share one short gate.
                lock (session.Gate)
                {
                    if (currentToken != session.Token || session.Stopped) continue;
                    long missing = frame - nextFrame;
                    if (missing > 0) Interlocked.Add(ref session.MissingFrames, missing);
                    session.Input.AddPacket(bytes, missing);
                    nextFrame = frame + BrowserPcmBuffer.PacketFrames;
                    pcmHasPackets = true;
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException)
            { /* Ignore malformed webpage messages. */ }
        }
    }

    private void FailPcm(PcmSession session, string expectedToken, string? code)
    {
        lock (session.Gate)
        {
            if (session.Stopped || session.Token != expectedToken || session.Failed != 0) return;
            session.Failed = 1;
        }
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!closed && ReferenceEquals(pcmSession, session) && session.Token == expectedToken)
                PcmFailed?.Invoke(code switch
                {
                    "module_load" => "網頁音訊模組載入失敗（PCM-MODULE）。請停止混音後重試，並提供網站網址以便檢查。",
                    "worklet_unavailable" => "目前瀏覽器無法使用音訊處理模組（PCM-WORKLET）。請更新 WebView2 Runtime 後重試。",
                    "sample_rate" => "目前音訊裝置無法提供 48 kHz 網頁擷取（PCM-RATE）。請改用其他裝置或本機歌曲。",
                    "processor" => "網頁音訊處理中斷（PCM-PROCESSOR）。請停止混音後重試。",
                    "busy" => "網頁音訊資料處理不及（PCM-BUSY）。請停止混音後重試。",
                    _ => "此網頁無法提供音訊擷取（PCM-CAPTURE）。請確認影片已播放；部分受保護或嵌入播放器無法使用相容模式。"
                });
        }));
    }

    private Task EndPcmWorker()
    {
        var session = pcmSession;
        pcmSession = null; pcmToken = null; pcmHasPackets = false;
        if (session == null) return Task.CompletedTask;
        lock (session.Gate)
        {
            Volatile.Write(ref session.Stopped, true);
            pcmHasPackets = false;
            session.Input.Reset();
        }
        session.Messages.Writer.TryComplete();
        return session.Worker;
    }

    private void SuspendDocumentPcm()
    {
        var session = pcmSession;
        if (session == null) return;
        lock (session.Gate)
        {
            string token = Guid.NewGuid().ToString("N");
            Volatile.Write(ref session.Token, token); pcmToken = token;
            session.Input.Reset(); pcmHasPackets = false;
        }
    }

    public async Task StopPcmAsync()
    {
        var owner = pcmMuteOwner;
        Task worker = EndPcmWorker();
        try { if (!closed && Browser.CoreWebView2 != null) await Browser.CoreWebView2.ExecuteScriptAsync("window.karaokePcm?.stop();"); }
        catch (Exception) { /* Browser teardown may already be in progress. */ }
        finally
        {
            if (owner != null && ReferenceEquals(pcmMuteOwner, owner) && pcmSession == null)
            {
                pcmMuteOwner = null;
                if (!closed && Browser.CoreWebView2 != null) Browser.CoreWebView2.IsMuted = owner.OriginalBrowserMuted;
            }
        }
        await worker;
    }
}
