using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Navigation;

namespace KaraokeMixer.App;

public partial class DriverSetupWindow : Window
{
    public DriverSetupWindow() => InitializeComponent();
    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        try
        {
            SetupStatus.Text = "正在驗證官方安裝包…";
            string setup = await Task.Run(() => VbCablePackage.Prepare(AppContext.BaseDirectory, Path.Combine(SettingsStore.Folder, "Installers")));
            using var process = Process.Start(new ProcessStartInfo(setup)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(setup)!, WindowStyle = ProcessWindowStyle.Normal
            }) ?? throw new InvalidOperationException("Windows 未啟動安裝程式。");
            SetupStatus.Text = "官方安裝視窗已開啟。請在視窗內按 Install Driver，完成後自行重新啟動電腦。";
            await process.WaitForExitAsync();
            SetupStatus.Text = "安裝視窗已結束。若已完成安裝，請儲存其他工作後自行重新啟動電腦；之後回混音台重新偵測。";
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { SetupStatus.Text = "你已取消 Windows 權限要求，未啟動安裝。"; }
        catch (Exception error) { SetupStatus.Text = "安裝程式未啟動：" + error.GetBaseException().Message; }
        finally { InstallButton.IsEnabled = true; }
    }
    private void Link_Click(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) { SetupStatus.Text = "無法開啟網頁：" + error.Message; }
        e.Handled = true;
    }
}
