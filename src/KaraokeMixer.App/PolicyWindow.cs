using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KaraokeMixer.App;

public sealed class PolicyWindow : Window
{
    public const int PolicyVersion = 5;
    public const string Author = "阿Q x Codex";
    public const string Contact = "Discord id:quebecliec";
    public const string Disclaimer = """
        K 歌混音台 — 使用條款與免責聲明（第 4 版）
        作者：阿Q x Codex
        聯絡方式：Discord id:quebecliec

        1. 著作權與平台規則
        本軟體提供播放、混音、升降調及錄音工具，不授予歌曲、影片、歌詞、表演或其他內容的使用權。使用者應取得必要授權，遵守所在地法令及 Discord、影音網站等平台規則。請勿利用本軟體侵害他人權利或規避網站的存取限制。

        2. 錄音與他人隱私
        錄音會儲存完整混音與獨立乾麥克風兩個 WAV 檔。乾軌代表本軟體加入回音之前的麥克風輸入；若裝置本身混入他人聲音或效果，乾軌也可能包含。錄音、公開直播或分享前，請依法告知相關人員並取得必要同意。麥克風靜音同時套用至兩軌。

        3. 本機檔案與相容性
        錄音只儲存在使用者選擇的本機資料夾，不會自動上傳。請保留原始媒體並自行備份重要錄音。電腦效能、音效裝置、網路、編解碼器、網站限制及儲存空間均可能影響使用；重要直播或錄音前請先測試。斷電、磁碟損壞等情形可能造成資料不完整，復原功能無法保證完整救回。

        4. 更新及第三方元件
        更新檢查可自行開啟或關閉；安裝前會詢問，混音或錄音期間不執行更新或強制重新啟動。更新保留個人設定、瀏覽器資料、媒體及錄音。VB-CABLE 等第三方元件由各自作者提供，適用各自授權與條款；本軟體與 Discord、YouTube 或其他平台無隸屬或背書關係。

        5. 自願使用統計
        同意本使用條款不代表同意傳送使用統計。統計需獨立勾選，預設關閉；尚未設定完整隱私告知與服務前不會開放啟用。可收集軟體版本、工作階段次數與時間、功能使用次數及分類錯誤碼。不收集音訊、錄音、媒體檔案、完整路徑、歌曲網址、搜尋文字、聊天內容或裝置識別碼。不提供個人追蹤或出售資料。撤回同意即停止收集與傳送並清除尚未送出的統計；已送出的匿名彙總無法識別或單獨刪除。

        6. 手動問題回報與功能建議
        此功能與使用統計獨立。只有你同意並送出後，才會傳送填寫的回報、對話文字、選填聯絡方式、程式版本及明確選取的附件。音檔與截圖不會自動上傳，送出前請確認內容與相關人員同意，勿包含密碼或不必要的他人資料。回報會連結本機程式 UUID，並以獨立憑證驗證查看與回覆權限；UUID 本身不是登入密碼。程式可讀取自己的歷史回報與管理員回覆。回報與附件依告知期限保存，與匿名統計分開；如需更正或刪除請提供回報編號聯絡營運者。本機識別與對話憑證請勿分享，遺失後可能無法重新存取原對話。

        7. 區域網路手機遙控
        手機遙控預設關閉，由你在電腦上啟用並提供配對碼。此功能限同一區域網路，使用未加密 HTTP，請只在可信任的私人網路使用。手機只交換控制指令及必要的混音、播放與錄音狀態，不接收麥克風音訊、錄音、歌曲檔案或後台管理帳密。電腦端配對授權在停用遙控或關閉程式後失效；瀏覽器可能保存配對 Cookie，直到期限或你自行清除。可隨時撤銷所有配對。手機斷線不停止電腦混音及錄音，請在電腦確認最終狀態。

        8. 責任範圍
        軟體按現況提供，於法律允許範圍內不保證特定用途、不中斷或零錯誤。責任限制僅在適用法律允許範圍內有效，不排除依法不得免除的責任、故意或重大過失責任，以及使用者依法享有的強制性權利。

        9. 服務識別與濫用處理
        接受本條款後，程式啟動與使用期間會透過 HTTPS 向營運者確認服務狀態，傳送隨機產生並保存在本機的程式 UUID 與版本；伺服器會記錄來源 IP 與最近連線時間，用於回報權限及防止濫用。這與可撤回的自願匿名統計分開，不建立硬體指紋。未封鎖識別資料於無活動且無保存中的回報後最多保留 365 天；生效中的封鎖紀錄保留至管理員解除。管理員可封鎖 UUID 或 IP；IP 可能由多人共用，若認為有誤請聯絡作者。明確收到封鎖結果時，程式會顯示缺少使用授權並倒數關閉，先完成錄音保存，不刪除本機資料。無法連線不等於被封鎖，離線時無法即時確認新封鎖。

        10. 自願電腦環境與回報診斷
        基本環境分享與匿名統計分開，預設關閉。另行同意並儲存後，會以本機 UUID 傳送 Windows 名稱、發行版本、完整組建、系統與程式架構、CPU 型號及核心數、記憶體總量、WebView2 與程式版本；之後在啟動時更新。可先預覽，取消分享會停止後續更新；已送出的基本資料可另外要求刪除。後台保留最新 10 份環境，超過設定期限（最多 365 天）未更新會清除。
        回報診斷須另行擷取、預覽並確認，只包含所列電腦環境、當下本程式 CPU／記憶體用量、選用音訊設備名稱及格式、可取得的驅動版本、混音設定、程式緩衝計數、分類錯誤碼與你填寫的 Discord／VB-CABLE 觀察。診斷會連結 UUID 及指定回報，不是匿名資料。草稿與重試編號保留在本機，不自動重送；明確送出的診斷隨回報保存，每份回報最多 20 份。停用或刪除基本分享不會刪除已手動送出的回報診斷，可提供回報編號聯絡作者處理。
        不收集電腦名稱、帳號、網域、MAC、硬體序號、歌曲網址、完整檔案路徑、錄音內容或其他程序清單。音檔與截圖仍須另行選取及確認。營運者可在私人後台查看規格歷史、差異、篩選彙整與匯出診斷，只供相容性與問題處理，不出售資料。

        如不同意，請關閉並停止使用本軟體。條款變更會重新提示。正式對外提供前，應依實際服務地區與營運方式確認條款及個資告知。
        """;

