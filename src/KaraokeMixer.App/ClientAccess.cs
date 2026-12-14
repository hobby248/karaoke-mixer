using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

public sealed record ClientStatus(Guid ClientId, bool Banned, int Unread);

/// <summary>Only a valid, owned explicit response can revoke access. Outages do not.</summary>
public sealed class ClientAccess : IDisposable
{
    private readonly ClientIdentity identity;
    private readonly string version;
    private readonly Uri origin;
    private readonly HttpClient client;
    public ClientAccess(UsageConfiguration configuration, ClientIdentity identity, string version, HttpMessageHandler? handler = null)
    {
        origin = new Uri(configuration.Endpoint);
        if (origin.Scheme != "https" || origin.UserInfo.Length != 0 || !ClientIdentityStore.Valid(identity) || !Version.TryParse(version, out _))
            throw new ArgumentException("服務識別設定不符。");
        this.identity = identity; this.version = version;
        client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, handler == null) { Timeout = TimeSpan.FromSeconds(8) };
    }
    public Task<ClientStatus?> RegisterAsync(CancellationToken token) => RequestAsync(true, token);
    public Task<ClientStatus?> GetStatusAsync(CancellationToken token) => RequestAsync(false, token);
    internal async Task<bool> UploadErrorAsync(AutomaticErrorReport report, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/api/client/automatic-error"));
            request.Headers.Add("X-Karaoke-Client", identity.ClientId.ToString());
            request.Headers.Add("X-Karaoke-Version", version);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", identity.Secret);
            request.Content = JsonContent.Create(report);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            // A permanently invalid/expired report must not block newer queued reports.
            return response.StatusCode is System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.BadRequest;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        { return false; }
    }
    private async Task<ClientStatus?> RequestAsync(bool register, CancellationToken token)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            token = deadline.Token;
            using var request = new HttpRequestMessage(register ? HttpMethod.Post : HttpMethod.Get,
                new Uri(origin, register ? "/api/client/register" : "/api/client/status"));
            request.Headers.Add("X-Karaoke-Client", identity.ClientId.ToString());
            request.Headers.Add("X-Karaoke-Version", version);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", identity.Secret);
            if (register) request.Content = JsonContent.Create(new { identity.ClientId, identity.Secret, Version = version });
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 32768) return null;
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var body = new MemoryStream();
            byte[] buffer = new byte[4096]; int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            { if (body.Length + count > 32768) return null; body.Write(buffer, 0, count); }
            using var document = JsonDocument.Parse(body.ToArray());
            var root = document.RootElement;
            if (!root.TryGetProperty("clientId", out var id) || !id.TryGetGuid(out Guid actual) || actual != identity.ClientId ||
                !root.TryGetProperty("banned", out var banned) || banned.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            int unread = root.TryGetProperty("unread", out var messages) && messages.TryGetInt32(out int value) && value is >= 0 and <= 100000 ? value : 0;
            return new(actual, banned.GetBoolean(), unread);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or IOException)
        { return null; }
    }
    public void Dispose() => client.Dispose();
}
