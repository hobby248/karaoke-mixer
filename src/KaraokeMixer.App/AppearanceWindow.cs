using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

public sealed class AppearanceWindow:Window
{
    public AppearanceWindow(UserSettings settings,Action changed,bool persist=true)
    {
        Title="外觀與語言";Width=500;Height=360;MinWidth=420;MinHeight=320;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        string beforeLanguage=L.Language,beforeTheme=UiPresentation.ThemeMode;bool committed=false;
        var root=new StackPanel{Margin=new Thickness(24)};Content=root;
        var language=new ComboBox{ItemsSource=new[]{"繁體中文","简体中文","English"},SelectedIndex=Array.IndexOf(new[]{"zh-TW","zh-CN","en"},L.Language),Margin=new Thickness(0,8,0,20)};
        var theme=new ComboBox{ItemsSource=new[]{"淺色","深色","跟隨 Windows"},SelectedIndex=Array.IndexOf(new[]{"light","dark","system"},UiPresentation.ThemeMode),Margin=new Thickness(0,8,0,20)};
        root.Children.Add(new TextBlock{Text="語言"});root.Children.Add(language);root.Children.Add(new TextBlock{Text="主題"});root.Children.Add(theme);
        language.SelectionChanged+=(_,_)=>{if(!UiPresentation.ApplyingLanguage&&language.SelectedIndex>=0)L.SetLanguage(new[]{"zh-TW","zh-CN","en"}[language.SelectedIndex]);};
        theme.SelectionChanged+=(_,_)=>{if(!UiPresentation.ApplyingLanguage&&theme.SelectedIndex>=0)UiPresentation.SetTheme(new[]{"light","dark","system"}[theme.SelectedIndex]);};
        var save=new Button{Content="套用並關閉",HorizontalAlignment=HorizontalAlignment.Right};root.Children.Add(save);
        save.Click+=(_,_)=>
        {
            string? oldLanguage=settings.Language,oldTheme=settings.Theme;settings.Language=L.Language;settings.Theme=UiPresentation.ThemeMode;
            try{if(persist)SettingsStore.Save(settings);committed=true;changed();DialogResult=true;}
            catch(Exception){settings.Language=oldLanguage;settings.Theme=oldTheme;UiMessage.Show(this,"暫時無法套用設定，請稍後重試。","設定未儲存");}
        };
        Closed+=(_,_)=>{if(!committed){L.SetLanguage(beforeLanguage);UiPresentation.SetTheme(beforeTheme);}};
    }
}
