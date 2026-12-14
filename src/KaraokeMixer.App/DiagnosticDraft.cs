using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

public sealed record DiagnosticDraft(Guid TicketId,Guid Id,DiagnosticSnapshot Snapshot,bool Submitted=false,bool Sent=false);
public sealed class DiagnosticDraftStore
{
    private readonly string path;
    private readonly Guid ticket;
    public DiagnosticDraftStore(Guid clientId,string origin,Guid ticketId,string? folder=null)
    {
        if(clientId==Guid.Empty||ticketId==Guid.Empty)throw new ArgumentException("回報識別碼無效。");
        ticket=ticketId;

        string scope=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin+"\n"+clientId.ToString("D"))))[..20];
        path=Path.Combine(folder??SettingsStore.Folder,$"diagnostic-{scope}-{ticketId:N}.json");
    }
    public DiagnosticDraft? Load()
    {
        if(!File.Exists(path))return null;
        if(new FileInfo(path).Length>65536)throw new InvalidDataException("本機診斷草稿無法讀取，原檔與備份已保留。");
        try
        {
            var draft=JsonSerializer.Deserialize<DiagnosticDraft>(File.ReadAllText(path));
            if(draft==null||draft.Id==Guid.Empty||draft.TicketId!=ticket||draft.Snapshot?.Environment==null)throw new JsonException();
            return draft;
        }
        catch(JsonException){throw new InvalidDataException("本機診斷草稿無法讀取，原檔與備份已保留。");}
    }
    public void Save(DiagnosticDraft value)
    {
        if(value.TicketId!=ticket||value.Id==Guid.Empty)throw new InvalidDataException("回報識別碼無效。");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if(bytes.Length>65536)throw new InvalidDataException("診斷資訊過大。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string pending=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){output.Write(bytes);output.Flush(true);}
            if(File.Exists(path))File.Replace(pending,path,path+".bak");else File.Move(pending,path);
        }
        finally{if(File.Exists(pending))File.Delete(pending);}
    }
}