    public PolicyWindow(UserSettings settings, bool firstRun)
    {
        Title = firstRun ? "使用前請閱讀" : "關於、使用條款與隱私設定";
        Width = 760; Height = 740; MinWidth = 580; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(18, 25, 37)); Foreground = Brushes.White;
        var root = new DockPanel { Margin = new Thickness(20) }; Content = root;
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var config = UsageConfiguration.Load();
        footer.Children.Add(new TextBlock { Text = config?.Notice ?? "使用統計尚未開放：營運者、服務位址、儲存地區與保存期限待完成設定。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) });
        var consent = new CheckBox { Content = "我自願傳送上述匿名使用統計（可隨時撤回）", IsChecked = config != null && settings.UsageConsent && settings.UsagePolicyId == config.PolicyId, IsEnabled = config != null, Foreground = Brushes.White, Margin = new Thickness(0, 8, 0, 8) };
        footer.Children.Add(consent);
        if(config != null)
        {
            var privacy=new Button{Content="開啟完整隱私政策",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,0,8)};
            privacy.Click+=(_,_)=>new ServicePrivacyWindow(config){Owner=this}.ShowDialog();
            footer.Children.Add(privacy);
        }
        var updates = new CheckBox { Content = "啟動時檢查更新；下載及安裝前仍會詢問", IsChecked = settings.CheckUpdates, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) };
        footer.Children.Add(updates);
        var button = new Button { Content = firstRun ? "同意使用條款並繼續" : "儲存並關閉", Padding = new Thickness(20, 10, 20, 10), HorizontalAlignment = HorizontalAlignment.Right };
        button.Click += (_, _) =>
        {
            settings.DisclaimerVersion = PolicyVersion; settings.CheckUpdates = updates.IsChecked == true;
            settings.UsageConsent = config != null && consent.IsChecked == true; settings.UsagePolicyId = config?.PolicyId;
            try { SettingsStore.Save(settings); DialogResult = true; }
            catch (Exception error) { UiMessage.Show(this, error.Message, "設定未儲存"); }
        };
        footer.Children.Add(button);
        footer.Children.Add(new TextBlock { Text = "跨網路協助調音須另行同意及允許，僅分享控制狀態；可隨時結束撤權，不傳音訊或檔案。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(new TextBox { Text = Disclaimer, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), FontSize = 15, Padding = new Thickness(0, 0, 12, 8) });
    }
}
