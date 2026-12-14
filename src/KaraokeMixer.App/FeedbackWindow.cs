using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Microsoft.Win32;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

/// <summary>Explicit support messages/uploads; background polling only reads conversations.</summary>
public sealed class FeedbackWindow:Window
{
    private readonly UsageConfiguration? config;
    private readonly SupportClient? support;
    private readonly SupportStateStore? store;
    private readonly SupportLocalState state;
    private readonly bool offline;
    private readonly Func<CancellationToken,Task<DiagnosticSnapshot>>? diagnosticCapture;
    private readonly ClientIdentity? diagnosticIdentity;
    private readonly string? diagnosticFolder;
    private DiagnosticSnapshotWindow? diagnosticWindow;
    private readonly Button diagnostics=new(){Content="預覽／附加診斷資訊"};
    private readonly CancellationTokenSource cancellation=new();
    private readonly DispatcherTimer poll=new(){Interval=TimeSpan.FromSeconds(20)},draftTimer=new(){Interval=TimeSpan.FromMilliseconds(700)};
    private readonly TextBox subject=new(){MaxLength=120},message=new(){MaxLength=4000,AcceptsReturn=true,MinHeight=140,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},contact=new(){MaxLength=180};
    private readonly ComboBox category=new(){ItemsSource=new[]{"問題回報","功能建議","其他"},SelectedIndex=0};
    private readonly CheckBox consent=new(){Content="我同意將上述欄位送給營運者處理這份回報",Margin=new Thickness(0,12,0,8)};
    private readonly Button send=new(){Content="送出回報"},refresh=new(){Content="重新整理對話"},replySend=new(){Content="送出回覆"},chooseFiles=new(){Content="選擇附件"},upload=new(){Content="上傳選取的附件"},clearFiles=new(){Content="清除附件選取"};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)},ticketHeader=new(){Tag="UserData",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,8)},uploadTarget=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TabControl tabs=new();
    private readonly ListBox tickets=new(){MinHeight=90,Height=150,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly StackPanel messages=new();
    private readonly TextBox reply=new(){MaxLength=4000,AcceptsReturn=true,MinHeight=110,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly CheckBox replyConsent=new(){Content="我同意傳送這份回覆的文字",Margin=new Thickness(0,10,0,6)},fileConsent=new(){Content="我確認有權分享選取的檔案，並同意上傳這些附件",Margin=new Thickness(0,10,0,6)};
    private readonly TextBox fileNames=new(){IsReadOnly=true,Tag="UserData",TextWrapping=TextWrapping.Wrap,MinHeight=45};
    private readonly List<SelectedFile> selectedFiles=[];
    private readonly List<Action> staticDataRefresh=[],messageDataRefresh=[];
    private SupportTicketDetail? selectedTicket;
    private Guid? selectedId,attachmentMessageId;
    private bool busy,closed,suppress,ready,dirty,storageFailed,discardApproved;
    private sealed record SelectedFile(Guid Id,string Path,long Size,string Hash){public bool Uploaded {get;set;}}

    public FeedbackWindow(UsageConfiguration? configuration=null,ClientIdentity? identity=null,string? storeFolder=null,bool offline=false,System.Net.Http.HttpMessageHandler? handler=null,Func<CancellationToken,Task<DiagnosticSnapshot>>? diagnosticCapture=null)
    {
        this.offline=offline;config=configuration??UsageConfiguration.Load();this.diagnosticCapture=diagnosticCapture;diagnosticFolder=storeFolder;
        Title="問題回報與功能建議";Width=820;Height=900;MinWidth=420;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        state=new(){ClientId=Guid.Empty};
        string? initializationError=null;
        try
        {
            var owner=identity??(offline?new ClientIdentity(Guid.Parse("22222222-2222-4222-8222-222222222222"),new string('2',64)):ClientIdentityStore.LoadOrCreate());
            diagnosticIdentity=owner;
            string origin=config!=null?new Uri(config.Endpoint).GetLeftPart(UriPartial.Authority):"unconfigured";
            store=new SupportStateStore(owner.ClientId,origin,storeFolder??(offline?Path.Combine(Path.GetTempPath(),"KaraokeMixer-smoke-"+Guid.NewGuid().ToString("N")):null));
            state=store.Load();
            if(!offline&&config?.FeedbackEnabled==true)support=new SupportClient(config,owner,handler);
        }
        catch(Exception){storageFailed=true;initializationError="本機回報草稿或身分無法讀取，原始資料已保留；請聯絡作者。";}

        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);root.Children.Add(tabs);
        BuildCompose();BuildHistory();RestoreCompose();
        status.Text=initializationError??(config?.FeedbackEnabled==true?"回報草稿保存在這部電腦；文字與附件都需要你按下送出。":"回報服務尚未設定。可先透過 Discord id:quebecliec 聯絡作者。");
        subject.TextChanged+=DraftChanged;message.TextChanged+=DraftChanged;contact.TextChanged+=DraftChanged;
        category.SelectionChanged+=(_,_)=>{if(!UiPresentation.ApplyingLanguage)ScheduleDraft();};
        reply.TextChanged+=DraftChanged;consent.Click+=(_,_)=>UpdateButtons();replyConsent.Click+=(_,_)=>UpdateButtons();fileConsent.Click+=(_,_)=>UpdateButtons();
        send.Click+=async(_,_)=>await PerformAsync(SendNewAsync);
        diagnostics.Click+=(_,_)=>
        {
            if(selectedId is not {} ticket||support==null||diagnosticIdentity==null||this.diagnosticCapture==null)return;
            diagnosticWindow=new DiagnosticSnapshotWindow(diagnosticIdentity.ClientId,support.ServiceOrigin,ticket,this.diagnosticCapture,
                (value,token)=>support.UploadDiagnosticsAsync(ticket,value,token),token=>support.GetDiagnosticsAsync(ticket,token),diagnosticFolder){Owner=this};
            try{diagnosticWindow.ShowDialog();}finally{diagnosticWindow=null;}
        };
        replySend.Click+=async(_,_)=>await PerformAsync(SendReplyAsync);
        refresh.Click+=async(_,_)=>await PerformAsync(()=>RefreshHistoryAsync(true));
        chooseFiles.Click+=async(_,_)=>await PerformAsync(ChooseFilesAsync);
        upload.Click+=async(_,_)=>await PerformAsync(UploadFilesAsync);
        clearFiles.Click+=(_,_)=>ClearSelectedFiles();
        tickets.SelectionChanged+=async(_,_)=>
        {
            if(suppress||busy||tickets.SelectedItem is not ListBoxItem {Tag:SupportTicketSummary item})return;
            if(!SaveDraft())return;
            selectedId=item.Id;selectedTicket=null;attachmentMessageId=null;
            suppress=true;reply.Text=state.Replies.GetValueOrDefault(item.Id)?.Text??"";replyConsent.IsChecked=false;suppress=false;
            messages.Children.Clear();messageDataRefresh.Clear();ticketHeader.Text="";ClearSelectedFiles();await PerformAsync(()=>LoadTicketAsync(item.Id,true));
        };
        tabs.SelectionChanged+=async(sender,args)=>{if(args.Source==tabs&&tabs.SelectedIndex==1&&!busy&&selectedId is {} id)await PerformAsync(()=>LoadTicketAsync(id,true));};
        draftTimer.Tick+=(_,_)=>{draftTimer.Stop();SaveDraft();};
        poll.Tick+=async(_,_)=>{if(!busy&&!subject.IsKeyboardFocusWithin&&!message.IsKeyboardFocusWithin&&!reply.IsKeyboardFocusWithin&&!contact.IsKeyboardFocusWithin)await PerformAsync(()=>RefreshHistoryAsync(tabs.SelectedIndex==1),quiet:true);};
        Loaded+=async(_,_)=>{if(!offline&&support!=null){await PerformAsync(()=>RefreshHistoryAsync(false));if(!closed)poll.Start();}};
        L.Changed+=RefreshDataLanguage;
        Closing+=(_,args)=>args.Cancel=!PrepareOwnerClose();
        Closed+=(_,_)=>{closed=true;poll.Stop();draftTimer.Stop();cancellation.Cancel();support?.Dispose();L.Changed-=RefreshDataLanguage;};
        ready=true;UpdateButtons();
    }
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,5)};
    private void BuildCompose()
    {
        var panel=new StackPanel{Margin=new Thickness(12)};
        tabs.Items.Add(new TabItem{Header="新回報",Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
        panel.Children.Add(new TextBlock{Text="問題回報與功能建議",FontSize=23,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(Label("回報會連結程式 UUID，傳送你填寫的內容與程式版本。附件須另行選取並同意後才上傳；不會自動附加錄音、歌曲或錯誤記錄。使用統計關閉時也能回報。"));
        if(config?.FeedbackEnabled==true)
        {
            var notice=Label("");notice.Tag="UserData";
            Action updateNotice=()=>notice.Text=L.F("接收者：{0}；地區：{1}；回報保存 {2} 天。\n聯絡：{3}",config.Operator,config.Region,config.FeedbackRetentionDays,config.Contact);
            updateNotice();staticDataRefresh.Add(updateNotice);panel.Children.Add(notice);
            var privacy=new Button{Content="閱讀完整隱私告知",HorizontalAlignment=HorizontalAlignment.Left};
            privacy.Click+=(_,_)=>new ServicePrivacyWindow(config){Owner=this}.ShowDialog();panel.Children.Add(privacy);
        }
        void Field(string caption,Control control){panel.Children.Add(Label(caption));control.Padding=new Thickness(8);panel.Children.Add(control);}
        Field("回報類型",category);Field("主旨（最多 120 字）",subject);Field("詳細內容／重現步驟（最多 4000 字）",message);Field("聯絡方式（選填，例如 Discord ID）",contact);
        panel.Children.Add(Label("請勿填寫密碼、私密內容或不必要的他人資料。聯絡方式僅用於這份回報的回覆。"));
        panel.Children.Add(consent);panel.Children.Add(send);
        panel.Children.Add(Label("送出後可在「對話紀錄」查看作者回覆、補充文字及選取附件。"));
    }
    private void BuildHistory()
    {
        var panel=new StackPanel{Margin=new Thickness(12)};
        tabs.Items.Add(new TabItem{Header="對話紀錄",Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
        panel.Children.Add(refresh);panel.Children.Add(Label("選擇回報以查看對話與未讀回覆。"));panel.Children.Add(tickets);panel.Children.Add(ticketHeader);panel.Children.Add(messages);
        panel.Children.Add(diagnostics);
        panel.Children.Add(Label("診斷資訊需另外預覽並確認，與音檔／截圖附件及匿名統計分開。"));
        panel.Children.Add(Label("補充回覆（最多 4000 字）"));panel.Children.Add(reply);panel.Children.Add(replyConsent);panel.Children.Add(replySend);
        panel.Children.Add(Label("附件只會加入所選的本人訊息。音訊上限 100 MiB；圖片上限 10 MiB。每則訊息最多 5 個附件，每份回報最多 20 個。"));
        panel.Children.Add(uploadTarget);panel.Children.Add(chooseFiles);panel.Children.Add(fileNames);panel.Children.Add(fileConsent);
        var buttons=new WrapPanel();buttons.Children.Add(upload);buttons.Children.Add(clearFiles);panel.Children.Add(buttons);
    }
    private void RestoreCompose()
    {
        suppress=true;var pending=state.PendingTicket;
        subject.Text=pending?.Subject??state.Draft.Subject;message.Text=pending?.Message??state.Draft.Message;contact.Text=pending?.Contact??state.Draft.Contact;
        string kind=pending?.Category??state.Draft.Category;category.SelectedIndex=kind=="suggestion"?1:kind=="other"?2:0;suppress=false;
    }
    private void DraftChanged(object sender,TextChangedEventArgs args)=>ScheduleDraft();
    private void ScheduleDraft(){if(!ready||suppress||closed)return;dirty=true;discardApproved=false;draftTimer.Stop();draftTimer.Start();UpdateButtons();}
    public bool PrepareOwnerClose()
    {
        if(diagnosticWindow!=null&&!diagnosticWindow.PrepareOwnerClose())return false;
        draftTimer.Stop();
        if(!dirty||SaveDraft()||discardApproved)return true;
        discardApproved=UiMessage.Show(this,"草稿無法保存。仍要關閉並捨棄尚未保存的文字嗎？","設定未儲存",MessageBoxButton.YesNo)==MessageBoxResult.Yes;
        return discardApproved;
    }
    private bool SaveDraft()
    {
        if(!ready||!dirty||store==null||storageFailed)return !storageFailed;
        state.Draft=new(){Category=new[]{"bug","suggestion","other"}[Math.Clamp(category.SelectedIndex,0,2)],Subject=subject.Text,Message=message.Text,Contact=contact.Text};
        if(selectedId is {} id)
        {
            if(!state.Replies.TryGetValue(id,out var draft)){draft=new();state.Replies[id]=draft;}
            if(draft.PendingId==null)draft.Text=reply.Text;
        }
        try{store.Save(state);dirty=false;return true;}
        catch(Exception){if(!closed)status.Text="回報草稿尚未保存，請保留視窗內容後重試。";return false;}
    }
    private void Persist(){if(store==null||storageFailed)throw new InvalidOperationException();store.Save(state);dirty=false;}
    private void UpdateButtons()
    {
        bool enabled=!busy&&!storageFailed&&config?.FeedbackEnabled==true;bool pending=state.PendingTicket!=null;
        subject.IsEnabled=message.IsEnabled=contact.IsEnabled=category.IsEnabled=!busy&&!pending;
        send.Content=pending?"重試同一份回報":"送出回報";
        send.IsEnabled=enabled&&consent.IsChecked==true&&!string.IsNullOrWhiteSpace(subject.Text)&&!string.IsNullOrWhiteSpace(message.Text);
        refresh.IsEnabled=enabled;tickets.IsEnabled=!busy;
        bool hasTicket=selectedId!=null&&selectedTicket?.Id==selectedId;
        diagnostics.IsEnabled=enabled&&hasTicket&&diagnosticCapture!=null&&diagnosticIdentity!=null;
        bool pendingReply=selectedId is {} id&&state.Replies.TryGetValue(id,out var draft)&&draft.PendingId!=null;
        reply.IsEnabled=enabled&&hasTicket&&!pendingReply;replySend.Content=pendingReply?"重試同一份回覆":"送出回覆";
        replySend.IsEnabled=enabled&&hasTicket&&replyConsent.IsChecked==true&&!string.IsNullOrWhiteSpace(reply.Text);
        chooseFiles.IsEnabled=enabled&&hasTicket&&attachmentMessageId!=null;
        upload.IsEnabled=chooseFiles.IsEnabled&&selectedFiles.Any(x=>!x.Uploaded)&&fileConsent.IsChecked==true;
        clearFiles.IsEnabled=!busy&&selectedFiles.Count>0;
    }
    private async Task PerformAsync(Func<Task> action,bool quiet=false)
    {
        if(busy||closed||offline||support==null)return;busy=true;UpdateButtons();
        try{await action();}
        catch(ArgumentException error){if(!closed&&!quiet)status.Text=error.Message;}
        catch(OperationCanceledException){if(!closed&&!quiet)status.Text="連線尚未確認，內容與編號已保留；請稍後重試。";}
        catch(Exception){if(!closed&&!quiet)status.Text="操作尚未確認成功，內容與編號已保留；請稍後使用同一編號重試。";}
        finally{busy=false;if(!closed)UpdateButtons();}
    }
    private async Task SendNewAsync()
    {
        if(consent.IsChecked!=true||!SaveDraft())return;
        var request=state.PendingTicket??new FeedbackRequest(Guid.NewGuid(),new[]{"bug","suggestion","other"}[Math.Clamp(category.SelectedIndex,0,2)],subject.Text.Trim(),message.Text.Trim(),string.IsNullOrWhiteSpace(contact.Text)?null:contact.Text.Trim(),UpdateService.CurrentVersion,true);
        FeedbackClient.Validate(request);state.PendingTicket=request;Persist();UpdateButtons();status.Text=string.Format("正在送出。回報編號：{0}",request.Id);
        await support!.CreateAsync(request,cancellation.Token);if(closed)return;
        bool added=!state.TicketIds.Contains(request.Id);if(added)state.TicketIds.Add(request.Id);
        state.PendingTicket=null;state.Draft=new();
        try{Persist();}catch{state.PendingTicket=request;if(added)state.TicketIds.Remove(request.Id);throw;}
        suppress=true;subject.Clear();message.Clear();contact.Clear();category.SelectedIndex=0;consent.IsChecked=false;suppress=false;
        selectedId=request.Id;tabs.SelectedIndex=1;status.Text=string.Format("已送出，請保留回報編號：{0}",request.Id);await RefreshHistoryAsync(true);
    }
    private async Task RefreshHistoryAsync(bool read)
    {
        if(!SaveDraft())return;
        var list=await support!.ListAsync(cancellation.Token);if(closed)return;suppress=true;tickets.Items.Clear();
        foreach(var ticket in list.Items)
        {
            var label=new TextBlock{Tag="UserData",Text=L.F("{0} · {1} · 未讀 {2}",ticket.Subject,StatusText(ticket.Status),ticket.Unread),TextWrapping=TextWrapping.Wrap};
            var item=new ListBoxItem{Tag=ticket,Content=label,Padding=new Thickness(8)};tickets.Items.Add(item);if(ticket.Id==selectedId)tickets.SelectedItem=item;
        }
        suppress=false;
        if(list.Items.Count==0&&state.PendingTicket==null&&!state.Replies.Values.Any(x=>x.PendingId!=null))status.Text="目前沒有回報紀錄。";
        if(selectedId is {} id&&list.Items.Any(x=>x.Id==id))await LoadTicketAsync(id,read);
        else if(selectedId!=null)
        {selectedId=null;selectedTicket=null;attachmentMessageId=null;messages.Children.Clear();messageDataRefresh.Clear();ticketHeader.Text="";suppress=true;reply.Clear();suppress=false;ClearSelectedFiles();UpdateTarget();}
    }
    private async Task LoadTicketAsync(Guid id,bool read)
    {
        var detail=await support!.GetAsync(id,cancellation.Token);if(closed||selectedId!=id)return;
        bool changed=selectedTicket?.Id!=id;selectedTicket=detail;ticketHeader.Text=L.F("{0} · {1}\n回報編號：{2}",detail.Subject,StatusText(detail.Status),id);
        messages.Children.Clear();messageDataRefresh.Clear();
        foreach(var item in detail.Messages)
        {
            var panel=new StackPanel{Margin=new Thickness(0,8,0,12)};
            var author=new TextBlock{Tag="UserData"};
            Action updateAuthor=()=>author.Text=L.F("{0} · {1}",item.Sender=="admin"?L.T("作者"):L.T("我"),item.CreatedAt.ToLocalTime().ToString("g"));
            updateAuthor();messageDataRefresh.Add(updateAuthor);panel.Children.Add(author);
            panel.Children.Add(new RichTextBox{Tag="UserData",IsReadOnly=true,IsDocumentEnabled=false,Document=new FlowDocument(new Paragraph(new Run(item.Text))){PagePadding=new Thickness(8)},VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,BorderThickness=new Thickness(1),MinHeight=40});
            foreach(var attachment in item.Attachments)
            {
                var fileLabel=new TextBlock{Tag="UserData",TextWrapping=TextWrapping.Wrap};
                Action updateFile=()=>fileLabel.Text=L.F("下載 {0}（{1} MiB）",attachment.FileName,(attachment.Size/1048576d).ToString("0.##"));
                updateFile();messageDataRefresh.Add(updateFile);
                var download=new Button{Content=fileLabel,HorizontalContentAlignment=HorizontalAlignment.Left};
                download.Click+=async(_,_)=>await PerformAsync(()=>DownloadAsync(id,attachment));panel.Children.Add(download);
            }
            if(item.Sender=="user")
            {
                var target=new Button{Content="將附件加入這則訊息",HorizontalAlignment=HorizontalAlignment.Left};
                target.Click+=(_,_)=>{if(!busy){attachmentMessageId=item.Id;ClearSelectedFiles();UpdateTarget();UpdateButtons();}};panel.Children.Add(target);
            }
            messages.Children.Add(panel);
        }
        if(changed)
        {
            suppress=true;reply.Text=state.Replies.GetValueOrDefault(id)?.Text??"";replyConsent.IsChecked=false;suppress=false;
            attachmentMessageId=detail.Messages.LastOrDefault(x=>x.Sender=="user")?.Id;ClearSelectedFiles();
        }
        else if(attachmentMessageId==null)attachmentMessageId=detail.Messages.LastOrDefault(x=>x.Sender=="user")?.Id;
        UpdateTarget();
        if(read&&tabs.SelectedIndex==1&&IsVisible&&IsActive&&WindowState!=WindowState.Minimized)await support.MarkReadAsync(id,cancellation.Token);
    }
    private static string StatusText(string value)=>L.T(value switch{"working"=>"處理中","resolved"=>"已解決",_=>"待處理"});
    private void RefreshDataLanguage()
    {
        if(closed)return;
        foreach(var update in staticDataRefresh)update();foreach(var update in messageDataRefresh)update();
        foreach(var item in tickets.Items.OfType<ListBoxItem>())if(item.Tag is SupportTicketSummary t&&item.Content is TextBlock text)text.Text=L.F("{0} · {1} · 未讀 {2}",t.Subject,StatusText(t.Status),t.Unread);
        if(selectedTicket is {} ticket)ticketHeader.Text=L.F("{0} · {1}\n回報編號：{2}",ticket.Subject,StatusText(ticket.Status),ticket.Id);
        UpdateTarget();
    }
    private void UpdateTarget()=>uploadTarget.Text=attachmentMessageId is {} id?L.F("附件將加入訊息：{0}",id):L.T("請先選擇一則本人訊息。");
    private async Task SendReplyAsync()
    {
        if(selectedId is not {} id||replyConsent.IsChecked!=true||!SaveDraft())return;
        if(!state.Replies.TryGetValue(id,out var draft)){draft=new(){Text=reply.Text};state.Replies[id]=draft;}
        draft.PendingId??=Guid.NewGuid();Persist();UpdateButtons();Guid messageId=draft.PendingId.Value;string text=draft.Text;
        await support!.SendMessageAsync(id,messageId,text,cancellation.Token);if(closed)return;
        draft.PendingId=null;draft.Text="";try{Persist();}catch{draft.PendingId=messageId;draft.Text=text;throw;}
        suppress=true;reply.Clear();replyConsent.IsChecked=false;suppress=false;attachmentMessageId=messageId;ClearSelectedFiles();
        status.Text="回覆已送出。";await RefreshHistoryAsync(true);
    }
    private async Task ChooseFilesAsync()
    {
        if(selectedTicket==null||attachmentMessageId==null)return;
        var dialog=new OpenFileDialog{Title=L.T("選擇要主動上傳的音訊或圖片"),Filter=L.T("支援的附件|*.wav;*.mp3;*.flac;*.ogg;*.m4a;*.aac;*.png;*.jpg;*.jpeg;*.gif;*.webp"),CheckFileExists=true,Multiselect=true};
        if(dialog.ShowDialog(this)!=true)return;
        int existing=selectedTicket.Messages.SingleOrDefault(x=>x.Id==attachmentMessageId)?.Attachments.Count??0;
        if(existing+selectedFiles.Count(x=>!x.Uploaded)+dialog.FileNames.Length>5||selectedTicket.Messages.Sum(x=>x.Attachments.Count)+selectedFiles.Count(x=>!x.Uploaded)+dialog.FileNames.Length>20){status.Text="附件數量超過限制，請減少選取檔案。";return;}
        var added=new List<SelectedFile>();
        foreach(string path in dialog.FileNames)
        {
            var type=SupportClient.AttachmentType(path);await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
            if(file.Length<1||file.Length>type.Limit)throw new ArgumentException("附件過大或為空檔案：音訊上限 100 MiB，圖片上限 10 MiB。");
            string digest=Convert.ToHexString(await SHA256.HashDataAsync(file,cancellation.Token));
            var pending=state.PendingAttachments.FirstOrDefault(x=>x.TicketId==selectedId&&x.MessageId==attachmentMessageId&&x.Size==file.Length&&x.Sha256==digest&&x.FileName==Path.GetFileName(path));
            added.Add(new(pending?.Id??Guid.NewGuid(),path,file.Length,digest));
        }
        if(closed)return;selectedFiles.AddRange(added);fileConsent.IsChecked=false;RefreshFiles();status.Text="附件已選取，尚未上傳。請確認同意後按上傳。";
    }
    private async Task UploadFilesAsync()
    {
        if(selectedId is not {} ticketId||attachmentMessageId is not {} messageId||fileConsent.IsChecked!=true)return;
        foreach(var file in selectedFiles.Where(x=>!x.Uploaded))
        {
            var pending=state.PendingAttachments.SingleOrDefault(x=>x.Id==file.Id)??new SupportPendingAttachment(file.Id,ticketId,messageId,Path.GetFileName(file.Path),file.Size,file.Hash);
            if(!state.PendingAttachments.Any(x=>x.Id==file.Id))state.PendingAttachments.Add(pending);
            Persist();
            status.Text="正在上傳選取的附件…";
            await support!.UploadAsync(ticketId,messageId,file.Id,file.Path,file.Hash,cancellation.Token);if(closed)return;
            state.PendingAttachments.Remove(pending);try{Persist();}catch{state.PendingAttachments.Add(pending);throw;}
            file.Uploaded=true;RefreshFiles();
        }
        fileConsent.IsChecked=false;status.Text="選取的附件已上傳。";await LoadTicketAsync(ticketId,true);
    }
    private async Task DownloadAsync(Guid ticketId,SupportAttachment attachment)
    {
        var dialog=new SaveFileDialog{Title=L.T("保存回報附件"),FileName=SupportClient.SafeFileName(attachment.FileName),Filter=L.T("所有檔案|*.*"),OverwritePrompt=true};
        if(dialog.ShowDialog(this)!=true)return;
        await support!.DownloadAsync(ticketId,attachment.Id,dialog.FileName,cancellation.Token);if(!closed)status.Text="附件已保存；開啟前請確認檔案來源。";
    }
    private void ClearSelectedFiles(){selectedFiles.Clear();fileConsent.IsChecked=false;RefreshFiles();UpdateButtons();}
    private void RefreshFiles()=>fileNames.Text=string.Join("\n",selectedFiles.Select(x=>(x.Uploaded?"✓ ":"")+Path.GetFileName(x.Path)+" ("+(x.Size/1048576d).ToString("0.##")+" MiB)"));

    internal void RunSmoke(string directory)
    {
        if(!offline)throw new InvalidOperationException("Support smoke requires offline:true");
        if(send.IsEnabled)throw new InvalidOperationException("Feedback enabled before content and consent");
        subject.Text="本機介面驗證";message.Text="此為自製測試內容；不會送出網路請求。";
        if(send.IsEnabled)throw new InvalidOperationException("Feedback enabled before independent consent");
        consent.IsChecked=true;UpdateButtons();
        if(send.IsEnabled!=(config?.FeedbackEnabled==true))throw new InvalidOperationException("Feedback availability does not match configuration");
        consent.IsChecked=false;UpdateButtons();UpdateLayout();
        UiSnapshot.Save((FrameworkElement)Content,Background,Path.Combine(directory,"feedback.png"));
    }
}
