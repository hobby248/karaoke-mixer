using System.Net;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KaraokeMixer.App;

public sealed record RemoteNetwork(IPAddress Address,IPAddress Mask,string Name)
{
    public override string ToString()=>Name+" — "+Address;
    public static IReadOnlyList<RemoteNetwork> List()=>NetworkInterface.GetAllNetworkInterfaces().Where(x=>x.OperationalStatus==OperationalStatus.Up&&x.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).SelectMany(n=>n.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&Private(a.Address)).Select(a=>new RemoteNetwork(a.Address,a.IPv4Mask,n.Name))).ToArray();
    public static bool Private(IPAddress address){var b=address.GetAddressBytes();return b.Length==4&&(b[0]==10||b[0]==192&&b[1]==168||b[0]==172&&b[1]>=16&&b[1]<=31);}
    public bool Includes(IPAddress? address)
    {
        if(address==null)return false;if(address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
        if(IPAddress.IsLoopback(Address))return IPAddress.IsLoopback(address);
        if(!Private(address))return false;var a=Address.GetAddressBytes();var b=address.GetAddressBytes();var m=Mask.GetAddressBytes();
        return b.Length==4&&Enumerable.Range(0,4).All(i=>(a[i]&m[i])==(b[i]&m[i]));
    }
}
public sealed record RemoteState(long Revision,string Language,string Theme,bool Running,bool Recording,bool Busy,bool LocalSource,bool CanPlay,double Position,double Duration,double MicGain,double MusicGain,double MasterGain,double Echo,int Key,bool MicMute,bool MusicMute,bool MonitorMic,double RecordSeconds,bool CanChangeKey=false,bool CanMonitor=false,double MusicMonitorGain=56,bool CanMusicMonitor=false,double MicBoostDb=0,bool MicGateEnabled=false,double MicGateThresholdDb=-45,bool MicGateOpen=true,double MicInputDb=-100,int MusicOffsetMs=0);
public sealed record RemoteCommand(Guid Id,long ExpectedRevision,string Action,JsonElement Value);
public sealed class RemoteConflictException:Exception;

