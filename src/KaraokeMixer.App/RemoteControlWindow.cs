using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace KaraokeMixer.App;

public sealed class RemoteControlWindow:Window
{
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    public RemoteControlWindow(Func<RemoteControlServer?> current,Func<RemoteNetwork,Task> start,Func<Task> stop)
    {
        Title="手機遙控";Width=620;Height=780;MinWidth=520;MinHeight=650;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new StackPanel{Margin=new Thickness(24)};Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        root.Children.Add(new TextBlock{Text="僅供同一區域網路使用",FontSize=22,Margin=new Thickness(0,0,0,12)});
        root.Children.Add(new TextBlock{Text="同區網遙控使用 HTTP，未加密；請只在可信任的私人網路使用。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        root.Children.Add(new TextBlock{Text="Windows 可能要求允許私人網路存取。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        var networks=new ComboBox{ItemsSource=RemoteNetwork.List(),SelectedIndex=0};root.Children.Add(networks);
        var buttons=new WrapPanel();root.Children.Add(buttons);
        var enable=new Button{Content="啟用手機遙控"};var disable=new Button{Content="停止手機遙控"};buttons.Children.Add(enable);buttons.Children.Add(disable);
        var address=new TextBox{IsReadOnly=true,Margin=new Thickness(0,12,0,8),FontSize=17};root.Children.Add(address);
        var code=new TextBlock{FontSize=24,Margin=new Thickness(0,6,0,6)};root.Children.Add(code);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};root.Children.Add(status);
        var qr=new Image{Width=230,Height=230,HorizontalAlignment=HorizontalAlignment.Center};RenderOptions.SetBitmapScalingMode(qr,System.Windows.Media.BitmapScalingMode.NearestNeighbor);root.Children.Add(qr);
        var pair=new WrapPanel{Margin=new Thickness(0,12,0,0)};var renew=new Button{Content="重新產生配對碼"};var revoke=new Button{Content="撤銷所有配對"};pair.Children.Add(renew);pair.Children.Add(revoke);root.Children.Add(pair);
        string? shown=null;bool busy=false;
        void Refresh()
        {
            var server=current();bool active=server!=null;
            enable.IsEnabled=!active&&!busy;disable.IsEnabled=active&&!busy;networks.IsEnabled=!active&&!busy;renew.IsEnabled=revoke.IsEnabled=active&&!busy;
            address.Text=server?.Address??L.T("尚未啟用");code.Text=server==null?"":L.T("配對碼")+"："+server.PairCode;
            if(server==null){qr.Source=null;shown=null;return;}
            status.Text=L.F("已配對 {0} 部裝置",server.SessionCount)+"\n"+(server.PairUsed?L.T("配對碼已使用，請重新產生"):DateTime.UtcNow>server.PairExpires?L.T("配對碼已過期，請重新產生"):L.F("配對碼有效至 {0}",server.PairExpires.ToLocalTime().ToString("HH:mm:ss")));
            if(shown==server.PairUrl)return;shown=server.PairUrl;
            using var generator=new QRCodeGenerator();using var data=generator.CreateQrCode(shown,QRCodeGenerator.ECCLevel.M);using var png=new PngByteQRCode(data);using var stream=new MemoryStream(png.GetGraphic(6));
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();qr.Source=bitmap;
        }
        enable.Click+=async(_,_)=>{if(networks.SelectedItem is not RemoteNetwork network){status.Text="沒有可用的私人網路位址，請連接同一區域網路。";return;}busy=true;Refresh();try{await start(network);}catch(Exception){status.Text="無法啟用手機遙控，請檢查私人網路與防火牆。";}finally{busy=false;Refresh();}};
        disable.Click+=async(_,_)=>{busy=true;Refresh();try{await stop();}finally{busy=false;Refresh();}};
        renew.Click+=(_,_)=>{current()?.RotatePair();Refresh();};revoke.Click+=(_,_)=>{current()?.Revoke();Refresh();};
        timer.Tick+=(_,_)=>Refresh();Loaded+=(_,_)=>{Refresh();timer.Start();};Closed+=(_,_)=>timer.Stop();
    }
}
