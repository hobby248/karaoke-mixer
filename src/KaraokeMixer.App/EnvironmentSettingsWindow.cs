using System.Windows;
using System.Windows.Controls;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

/// <summary>Explicit preview and consent UI. Collection, persistence and transport belong to callbacks.</summary>
public sealed class EnvironmentSettingsWindow:Window
{
    private readonly CancellationTokenSource lifetime=new();
    private readonly Func<CancellationToken,Task<EnvironmentProfile>> preview;
    private readonly Func<bool,CancellationToken,Task> applyConsent;
    private readonly Func<CancellationToken,Task> clearRemote;
    private readonly Func<bool>? currentConsent;
    private readonly TextBox profileText=new(){Tag="UserData",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=210,MaxHeight=380,Padding=new Thickness(10)};
    private readonly CheckBox consentBox;
    private readonly Button previewButton=new(){Content="預覽本機基本環境",MinHeight=36,Padding=new Thickness(12,7,12,7)},saveButton=new(){Content="儲存",MinHeight=36,Padding=new Thickness(12,7,12,7)},deleteButton=new(){Content="刪除已送出的基本環境資料",MinHeight=36,Padding=new Thickness(12,7,12,7)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
    private readonly TextBlock appliedState=new(){Tag="UserData",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private EnvironmentProfile? shown;
    private bool busy,closed,appliedConsent,discardApproved;

    public EnvironmentSettingsWindow(bool consent,Func<CancellationToken,Task<EnvironmentProfile>> preview,Func<bool,CancellationToken,Task> applyConsent,Func<CancellationToken,Task> clearRemote,Func<bool>? currentConsent=null)
    {
        this.preview=preview??throw new ArgumentNullException(nameof(preview));this.applyConsent=applyConsent??throw new ArgumentNullException(nameof(applyConsent));this.clearRemote=clearRemote??throw new ArgumentNullException(nameof(clearRemote));
        this.currentConsent=currentConsent;appliedConsent=consent;
        Title="基本環境資料與隱私";Width=760;Height=820;MinWidth=400;MinHeight=400;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(22)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        panel.Children.Add(new TextBlock{Text="自願提供基本環境資料",FontSize=23,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        panel.Children.Add(Notice("這是獨立且預設關閉的選項，不是匿名使用統計。資料會連結本程式的識別碼（UUID），供作者檢查版本與硬體相容性。"));
        panel.Children.Add(Notice("基本資料包含 Windows 名稱、版本與完整組建、系統與程式架構、CPU 型號與核心數、實體記憶體總量、WebView2 及程式版本。不包含電腦名稱、帳號、網域名稱、MAC、序號、歌曲、檔案路徑、網址、錄音或原始程序清單。"));
        panel.Children.Add(Notice("只有同意並儲存後才會傳送基本資料，之後可在啟動時更新；取消勾選並儲存可停止後續傳送。這不代表同意送出詳細音訊診斷。"));
        panel.Children.Add(previewButton);panel.Children.Add(profileText);
        panel.Children.Add(Notice("預覽只在本機擷取並顯示，不會上傳。尚未預覽時不會自動擷取。"));
        consentBox=new CheckBox{Content="我自願提供與本程式識別碼連結的基本環境資料",IsChecked=consent,Margin=new Thickness(0,14,0,12)};panel.Children.Add(consentBox);panel.Children.Add(appliedState);
        consentBox.Checked+=(_,_)=>discardApproved=false;consentBox.Unchecked+=(_,_)=>discardApproved=false;
        panel.Children.Add(deleteButton);
        panel.Children.Add(Notice("刪除會停用基本環境分享，並移除後台的基本環境與歷史；不會刪除已在問題回報中主動送出的詳細診斷。"));
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        buttons.Children.Add(saveButton);var closeButton=new Button{Content="關閉",MinHeight=36,Padding=new Thickness(12,7,12,7),Margin=new Thickness(8,0,0,0)};buttons.Children.Add(closeButton);panel.Children.Add(buttons);panel.Children.Add(status);
        previewButton.Click+=async(_,_)=>await RunAsync(async token=>{var result=await this.preview(token);if(closed)return;shown=result;RenderPreview();status.Text="預覽完成，尚未上傳。";});
        saveButton.Click+=async(_,_)=>
        {
            bool selected=consentBox.IsChecked==true;
            await RunAsync(async token=>{await this.applyConsent(selected,token);appliedConsent=selected;if(!closed)status.Text=selected?"基本環境分享設定已套用。":"已關閉基本環境分享。";},modifiesConsent:true);
        };
        deleteButton.Click+=async(_,_)=>
        {
            if(busy||UiMessage.Show(this,"確定停用基本環境分享並刪除後台的基本環境與歷史？已手動送出的問題回報診斷會保留。","刪除基本環境資料",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            await RunAsync(async token=>{await this.clearRemote(token);appliedConsent=false;if(!closed)status.Text="基本環境與歷史已刪除；問題回報中的詳細診斷仍保留。";},modifiesConsent:true);
        };
        closeButton.Click+=(_,_)=>Close();
        L.Changed+=RenderPreview;
        Closing+=(_,args)=>args.Cancel=!PrepareOwnerClose();
        Closed+=(_,_)=>{closed=true;lifetime.Cancel();L.Changed-=RenderPreview;};
        RenderPreview();
        ResponsiveWindow.Apply(this);
    }
    private static TextBlock Notice(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
    private void RenderPreview()
    {
        if(closed)return;profileText.Text=shown==null?L.T("尚未預覽。"):DiagnosticsText.Profile(shown);
        appliedState.Text=L.F("目前已儲存的基本環境分享：{0}",L.T(appliedConsent?"開":"關"));
    }
    private bool ReadAppliedConsent(){try{return currentConsent?.Invoke()??appliedConsent;}catch(Exception){return appliedConsent;}}
    public bool PrepareOwnerClose()
    {
        if(closed||discardApproved)return true;appliedConsent=ReadAppliedConsent();RenderPreview();
        string? question=busy?"操作仍在進行。關閉只會取消尚未完成的連線，不會撤回已儲存的分享設定。仍要關閉嗎？":
            (consentBox.IsChecked==true)!=appliedConsent?"尚未儲存的分享選擇將捨棄，已儲存設定保持不變。仍要關閉嗎？":null;
        if(question==null)return true;
        discardApproved=UiMessage.Show(this,question,"基本環境資料與隱私",MessageBoxButton.YesNo)==MessageBoxResult.Yes;
        return discardApproved;
    }
    private async Task RunAsync(Func<CancellationToken,Task> action,bool modifiesConsent=false)
    {
        if(busy||closed)return;bool before=ReadAppliedConsent();bool failed=false;busy=true;SetEnabled(false);
        try{await action(lifetime.Token);}
        catch(OperationCanceledException){failed=true;if(!closed)status.Text="操作已取消，請確認設定狀態後重試。";}
        catch(Exception){failed=true;if(!closed)status.Text="操作尚未確認成功，請確認設定狀態後重試。";}
        finally
        {
            busy=false;appliedConsent=ReadAppliedConsent();
            if(!closed)
            {
                if(modifiesConsent)consentBox.IsChecked=appliedConsent;
                if(failed&&modifiesConsent&&currentConsent!=null)
                    status.Text=appliedConsent!=before?"基本環境分享設定已儲存；傳送或刪除尚未確認，請稍後重試。":"操作尚未確認成功；請查看目前已儲存的分享設定後重試。";
                RenderPreview();SetEnabled(true);
            }
        }
    }
    private void SetEnabled(bool enabled)=>previewButton.IsEnabled=saveButton.IsEnabled=deleteButton.IsEnabled=consentBox.IsEnabled=enabled;
}
