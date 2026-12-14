using System.Windows;
using System.Windows.Controls;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

/// <summary>Durable previews and immutable retry IDs; opening this window sends nothing.</summary>
public sealed class DiagnosticSnapshotWindow:Window
{
    private readonly Func<CancellationToken,Task<DiagnosticSnapshot>> capture;
    private readonly Func<DiagnosticUpload,CancellationToken,Task> send;
    private readonly Func<CancellationToken,Task<List<StoredDiagnostic>>> list;
    private readonly DiagnosticDraftStore store;
    private readonly CancellationTokenSource lifetime=new();
    private readonly TextBox preview=new(){IsReadOnly=true,Tag="UserData",TextWrapping=TextWrapping.Wrap,MinHeight=230,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly ComboBox subsystem=new(),noise=new(),autoGain=new();
    private readonly TextBox loss=new(){MaxLength=500,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MinHeight=60};
    private readonly CheckBox consent=new(){Content="我已檢查預覽，並同意將這份診斷連結到此回報",Margin=new Thickness(0,12,0,8)};
    private readonly Button collect=new(){Content="擷取／預覽診斷"},upload=new(){Content="送出這份診斷"},history=new(){Content="查看已送出診斷"};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
    private DiagnosticDraft? draft;
    private bool busy,loading,closed,storageFailed,dirtyUnsaved;
    private readonly Guid ticketId;

    public DiagnosticSnapshotWindow(Guid clientId,string origin,Guid ticketId,Func<CancellationToken,Task<DiagnosticSnapshot>> capture,
        Func<DiagnosticUpload,CancellationToken,Task> send,Func<CancellationToken,Task<List<StoredDiagnostic>>> list,string? folder=null)
    {
        this.capture=capture;this.send=send;this.list=list;this.ticketId=ticketId;store=new(clientId,origin,ticketId,folder);
        Title="回報診斷資訊";Width=720;Height=820;MinWidth=400;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);
        var panel=new StackPanel();root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        panel.Children.Add(new TextBlock{Text="回報診斷資訊",FontSize=22});
        panel.Children.Add(Label("這份診斷會連結此回報與程式 UUID，包含預覽中的電腦環境、當下程式負載、選用音訊設備、混音設定與分類錯誤碼。這不是匿名統計；基本規格分享關閉時仍可單獨確認送出。"));
        panel.Children.Add(Label("不會自動附上錄音、歌曲、網址、檔案路徑或原始錯誤記錄。診斷草稿保留在本機，重開後不自動重送。"));
        var actions=new WrapPanel();actions.Children.Add(collect);actions.Children.Add(history);panel.Children.Add(actions);panel.Children.Add(preview);
        Configure(subsystem,new[]{"unknown","standard","legacy"},new[]{"未知／未確認","標準（Standard）","傳統（Legacy）"});
        Configure(noise,new[]{"unknown","on","off"},new[]{"未知／未確認","已開啟","已關閉"});Configure(autoGain,new[]{"unknown","on","off"},new[]{"未知／未確認","已開啟","已關閉"});
        panel.Children.Add(Label("以下 Discord／VB-CABLE 狀態由你填寫，程式不會自動讀取或修改其他軟體設定。"));
        Field(panel,"Discord 音訊子系統",subsystem);Field(panel,"Discord 降噪",noise);Field(panel,"Discord 自動增益",autoGain);Field(panel,"VB-CABLE loss 觀察（選填，最多 500 字）",loss);
        panel.Children.Add(consent);panel.Children.Add(upload);
        try{draft=store.Load();Restore();}catch(Exception){storageFailed=true;status.Text="本機診斷草稿無法讀取，原檔與備份已保留。";}
        collect.Click+=async(_,_)=>await Perform(async()=>
        {
            if(draft is {Sent:false}&&UiMessage.Show(this,"重新擷取會取代目前預覽並建立新的編號；舊草稿會保留備份。是否繼續？","回報診斷資訊",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            var snapshot=await capture(lifetime.Token);if(closed)return;
            var next=new DiagnosticDraft(ticketId,Guid.NewGuid(),snapshot);store.Save(next);draft=next;Restore();
        });
        upload.Click+=async(_,_)=>await Perform(async()=>
        {
            if(draft==null||draft.Sent||consent.IsChecked!=true)return;
            consent.IsChecked=false;
            var attempt=draft with{Submitted=true};store.Save(attempt);draft=attempt;UpdateButtons();
            await send(new(attempt.Id,true,attempt.Snapshot),lifetime.Token);
            var completed=attempt with{Sent=true};store.Save(completed);draft=completed;consent.IsChecked=false;
            status.Text="診斷已送出。";
        });
        history.Click+=async(_,_)=>await Perform(async()=>
        {
            var items=await list(lifetime.Token);if(closed)return;
            var text=new TextBox{Tag="UserData",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text=items.Count==0?L.T("尚無已送出的診斷。"):string.Join("\n\n────────\n\n",items.Select(x=>DiagnosticsText.Snapshot(x.Snapshot)))};
            new Window{Owner=this,Title="已送出診斷",Width=680,Height=680,Content=text,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
        });
        foreach(var box in new[]{subsystem,noise,autoGain})box.SelectionChanged+=(_,_)=>Edit();loss.TextChanged+=(_,_)=>Edit();consent.Click+=(_,_)=>UpdateButtons();
        Closing+=(_,args)=>args.Cancel=!PrepareOwnerClose();
        L.Changed+=RefreshPreview;
        Closed+=(_,_)=>{closed=true;lifetime.Cancel();L.Changed-=RefreshPreview;};UpdateButtons();
    }
    private void RefreshPreview()
    {
        if(closed)return;
        foreach(var box in new[]{subsystem,noise,autoGain})
            foreach(var item in box.Items.OfType<ComboBoxItem>())item.Content=L.T((string)item.Resources["DiagnosticCaption"]);
        if(draft!=null)preview.Text=DiagnosticsText.Snapshot(draft.Snapshot);
    }
    public bool PrepareOwnerClose()=>!dirtyUnsaved||UiMessage.Show(this,"診斷草稿無法保存。仍要關閉並捨棄尚未保存的內容嗎？","設定未儲存",MessageBoxButton.YesNo)==MessageBoxResult.Yes;
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,6)};
    private static void Field(Panel panel,string caption,Control input){panel.Children.Add(Label(caption));panel.Children.Add(input);}
    private static void Configure(ComboBox box,string[] values,string[] captions)
    {
        // Items outside an open popup are absent from the visual translation walk.
        // Translate from stable captions explicitly without translating enum values.
        box.Tag="UserData";
        for(int i=0;i<values.Length;i++)
        {
            var item=new ComboBoxItem{Tag=values[i],Content=L.T(captions[i])};
            item.Resources["DiagnosticCaption"]=captions[i];box.Items.Add(item);
        }
        box.SelectedIndex=0;
    }
    private static string Value(ComboBox box)=>(box.SelectedItem as ComboBoxItem)?.Tag as string??"unknown";
    private static void Select(ComboBox box,string value)=>box.SelectedItem=box.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>x.Tag as string==value)??box.Items[0];
    private void Restore()
    {
        loading=true;
        try
        {
            consent.IsChecked=false;
            if(draft==null){preview.Text="";return;}
            preview.Text=DiagnosticsText.Snapshot(draft.Snapshot);Select(subsystem,draft.Snapshot.DiscordSubsystem);Select(noise,draft.Snapshot.DiscordNoiseSuppression);Select(autoGain,draft.Snapshot.DiscordAutoGain);loss.Text=draft.Snapshot.VbCableLossNotes;
            if(draft.Sent)status.Text="診斷已送出。";else if(draft.Submitted)status.Text="先前送出結果尚未確認；重新同意後會沿用原編號及內容重試。";
        }
        finally{loading=false;UpdateButtons();}
    }
    private void Edit()
    {
        if(loading||busy||draft==null||draft.Submitted)return;
        try
        {
            var next=draft with{Snapshot=draft.Snapshot with{DiscordSubsystem=Value(subsystem),DiscordNoiseSuppression=Value(noise),DiscordAutoGain=Value(autoGain),VbCableLossNotes=loss.Text}};
            store.Save(next);draft=next;preview.Text=DiagnosticsText.Snapshot(next.Snapshot);consent.IsChecked=false;
        }
        catch(Exception){storageFailed=true;dirtyUnsaved=true;status.Text="診斷草稿未能保存；請保留原檔並稍後重試。";consent.IsChecked=false;}
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        upload.IsEnabled=!busy&&!storageFailed&&draft is {Sent:false}&&consent.IsChecked==true;
        collect.IsEnabled=!busy&&!storageFailed;history.IsEnabled=!busy;
        foreach(var field in new Control[]{subsystem,noise,autoGain,loss})field.IsEnabled=!busy&&!storageFailed&&draft is {Submitted:false};
    }
    private async Task Perform(Func<Task> action)
    {
        if(busy)return;busy=true;UpdateButtons();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception){if(!closed)status.Text="診斷尚未完成，內容與編號會保留。請確認後台已更新，再用同一份內容重試。";}
        finally{busy=false;if(!closed)UpdateButtons();}
    }
}
