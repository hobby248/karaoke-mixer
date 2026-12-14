using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

/// <summary>Explicit session consent and bounded audio controls; never queues or replays mutations.</summary>
public sealed class CloudTuningWindow : Window
{
    private sealed class Editor(string action, TuningPermissions permission, bool boolean)
    {
        public string Action { get; } = action;
        public TuningPermissions Permission { get; } = permission;
        public bool Boolean { get; } = boolean;
        public StackPanel Panel { get; } = new() { Margin = new Thickness(0, 8, 0, 10) };
        public TextBox Number { get; } = new() { Width = 92, MinHeight = 32, Margin = new Thickness(0, 0, 8, 0) };
        public Slider Slider { get; } = new() { Minimum = 0, Maximum = 150, SmallChange = 1, LargeChange = 5, MinWidth = 0 };
        public CheckBox Toggle { get; } = new() { MinHeight = 32 };
        public Button Apply { get; } = new() { Content = "套用此項", MinHeight = 34 };
    }

    private readonly Func<TuningState> snapshot;
    private readonly Func<TuningCommand, CancellationToken, Task<TuningState>> execute;
    private readonly Func<TuningClient>? clientFactory;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CheckBox consent = new()
    {
        Name = "CloudTuningConsent",
        Content = new TextBlock { Text = "我同意以 HTTPS 分享本次調音狀態與指令；不傳音訊或檔案，連線結束清除暫存。", TextWrapping = TextWrapping.Wrap },
        Margin = new Thickness(0, 10, 0, 14), VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly CheckBox allowMic = new() { Content = "麥克風", IsChecked = true };
    private readonly CheckBox allowMusic = new() { Content = "伴奏", IsChecked = true };
    private readonly CheckBox allowMix = new() { Content = "混音", IsChecked = true };
    private readonly Button create = new() { Name = "CloudTuningCreate", Content = "產生協助碼" };
    private readonly Button join = new() { Name = "CloudTuningJoin", Content = "連線並申請協助" };
    private readonly Button end = new() { Name = "CloudTuningEnd", Content = "結束協助並撤回權限", IsEnabled = false };
    private readonly Button copy = new() { Name = "CloudTuningCopy", Content = "複製協助碼", IsEnabled = false };
    private readonly Button approve = new() { Name = "CloudTuningApprove", Content = "允許本次協助" };
    private readonly Button deny = new() { Name = "CloudTuningDeny", Content = "拒絕並結束" };
    private readonly Button refreshForm = new() { Name = "CloudTuningRefreshForm", Content = "放棄編輯並讀取目前設定" };
    private readonly TextBox joinCode = new() { Name = "CloudTuningJoinCode", MaxLength = 10, MinWidth = 0, FontSize = 22, Margin = new Thickness(0, 6, 0, 8) };
    private readonly TextBox invitationCode = new() { Name = "CloudTuningCode", IsReadOnly = true, Tag = "UserData", FontSize = 26, HorizontalContentAlignment = HorizontalAlignment.Center, MinWidth = 0 };
    private readonly TextBlock roleText = Text("尚未連線");
    private readonly TextBlock status = Text("請先勾選本次分享同意，再選擇主機或協助者。");
    private readonly TextBlock expiry = Text("");
    private readonly TextBlock formVersion = Text("");
    private readonly TextBlock latestVersion = Text("");
    private readonly TextBlock inputLevel = Text("");
    private readonly TextBlock gateStatus = Text("");
    private readonly TextBlock receipt = Text("");
    private readonly TextBlock capabilities = Text("");
    private readonly StackPanel approvalPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 8) };
    private readonly StackPanel helperPanel = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, Editor> editors = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, bool> executed = new();
    private TuningClient? client;
    private CancellationTokenSource? phaseCancellation;
    private Guid? sessionId, acknowledgedCommand, pendingCommand;
    private DateTimeOffset sessionExpires, codeExpires, pendingExpires;
    private TuningPermissions permissions;
    private TuningState? latestState;
    private long generation;
    private long? editingRevision;
    private bool owner, ownerApproved, helperActive, acknowledgedApplied, ioBusy, rendering, dirty, closed;
    private string statusKey = "請先勾選本次分享同意，再選擇主機或協助者。", roleKey = "尚未連線", receiptKey = "";

    public CloudTuningWindow(Func<TuningState> snapshot, Func<TuningCommand, CancellationToken, Task<TuningState>> execute, Func<TuningClient>? clientFactory = null)
    {
        this.snapshot = snapshot; this.execute = execute; this.clientFactory = clientFactory;
        NameScope.SetNameScope(this, new NameScope());
        Title = "跨網路協助調音";
        Width = 640; Height = 820; MinWidth = 360; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new StackPanel { Margin = new Thickness(18), MinWidth = 0 };
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        root.Children.Add(new TextBlock { Text = "跨網路協助調音", FontSize = 23, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(Text("雙方開啟同一程式，以 10 位協助碼連線。主機必須另外按下允許，才會開放所選調音權限。"));
        root.Children.Add(Text("請只將協助碼交給信任的人。離線或結束即停止授權，本機混音會繼續。"));
        root.Children.Add(consent);
        root.Children.Add(Heading("主機：讓別人協助這台電腦"));
        root.Children.Add(Text("允許分享的調音範圍（至少一組；連線期間固定）："));
        var groups = new WrapPanel(); groups.Children.Add(allowMic); groups.Children.Add(allowMusic); groups.Children.Add(allowMix); root.Children.Add(groups);
        root.Children.Add(create); root.Children.Add(invitationCode); root.Children.Add(copy); root.Children.Add(expiry);
        root.Children.Add(Heading("協助者：調整另一台電腦"));
        root.Children.Add(Text("輸入對方的 10 位協助碼")); root.Children.Add(joinCode); root.Children.Add(join);
        root.Children.Add(Heading("連線狀態")); root.Children.Add(roleText); root.Children.Add(status);
        approvalPanel.Children.Add(Text("有協助者申請連線。允許對方調整已勾選的項目嗎？"));
        var approvalButtons = new WrapPanel(); approvalButtons.Children.Add(approve); approvalButtons.Children.Add(deny); approvalPanel.Children.Add(approvalButtons); root.Children.Add(approvalPanel);
        root.Children.Add(end); root.Children.Add(receipt);
        helperPanel.Children.Add(Heading("允許的調音項目")); helperPanel.Children.Add(latestVersion); helperPanel.Children.Add(formVersion);
        helperPanel.Children.Add(Text("編輯時會保留原版本。若主機已變更，套用可能發生衝突；請重新讀取後再手動操作。"));
        helperPanel.Children.Add(inputLevel); helperPanel.Children.Add(gateStatus); helperPanel.Children.Add(capabilities);
        AddNumber("micGain", "麥克風音量（%）", TuningPermissions.Microphone, 0, 150);
        AddNumber("micBoostDb", "麥克風額外增益（%）", TuningPermissions.Microphone, 0, 900);
        AddBoolean("micGateEnabled", "啟用麥克風噪音門", TuningPermissions.Microphone);
        AddNumber("micGateThresholdDb", "噪音門門檻（dB）", TuningPermissions.Microphone, -80, -10);
        AddBoolean("micMute", "麥克風靜音", TuningPermissions.Microphone);
        AddNumber("musicGain", "伴奏輸出（聽眾，%）", TuningPermissions.Music, 0, 150);
        AddNumber("musicMonitorGain", "伴奏監聽（自己，%）", TuningPermissions.Music, 0, 150);
        AddNumber("key", "伴奏升降 Key", TuningPermissions.Music, -12, 12);
        AddBoolean("musicMute", "伴奏輸出靜音", TuningPermissions.Music);
        AddNumber("masterGain", "混音輸出（聽眾，%）", TuningPermissions.Mix, 0, 100);
        AddNumber("echo", "人聲回音（%）", TuningPermissions.Mix, 0, 40);
        AddBoolean("monitorMic", "監聽我的人聲", TuningPermissions.Mix);
        refreshForm.Click += (_, _) => { if (!ioBusy && pendingCommand is null) { dirty = false; editingRevision = null; RenderHelper(); } };
        helperPanel.Children.Add(refreshForm); root.Children.Add(helperPanel);
        root.Children.Add(Text("本次連線最長 1 小時；協助碼 5 分鐘有效。只傳調音狀態與指令，不提供音訊、檔案、播放或錄音控制。"));
        create.Click += async (_, _) => await BeginAsync(true);
        join.Click += async (_, _) => await BeginAsync(false);
        approve.Click += async (_, _) => await ApproveAsync(true);
        deny.Click += async (_, _) => await ApproveAsync(false);
        end.Click += (_, _) => StopLocally();
        copy.Click += (_, _) => { try { if (owner && sessionId.HasValue && DateTimeOffset.UtcNow < codeExpires) { Clipboard.SetText(invitationCode.Text); SetStatus("協助碼已複製。請只提供給信任的人。"); } } catch { SetStatus("暫時無法複製，請手動抄下協助碼。"); } };
        consent.Checked += (_, _) => RefreshButtons(); consent.Unchecked += (_, _) => RefreshButtons();
        foreach (var group in new[] { allowMic, allowMusic, allowMix }) { group.Checked += (_, _) => RefreshButtons(); group.Unchecked += (_, _) => RefreshButtons(); }
        joinCode.TextChanged += (_, _) => RefreshButtons();
        timer.Tick += async (_, _) => await TickAsync();
        Closed += (_, _) => { closed = true; StopLocally(); };
        L.Changed += LanguageChanged;
        Closed += (_, _) => L.Changed -= LanguageChanged;
        allowMic.Name = "CloudTuningAllowMic"; allowMusic.Name = "CloudTuningAllowMusic"; allowMix.Name = "CloudTuningAllowMix";
        status.Name = "CloudTuningStatus"; roleText.Name = "CloudTuningRole"; receipt.Name = "CloudTuningReceipt";
        foreach (FrameworkElement element in new FrameworkElement[] { consent, create, join, end, copy, approve, deny, refreshForm, joinCode, invitationCode, allowMic, allowMusic, allowMix, status, roleText, receipt }) RegisterName(element.Name, element);
        RefreshButtons();
    }

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 5), MinWidth = 0 };
    private static TextBlock Heading(string value) => new() { Text = value, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 6) };
    private TuningPermissions SelectedPermissions => (allowMic.IsChecked == true ? TuningPermissions.Microphone : 0) | (allowMusic.IsChecked == true ? TuningPermissions.Music : 0) | (allowMix.IsChecked == true ? TuningPermissions.Mix : 0);
    private static bool ValidCode(string text) => text.Length == 10 && text.All(c => c is >= '0' and <= '9');
    private bool Current(long phase, CancellationToken token) => !closed && !token.IsCancellationRequested && Interlocked.Read(ref generation) == phase;
    private void SetStatus(string text) { statusKey = text; status.Text = L.T(text); }
    private void SetRole(string text) { roleKey = text; roleText.Text = L.T(text); }
    private void SetReceipt(string text) { receiptKey = text; receipt.Text = L.T(text); }
    private void RenderExpiry() => expiry.Text = owner && sessionId.HasValue ? L.F("協助碼有效至：{0}\n本次連線截止：{1}", codeExpires.ToLocalTime().ToString("HH:mm:ss"), sessionExpires.ToLocalTime().ToString("HH:mm:ss")) : "";
    private void LanguageChanged() { if (!closed) { SetStatus(statusKey); SetRole(roleKey); SetReceipt(receiptKey); RenderExpiry(); RenderHelper(); RefreshButtons(); } }

    private void AddNumber(string action, string label, TuningPermissions permission, double minimum, double maximum)
    {
        var editor = new Editor(action, permission, false);
        editor.Number.Name = "CloudTuning_" + action; editor.Apply.Name = "CloudTuningApply_" + action;
        editor.Slider.Name = "CloudTuningSlider_" + action;
        editor.Slider.Minimum = minimum; editor.Slider.Maximum = maximum;
        editor.Slider.IsSnapToTickEnabled = true; editor.Slider.TickFrequency = 1;
        editor.Panel.Children.Add(Text(label)); editor.Panel.Children.Add(editor.Slider);
        var row = new WrapPanel(); row.Children.Add(editor.Number); row.Children.Add(editor.Apply); editor.Panel.Children.Add(row);
        editor.Number.PreviewGotKeyboardFocus += (_, _) => BeginEditing();
        editor.Slider.PreviewGotKeyboardFocus += (_, _) => BeginEditing();
        editor.Slider.PreviewMouseDown += (_, _) => BeginEditing();
        editor.Number.TextChanged += (_, _) =>
        {
            if (rendering) return; BeginEditing();
            if (TryNumber(editor.Number.Text, out double number) && number >= minimum && number <= maximum)
            { rendering = true; try { editor.Slider.Value = number; } finally { rendering = false; } }
        };
        editor.Slider.ValueChanged += (_, _) =>
        {
            if (rendering) return; BeginEditing();
            rendering = true; try { editor.Number.Text = editor.Slider.Value.ToString("0.###", CultureInfo.CurrentCulture); } finally { rendering = false; }
        };
        editor.Apply.Click += async (_, _) => await SendAsync(editor);
        RegisterName(editor.Number.Name, editor.Number); RegisterName(editor.Slider.Name, editor.Slider); RegisterName(editor.Apply.Name, editor.Apply);
        editors.Add(action, editor); helperPanel.Children.Add(editor.Panel);
    }

    private void AddBoolean(string action, string label, TuningPermissions permission)
    {
        var editor = new Editor(action, permission, true); editor.Toggle.Content = label;
        editor.Toggle.Name = "CloudTuning_" + action; editor.Apply.Name = "CloudTuningApply_" + action;
        editor.Toggle.PreviewGotKeyboardFocus += (_, _) => BeginEditing();
        editor.Toggle.PreviewMouseDown += (_, _) => BeginEditing();
        editor.Toggle.Checked += (_, _) => { if (!rendering) BeginEditing(); };
        editor.Toggle.Unchecked += (_, _) => { if (!rendering) BeginEditing(); };
        editor.Apply.Click += async (_, _) => await SendAsync(editor);
        RegisterName(editor.Toggle.Name, editor.Toggle); RegisterName(editor.Apply.Name, editor.Apply);
        editor.Panel.Children.Add(editor.Toggle); editor.Panel.Children.Add(editor.Apply);
        editors.Add(action, editor); helperPanel.Children.Add(editor.Panel);
    }

    private static bool TryNumber(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);

    private TuningClient CreateClient()
    {
        if (clientFactory is not null) return clientFactory();
        var configuration = UsageConfiguration.Load() ?? throw new InvalidDataException();
        return new TuningClient(configuration, ClientIdentityStore.LoadOrCreate(), UpdateService.CurrentVersion);
    }

    private void BeginEditing()
    {
        if (rendering || !helperActive || latestState is null || pendingCommand.HasValue) return;
        if (!dirty) { dirty = true; editingRevision = latestState.Revision; }
        formVersion.Text = L.F("輸入依據版本：{0}", editingRevision);
    }

    private async Task BeginAsync(bool asOwner)
    {
        if (closed || ioBusy || client is not null || sessionId.HasValue || consent.IsChecked != true) return;
        TuningPermissions requested = SelectedPermissions;
        string code = joinCode.Text.Trim();
        if (asOwner && requested == TuningPermissions.None) { SetStatus("請至少允許一組調音權限。"); return; }
        if (!asOwner && !ValidCode(code)) { SetStatus("請輸入 10 位數字協助碼。"); return; }
        long phase = Interlocked.Increment(ref generation);
        var cancellation = new CancellationTokenSource(); phaseCancellation = cancellation; CancellationToken token = cancellation.Token;
        owner = asOwner; ioBusy = true; permissions = asOwner ? requested : TuningPermissions.None;
        SetRole(asOwner ? "目前角色：主機" : "目前角色：協助者");
        SetStatus("正在建立安全連線，請稍候。"); RefreshButtons();
        try
        {
            var service = CreateClient(); client = service;
            if (!Current(phase, token)) return;
            if (asOwner)
            {
                TuningState initial = snapshot(); if (!TuningRules.ValidState(initial)) throw new InvalidDataException();
                var invitation = await service.CreateAsync(new(Guid.NewGuid(), initial, requested, true), token);
                if (!Current(phase, token)) return;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (invitation.CodeExpires <= now || invitation.CodeExpires > now.AddMinutes(5).AddSeconds(5) || invitation.Expires <= now || invitation.Expires > now.AddHours(1).AddSeconds(5)) throw new InvalidDataException();
                sessionId = invitation.SessionId; sessionExpires = invitation.Expires; codeExpires = invitation.CodeExpires;
                invitationCode.Text = invitation.Code;
                RenderExpiry();
                SetStatus("等待協助者輸入代碼；連線申請仍需要你明確允許。");
            }
            else
            {
                Guid joined = await service.JoinAsync(code, true, token); if (!Current(phase, token)) return;
                sessionId = joined; sessionExpires = DateTimeOffset.UtcNow.AddHours(1);
                SetStatus("已送出連線申請，等待主機允許。");
            }
            if (Current(phase, token)) timer.Start();
        }
        catch (Exception) { if (Current(phase, token)) StopWithStatus("無法建立協助連線。請確認代碼、服務設定與網路後重新勾選同意。"); }
        finally { if (Current(phase, token)) { ioBusy = false; RefreshButtons(); } }
    }

    private async Task ApproveAsync(bool allow)
    {
        var cancellation = phaseCancellation;
        if (!owner || !sessionId.HasValue || client is null || ioBusy || cancellation is null || approvalPanel.Visibility != Visibility.Visible) return;
        long phase = Interlocked.Read(ref generation); CancellationToken token = cancellation.Token; var service = client; Guid id = sessionId.Value;
        if (!Current(phase, token)) return;
        ioBusy = true; RefreshButtons();
        try
        {
            await service.ApproveAsync(id, allow, token); if (!Current(phase, token)) return;
            approvalPanel.Visibility = Visibility.Collapsed;
            if (!allow) { StopWithStatus("已拒絕協助申請；本機混音不受影響。"); return; }
            ownerApproved = true; SetStatus("協助已允許；可隨時結束並撤回權限。");
        }
        catch (Exception) { if (Current(phase, token)) StopWithStatus("連線無法確認，已停止授權；本機混音會繼續。"); }
        finally { if (Current(phase, token)) { ioBusy = false; RefreshButtons(); } }
    }

    private async Task TickAsync()
    {
        var cancellation = phaseCancellation;
        if (closed || ioBusy || !sessionId.HasValue || client is null || cancellation is null) return;
        long phase = Interlocked.Read(ref generation); CancellationToken token = cancellation.Token; var service = client; Guid id = sessionId.Value;
        if (!Current(phase, token)) return;
        if (DateTimeOffset.UtcNow >= sessionExpires) { StopWithStatus("本次協助已到期，已停止授權；本機混音會繼續。"); return; }
        ioBusy = true; RefreshButtons();
        try
        {
            if (owner)
            {
                TuningState local = snapshot(); if (!TuningRules.ValidState(local)) throw new InvalidDataException();
                Guid? ack = acknowledgedCommand; bool applied = acknowledgedApplied;
                var view = await service.PollAsync(id, new(local, ack, applied), token);
                if (!Current(phase, token)) return;
                if (ack.HasValue) { acknowledgedCommand = null; acknowledgedApplied = false; }
                if (view.Status == "active" && !ownerApproved) throw new InvalidDataException();
                approvalPanel.Visibility = view.Pending && !ownerApproved ? Visibility.Visible : Visibility.Collapsed;
                if (view.Pending) SetStatus("有協助者申請連線，請選擇允許或拒絕。");
                if (view.Delivery is { } delivery) await ApplyDeliveryAsync(delivery, phase, token);
            }
            else
            {
                var view = await service.ReadAsync(id, token); if (!Current(phase, token)) return; ReceiveHelper(view);
            }
        }
        catch (Exception) { if (Current(phase, token)) StopWithStatus("連線無法確認，已停止授權；本機混音會繼續。"); }
        finally { if (Current(phase, token)) { ioBusy = false; RefreshButtons(); } }
    }

    private async Task ApplyDeliveryAsync(TuningCommandDelivery delivery, long phase, CancellationToken token)
    {
        if (!Current(phase, token) || !ownerApproved || !sessionId.HasValue) return;
        var command = delivery.Command;
        if (executed.TryGetValue(command.Id, out bool prior)) { acknowledgedCommand = command.Id; acknowledgedApplied = prior; return; }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool allowed = TuningRules.ValidCommand(command) && delivery.Expires > now && delivery.Expires <= now.AddSeconds(5) &&
            TuningRules.Permission(command.Action) != TuningPermissions.None && (permissions & TuningRules.Permission(command.Action)) == TuningRules.Permission(command.Action);
        bool applied = false;
        // Mark before invoking the dispatcher callback; an identical delivery must never execute again.
        executed.Add(command.Id, false);
        if (allowed)
        {
            token.ThrowIfCancellationRequested(); if (!Current(phase, token)) return;
            try { var result = await execute(command, token); if (!Current(phase, token)) return; applied = TuningRules.ValidState(result) && result.Revision > command.ExpectedRevision; }
            catch (RemoteConflictException) { applied = false; }
        }
        if (!Current(phase, token)) return;
        executed[command.Id] = applied; acknowledgedCommand = command.Id; acknowledgedApplied = applied;
        SetReceipt(applied ? "已套用協助者的調音指令。" : "調音指令已過期、衝突或超出允許範圍，未套用。");
    }

    private void ReceiveHelper(HelperTuningView view)
    {
        if (view.Status == "pending") { if (helperActive) throw new InvalidDataException(); SetStatus("已送出連線申請，等待主機允許。"); helperPanel.Visibility = Visibility.Collapsed; return; }
        if (view.State is null || !TuningRules.ValidState(view.State) || view.Permissions == TuningPermissions.None || helperActive && permissions != view.Permissions || latestState is { } previous && view.State.Revision < previous.Revision) throw new InvalidDataException();
        permissions = view.Permissions; latestState = view.State; helperActive = true; helperPanel.Visibility = Visibility.Visible;
        SetStatus("已獲主機允許，可調整下列項目。只會傳送你手動套用的指令。");
        if (pendingCommand.HasValue && view.LastCommandId == pendingCommand)
        {
            if (view.LastCommandStatus is "applied" or "conflict" or "expired" or "uncertain")
            {
                SetReceipt(view.LastCommandStatus switch
                {
                    "applied" => "主機已確認套用。",
                    "conflict" => "主機設定已變更，未套用；已讀取目前設定，請手動重試。",
                    "expired" => "指令已過期，未套用；請確認目前設定後再手動操作。",
                    _ => "操作結果尚未確認；請確認目前設定，不會自動重送。"
                });
                pendingCommand = null; dirty = false; editingRevision = null;
            }
        }
        if (pendingCommand.HasValue && DateTimeOffset.UtcNow >= pendingExpires)
        {
            pendingCommand = null; dirty = false; editingRevision = null;
            SetReceipt("操作結果尚未確認；請確認目前設定，不會自動重送。");
        }
        RenderHelper();
    }

    private static double Number(TuningState value, string action) => action switch
    {
        "micGain" => value.MicGain, "micBoostDb" => value.MicBoostDb, "micGateThresholdDb" => value.MicGateThresholdDb,
        "musicGain" => value.MusicGain, "musicMonitorGain" => value.MusicMonitorGain,
        "masterGain" => value.MasterGain, "echo" => value.Echo, "key" => value.Key, _ => 0
    };
    private static bool Boolean(TuningState value, string action) => action switch
    { "micGateEnabled" => value.MicGateEnabled, "micMute" => value.MicMute, "musicMute" => value.MusicMute, "monitorMic" => value.MonitorMic, _ => false };
    private static bool Capable(TuningState value, string action) => action switch
    { "musicMonitorGain" => value.CanMusicMonitor, "key" => value.CanChangeKey, "monitorMic" => value.CanMonitor, _ => true };

    private void RenderHelper()
    {
        if (!helperActive || latestState is not { } current) return;
        latestVersion.Text = L.F("目前版本：{0}", current.Revision);
        formVersion.Text = L.F("輸入依據版本：{0}", editingRevision ?? current.Revision);
        inputLevel.Text = L.F("麥克風原始輸入：{0:0.0} dBFS", current.MicInputDb);
        gateStatus.Text = L.T(!current.MicGateEnabled ? "噪音門未啟用" : !current.Running ? "開始混音後顯示收音狀態" : current.MicGateOpen ? "噪音門開啟，人聲通過" : "噪音門關閉，抑制底噪");
        capabilities.Text = L.T("不支援的監聽或升降 Key 項目會停用。調音不會開始播放或錄音。");
        rendering = true;
        try
        {
            foreach (var editor in editors.Values)
            {
                editor.Panel.Visibility = (permissions & editor.Permission) != 0 ? Visibility.Visible : Visibility.Collapsed;
                if (dirty || pendingCommand.HasValue) continue;
                if (editor.Boolean) editor.Toggle.IsChecked = Boolean(current, editor.Action);
                else { double number = Number(current, editor.Action); if (editor.Action == "micBoostDb") number = GainPresentation.ExtraPercent(number); editor.Slider.Value = number; editor.Number.Text = number.ToString("0.###", CultureInfo.CurrentCulture); }
            }
        }
        finally { rendering = false; }
        RefreshButtons();
    }

    private async Task SendAsync(Editor editor)
    {
        var cancellation = phaseCancellation;
        if (owner || !helperActive || ioBusy || pendingCommand.HasValue || latestState is not { } current || current.Busy || client is null || !sessionId.HasValue || cancellation is null ||
            (permissions & editor.Permission) == 0 || !Capable(current, editor.Action)) return;
        JsonElement value;
        if (editor.Boolean) value = JsonSerializer.SerializeToElement(editor.Toggle.IsChecked == true);
        else
        {
            if (!TryNumber(editor.Number.Text, out double number) || editor.Action == "key" && number != Math.Truncate(number)) { SetStatus("請輸入範圍內的有效數值；升降 Key 須為整數。"); return; }
            if (editor.Action == "micBoostDb")
            {
                if (number < 0 || number > 900) { SetStatus("請輸入範圍內的有效數值；升降 Key 須為整數。"); return; }
                number = GainPresentation.BoostDb(number);
            }
            value = editor.Action == "key" ? JsonSerializer.SerializeToElement((int)number) : JsonSerializer.SerializeToElement(number);
        }
        var command = new TuningCommand(Guid.NewGuid(), editingRevision ?? current.Revision, editor.Action, value);
        if (!TuningRules.ValidCommand(command)) { SetStatus("請輸入範圍內的有效數值；升降 Key 須為整數。"); return; }
        long phase = Interlocked.Read(ref generation); CancellationToken token = cancellation.Token; var service = client; Guid id = sessionId.Value;
        if (!Current(phase, token)) return;
        pendingCommand = command.Id; pendingExpires = DateTimeOffset.UtcNow.AddSeconds(5); ioBusy = true;
        SetReceipt("指令傳送中；確認結果前無法傳送下一項。"); RefreshButtons();
        try
        {
            var view = await service.CommandAsync(id, command, token); if (!Current(phase, token)) return;
            SetReceipt("指令等待主機確認；不會自動重送。"); ReceiveHelper(view);
        }
        catch (TuningServiceException error) when (error.Status == 409)
        {
            if (!Current(phase, token)) return;
            pendingCommand = null; dirty = false; editingRevision = null;
            SetReceipt("主機設定已變更，未套用；已讀取目前設定，請手動重試。");
            try { var view = await service.ReadAsync(id, token); if (Current(phase, token)) ReceiveHelper(view); }
            catch (Exception) { if (Current(phase, token)) StopWithStatus("連線無法確認，已停止授權；本機混音會繼續。"); }
        }
        catch (Exception) { if (Current(phase, token)) StopWithStatus("操作結果尚未確認，已停止授權；請確認目前設定，不會自動重送。"); }
        finally { if (Current(phase, token)) { ioBusy = false; RefreshButtons(); } }
    }

    private void RefreshButtons()
    {
        bool active = client is not null || sessionId.HasValue;
        bool idle = !closed && !active && !ioBusy;
        consent.IsEnabled = idle; allowMic.IsEnabled = allowMusic.IsEnabled = allowMix.IsEnabled = idle;
        joinCode.IsEnabled = idle;
        create.IsEnabled = idle && consent.IsChecked == true && SelectedPermissions != TuningPermissions.None;
        join.IsEnabled = idle && consent.IsChecked == true && ValidCode(joinCode.Text.Trim());
        end.IsEnabled = (active || ioBusy) && !closed;
        copy.IsEnabled = owner && sessionId.HasValue && DateTimeOffset.UtcNow < codeExpires && !closed;
        approve.IsEnabled = deny.IsEnabled = owner && active && !ioBusy && approvalPanel.Visibility == Visibility.Visible;
        bool editable = !closed && !owner && helperActive && latestState is { Busy: false } && active && !pendingCommand.HasValue;
        refreshForm.IsEnabled = editable && !ioBusy;
        foreach (var editor in editors.Values)
        {
            bool allowed = editable && (permissions & editor.Permission) != 0 && latestState is { } current && Capable(current, editor.Action);
            editor.Apply.IsEnabled = allowed && !ioBusy; editor.Number.IsEnabled = allowed; editor.Slider.IsEnabled = allowed; editor.Toggle.IsEnabled = allowed;
        }
    }

    private void StopWithStatus(string message) { StopLocally(); SetStatus(message); }

    /// <summary>Revoke locally before any network cleanup. Safe to call repeatedly or during create/join.</summary>
    public void StopLocally()
    {
        long stoppedPhase = Interlocked.Increment(ref generation);
        var cancellation = Interlocked.Exchange(ref phaseCancellation, null);
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => FinishStop(cancellation, stoppedPhase))); return; }
        FinishStop(cancellation, stoppedPhase);
    }

    private void FinishStop(CancellationTokenSource? cancellation, long stoppedPhase)
    {
        if (Interlocked.Read(ref generation) != stoppedPhase) { cancellation?.Dispose(); return; }
        // Also cover a stop racing with synchronous create setup before its CTS was published.
        var pendingCancellation = Interlocked.Exchange(ref phaseCancellation, null);
        if (pendingCancellation is not null && !ReferenceEquals(pendingCancellation, cancellation))
        { try { pendingCancellation.Cancel(); } catch (ObjectDisposedException) { } pendingCancellation.Dispose(); }
        timer.Stop(); var previous = client; Guid? id = sessionId;
        client = null; sessionId = null; ownerApproved = false; helperActive = false; ioBusy = false;
        owner = false; permissions = TuningPermissions.None; acknowledgedCommand = null; acknowledgedApplied = false;
        pendingCommand = null; dirty = false; editingRevision = null; latestState = null; executed.Clear();
        approvalPanel.Visibility = helperPanel.Visibility = Visibility.Collapsed;
        invitationCode.Text = ""; expiry.Text = ""; SetReceipt(""); inputLevel.Text = ""; gateStatus.Text = "";
        latestVersion.Text = formVersion.Text = ""; joinCode.Text = ""; consent.IsChecked = false;
        SetRole("尚未連線"); SetStatus("協助已結束；本機混音不受影響。"); RefreshButtons();
        cancellation?.Dispose();
        if (previous is not null) _ = CleanupAsync(previous, id);
    }

    private static async Task CleanupAsync(TuningClient previous, Guid? id)
    {
        try { if (id.HasValue) { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await previous.EndAsync(id.Value, timeout.Token); } }
        catch (Exception) { /* Local revocation is already complete; server heartbeats also expire abandoned sessions. */ }
        finally { previous.Dispose(); }
    }
}
