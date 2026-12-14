using System.Net.Http;
using System.Net.Http.Json;

namespace KaraokeMixer.App;

public sealed record FeedbackRequest(Guid Id,string Category,string Subject,string Message,string? Contact,string Version,bool Consent);
public sealed class FeedbackClient(UsageConfiguration configuration,HttpMessageHandler? handler=null)
{
    internal static void Validate(FeedbackRequest value)
    {
        if(!value.Consent || value.Id==Guid.Empty || string.IsNullOrWhiteSpace(value.Subject) || value.Subject.Length>120 || string.IsNullOrWhiteSpace(value.Message) || value.Message.Length>4000 || value.Contact?.Length>180 || !new[]{"bug","suggestion","other"}.Contains(value.Category)) throw new ArgumentException("請檢查回報內容與送出同意。");
    }
    public async Task<Guid> SendAsync(FeedbackRequest value,CancellationToken token)
    {
        Validate(value);
        if(!configuration.FeedbackEnabled) throw new ArgumentException("請檢查回報內容與送出同意。");
        if(configuration.FeedbackEndpoint.Scheme!="https" || configuration.FeedbackEndpoint.UserInfo.Length!=0) throw new ArgumentException("回報服務須使用 HTTPS。");
        using var client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false},handler==null){Timeout=TimeSpan.FromSeconds(20)};
        using var response=await client.PostAsJsonAsync(configuration.FeedbackEndpoint,value,token);
        if(!response.IsSuccessStatusCode) throw new HttpRequestException(response.StatusCode==System.Net.HttpStatusCode.TooManyRequests?"回報較頻繁，請稍後使用同一編號重試。":"回報未確認成功，內容仍保留在視窗；請稍後重試，勿重複建立回報。");
        var receipt=await response.Content.ReadFromJsonAsync<Receipt>(cancellationToken:token);
        if(receipt?.Ticket!=value.Id) throw new HttpRequestException("回報收據無法確認，請保留回報編號並稍後重試。");
        return receipt.Ticket;
    }
    private sealed record Receipt(Guid Ticket);
}
