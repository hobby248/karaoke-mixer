using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

public sealed class TuningServiceException(int status) : Exception("協助調音連線無法完成。")
{
    public int Status { get; } = status;
}

/// <summary>Explicit, bounded control exchange. No persistent queue, redirects or automatic mutation retries.</summary>
public sealed class TuningClient : IDisposable
{
    private readonly HttpClient http;
    private readonly Uri origin;
    private readonly ClientIdentity identity;
    private readonly string version;
    private readonly SemaphoreSlim registration = new(1, 1);
    private bool registered;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public TuningClient(UsageConfiguration config, ClientIdentity identity, string version, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0 || !ClientIdentityStore.Valid(identity) || !Version.TryParse(version, out _)) throw new ArgumentException("協助調音設定無法使用。");
        origin = new UriBuilder(endpoint) { Path = "/", Query = "", Fragment = "" }.Uri;
        this.identity = identity; this.version = version;
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, handler is null) { Timeout = TimeSpan.FromSeconds(3) };
    }
    private HttpRequestMessage Request(HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, new Uri(origin, path));
        request.Headers.Add("X-Karaoke-Client", identity.ClientId.ToString("D"));
        request.Headers.Add("X-Karaoke-Version", version);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", identity.Secret);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        return request;
    }
    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken token)
    {
        try
        {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(3));
        using var request = Request(method, path, body);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (!response.IsSuccessStatusCode) throw new TuningServiceException((int)response.StatusCode);
        if (response.Content.Headers.ContentLength > 32768) throw new InvalidDataException("協助調音資料過大。");
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var data = new MemoryStream(); byte[] buffer = new byte[4096]; int count;
        while ((count = await stream.ReadAsync(buffer, deadline.Token)) > 0)
        { if (data.Length + count > 32768) throw new InvalidDataException("協助調音資料過大。"); data.Write(buffer, 0, count); }
        if (typeof(T) == typeof(bool)) return (T)(object)true;
        return JsonSerializer.Deserialize<T>(data.ToArray(), Json) ?? throw new InvalidDataException("協助調音回應無效。");
        }
        catch (HttpRequestException) { throw new TuningServiceException(503); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TuningServiceException(504); }
        catch (JsonException) { throw new TuningServiceException(502); }
        catch (InvalidDataException) { throw new TuningServiceException(502); }
        catch (IOException) { throw new TuningServiceException(502); }
    }
    private sealed record Registration(Guid ClientId, bool? Banned);
    private async Task RegisterAsync(CancellationToken token)
    {
        if (registered) return;
        await registration.WaitAsync(token);
        try
        {
            if (registered) return;
            var result = await SendAsync<Registration>(HttpMethod.Post, "/api/client/register", new { identity.ClientId, identity.Secret, Version = version }, token);
            if (result is null || result.ClientId != identity.ClientId || result.Banned is not false) throw new TuningServiceException(403);
            registered = true;
        }
        finally { registration.Release(); }
    }
    private async Task<T> CallAsync<T>(HttpMethod method, string path, object? body, CancellationToken token)
    { await RegisterAsync(token); return (await SendAsync<T>(method, path, body, token))!; }
    public async Task<TuningInvitation> CreateAsync(CreateTuning input, CancellationToken token)
    {
        if (!input.Consent || !TuningRules.ValidState(input.State) || input.Id == Guid.Empty || input.Permissions == TuningPermissions.None || (input.Permissions & ~TuningPermissions.All) != 0) throw new ArgumentException("請確認分享範圍及同意。");
        var result = await CallAsync<TuningInvitation>(HttpMethod.Post, "/api/tuning/sessions", input, token);
        if (result.SessionId != input.Id || result.Code is not { Length: 10 } || result.Code.Any(c => c is < '0' or > '9') || result.CodeExpires > result.Expires) throw new InvalidDataException("協助調音回應無效。");
        return result;
    }
    private sealed record Joined(Guid SessionId);
    public async Task<Guid> JoinAsync(string code, bool consent, CancellationToken token)
    {
        if (!consent || code.Length != 10 || code.Any(c => c is < '0' or > '9')) throw new ArgumentException("請輸入 10 位協助碼並勾選同意。");
        var result = await CallAsync<Joined>(HttpMethod.Post, "/api/tuning/join", new JoinTuning(code, true), token);
        if (result.SessionId == Guid.Empty) throw new InvalidDataException("協助調音回應無效。");
        return result.SessionId;
    }
    public Task<bool> ApproveAsync(Guid session, bool allow, CancellationToken token) => CallAsync<bool>(HttpMethod.Post, Path(session) + "/approve", new ApproveTuning(allow), token);
    public Task<bool> EndAsync(Guid session, CancellationToken token) => CallAsync<bool>(HttpMethod.Delete, Path(session), null, token);
    public async Task<OwnerTuningView> PollAsync(Guid session, OwnerTuningPoll input, CancellationToken token)
    {
        if (input is null || !TuningRules.ValidState(input.State) || input.CompletedCommandId == Guid.Empty) throw new ArgumentException("協助調音狀態無效。");
        var view = await CallAsync<OwnerTuningView>(HttpMethod.Post, Path(session) + "/poll", input, token);
        if (view.Status is not ("waiting" or "pending" or "active") || view.Delivery is { } d && (!TuningRules.ValidCommand(d.Command) || view.Status != "active")) throw new InvalidDataException("協助調音回應無效。");
        return view;
    }
    public async Task<HelperTuningView> ReadAsync(Guid session, CancellationToken token) => Validate(await CallAsync<HelperTuningView>(HttpMethod.Get, Path(session), null, token));
    public async Task<HelperTuningView> CommandAsync(Guid session, TuningCommand command, CancellationToken token)
    {
        if (!TuningRules.ValidCommand(command)) throw new ArgumentException("協助調音指令無效。");
        return Validate(await CallAsync<HelperTuningView>(HttpMethod.Post, Path(session) + "/commands", command, token));
    }
    private static HelperTuningView Validate(HelperTuningView view)
    {
        if (view.Status is not ("pending" or "active") || view.Status == "active" && (view.State is null || !TuningRules.ValidState(view.State)) || view.Status == "pending" && (view.State is not null || view.Permissions != TuningPermissions.None) || (view.Permissions & ~TuningPermissions.All) != 0 || view.LastCommandStatus is not (null or "queued" or "delivered" or "applied" or "conflict" or "expired" or "uncertain")) throw new InvalidDataException("協助調音回應無效。");
        return view;
    }
    private static string Path(Guid id) => id == Guid.Empty ? throw new ArgumentException("協助編號無效。") : $"/api/tuning/sessions/{id:D}";

    internal Task PrepareChoirAsync(CancellationToken token) => RegisterAsync(token);
    internal Task<ChoirView> EnterChoirAsync(ChoirAdmission input, CancellationToken token) =>
        CallAsync<ChoirView>(HttpMethod.Post, "/api/choir/rooms", input, token);
    internal Task<ChoirView> ReadChoirAsync(Guid room, CancellationToken token) =>
        CallAsync<ChoirView>(HttpMethod.Get, ChoirPath(room), null, token);
    internal Task<ChoirView> CommandChoirAsync(Guid room, ChoirCommand input, CancellationToken token) =>
        CallAsync<ChoirView>(HttpMethod.Post, ChoirPath(room), input, token);
    internal Task<bool> LeaveChoirAsync(Guid room) =>
        CallAsync<bool>(HttpMethod.Delete, ChoirPath(room), null, CancellationToken.None);
    private static string ChoirPath(Guid room) => $"/api/choir/rooms/{room:D}";

    public void Dispose() { http.Dispose(); }
}
