using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Collections.Concurrent;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

/// <summary>Authenticated support API. Never follows redirects or silently retries mutations.</summary>
public sealed class SupportClient:IDisposable
{
    public const long MaxAudioBytes=100L*1024*1024,MaxImageBytes=10L*1024*1024;
    private const int MaxJsonBytes=4*1024*1024;
    private static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    private readonly UsageConfiguration configuration;
    private readonly ClientIdentity identity;
    private readonly HttpClient client;
    private readonly Uri origin;
    private readonly SemaphoreSlim registration=new(1,1);
    private readonly ConcurrentDictionary<Guid,Guid[]> readCandidates=new();
    private bool registered;

    public SupportClient(UsageConfiguration configuration,ClientIdentity identity,HttpMessageHandler? handler=null)
    {
        this.configuration=configuration;this.identity=identity;
        if(!Uri.TryCreate(configuration.Endpoint,UriKind.Absolute,out var endpoint)||endpoint.UserInfo.Length!=0||endpoint.Fragment.Length!=0||
            (endpoint.Scheme!="https" && !(handler!=null&&endpoint.Scheme=="http"&&endpoint.IsLoopback)))throw new ArgumentException("回報服務須使用 HTTPS。");
        if(identity.ClientId==Guid.Empty||identity.Secret==null||identity.Secret.Length!=64||!identity.Secret.All(Uri.IsHexDigit))throw new ArgumentException("客戶端身分無法使用，請保留原始設定並聯絡作者。");
        origin=new UriBuilder(endpoint){Path="/",Query="",Fragment=""}.Uri;
        client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false},handler==null){Timeout=TimeSpan.FromMinutes(5)};
    }
    public string ServiceOrigin=>origin.GetLeftPart(UriPartial.Authority);
    public async Task UploadEnvironmentAsync(EnvironmentUpload value, CancellationToken token)
    {
        if(!value.Consent || value.Id==Guid.Empty)throw new ArgumentException("請先同意傳送電腦環境資訊。");
        await EnsureRegisteredAsync(token);
        token.ThrowIfCancellationRequested();
        using var request=Request(HttpMethod.Post,"/api/client/environment",JsonContent.Create(value));
        var receipt=await JsonAsync<SupportMessageReceipt>(request,token);
        if(receipt.Id!=value.Id)throw InvalidReceipt();
    }
    public async Task DeleteEnvironmentAsync(CancellationToken token)
    {
        await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Delete,"/api/client/environment");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);CheckStatus(response);
    }
    public async Task UploadDiagnosticsAsync(Guid ticketId,DiagnosticUpload value,CancellationToken token)
    {
        CheckId(ticketId);
        if(!value.Consent||value.Id==Guid.Empty)throw new ArgumentException("請先確認傳送這份診斷資訊。");
        if(JsonSerializer.SerializeToUtf8Bytes(value,json).Length>24000)throw new ArgumentException("診斷資訊過大。");
        await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Post,$"/api/support/tickets/{ticketId:D}/diagnostics",JsonContent.Create(value));
        var receipt=await JsonAsync<SupportMessageReceipt>(request,token);
        if(receipt.Id!=value.Id)throw InvalidReceipt();
    }
    public async Task<List<StoredDiagnostic>> GetDiagnosticsAsync(Guid ticketId,CancellationToken token)
    {
        CheckId(ticketId);await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Get,$"/api/support/tickets/{ticketId:D}/diagnostics");
        var receipt=await JsonAsync<DiagnosticList>(request,token);
        if(receipt.Items==null||receipt.Items.Count>20||receipt.Items.Any(x=>x.TicketId!=ticketId||x.Id==Guid.Empty))throw InvalidReceipt();
        return receipt.Items;
    }
    private sealed record DiagnosticList(List<StoredDiagnostic> Items);
    private HttpRequestMessage Request(HttpMethod method,string path,HttpContent? content=null)
    {
        var request=new HttpRequestMessage(method,new Uri(origin,path)){Content=content};
        request.Headers.Add("X-Karaoke-Client",identity.ClientId.ToString("D"));
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",identity.Secret);
        request.Headers.Add("X-Karaoke-Version",UpdateService.CurrentVersion);
        return request;
    }
    public async Task EnsureRegisteredAsync(CancellationToken token)
    {
        if(registered)return;
        await registration.WaitAsync(token);
        try
        {
            if(registered)return;
            using var request=Request(HttpMethod.Post,"/api/client/register",JsonContent.Create(new{clientId=identity.ClientId,secret=identity.Secret,version=UpdateService.CurrentVersion}));
            var status=await JsonAsync<RegistrationReceipt>(request,token);
            if(status.ClientId!=identity.ClientId)throw InvalidReceipt();
            if(status.Banned)throw new HttpRequestException("此客戶端目前無法使用回報服務。");
            registered=true;
        }
        finally{registration.Release();}
    }
    public async Task<SupportTicketList> ListAsync(CancellationToken token)
    {
        await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Get,"/api/support/tickets");
        var result=await JsonAsync<SupportTicketList>(request,token);
        if(result.Items==null||result.Items.Count>100||result.Total<0||result.Total>100||result.Items.Any(x=>x==null||x.Id==Guid.Empty||x.Subject==null||x.Subject.Length>120||x.Unread<0)||result.Items.Select(x=>x.Id).Distinct().Count()!=result.Items.Count)throw InvalidReceipt();
        return result;
    }
    public async Task<SupportTicketDetail> GetAsync(Guid ticketId,CancellationToken token)
    {
        CheckId(ticketId);await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Get,$"/api/support/tickets/{ticketId:D}");
        var result=await JsonAsync<SupportTicketDetail>(request,token);
        if(result.Id!=ticketId||result.Subject==null||result.Subject.Length>120||result.Messages==null||result.Messages.Count>500||result.Messages.Any(x=>x==null||x.Id==Guid.Empty||x.Sender is not ("user" or "admin")||x.Text==null||x.Text.Length>4000||x.Attachments==null||x.Attachments.Count>5||x.Attachments.Any(a=>!ValidAttachment(a))))throw InvalidReceipt();
        if(result.Messages.Select(x=>x.Id).Distinct().Count()!=result.Messages.Count||result.Messages.Sum(x=>x.Attachments.Count)>20)throw InvalidReceipt();
        readCandidates[ticketId]=result.Messages.Where(x=>x.Sender=="admin").Select(x=>x.Id).ToArray();
        return result;
    }
    public async Task<SupportCreateReceipt> CreateAsync(FeedbackRequest value,CancellationToken token)
    {
        FeedbackClient.Validate(value);
        if(!configuration.FeedbackEnabled)throw new InvalidOperationException("回報服務尚未設定。");
        await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Post,"/api/support/tickets",JsonContent.Create(value));
        var result=await JsonAsync<SupportCreateReceipt>(request,token);
        if(result.Ticket!=value.Id||result.MessageId!=value.Id)throw InvalidReceipt();
        return result;
    }
    public async Task<SupportMessageReceipt> SendMessageAsync(Guid ticketId,Guid messageId,string message,CancellationToken token)
    {
        CheckId(ticketId);CheckId(messageId);
        if(string.IsNullOrWhiteSpace(message)||message.Length>4000)throw new ArgumentException("請輸入回覆內容（最多 4000 字）。");
        await EnsureRegisteredAsync(token);
        using var request=Request(HttpMethod.Post,$"/api/support/tickets/{ticketId:D}/messages",JsonContent.Create(new{id=messageId,message}));
        var result=await JsonAsync<SupportMessageReceipt>(request,token);
        if(result.Id!=messageId)throw InvalidReceipt();
        return result;
    }
    public async Task MarkReadAsync(Guid ticketId,CancellationToken token)
    {
        CheckId(ticketId);await EnsureRegisteredAsync(token);
        // Only IDs in the detail already displayed are eligible; a concurrent reply remains unread.
        Guid[] ids=readCandidates.GetValueOrDefault(ticketId)??[];
        using var request=Request(HttpMethod.Post,$"/api/support/tickets/{ticketId:D}/read",JsonContent.Create(new{messageIds=ids}));
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        CheckStatus(response);
    }
    public static (string ContentType,long Limit) AttachmentType(string path)=>Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png"=>("image/png",MaxImageBytes),".jpg" or ".jpeg"=>("image/jpeg",MaxImageBytes),".gif"=>("image/gif",MaxImageBytes),".webp"=>("image/webp",MaxImageBytes),
        ".wav"=>("audio/wav",MaxAudioBytes),".mp3"=>("audio/mpeg",MaxAudioBytes),".flac"=>("audio/flac",MaxAudioBytes),".ogg"=>("audio/ogg",MaxAudioBytes),".m4a"=>("audio/mp4",MaxAudioBytes),".aac"=>("audio/aac",MaxAudioBytes),
        _=>throw new ArgumentException("附件僅支援 WAV、MP3、FLAC、OGG、M4A、AAC 音訊及 PNG、JPG、GIF、WebP 圖片。")
    };
    public Task<SupportAttachment> UploadAsync(Guid ticketId,Guid messageId,Guid attachmentId,string path,CancellationToken token)=>UploadAsync(ticketId,messageId,attachmentId,path,null,token);
    public async Task<SupportAttachment> UploadAsync(Guid ticketId,Guid messageId,Guid attachmentId,string path,string? expectedSha256,CancellationToken token)
    {
        CheckId(ticketId);CheckId(messageId);CheckId(attachmentId);
        var type=AttachmentType(path);
        // A shared read handle prevents concurrent modification while hashing/signature validation/upload runs.
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
        if(file.Length<1||file.Length>type.Limit)throw new ArgumentException("附件過大或為空檔案：音訊上限 100 MiB，圖片上限 10 MiB。");
        long size=file.Length;byte[] prefix=new byte[Math.Min(32,(int)Math.Min(file.Length,32))];await file.ReadExactlyAsync(prefix,token);
        if(!SignatureMatches(Path.GetExtension(path),prefix))throw new ArgumentException("附件格式與副檔名不符，請選擇有效的音訊或圖片。");
        if(expectedSha256!=null)
        {
            file.Position=0;string digest=Convert.ToHexString(await SHA256.HashDataAsync(file,token));
            if(!digest.Equals(expectedSha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("附件選取後已變更，請重新選擇並確認同意。");
        }
        file.Position=0;await EnsureRegisteredAsync(token);
        using var form=new MultipartFormDataContent();
        form.Add(new StringContent(attachmentId.ToString("D")),"id");
        var content=new StreamContent(file);content.Headers.ContentType=new MediaTypeHeaderValue(type.ContentType);
        form.Add(content,"file",SafeFileName(Path.GetFileName(path)));
        using var request=Request(HttpMethod.Post,$"/api/support/tickets/{ticketId:D}/attachments?messageId={messageId:D}",form);
        var result=await JsonAsync<SupportAttachment>(request,token,longOperation:true);
        if(!ValidAttachment(result)||result.Id!=attachmentId||result.Size!=size)throw InvalidReceipt();
        return result;
    }
    public async Task DownloadAsync(Guid ticketId,Guid attachmentId,string destination,CancellationToken token)
    {
        CheckId(ticketId);CheckId(attachmentId);await EnsureRegisteredAsync(token);
        string full=Path.GetFullPath(destination),directory=Path.GetDirectoryName(full)!;
        if(!Directory.Exists(directory))throw new DirectoryNotFoundException();
        string pending=Path.Combine(directory,".karaoke-download-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using var request=Request(HttpMethod.Get,$"/api/support/tickets/{ticketId:D}/attachments/{attachmentId:D}");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);CheckStatus(response);
            string media=response.Content.Headers.ContentType?.MediaType??"";
            long limit=media.StartsWith("image/",StringComparison.OrdinalIgnoreCase)?MaxImageBytes:MaxAudioBytes;
            if(response.Content.Headers.ContentLength is long declared&&(declared<1||declared>limit))throw new InvalidDataException("附件下載大小不符，未保存檔案。");
            await using var input=await response.Content.ReadAsStreamAsync(token);
            await using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                long count=0;byte[] buffer=new byte[65536];int length;
                while((length=await input.ReadAsync(buffer,token))>0){count+=length;if(count>limit)throw new InvalidDataException("附件下載大小不符，未保存檔案。");await output.WriteAsync(buffer.AsMemory(0,length),token);}
                if(count==0||(response.Content.Headers.ContentLength is long expected&&count!=expected))throw new InvalidDataException("附件下載大小不符，未保存檔案。");
                await output.FlushAsync(token);output.Flush(true);
            }
            token.ThrowIfCancellationRequested();File.Move(pending,full,true);
        }
        finally{if(File.Exists(pending))File.Delete(pending);}
    }
    public static string SafeFileName(string value)
    {
        string name=Path.GetFileName(value);name=new string(name.Select(x=>char.IsControl(x)||Path.GetInvalidFileNameChars().Contains(x)?'_':x).ToArray()).Trim().TrimEnd('.');
        if(name.Length>120)name=name[..100]+Path.GetExtension(name)[..Math.Min(16,Path.GetExtension(name).Length)];
        return name.Length==0?"attachment":name;
    }
    private static bool SignatureMatches(string extension,ReadOnlySpan<byte> p)
    {
        return extension.ToLowerInvariant() switch
        {
            ".png"=>p.StartsWith(new byte[]{137,80,78,71,13,10,26,10}),".jpg" or ".jpeg"=>p.StartsWith(new byte[]{255,216,255}),
            ".gif"=>p.StartsWith("GIF87a"u8)||p.StartsWith("GIF89a"u8),".webp"=>p.Length>=12&&p[..4].SequenceEqual("RIFF"u8)&&p[8..12].SequenceEqual("WEBP"u8),
            ".wav"=>p.Length>=12&&p[..4].SequenceEqual("RIFF"u8)&&p[8..12].SequenceEqual("WAVE"u8),".flac"=>p.StartsWith("fLaC"u8),".ogg"=>p.StartsWith("OggS"u8),
            ".m4a"=>p.Length>=12&&p[4..8].SequenceEqual("ftyp"u8),".mp3"=>p.StartsWith("ID3"u8)||(p.Length>=2&&p[0]==255&&(p[1]&0xE0)==0xE0),
            ".aac"=>p.Length>=2&&p[0]==255&&(p[1]&0xF6)==0xF0,_=>false
        };
    }
    private async Task<T> JsonAsync<T>(HttpRequestMessage request,CancellationToken token,bool longOperation=false)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(longOperation?TimeSpan.FromMinutes(5):TimeSpan.FromSeconds(30));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);CheckStatus(response);
        if(response.Content.Headers.ContentLength>MaxJsonBytes)throw InvalidReceipt();
        await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);using var memory=new MemoryStream();byte[] buffer=new byte[16384];int count;
        while((count=await input.ReadAsync(buffer,timeout.Token))>0){if(memory.Length+count>MaxJsonBytes)throw InvalidReceipt();memory.Write(buffer,0,count);}
        try{return JsonSerializer.Deserialize<T>(memory.ToArray(),json)??throw InvalidReceipt();}catch(JsonException){throw InvalidReceipt();}
    }
    private static bool ValidAttachment(SupportAttachment value)=>value!=null&&value.Id!=Guid.Empty&&value.FileName!=null&&value.FileName.Length is >0 and <=240&&value.Size is >0 and <=MaxAudioBytes&&value.ContentType!=null;
    private static void CheckId(Guid value){if(value==Guid.Empty)throw new ArgumentException("回報識別碼無效。");}
    private static HttpRequestException InvalidReceipt()=>new("回報資料無法確認，請保留內容與編號後重試。");
    private static void CheckStatus(HttpResponseMessage response)
    {
        if(response.IsSuccessStatusCode)return;
        throw new HttpRequestException(response.StatusCode==HttpStatusCode.TooManyRequests?"回報較頻繁，請稍後使用同一編號重試。":"回報服務暫時無法使用，請保留內容與編號後重試。",null,response.StatusCode);
    }
    private sealed record RegistrationReceipt(Guid ClientId,bool Banned,int Unread);
    // In-flight registration may still release its semaphore after cancellation.
    public void Dispose()=>client.Dispose();
}
