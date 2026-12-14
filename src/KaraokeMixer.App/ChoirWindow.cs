using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KaraokeMixer.Audio;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

internal sealed class ChoirWindow : Window
{
    private readonly Func<(SongSource Song, string Path)?> acquire;
    private readonly Action<bool, bool> route;
    private readonly Func<TuningClient> makeClient;
    private readonly ChoirClock clock = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly CheckBox consent = new() { Name = "ChoirConsent", Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBox joinCode = new() { Name = "ChoirJoinCode", MaxLength = 64, MinHeight = 30 };
    private readonly TextBox youtubeLink = new() { Name = "ChoirYoutubeLink", MaxLength = 1024, MinHeight = 30 };
    private readonly TextBox roomCode = new() { Name = "ChoirRoomCode", IsReadOnly = true, FontSize = 24, MinHeight = 36 };
    private readonly TextBlock status = Text("", "ChoirStatus");
    private readonly TextBlock position = Text("", "ChoirPosition");
    private readonly TextBlock targetLabel = Text("");
    private readonly Slider target = new() { Minimum = 0, Maximum = 1000, SmallChange = 1000, LargeChange = 5000 };
    private readonly Button create = Button("開啟合唱房", "ChoirCreate"), join = Button("加入合唱房", "ChoirJoin");
    private readonly Button copy = Button("複製房間碼", "ChoirCopy"), ready = Button("我準備好了", "ChoirReady");
    private readonly Button play = Button("播放", "ChoirPlay"), pause = Button("暫停", "ChoirPause");
    private readonly Button restart = Button("從頭播放", "ChoirRestart"), seek = Button("跳到指定位置", "ChoirSeek");
    private readonly Button leave = Button("結束合唱房", "ChoirLeave");
    private readonly StackPanel admission = new(), room = new(), controls = new(), invite = new();
    private SongSource? song;
    private ChoirYoutubeWindow? youtube;
    private string? videoId;
    private TuningClient? client;
    private CancellationTokenSource? session;
    private ChoirView? view;
    private ChoirCommand? queued;
    private bool busy, closed, notice, owns, host;
    private double nextPoll, lastTiming, lastCorrection, driftSince;
    private long revision = -1;
    private int duration;

    internal ChoirWindow(Func<(SongSource Song, string Path)?> acquire, Action<bool, bool> route, Func<TuningClient>? makeClient = null)
    {
        this.acquire = acquire; this.route = route; this.makeClient = makeClient ?? CreateClient;
        Title = "雙人合唱房（測試中・未驗證）";
        Width = 570; Height = 680; MinWidth = 330; MinHeight = 340;
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new StackPanel { Margin = new Thickness(18) };
        var scroll = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(BackgroundProperty, "AppBackground");
        Content = scroll;
        root.Children.Add(new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold });
        root.Children.Add(admission);
        admission.Children.Add(Text("本機模式：兩邊使用同一份檔案。先選耳機、Key 歸零並開始混音，伴奏先不要播放。"));
        admission.Children.Add(Text("請在 Discord 同一個語音頻道連麥。本機模式只有房主送伴奏，加入者只送人聲。網路與裝置延遲仍可能讓聽眾聽到人聲有先後。"));
        admission.Children.Add(Text("同意後，程式會傳送房間識別碼、安裝 UUID、服務驗證資訊、版本、伴奏檔案指紋與長度、準備狀態及播放指令。後台會收到來源 IP。程式不傳送麥克風、伴奏原檔、錄音、歌名或檔案路徑。"));
        admission.Children.Add(Text("房間同步資料只留在後台記憶體，離房、逾時或服務重啟後清除。安裝與最近連線紀錄依既有服務政策保存，預設未活動 365 天清理；有封鎖或未到期回報時依政策延長。此同意與使用統計分開。"));
        admission.Children.Add(Text("YouTube 模式：雙方用官方播放器各自收聽。影片識別碼放在分享給對方的房間碼；後台只收比對用的指紋與長度。官方播放器直接連 YouTube。"));
        consent.Content = Text("我已閱讀，並同意傳送本次合唱所需的資料。");
        admission.Children.Add(consent);
        admission.Children.Add(Text("開房用 YouTube 連結（留空使用本機檔案）"));
        admission.Children.Add(youtubeLink);
        admission.Children.Add(create);
        admission.Children.Add(Text("加入：貼上房主給的完整房間碼"));
        admission.Children.Add(joinCode);
        admission.Children.Add(join);
        root.Children.Add(status);
        root.Children.Add(room);
        room.Children.Add(position);
        room.Children.Add(invite);
        invite.Children.Add(Text("只把房間碼交給受邀歌手。"));
        invite.Children.Add(roomCode); invite.Children.Add(copy);
        room.Children.Add(ready);
        room.Children.Add(controls);
        var playback = new WrapPanel();
        playback.Children.Add(play); playback.Children.Add(pause); playback.Children.Add(restart);
        controls.Children.Add(playback);
        controls.Children.Add(targetLabel); controls.Children.Add(target); controls.Children.Add(seek);
        room.Children.Add(leave);

        consent.Checked += (_, _) => Refresh(); consent.Unchecked += (_, _) => Refresh();
        joinCode.TextChanged += (_, _) => Refresh();
        create.Click += async (_, _) => await EnterAsync(null);
        join.Click += async (_, _) => await EnterAsync(joinCode.Text.Trim());
        ready.Click += (_, _) => Queue(new("ready"));
        play.Click += (_, _) => Queue(new("play"));
        pause.Click += (_, _) => Queue(new("pause"));
        restart.Click += (_, _) => Queue(new("restart"));
        seek.Click += (_, _) => Queue(new("seek", (int)target.Value));
        leave.Click += (_, _) => End("已結束合唱房，伴奏已暫停。");
        target.ValueChanged += (_, _) => targetLabel.Text = L.F("跳轉位置：{0}", FormatMs((int)target.Value));
        copy.Click += (_, _) =>
        {
            if (view?.Code is null) return;
            try { Clipboard.SetText(roomCode.Text); Status("已複製房間碼。"); }
            catch (ExternalException) { Status("無法複製，請手動選取代碼。"); }
        };
        timer.Tick += async (_, _) => await TickAsync();
        Closed += (_, _) => { closed = true; End(""); };
        Refresh();
    }

