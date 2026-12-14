using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KaraokeMixer.App;

public static class L
{
    private static readonly Dictionary<string,Dictionary<string,string>> entries=Read();
    private static readonly Dictionary<string,string> cache=new();
    private static readonly Regex hole=new(@"\{(\d+)(?:[^}]*)\}",RegexOptions.CultureInvariant);
    private static readonly List<(Regex Pattern,string Key,int[] Indices)> patterns=BuildPatterns();
    public static string Language {get;private set;}="zh-TW";
    public static event Action? Changed;
    public static readonly HashSet<string> Missing=new();
    public static bool CollectMissing {get;set;}
    public static string Normalize(string? value)=>value switch{"zh-TW"=>"zh-TW","zh-CN"=>"zh-CN","en"=>"en",_=>CultureInfo.CurrentUICulture.Name.StartsWith("zh",StringComparison.OrdinalIgnoreCase)?(CultureInfo.CurrentUICulture.Name.Contains("CN",StringComparison.OrdinalIgnoreCase)||CultureInfo.CurrentUICulture.Name.Contains("Hans",StringComparison.OrdinalIgnoreCase)?"zh-CN":"zh-TW"):"en"};
    public static void SetLanguage(string? language)
    {
        Language=Normalize(language);cache.Clear();Changed?.Invoke();
    }
    public static string F(string format,params object?[] arguments)=>string.Format(CultureInfo.CurrentCulture,T(format),arguments);
    public static string T(string? text)
    {
        if(string.IsNullOrEmpty(text)||Language=="zh-TW")return text??"";
        string key=text.Replace("\r\n","\n");
        if(entries.TryGetValue(key,out var values)&&values.TryGetValue(Language,out var exact))return exact;
        if(!key.Any(x=>x>='\u3400'&&x<='\u9fff'))return text;
        if(cache.TryGetValue(key,out var found))return found;
        foreach(var (pattern,template,indices) in patterns)
        {
            Match match;try{match=pattern.Match(key);}catch(RegexMatchTimeoutException){continue;}if(!match.Success)continue;
            var args=new object[indices.Max()+1];
            for(int i=0;i<indices.Length;i++){string captured=match.Groups[i+1].Value;args[indices[i]]=captured.Length<key.Length?T(captured):captured;}
            try{found=string.Format(CultureInfo.InvariantCulture,entries[template][Language],args);return Remember(key,found);}catch(FormatException){}
        }
        if(CollectMissing)Missing.Add(key);return Remember(key,text);
    }
    private static string Remember(string key,string value){if(cache.Count>2048)cache.Clear();cache[key]=value;return value;}
    private static Dictionary<string,Dictionary<string,string>> Read()
    {
        using var stream=typeof(L).Assembly.GetManifestResourceStream("KaraokeMixer.Strings.json");
        if(stream==null)return new();
        return JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(stream)!.ToDictionary(x=>x.Key.Replace("\r\n","\n"),x=>x.Value);
    }
    private static List<(Regex,string,int[])> BuildPatterns()
    {
        var list=new List<(Regex,string,int[])>();
        foreach(var key in entries.Keys.OrderByDescending(x=>x.Length))
        {
            var matches=hole.Matches(key);if(matches.Count==0)continue;
            int offset=0;var pattern="^";var indices=new List<int>();
            foreach(Match match in matches){pattern+=Regex.Escape(key[offset..match.Index])+"([\\s\\S]*?)";indices.Add(int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture));offset=match.Index+match.Length;}
            pattern+=Regex.Escape(key[offset..])+"$";
            list.Add((new Regex(pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)),key,indices.ToArray()));
        }
        return list;
    }
}
