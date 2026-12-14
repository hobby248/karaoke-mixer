using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace KaraokeMixer.App;

public static class UiPresentation
{
    private sealed class TextSlot(DependencyObject target,DependencyProperty property,string original)
    {
        public string Original=original;public bool Applying;
        public void Refresh(){Applying=true;try{target.SetCurrentValue(property,L.T(Original));}finally{Applying=false;}}
    }
    private sealed class WindowData
    {
        public readonly Dictionary<DependencyObject,List<TextSlot>> Slots=new();
        public readonly List<Action> Cleanup=new();
        public readonly Dictionary<ComboBox,string[]> ComboSources=new();
    }
    private static readonly ConditionalWeakTable<Window,WindowData> windows=new();
    public static string ThemeMode {get;private set;}="dark";
    public static string EffectiveTheme=>ThemeMode=="system"?(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",0) is int n&&n!=0?"light":"dark"):ThemeMode;
    private static bool initialized;
    private static ImageSource? appIcon;
    public static bool ApplyingLanguage {get;private set;}
    public static void Initialize(UserSettings settings)
    {
        if(!initialized)
        {
            appIcon=BitmapFrame.Create(new Uri("pack://application:,,,/Assets/App.ico"));
            appIcon.Freeze();
            initialized=true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement),FrameworkElement.LoadedEvent,new RoutedEventHandler(OnLoaded));
            L.Changed+=Refresh;
            SystemEvents.UserPreferenceChanged+=SystemChanged;
            Application.Current.Exit+=(_,_)=>SystemEvents.UserPreferenceChanged-=SystemChanged;
        }
        ThemeMode=settings.Theme is "light" or "dark" or "system"?settings.Theme:"dark";
        L.SetLanguage(settings.Language);SetTheme(ThemeMode);
    }
    public static void SetTheme(string? theme)
    {
        ThemeMode=theme is "light" or "system"?theme:"dark";
        bool light=EffectiveTheme=="light";var resources=Application.Current.Resources;
        void Brush(string key,string value)=>resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        Brush("AppBackground",light?"#F1F4F8":"#10151F");Brush("AppForeground",light?"#162234":"#F2F5FA");
        Brush("PanelBackground",light?"#FFFFFF":"#1B2433");Brush("ControlBackground",light?"#DFE7F1":"#2A3850");
        Brush("InputBackground",light?"#FFFFFF":"#253247");Brush("MutedForeground",light?"#4D5C70":"#B0BED1");
        Brush("BorderBrush",light?"#ACBACB":"#52627B");Brush("AccentBrush","#247C62");
        Brush("SuccessForeground",light?"#146C50":"#73E3B9");
        Brush("MixBackground",light?"#F3F5F7":"#111519");Brush("MixRail",light?"#FFFFFF":"#151A1F");
        Brush("MixSurface",light?"#FFFFFF":"#1A2027");Brush("MixRaised",light?"#F0F3F6":"#222A33");
        Brush("MixLine",light?"#DCE2E8":"#2D353E");Brush("MixText",light?"#202D38":"#F0F3F6");
        Brush("MixMuted",light?"#657583":"#9AA7B5");Brush("MixTrack",light?"#DCE4E9":"#343E49");
        Brush("MixAccent",light?"#197F5B":"#71DFB5");Brush("MixAccentText",light?"#FFFFFF":"#102B21");
        Brush("MixMonitorAccent",light?"#9B642C":"#EFC18C");Brush("MixSelected",light?"#ECF7F1":"#20322E");
        Refresh();
    }
    private static void SystemChanged(object sender,UserPreferenceChangedEventArgs e){if(ThemeMode=="system")Application.Current.Dispatcher.BeginInvoke(()=>SetTheme("system"));}
    private static void OnLoaded(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement element)return;
        var window=element as Window??Window.GetWindow(element);if(window==null)return;
        if(window.Icon==null)window.SetCurrentValue(Window.IconProperty,appIcon);
        var data=windows.GetValue(window,w=>{var d=new WindowData();w.Closed+=(_,_)=>{foreach(var clean in d.Cleanup)clean();d.Cleanup.Clear();d.Slots.Clear();d.ComboSources.Clear();};return d;});
        if(element is Window)Walk(element,child=>{Attach(child,data);ApplyColors(child);});else{Attach(element,data);ApplyColors(element);}
    }
    private static void Attach(FrameworkElement element,WindowData data)
    {
        // Conversation messages, attachment names and other user content are never UI translations.
        for (DependencyObject? owner = element; owner != null; owner = owner is Visual ? VisualTreeHelper.GetParent(owner) : LogicalTreeHelper.GetParent(owner))
            if (owner is FrameworkElement { Tag: "UserData" }) return;
        if(data.Slots.ContainsKey(element))return;
        var slots=new List<TextSlot>();data.Slots[element]=slots;
        if(element is ComboBox stringCombo&&stringCombo.ItemsSource is IEnumerable<string> source){data.ComboSources[stringCombo]=source.ToArray();TranslateCombo(stringCombo,data.ComboSources[stringCombo]);}
        void Track(DependencyProperty property,DependencyObject? owner=null)
        {
            var target=owner??element;if(target.GetValue(property) is not string text)return;
            var slot=new TextSlot(target,property,text);slots.Add(slot);
            var descriptor=DependencyPropertyDescriptor.FromProperty(property,target.GetType());
            EventHandler handler=(_,_)=>{if(slot.Applying)return;if(target.GetValue(property) is string s){slot.Original=s;slot.Refresh();}};
            descriptor.AddValueChanged(target,handler);data.Cleanup.Add(()=>descriptor.RemoveValueChanged(target,handler));slot.Refresh();
        }
        if(element is Window)Track(Window.TitleProperty);
        bool deviceDisplay=false;DependencyObject? ancestor=element;
        for(int depth=0;ancestor is Visual&&depth<20;depth++,ancestor=VisualTreeHelper.GetParent(ancestor))if(ancestor is ComboBox combo&&combo.Name is "MicBox" or "OutputBox" or "MonitorBox" or "BrowserBox"){deviceDisplay=true;break;}
        if(element is TextBlock block&&element.TemplatedParent==null&&!deviceDisplay&&element.Name!="RecordingPath")
        {
            if(block.Inlines.Any(x=>x is System.Windows.Documents.Hyperlink))
            {
                // Run.Text changes the shared WPF text container; snapshot before translating.
                foreach(var inline in block.Inlines.ToArray()){if(inline is System.Windows.Documents.Run run)Track(System.Windows.Documents.Run.TextProperty,run);if(inline is System.Windows.Documents.Hyperlink link)foreach(var child in link.Inlines.OfType<System.Windows.Documents.Run>().ToArray())Track(System.Windows.Documents.Run.TextProperty,child);}
            }
            else Track(TextBlock.TextProperty);
        }
        if(element is TextBox {IsReadOnly:true})Track(TextBox.TextProperty);
        if(element is ContentControl&&element.GetValue(ContentControl.ContentProperty) is string)Track(ContentControl.ContentProperty);
        if(element is HeaderedContentControl&&element.GetValue(HeaderedContentControl.HeaderProperty) is string)Track(HeaderedContentControl.HeaderProperty);
        if(element is HeaderedItemsControl&&element.GetValue(HeaderedItemsControl.HeaderProperty) is string)Track(HeaderedItemsControl.HeaderProperty);
        if(element.ToolTip is string)Track(FrameworkElement.ToolTipProperty);
    }
    private static void Refresh()
    {
        foreach(Window window in Application.Current.Windows)
        {
            if(windows.TryGetValue(window,out var data)){Walk(window,child=>Attach(child,data));foreach(var (combo,source) in data.ComboSources.ToArray())TranslateCombo(combo,source);foreach(var slot in data.Slots.Values.SelectMany(x=>x).ToArray())slot.Refresh();}
            Walk(window,ApplyColors);
        }
    }
    private static void TranslateCombo(ComboBox combo,string[] source)
    {
        var translated=source.Select(L.T).ToArray();if(combo.ItemsSource is IEnumerable<string> current&&current.SequenceEqual(translated))return;
        int selected=combo.SelectedIndex;ApplyingLanguage=true;
        try{combo.ItemsSource=translated;combo.SelectedIndex=selected;}finally{ApplyingLanguage=false;}
    }
    private static void Walk(DependencyObject parent,Action<FrameworkElement> action)
    {
        if(parent is FrameworkElement fe)action(fe);
        if(parent is not Visual)return;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)Walk(VisualTreeHelper.GetChild(parent,i),action);
    }
    private static void ApplyColors(FrameworkElement element)
    {
        if (element is MainWindow || Window.GetWindow(element) is MainWindow) return;
        void Set(DependencyProperty p,string key)=>element.SetResourceReference(p,key);
        if(element is Window&&element is not LocalVideoWindow){Set(Control.BackgroundProperty,"AppBackground");Set(Control.ForegroundProperty,"AppForeground");}
        else if(element is TextBlock text&&element.TemplatedParent==null)
        {
            if(text.Foreground is SolidColorBrush b&&b.Color.G>b.Color.R*1.3&&b.Color.G>b.Color.B*1.05){Set(TextBlock.ForegroundProperty,"SuccessForeground");return;}
            if(text.Foreground is SolidColorBrush orange&&orange.Color.R>200&&orange.Color.G>80&&orange.Color.G<190&&orange.Color.B<80)return;
            // Video overlays keep white text against their black playback canvas.
            if(Window.GetWindow(text) is LocalVideoWindow)return;
            Set(TextBlock.ForegroundProperty,"AppForeground");
        }
        else if(element is Border border&&element.TemplatedParent==null&&border.Background is SolidColorBrush color&&color.Color.A>0&&color.Color.R<65&&color.Color.G<75&&color.Color.B<100)Set(Border.BackgroundProperty,"PanelBackground");
        else if(element is TextBoxBase or ComboBox or ComboBoxItem or ListBox)
        {Set(Control.BackgroundProperty,"InputBackground");Set(Control.ForegroundProperty,"AppForeground");Set(Control.BorderBrushProperty,"BorderBrush");}
        else if(element is Button button)
        {
            bool accent=button.Background is SolidColorBrush bg&&bg.Color.G>bg.Color.R*1.6&&bg.Color.G>bg.Color.B;
            if(!accent){Set(Control.BackgroundProperty,"ControlBackground");Set(Control.ForegroundProperty,"AppForeground");}
        }
        else if(element is CheckBox or RadioButton)Set(Control.ForegroundProperty,"AppForeground");
        else if(element is ProgressBar)Set(Control.BackgroundProperty,"ControlBackground");
    }
}

public static class UiMessage
{
    public static MessageBoxResult Show(string message,string caption="",MessageBoxButton buttons=MessageBoxButton.OK)=>MessageBox.Show(L.T(message),L.T(caption),buttons);
    public static MessageBoxResult Show(Window owner,string message,string caption="",MessageBoxButton buttons=MessageBoxButton.OK)=>MessageBox.Show(owner,L.T(message),L.T(caption),buttons);
}