    private static TuningClient CreateClient()
    {
        var config = UsageConfiguration.Load() ?? throw new InvalidDataException();
        return new(config, ClientIdentityStore.LoadOrCreate(), UpdateService.CurrentVersion);
    }

    private async Task EnterAsync(string? invitation)
    {
        if (closed || busy || owns || consent.IsChecked != true) return;
        string? code = null, id = null;
        if (invitation is not null)
        {
            if (ChoirYoutubeLink.Invitation(invitation) is not { } parsed) return;
            (code, id) = parsed;
        }
        else if (!string.IsNullOrWhiteSpace(youtubeLink.Text))
        {
            id = ChoirYoutubeLink.VideoId(youtubeLink.Text);
            if (id is null) { Status("請輸入有效的 YouTube 影片連結。"); return; }
        }
        var track = id is null ? acquire() : null;
        if (id is null && track is null) { Status("請先選擇本機伴奏與耳機，Key 歸零，開始混音後保持伴奏暫停。"); return; }
        var phase = new CancellationTokenSource();
        session = phase; busy = true; owns = true; host = code is null; song = track?.Song; videoId = id;
        if (song is not null) route(true, !host);
        Status("正在確認伴奏並連線…"); Refresh();
        try
        {
            string hash;
            if (id is not null)
            {
                var player = new ChoirYoutubeWindow(id) { Owner = this };
                youtube = player;
                player.Closed += (_, _) => { if (youtube == player) { youtube = null; End("YouTube 播放器已關閉，合唱房已結束。"); } };
                player.Show();
                var preparedDuration = await player.PrepareAsync(phase.Token);
                if (session != phase) return;
                if (preparedDuration is null) { End(ChoirYoutubeWindow.PlaybackError); return; }
                duration = preparedDuration.Value;
                hash = ChoirYoutubeLink.Fingerprint(id);
            }
            else if (track is { } local)
            {
                duration = (int)Math.Clamp(local.Song.Duration.TotalMilliseconds, 0, ChoirRules.MaxDurationMs + 1);
                if (duration is < 1 or > ChoirRules.MaxDurationMs) { End("伴奏長度無效，合唱房最多支援 4 小時的檔案。"); return; }
                await using var stream = new FileStream(local.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, phase.Token));
            }
            else throw new InvalidDataException();
            if (session != phase) return;
            var transport = makeClient();
            client = transport;
            await transport.PrepareChoirAsync(phase.Token);
            double sent = ChoirClock.LocalMs;
            var result = await transport.EnterChoirAsync(new(new(hash, duration), true, code), phase.Token);
            if (session != phase) return;
            lastTiming = ChoirClock.LocalMs;
            Receive(result, sent);
            notice = false;
            timer.Start();
        }
        catch (TuningServiceException error) { if (session == phase) End(Error(error.Status)); }
        catch (Exception) { if (session == phase) End(id is null ? "無法讀取伴奏或建立合唱連線。" : "無法開啟 YouTube 播放器或建立合唱連線。"); }
        finally { if (session == phase) { busy = false; Refresh(); } }
    }

    private void Queue(ChoirCommand action)
    {
        if (view is null || queued is not null || !clock.Ready) return;
        queued = action; notice = false; Refresh();
    }

    private async Task TickAsync()
    {
        if (session is not { } phase || view is not { } current || client is not { } transport || song is null && youtube is null) return;
        double local = ChoirClock.LocalMs;
        if (local - lastTiming >= 3500) { End("同步連線中斷，伴奏已暫停。請重新開房。"); return; }
        try { if (clock.Ready) ApplyCue(current, local); }
        catch (Exception) { End("無法同步本機伴奏，合唱房已結束。"); return; }
        if (busy || queued is null && local < nextPoll) return;
        var command = queued; queued = null;
        busy = true; nextPoll = local + 650;
        try
        {
            var result = command is null
                ? await transport.ReadChoirAsync(current.RoomId, phase.Token)
                : await transport.CommandChoirAsync(current.RoomId, command, phase.Token);
            if (session != phase) return;
            Receive(result, local);
            if (command is not null) notice = false;
        }
        catch (TuningServiceException error)
        {
            if (session != phase) return;
            if (error.Status is 400 or 409 or 412) { notice = true; Status(Error(error.Status)); }
            else End(Error(error.Status));
        }
        catch (Exception) { if (session == phase) End("同步連線中斷，伴奏已暫停。請重新開房。"); }
        finally { if (session == phase) { busy = false; Refresh(); } }
    }

    private void Receive(ChoirView result, double sent)
    {
        bool CueValid(ChoirCue? cue) => cue is not null && cue.Revision >= 0 && cue.AtMs >= 0
            && cue.PositionMs >= 0 && cue.PositionMs <= result.DurationMs;
        if (result.RoomId == Guid.Empty || view is { } old && (old.RoomId != result.RoomId || result.ServerMs < old.ServerMs)
            || result.Host != host || result.ServerMs < 0 || Math.Abs(result.DurationMs - (long)duration) > 100
            || result.DurationMs is < 1 or > ChoirRules.MaxDurationMs
            || !CueValid(result.Current) || result.Current.AtMs > result.ServerMs
            || result.Pending is { } pending && (!CueValid(pending) || pending.Revision != result.Current.Revision + 1
                || pending.AtMs <= result.ServerMs || pending.AtMs - result.ServerMs > ChoirRules.LeadMs)
            || result.Code is not null && (!host || result.GuestPresent || !ChoirRules.ValidCode(result.Code)))
            throw new InvalidDataException();
        double received = ChoirClock.LocalMs;
        if (received - sent <= 1200) { clock.Observe(result.ServerMs, sent, received); lastTiming = received; }
        view = result;
        if (target.Maximum != result.DurationMs) target.Maximum = result.DurationMs;
        targetLabel.Text = L.F("跳轉位置：{0}", FormatMs((int)target.Value));
        Refresh();
    }

    private void ApplyCue(ChoirView current, double local)
    {
        double server = clock.ServerMs;
        var next = current.Pending;
        var cue = next is not null && server >= next.AtMs ? next : current.Current;
        if (cue.Revision < revision) return;
        int limit = Math.Min(duration, current.DurationMs);
        int ms = cue.PositionAt(server, limit);
        bool playing = cue.Playing && ms < limit;
        if (youtube is { } player)
        {
            if (revision != cue.Revision)
            {
                player.Apply(ms, playing);
                revision = cue.Revision;
            }
            else player.UpdateTarget(ms, playing);
        }
        else if (song is { } track) ApplyLocalCue(track, cue, ms, playing, local);
        string info = L.F("{0} / {1}", FormatMs(ms), FormatMs(limit));
        if (next is not null && server < next.AtMs)
            info += "  ·  " + L.F("{0} 秒後同步操作", Math.Ceiling((next.AtMs - server) / 1000));
        if (position.Text != info) position.Text = info;
    }

    private void ApplyLocalCue(SongSource track, ChoirCue cue, int ms, bool playing, double local)
    {
        if (revision != cue.Revision)
        {
            track.SetRoomPlayback(TimeSpan.FromMilliseconds(ms), playing);
            revision = cue.Revision; lastCorrection = local; driftSince = 0;
        }
        else if (!playing && track.IsPlaying)
            track.SetRoomPlayback(TimeSpan.FromMilliseconds(ms), false);
        else if (playing && (Math.Abs(track.RoomPosition.TotalMilliseconds - ms) > 150 || !track.IsPlaying) && local - lastCorrection > 1000)
        {
            if (driftSince == 0) driftSince = local;
            if (local - driftSince >= 350)
            {
                track.SetRoomPlayback(TimeSpan.FromMilliseconds(ms), true);
                lastCorrection = local; driftSince = 0;
            }
        }
        else driftSince = 0;
    }

    private void End(string message)
    {
        timer.Stop();
        var phase = session; session = null;
        phase?.Cancel(); phase?.Dispose();
        var transport = client; client = null;
        var previous = view; view = null;
        queued = null; busy = false; notice = false; revision = -1;
        nextPoll = lastCorrection = driftSince = 0; clock.Clear();
        // Pause before restoring the normal output route, so guest music cannot leak.
        if (song is not null) { song.Pause(); route(false, false); }
        var player = youtube; youtube = null; videoId = null; player?.Close();
        owns = false; song = null;
        if (transport is not null)
        {
            if (previous is { } ended) _ = LeaveAsync(transport, ended.RoomId);
            else transport.Dispose();
        }
        consent.IsChecked = false; joinCode.Clear(); roomCode.Clear();
        Status(message); Refresh();
    }

    private static async Task LeaveAsync(TuningClient transport, Guid room)
    {
        using (transport)
            try { await transport.LeaveChoirAsync(room); }
            catch (Exception) { /* Server lease removes room state if the leave cannot arrive. */ }
    }

    private void Refresh()
    {
        bool entered = view is not null;
        admission.Visibility = entered ? Visibility.Collapsed : Visibility.Visible;
        room.Visibility = entered ? Visibility.Visible : Visibility.Collapsed;
        consent.IsEnabled = joinCode.IsEnabled = youtubeLink.IsEnabled = !owns;
        create.IsEnabled = !owns && consent.IsChecked == true;
        join.IsEnabled = create.IsEnabled && ChoirYoutubeLink.Invitation(joinCode.Text) is not null;
        if (view is not { } current) return;
        invite.Visibility = current.Code is null ? Visibility.Collapsed : Visibility.Visible;
        roomCode.FontSize = videoId is null ? 24 : 17;
        roomCode.Text = current.Code is { } code && videoId is { } id ? ChoirYoutubeLink.Share(code, id) : current.Code ?? "";
        controls.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
        ready.IsEnabled = clock.Ready && queued is null && !busy && !(host ? current.HostReady : current.GuestReady);
        bool change = host && clock.Ready && current.HostReady && current.GuestReady && current.Pending is null && queued is null && !busy;
        play.IsEnabled = change && !current.Current.Playing; pause.IsEnabled = change && current.Current.Playing;
        restart.IsEnabled = seek.IsEnabled = change;
        if (!notice)
        {
            string line = L.T(videoId is not null ? "YouTube 伴奏只供各自監聽；請在 Discord 連麥。"
                : host ? "房主：Discord 輸出伴奏與自己人聲。" : "加入者：Discord 只輸出自己人聲。");
            status.Text = line + "\n" + L.T(!clock.Ready ? "正在確認同步時間…" : !current.GuestPresent
                ? "等待對方加入。" : current.HostReady && current.GuestReady ? "兩位歌手已準備。" : "請兩位歌手都按「我準備好了」。");
        }
    }

    private void Status(string value) => status.Text = L.T(value);
    private static string FormatMs(int ms) => $"{ms / 60000:00}:{ms / 1000 % 60:00}";
    private static string Error(int code) => code switch
    {
        404 or 405 => "目前後台未支援合唱房，需升級至 0.8.0。",
        401 or 403 => "合唱服務驗證未通過。",
        410 => "房間已結束、逾時或房間碼無效。",
        422 => "伴奏檔不一致。請選擇房主使用的同一份檔案。",
        409 => "房間已滿、尚有操作待完成，或你已在另一間合唱房。",
        412 => "請等兩位歌手都準備好。",
        429 => "合唱服務繁忙，請稍後再試。",
        _ => "無法連線到合唱服務。請檢查網路後重試。"
    };

    private static TextBlock Text(string value, string name = "") => new()
    { Name = name, Text = L.T(value), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private static Button Button(string value, string name) => new()
    { Name = name, Content = L.T(value), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 8, 5) };
}