public sealed class RemoteControlServer:IAsyncDisposable
{
    private sealed class Session
    {
        public string Csrf=Token();public DateTime Expires=DateTime.UtcNow.AddHours(8);
        public readonly Dictionary<Guid,(string Payload,RemoteState State)> Receipts=new();
        public DateTime Window=DateTime.UtcNow;public int Calls;
    }
    private readonly object sync=new();private readonly Dictionary<string,Session> sessions=new();
    private readonly Dictionary<string,(DateTime Since,int Count)> failures=new();private readonly SemaphoreSlim commands=new(1,1);
    private WebApplication? app;private bool stopped;
    private readonly Func<Task<RemoteState>> snapshot;private readonly Func<RemoteCommand,Task<RemoteState>> execute;
    private readonly RemoteNetwork network;
    public string Address {get;private set;}="";
    public string PairCode {get;private set;}="";
    public string PairToken {get;private set;}="";
    public DateTime PairExpires {get;private set;}
    public bool PairUsed {get;private set;}
    public string PairUrl=>Address+"/#pair="+PairToken;
    public int SessionCount {get{lock(sync){Prune();return sessions.Count;}}}
    private string CookieName=>"Karaoke.Remote."+new Uri(Address).Port;
    private static string Token()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public RemoteControlServer(RemoteNetwork network,Func<Task<RemoteState>> snapshot,Func<RemoteCommand,Task<RemoteState>> execute){this.network=network;this.snapshot=snapshot;this.execute=execute;RotatePair();}
    public void RotatePair(){lock(sync){PairCode=RandomNumberGenerator.GetInt32(10000000,100000000).ToString(System.Globalization.CultureInfo.InvariantCulture);PairToken=Token();PairExpires=DateTime.UtcNow.AddMinutes(2);PairUsed=false;}}
    public void Revoke(){lock(sync){sessions.Clear();RotatePair();}}
    private void Prune(){foreach(var key in sessions.Where(x=>x.Value.Expires<DateTime.UtcNow).Select(x=>x.Key).ToArray())sessions.Remove(key);}
    private Session? Authenticate(HttpContext c)
    {
        lock(sync){Prune();if(stopped||!c.Request.Cookies.TryGetValue(CookieName,out var key)||!sessions.TryGetValue(key,out var session))return null;return session;}
    }
    public async Task StartAsync()
    {
        if(!RemoteNetwork.Private(network.Address)&&!IPAddress.IsLoopback(network.Address))throw new InvalidOperationException("Private network required");
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>{k.Listen(network.Address,0);k.Limits.MaxRequestBodySize=8192;});
        app=builder.Build();
        app.Use(async(c,next)=>
        {
            c.Response.Headers.CacheControl="no-store";c.Response.Headers["X-Content-Type-Options"]="nosniff";c.Response.Headers["X-Frame-Options"]="DENY";c.Response.Headers["Referrer-Policy"]="no-referrer";
            c.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            if(stopped||!network.Includes(c.Connection.RemoteIpAddress)||!IPAddress.TryParse(c.Request.Host.Host,out var host)||!host.Equals(network.Address)){c.Response.StatusCode=403;return;}
            string origin=c.Request.Headers.Origin.ToString();
            if((origin.Length>0&&origin!=Address)||(c.Request.Method=="POST"&&origin!=Address)){c.Response.StatusCode=403;return;}
            if(c.Request.QueryString.HasValue){c.Response.StatusCode=400;return;}
            try{await next();}catch(RemoteConflictException){if(!c.Response.HasStarted)c.Response.StatusCode=409;}catch(Exception){if(!c.Response.HasStarted)c.Response.StatusCode=400;}
        });
        app.MapGet("/",()=>Asset("KaraokeMixer.Remote.remote.html","text/html; charset=utf-8"));
        app.MapGet("/remote.js",()=>Asset("KaraokeMixer.Remote.remote.js","text/javascript; charset=utf-8"));
        app.MapPost("/pair",async(HttpContext c)=>
        {
            if(!c.Request.HasJsonContentType()){c.Response.StatusCode=415;return;}
            using var doc=await JsonDocument.ParseAsync(c.Request.Body,cancellationToken:c.RequestAborted);
            string? code=doc.RootElement.TryGetProperty("code",out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
            string ip=c.Connection.RemoteIpAddress!.ToString();Session? session=null;string key="";int error=401;
            lock(sync)
            {
                Prune();if(failures.Count>=128)foreach(var old in failures.Where(x=>DateTime.UtcNow-x.Value.Since>TimeSpan.FromMinutes(5)).Select(x=>x.Key).ToArray())failures.Remove(old);
                (DateTime Since,int Count) limit=failures.GetValueOrDefault(ip,(DateTime.UtcNow,0));if(DateTime.UtcNow-limit.Since>TimeSpan.FromMinutes(5))limit=(DateTime.UtcNow,0);
                if(limit.Count>=8||sessions.Count>=8||failures.Count>=128&&!failures.ContainsKey(ip))error=429;
                else if(!PairUsed&&DateTime.UtcNow<PairExpires&&code!=null&&(Fixed(code,PairCode)||Fixed(code,PairToken)))
                {PairUsed=true;key=Token();session=new();sessions.Add(key,session);failures.Remove(ip);}
                else failures[ip]=(limit.Since,limit.Count+1);
            }
            if(session==null){c.Response.StatusCode=error;return;}
            c.Response.Cookies.Append(CookieName,key,new CookieOptions{HttpOnly=true,SameSite=SameSiteMode.Strict,Path="/",MaxAge=TimeSpan.FromHours(8),IsEssential=true});
            await c.Response.WriteAsJsonAsync(new{csrf=session.Csrf},c.RequestAborted);
        });
        app.MapGet("/session",(HttpContext c)=>Authenticate(c) is {} s?Results.Json(new{csrf=s.Csrf}):Results.Unauthorized());
        app.MapGet("/api/state",async(HttpContext c)=>
        {
            var session=Authenticate(c);if(session==null||!Fixed(c.Request.Headers["X-Remote-Token"].ToString(),session.Csrf))return Results.Unauthorized();
            return Results.Json(await snapshot());
        });
        app.MapPost("/api/command",async(HttpContext c)=>
        {
            var session=Authenticate(c);if(session==null||!Fixed(c.Request.Headers["X-Remote-Token"].ToString(),session.Csrf))return Results.Unauthorized();
            if(!c.Request.HasJsonContentType())return Results.StatusCode(415);
            var command=await c.Request.ReadFromJsonAsync<RemoteCommand>(c.RequestAborted);if(command==null||command.Id==Guid.Empty||!Valid(command))return Results.BadRequest();
            string payload=JsonSerializer.Serialize(new{command.Id,command.ExpectedRevision,command.Action,Value=command.Value.ValueKind==JsonValueKind.Undefined?(JsonElement?)null:command.Value});
            await commands.WaitAsync(c.RequestAborted);
            try
            {
                if(Authenticate(c)!=session)return Results.Unauthorized();
                if(session.Receipts.TryGetValue(command.Id,out var receipt))return receipt.Payload==payload?Results.Json(receipt.State):Results.Conflict();
                if(DateTime.UtcNow-session.Window>TimeSpan.FromSeconds(1)){session.Window=DateTime.UtcNow;session.Calls=0;}
                if(++session.Calls>20)return Results.StatusCode(429);
                var state=await execute(command);
                if(session.Receipts.Count>=64)session.Receipts.Remove(session.Receipts.Keys.First());
                session.Receipts[command.Id]=(payload,state);return Results.Json(state);
            }
            finally{commands.Release();}
        });
        await app.StartAsync();
        Address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().TrimEnd('/');
    }
    private static bool Fixed(string a,string b)=>a.Length==b.Length&&CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(a),System.Text.Encoding.UTF8.GetBytes(b));
    private static IResult Asset(string name,string type)
    {
        using var stream=typeof(RemoteControlServer).Assembly.GetManifestResourceStream(name);if(stream==null)return Results.NotFound();using var data=new MemoryStream();stream.CopyTo(data);return Results.Bytes(data.ToArray(),type);
    }
    public static bool Valid(RemoteCommand c)
    {
        if(c.ExpectedRevision<0)return false;
        if(c.Action is "play" or "pause" or "rewind" or "recordStart" or "recordStop")return true;
        if(c.Action is "micMute" or "musicMute" or "monitorMic" or "micGateEnabled")return c.Value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        if(c.Action=="micGateThresholdDb")return c.Value.ValueKind==JsonValueKind.Number&&c.Value.TryGetDouble(out double threshold)&&double.IsFinite(threshold)&&threshold>=-80&&threshold<=-10;
        if(c.Action is "language" or "theme")return c.Value.ValueKind==JsonValueKind.String&&(c.Action=="language"?new[]{"zh-TW","zh-CN","en"}:new[]{"light","dark"}).Contains(c.Value.GetString());
        if(c.Value.ValueKind!=JsonValueKind.Number||!c.Value.TryGetDouble(out double value)||!double.IsFinite(value))return false;
        return c.Action switch{"micGain" or "musicGain" or "musicMonitorGain"=>value>=0&&value<=150,"micBoostDb"=>value>=0&&value<=20,"musicOffsetMs"=>value>=0&&value<=2000&&value==(int)value,"masterGain"=>value>=0&&value<=100,"echo"=>value>=0&&value<=40,"key"=>value>=-12&&value<=12&&value==(int)value,"seek"=>value>=0&&value<=86400,_=>false};
    }
    public async ValueTask DisposeAsync()
    {
        lock(sync){stopped=true;sessions.Clear();PairUsed=true;}
        if(app!=null){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));try{await app.StopAsync(timeout.Token);}catch(OperationCanceledException){}await app.DisposeAsync();app=null;}
    }
}
