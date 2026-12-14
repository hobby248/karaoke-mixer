using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KaraokeMixer.App;

public sealed record SupportTicketSummary(Guid Id,string Subject,string Category,string Status,DateTimeOffset UpdatedAt,int Unread);
public sealed record SupportTicketList(List<SupportTicketSummary> Items,int Total);
public sealed record SupportAttachment(Guid Id,string FileName,string ContentType,long Size);
public sealed record SupportMessage(Guid Id,string Sender,string Text,DateTimeOffset CreatedAt,List<SupportAttachment> Attachments);
public sealed record SupportTicketDetail(Guid Id,string Subject,string Category,string Status,List<SupportMessage> Messages);
public sealed record SupportCreateReceipt(Guid Ticket,Guid MessageId);
public sealed record SupportMessageReceipt(Guid Id);

public sealed class SupportDraft
{
    public string Category {get;set;}="bug";
    public string Subject {get;set;}="";
    public string Message {get;set;}="";
    public string Contact {get;set;}="";
}
public sealed class SupportReplyDraft
{
    public string Text {get;set;}="";
    public Guid? PendingId {get;set;}
}
public sealed record SupportPendingAttachment(Guid Id,Guid TicketId,Guid MessageId,string FileName,long Size,string Sha256);
public sealed class SupportLocalState
{
    public int Format {get;set;}=1;
    public Guid ClientId {get;set;}
    public List<Guid> TicketIds {get;set;}=[];
    public SupportDraft Draft {get;set;}=new();
    public FeedbackRequest? PendingTicket {get;set;}
    public Dictionary<Guid,SupportReplyDraft> Replies {get;set;}=[];
    public List<SupportPendingAttachment> PendingAttachments {get;set;}=[];
}

/// <summary>Local text drafts and immutable retry IDs. Files are never queued for automatic upload.</summary>
public sealed class SupportStateStore
{
    private readonly string path;
    private readonly Guid clientId;
    public SupportStateStore(Guid clientId,string serviceOrigin,string? folder=null)
    {
        if(clientId==Guid.Empty)throw new ArgumentException(nameof(clientId));
        this.clientId=clientId;
        string scope=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serviceOrigin+"\n"+clientId.ToString("D"))))[..20];
        path=Path.Combine(folder??SettingsStore.Folder,"support-"+scope+".json");
    }
    public SupportLocalState Load()
    {
        if(!File.Exists(path))return new(){ClientId=clientId};
        try{return Read(path);}
        catch(Exception error) when(error is JsonException or InvalidDataException)
        {
            // Never silently reset pending IDs: doing so can create duplicate server messages.
            throw new InvalidDataException("本機回報草稿無法讀取，原檔與備份已保留。",error);
        }
    }
    private SupportLocalState Read(string file)
    {
        if(new FileInfo(file).Length>4*1024*1024)throw new InvalidDataException("回報草稿檔案過大。");
        var state=JsonSerializer.Deserialize<SupportLocalState>(File.ReadAllText(file))??throw new InvalidDataException();
        // Server's 100-ticket cap is a recent/active cap, not a lifetime local-history limit.
        if(state.Format!=1||state.ClientId!=clientId||state.Draft==null||state.TicketIds==null||state.Replies==null||state.PendingAttachments==null||state.TicketIds.Count>10000||state.Replies.Count>10000||state.PendingAttachments.Count>10000||state.TicketIds.Any(x=>x==Guid.Empty))throw new InvalidDataException();
        if(state.Draft.Subject==null||state.Draft.Message==null||state.Draft.Contact==null||state.Draft.Subject.Length>120||state.Draft.Message.Length>4000||state.Draft.Contact.Length>180)throw new InvalidDataException();
        if(state.Replies.Any(x=>x.Key==Guid.Empty||x.Value==null||x.Value.Text==null||x.Value.Text.Length>4000||x.Value.PendingId==Guid.Empty))throw new InvalidDataException();
        if(state.PendingAttachments.Any(x=>x==null||x.Id==Guid.Empty||x.TicketId==Guid.Empty||x.MessageId==Guid.Empty||x.FileName==null||x.FileName.Length>240||x.Size is <1 or >SupportClient.MaxAudioBytes||x.Sha256==null||x.Sha256.Length!=64||!x.Sha256.All(Uri.IsHexDigit)))throw new InvalidDataException();
        if(state.PendingTicket is {} ticket)FeedbackClient.Validate(ticket);
        return state;
    }
    public void Save(SupportLocalState state)
    {
        if(state.ClientId!=clientId)throw new InvalidDataException();
        string directory=Path.GetDirectoryName(path)!;Directory.CreateDirectory(directory);
        string pending=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {JsonSerializer.Serialize(stream,state);stream.Flush(true);}
            // Validate the exact serialized snapshot with the same bounds used on restart.
            // A rejected save leaves the last readable state untouched, including pending IDs.
            _=Read(pending);
            if(File.Exists(path))File.Replace(pending,path,path+".bak");else File.Move(pending,path);
        }
        finally{if(File.Exists(pending))File.Delete(pending);}
    }
}
