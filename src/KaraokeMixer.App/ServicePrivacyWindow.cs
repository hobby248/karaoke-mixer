using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KaraokeMixer.App;

public sealed class ServicePrivacyWindow : Window
{
    public ServicePrivacyWindow(UsageConfiguration config)
    {
        Title="使用統計與回報隱私告知";Width=740;Height=700;MinWidth=520;MinHeight=440;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=new SolidColorBrush(Color.FromRgb(18,25,37));Foreground=Brushes.White;
        string text=$"""
            營運者：{config.Operator}
            聯絡：{config.Contact}
            後台處理與儲存地區：{config.Region}

            自願使用統計
            用於改善軟體功能與相容性。預設關閉，須另外勾選同意。收集版本、UTC 日期、工作階段次數與分鐘、功能使用次數及分類錯誤次數；不收集音訊、錄音、媒體檔案、歌名、網址、路徑、搜尋、聊天或裝置識別碼。統計保存 {config.RetentionDays} 天，期限清理每小時執行。

            手動問題與建議
            只有同意並送出後，才傳送回報、對話文字、選填聯絡方式、版本及明確選取的音檔或截圖；不會自動上傳錄音。回報與附件連結程式 UUID，以獨立憑證限制查看及回覆權限，與匿名統計分開保存，於最後活動後保存 {config.FeedbackRetentionDays} 天。到期或刪除時移除索引；未引用的附件會在安全緩衝期與清理排程後刪除，通常不超過 25 小時。程式可讀取自己的歷史對話與管理員回覆。請勿提供密碼或不必要的他人資料；送出音檔及截圖前請確認必要同意。

            存取與撤回
            資料由上述營運者接收，只供管理員登入查看，不出售資料。可隨時在程式內關閉使用統計；停止後清除尚未送出的佇列。統計沒有個人識別，已送出的彙總無法按個人辨識刪除。手動回報如需更正或刪除，請提供回報編號與營運者聯絡。服務設定變更時，使用統計須重新取得同意。

            連線與主機記錄
            傳輸使用 HTTPS。接受使用條款後，程式啟動與使用期間會傳送隨機程式 UUID、版本並確認服務狀態；伺服器記錄來源 IP 與最近連線時間，以驗證回報權限及防止濫用，不建立硬體指紋，也不將 UUID 或 IP 加入自願匿名統計。無活動且無保存中的回報後，未封鎖識別資料最多保存 365 天；生效中的封鎖紀錄保留至管理員解除。明確被封鎖時會先完成錄音保存，再倒數關閉；連線失敗不等於被封鎖。NAS、網路代理與主機其他記錄由營運者依實際環境設定及揭露。
            """;
        text += "\n\n" + L.T("10. 自願電腦環境與回報診斷\n基本環境分享與匿名統計分開，預設關閉。另行同意並儲存後，會以本機 UUID 傳送 Windows 名稱、發行版本、完整組建、系統與程式架構、CPU 型號及核心數、記憶體總量、WebView2 與程式版本；之後在啟動時更新。可先預覽，取消分享會停止後續更新；已送出的基本資料可另外要求刪除。後台保留最新 10 份環境，超過設定期限（最多 365 天）未更新會清除。\n回報診斷須另行擷取、預覽並確認，只包含所列電腦環境、當下本程式 CPU／記憶體用量、選用音訊設備名稱及格式、可取得的驅動版本、混音設定、程式緩衝計數、分類錯誤碼與你填寫的 Discord／VB-CABLE 觀察。診斷會連結 UUID 及指定回報，不是匿名資料。草稿與重試編號保留在本機，不自動重送；明確送出的診斷隨回報保存，每份回報最多 20 份。停用或刪除基本分享不會刪除已手動送出的回報診斷，可提供回報編號聯絡作者處理。\n不收集電腦名稱、帳號、網域、MAC、硬體序號、歌曲網址、完整檔案路徑、錄音內容或其他程序清單。音檔與截圖仍須另行選取及確認。營運者可在私人後台查看規格歷史、差異、篩選彙整與匯出診斷，只供相容性與問題處理，不出售資料。");
        text += "\n\n" + L.T("跨網路協助調音\n預設不連線；每次分享或協助前須另外勾選同意。以 HTTPS 將本次音量、增益、噪音門、回音、升降 Key、監聽能力與必要控制狀態傳至營運者伺服器，連結雙方程式 UUID 以驗證權限，沿用來源 IP 防濫用。主機明確允許後，配對協助者只能調整允許項目，不取得管理員權限。伺服器只在記憶體暫存本場狀態與有界指令回條，最長一小時；結束、失聯或服務重啟即撤權並清除暫存。無音訊、歌曲、檔案或錄音傳輸，不永久保存調音歷史。套用後的設定保存在主機，結束協助不自動還原。可隨時結束；連線中斷不停止本機混音，未確認的指令不自動重送。請只把協助碼交給信任的人。");
        Content=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Background=Brushes.Transparent,Foreground=Brushes.White,BorderThickness=new Thickness(0),Margin=new Thickness(24),FontSize=15};
    }
}
