using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using KaraokeMixer.App;

// Each HTTP fixture uses a real, ephemeral loopback Kestrel listener. The delegates
// below are in-memory only: these checks never load audio, settings, or NAS data.
var tests = new (string Name, Func<Task> Run)[]
{
    ("Private subnet restrictions", () =>
    {
        var network = new RemoteNetwork(IPAddress.Parse("192.168.42.10"), IPAddress.Parse("255.255.255.0"), "fixture");
        Check(network.Includes(IPAddress.Parse("192.168.42.20")), "Same subnet rejected");
        Check(network.Includes(IPAddress.Parse("::ffff:192.168.42.20")), "Mapped IPv4 rejected");
        Check(!network.Includes(IPAddress.Parse("192.168.43.20")), "Different subnet accepted");
        Check(!network.Includes(IPAddress.Parse("8.8.8.8")), "Public IP accepted");
        Check(!network.Includes(IPAddress.Loopback), "Loopback accepted by private subnet");
        Check(!network.Includes(IPAddress.IPv6Loopback), "IPv6 accepted by IPv4 subnet");
        Check(!network.Includes(null), "Null address accepted");
        Check(RemoteNetwork.Private(IPAddress.Parse("10.1.2.3")), "10/8 rejected");
        Check(RemoteNetwork.Private(IPAddress.Parse("172.16.0.1")) && RemoteNetwork.Private(IPAddress.Parse("172.31.255.254")), "172 private boundary rejected");
        Check(!RemoteNetwork.Private(IPAddress.Parse("172.15.255.254")) && !RemoteNetwork.Private(IPAddress.Parse("172.32.0.1")), "172 public boundary accepted");
        return Task.CompletedTask;
    }),
    ("Embedded page and script with restrictive headers", () => WithFixture(async f =>
    {
        using var page = await f.Anonymous.Http.GetAsync("/");
        Status(page, HttpStatusCode.OK);
        string html = await page.Content.ReadAsStringAsync();
        Check(html.Contains("/remote.js") && html.Contains("同區網遙控使用 HTTP"), "Page assets/disclosure absent");
        Check(page.Headers.GetValues("Content-Security-Policy").Single().Contains("frame-ancestors 'none'"), "Missing frame CSP");
        Check(page.Headers.GetValues("X-Frame-Options").Single() == "DENY", "Missing frame denial");
        Check(page.Headers.CacheControl?.NoStore == true, "Page can be cached");
        using var script = await f.Anonymous.Http.GetAsync("/remote.js");
        Status(script, HttpStatusCode.OK);
        string js = await script.Content.ReadAsStringAsync();
        Check(js.Contains("getRandomValues") && js.Contains("history.replaceState"), "UUID fallback or fragment cleanup absent");
    })),
    ("Unauthenticated session, state, and command are denied", () => WithFixture(async f =>
    {
        using var session = await f.Anonymous.Http.GetAsync("/session"); Status(session, HttpStatusCode.Unauthorized);
        using var state = await f.Anonymous.Http.GetAsync("/api/state"); Status(state, HttpStatusCode.Unauthorized);
        using var command = await f.Anonymous.CommandAsync(Guid.NewGuid(), 1, "play"); Status(command, HttpStatusCode.Unauthorized);
        Check(f.Server.SessionCount == 0 && f.Executions == 0, "Unauthenticated request created state");
    })),
    ("Host and Origin checks block cross-origin requests", () => WithFixture(async f =>
    {
        using var host = new HttpRequestMessage(HttpMethod.Get, "/"); host.Headers.Host = "attacker.example";
        using var hostReply = await f.Anonymous.Http.SendAsync(host); Status(hostReply, HttpStatusCode.Forbidden);
        using var origin = new HttpRequestMessage(HttpMethod.Get, "/session"); origin.Headers.Add("Origin", "http://attacker.example");
        using var originReply = await f.Anonymous.Http.SendAsync(origin); Status(originReply, HttpStatusCode.Forbidden);
        using var absent = new HttpRequestMessage(HttpMethod.Post, "/pair") { Content = JsonContent.Create(new { code = f.Server.PairCode }) };
        using var absentReply = await f.Anonymous.Http.SendAsync(absent); Status(absentReply, HttpStatusCode.Forbidden);
        using var foreign = new HttpRequestMessage(HttpMethod.Post, "/pair") { Content = JsonContent.Create(new { code = f.Server.PairCode }) };
        foreign.Headers.Add("Origin", "null");
        using var foreignReply = await f.Anonymous.Http.SendAsync(foreign); Status(foreignReply, HttpStatusCode.Forbidden);
        Check(!f.Server.PairUsed, "Rejected origin consumed pairing code");
    })),
    ("Query parameters are rejected rather than used for pairing", () => WithFixture(async f =>
    {
        using var response = await f.Anonymous.Http.GetAsync("/?pair=" + f.Server.PairToken);
        Status(response, HttpStatusCode.BadRequest); Check(!f.Server.PairUsed, "Query consumed pairing");
    })),
    ("QR pairing is one use and sets HttpOnly Strict cookie", () => WithFixture(async f =>
    {
        string code = f.Server.PairToken;
        using var reply = await f.Anonymous.PairAsync(code); Status(reply, HttpStatusCode.OK);
        string cookie = reply.Headers.GetValues("Set-Cookie").Single();
        Check(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase), "Cookie is not HttpOnly");
        Check(cookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase), "Cookie SameSite is not Strict");
        Check(f.Server.PairUsed && f.Server.SessionCount == 1, "Pair was not consumed");
        using var duplicate = f.NewClient(); using var denied = await duplicate.PairAsync(code); Status(denied, HttpStatusCode.Unauthorized);
        Check(f.Server.SessionCount == 1, "Reused token created a second session");
    })),
    ("Manual pairing is one use; session restore only reads existing session", () => WithFixture(async f =>
    {
        string code = f.Server.PairCode; Check(code.Length == 8 && code.All(char.IsAsciiDigit), "Manual code is not eight digits");
        using var pair = await f.Anonymous.PairAsync(code); Status(pair, HttpStatusCode.OK);
        using var restore = await f.Anonymous.Http.GetAsync("/session"); Status(restore, HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await restore.Content.ReadAsStringAsync());
        Check(json.RootElement.GetProperty("csrf").GetString() == f.Anonymous.Csrf, "Restored CSRF differs");
        using var another = f.NewClient(); using var denied = await another.PairAsync(code); Status(denied, HttpStatusCode.Unauthorized);
        Check(f.Server.SessionCount == 1, "Session restoration created a pairing");
    })),
    ("Eight failed pairing guesses cause subsequent attempts to be rate limited", () => WithFixture(async f =>
    {
        for (int i = 0; i < 8; i++) { using var wrong = await f.Anonymous.PairAsync("not-a-valid-code"); Status(wrong, HttpStatusCode.Unauthorized); }
        using var limited = await f.Anonymous.PairAsync(f.Server.PairCode); Status(limited, HttpStatusCode.TooManyRequests);
        Check(f.Server.SessionCount == 0 && !f.Server.PairUsed, "Rate-limited attempt established a session");
    })),
    ("Cookie authentication also requires the CSRF header", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        using var noHeader = await f.Anonymous.Http.GetAsync("/api/state"); Status(noHeader, HttpStatusCode.Unauthorized);
        using var wrong = f.Anonymous.Request(HttpMethod.Get, "/api/state", csrf: "incorrect");
        using var wrongReply = await f.Anonymous.Http.SendAsync(wrong); Status(wrongReply, HttpStatusCode.Unauthorized);
        using var valid = await f.Anonymous.StateAsync(); Status(valid, HttpStatusCode.OK);
        using var noCommandHeader = await f.Anonymous.CommandAsync(Guid.NewGuid(), 1, "play", csrf: ""); Status(noCommandHeader, HttpStatusCode.Unauthorized);
        Check(f.Executions == 0, "Missing CSRF executed a command");
    })),
    ("Unknown actions and out-of-range values are rejected", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        var invalid = new (string Action, object? Value)[] { ("micGain", -1), ("micGain", 151), ("musicGain", 151), ("masterGain", 101), ("echo", 41), ("key", 12.5), ("key", -13), ("seek", -1), ("seek", 86401), ("micMute", "true"), ("language", "fr"), ("theme", "system"), ("shell", "run"), ("musicOffsetMs", -1), ("musicOffsetMs", 2001), ("musicOffsetMs", 0.5), ("musicOffsetMs", "100"), ("musicOffsetMs", null) };
        foreach (var item in invalid) { using var response = await f.Anonymous.CommandAsync(Guid.NewGuid(), 1, item.Action, item.Value, true); Status(response, HttpStatusCode.BadRequest); }
        using var revision = await f.Anonymous.CommandAsync(Guid.NewGuid(), -1, "play"); Status(revision, HttpStatusCode.BadRequest);
        using var emptyId = await f.Anonymous.CommandAsync(Guid.Empty, 1, "play"); Status(emptyId, HttpStatusCode.BadRequest);
        using var nonFinite = f.Anonymous.Request(HttpMethod.Post, "/api/command");
        nonFinite.Content = new StringContent("{\"id\":\"" + Guid.NewGuid() + "\",\"expectedRevision\":1,\"action\":\"micGain\",\"value\":1e999}", Encoding.UTF8, "application/json");
        using var nonFiniteReply = await f.Anonymous.Http.SendAsync(nonFinite); Status(nonFiniteReply, HttpStatusCode.BadRequest);
        Check(f.Executions == 0, "Invalid input reached execute");
    })),
    ("Commands without a value serialize and execute correctly", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        foreach (string action in new[] { "play", "pause", "rewind", "recordStart", "recordStop" })
        {
            using var response = await f.Anonymous.CommandAsync(Guid.NewGuid(), f.State.Revision, action); Status(response, HttpStatusCode.OK);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Check(json.RootElement.GetProperty("revision").GetInt64() == f.State.Revision, "Command receipt is not current");
        }
        Check(f.Executions == 5, "Value-free actions were not executed exactly once");
    })),
    ("Command IDs deduplicate identical payloads and reject changed payloads", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        Guid id = Guid.NewGuid(); long revision = f.State.Revision;
        using var first = await f.Anonymous.CommandAsync(id, revision, "micGain", 120, true); Status(first, HttpStatusCode.OK);
        string receipt = await first.Content.ReadAsStringAsync();
        using var retry = await f.Anonymous.CommandAsync(id, revision, "micGain", 120, true); Status(retry, HttpStatusCode.OK);
        Check(await retry.Content.ReadAsStringAsync() == receipt && f.Executions == 1, "Identical retry executed twice or changed its receipt");
        using var changed = await f.Anonymous.CommandAsync(id, revision, "micGain", 121, true); Status(changed, HttpStatusCode.Conflict);
        Check(f.Executions == 1 && f.State.MicGain == 120, "Changed ID payload executed");
    })),
    ("Personal music monitor accepts decimal boundaries independently and deduplicates retries", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        double audienceGain = f.State.MusicGain, masterGain = f.State.MasterGain;
        Check(f.State.CanMusicMonitor && f.State.MusicMonitorGain == 56, "Monitor capability/default incorrect");
        foreach (double value in new[] { 0d, 0.1d, 1d, 150d })
        {
            Guid id = Guid.NewGuid(); long revision = f.State.Revision; int executions = f.Executions;
            using var first = await f.Anonymous.CommandAsync(id, revision, "musicMonitorGain", value, true); Status(first, HttpStatusCode.OK);
            string receipt = await first.Content.ReadAsStringAsync(); using var json = JsonDocument.Parse(receipt);
            Check(json.RootElement.GetProperty("musicMonitorGain").GetDouble() == value, "Monitor receipt lost decimal precision");
            Check(json.RootElement.GetProperty("canMusicMonitor").GetBoolean(), "Monitor receipt lost capability");
            Check(f.State.MusicMonitorGain == value && f.State.MusicGain == audienceGain && f.State.MasterGain == masterGain, "Personal monitor changed audience output");
            using var duplicate = await f.Anonymous.CommandAsync(id, revision, "musicMonitorGain", value, true); Status(duplicate, HttpStatusCode.OK);
            Check(await duplicate.Content.ReadAsStringAsync() == receipt && f.Executions == executions + 1, "Monitor retry executed twice or changed receipt");
        }
        int accepted = f.Executions; long acceptedRevision = f.State.Revision;
        foreach (double value in new[] { -0.1d, 150.1d })
        {
            using var invalid = await f.Anonymous.CommandAsync(Guid.NewGuid(), acceptedRevision, "musicMonitorGain", value, true); Status(invalid, HttpStatusCode.BadRequest);
        }
        Check(f.Executions == accepted && f.State.Revision == acceptedRevision && f.State.MusicMonitorGain == 150, "Out-of-range monitor value changed state");
        using var audience = await f.Anonymous.CommandAsync(Guid.NewGuid(), acceptedRevision, "musicGain", 23.4, true); Status(audience, HttpStatusCode.OK);
        Check(f.State.MusicGain == 23.4 && f.State.MusicMonitorGain == 150, "Audience output changed personal monitor");
    })),
    ("Stale revisions and concurrent sessions cannot overwrite each other", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        f.Server.RotatePair(); using var second = f.NewClient(); using var secondPair = await second.PairAsync(f.Server.PairCode); Status(secondPair, HttpStatusCode.OK);
        long revision = f.State.Revision;
        var replies = await Task.WhenAll(f.Anonymous.CommandAsync(Guid.NewGuid(), revision, "seek", 30, true), second.CommandAsync(Guid.NewGuid(), revision, "seek", 60, true));
        try { Check(replies.Count(x => x.StatusCode == HttpStatusCode.OK) == 1 && replies.Count(x => x.StatusCode == HttpStatusCode.Conflict) == 1, "Concurrent stale commands both executed"); }
        finally { foreach (var response in replies) response.Dispose(); }
        Check(f.Executions == 1, "Concurrent command execution count incorrect");
        using var stale = await f.Anonymous.CommandAsync(Guid.NewGuid(), revision, "play"); Status(stale, HttpStatusCode.Conflict);
        Check(f.Executions == 1, "Stale revision executed");
    })),
    ("Rotating pairing preserves existing sessions; revoking invalidates them", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        string previous = f.Server.PairToken; f.Server.RotatePair();
        Check(previous != f.Server.PairToken && !f.Server.PairUsed, "Pair rotation did not replace token");
        using var stillActive = await f.Anonymous.StateAsync(); Status(stillActive, HttpStatusCode.OK);
        f.Server.Revoke(); Check(f.Server.SessionCount == 0, "Revoke left sessions active");
        using var revoked = await f.Anonymous.StateAsync(); Status(revoked, HttpStatusCode.Unauthorized);
        using var restored = await f.Anonymous.Http.GetAsync("/session"); Status(restored, HttpStatusCode.Unauthorized);
    })),
    ("Microphone extra gain validates bounds, leaves other gains alone and deduplicates", () => WithFixture(async f =>
    {
        using var pair=await f.Anonymous.PairAsync(f.Server.PairCode);Status(pair,HttpStatusCode.OK);
        double music=f.State.MusicGain,monitor=f.State.MusicMonitorGain,mic=f.State.MicGain;
        foreach(double value in new[]{0d,6d,12d,20d})
        {
            Guid id=Guid.NewGuid();long revision=f.State.Revision;int executions=f.Executions;
            using var first=await f.Anonymous.CommandAsync(id,revision,"micBoostDb",value,true);Status(first,HttpStatusCode.OK);
            using var duplicate=await f.Anonymous.CommandAsync(id,revision,"micBoostDb",value,true);Status(duplicate,HttpStatusCode.OK);
            Check(f.State.MicBoostDb==value&&f.State.MusicGain==music&&f.State.MusicMonitorGain==monitor&&f.State.MicGain==mic,"Boost changed other controls");
            Check(f.Executions==executions+1&&await first.Content.ReadAsStringAsync()==await duplicate.Content.ReadAsStringAsync(),"Boost retried mutation");
        }
        int before=f.Executions;
        foreach(double invalid in new[]{-.1d,20.1d}){using var result=await f.Anonymous.CommandAsync(Guid.NewGuid(),f.State.Revision,"micBoostDb",invalid,true);Status(result,HttpStatusCode.BadRequest);}
        Check(f.Executions==before&&f.State.MicBoostDb==20,"Invalid boost changed state");
    })),
    ("Noise gate enable and threshold synchronize without changing gain or backing", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        using var enabled = await f.Anonymous.CommandAsync(Guid.NewGuid(), f.State.Revision, "micGateEnabled", true, true); Status(enabled, HttpStatusCode.OK);
        foreach (double threshold in new[] { -80d, -45d, -10d })
        {
            using var reply = await f.Anonymous.CommandAsync(Guid.NewGuid(), f.State.Revision, "micGateThresholdDb", threshold, true); Status(reply, HttpStatusCode.OK);
            Check(f.State.MicGateThresholdDb == threshold && f.State.MicGateEnabled && f.State.MicGain == 100 && f.State.MusicGain == 70, "Noise gate command affected other controls");
        }
        foreach (object invalid in new object[] { -81d, -9d, "-45", true })
        { using var reply = await f.Anonymous.CommandAsync(Guid.NewGuid(), f.State.Revision, "micGateThresholdDb", invalid, true); Status(reply, HttpStatusCode.BadRequest); }
        using var wrong = await f.Anonymous.CommandAsync(Guid.NewGuid(), f.State.Revision, "micGateEnabled", 1, true); Status(wrong, HttpStatusCode.BadRequest);
    })),
    ("Gate meter status can update without invalidating a control revision", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        long revision = f.State.Revision; f.State = f.State with { MicGateOpen = false, MicInputDb = -63 };
        using var reply = await f.Anonymous.StateAsync(); Status(reply, HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        Check(json.RootElement.GetProperty("revision").GetInt64() == revision && json.RootElement.GetProperty("micInputDb").GetDouble() == -63, "Meter changed control revision or was not synchronized");
    })),
    ("Audience music offset synchronizes bounded integer milliseconds without changing monitor", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        foreach (int milliseconds in new[] { 0, 1, 150, 2000, 0 })
        {
            using var reply = await f.Anonymous.CommandAsync(Guid.NewGuid(), f.State.Revision, "musicOffsetMs", milliseconds, true); Status(reply, HttpStatusCode.OK);
            using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
            Check(json.RootElement.GetProperty("musicOffsetMs").GetInt32() == milliseconds && f.State.MusicMonitorGain == 56 && f.State.MusicGain == 70, "Offset changed a volume or was not synchronized");
        }
    })),
    ("State exposes only the remote control contract", () => WithFixture(async f =>
    {
        using var pair = await f.Anonymous.PairAsync(f.Server.PairCode); Status(pair, HttpStatusCode.OK);
        using var response = await f.Anonymous.StateAsync(); Status(response, HttpStatusCode.OK);
        string text = await response.Content.ReadAsStringAsync(); using var json = JsonDocument.Parse(text);
        var allowed = new HashSet<string>("revision language theme running recording busy localSource canPlay position duration micGain micBoostDb musicGain musicMonitorGain masterGain echo key micMute musicMute monitorMic recordSeconds canChangeKey canMonitor canMusicMonitor micGateEnabled micGateThresholdDb micGateOpen micInputDb musicOffsetMs".Split(' '));
        Check(json.RootElement.EnumerateObject().All(x => allowed.Contains(x.Name)), "State exposed an unexpected property");
        Check(!text.Contains("http", StringComparison.OrdinalIgnoreCase) && !text.Contains("example.invalid", StringComparison.OrdinalIgnoreCase) && !text.Contains("\\\\"), "State exposed a URL, NAS domain, or file path");
    }))
};

int passed = 0;
foreach (var test in tests)
{
    try { await test.Run(); passed++; Console.WriteLine("PASS " + test.Name); }
    catch (Exception error) { Console.Error.WriteLine("FAIL " + test.Name + ": " + error); }
}
Console.WriteLine($"Remote HTTP checks: {passed}/{tests.Length} passed.");
return passed == tests.Length ? 0 : 1;

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static void Status(HttpResponseMessage response, HttpStatusCode expected) => Check(response.StatusCode == expected, $"Expected {(int)expected}, received {(int)response.StatusCode}");
static async Task WithFixture(Func<Fixture, Task> test) { await using var fixture = await Fixture.CreateAsync(); await test(fixture); }

sealed class Fixture : IAsyncDisposable
{
    public RemoteState State = new(1,"zh-TW","light",true,false,false,true,true,0,180,100,70,80,0,0,false,false,false,0,true,true,56,true);
    public int Executions;
    public RemoteControlServer Server { get; }
    public Client Anonymous { get; private set; } = null!;
    private readonly List<Client> clients = [];
    private Fixture()
    {
        Server = new(new(IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), "loopback-only fixture"), () => Task.FromResult(State), command =>
        {
            if (command.ExpectedRevision != State.Revision) throw new RemoteConflictException();
            Executions++;
            State = command.Action switch
            {
                "micGain" => State with { MicGain = command.Value.GetDouble() },
                "micBoostDb" => State with { MicBoostDb = command.Value.GetDouble() },
                "micGateEnabled" => State with { MicGateEnabled = command.Value.GetBoolean() },
                "micGateThresholdDb" => State with { MicGateThresholdDb = command.Value.GetDouble() },
                "musicOffsetMs" => State with { MusicOffsetMs = command.Value.GetInt32() },
                "musicGain" => State with { MusicGain = command.Value.GetDouble() },
                "musicMonitorGain" => State with { MusicMonitorGain = command.Value.GetDouble() },
                "seek" => State with { Position = command.Value.GetDouble() },
                "recordStart" => State with { Recording = true },
                "recordStop" => State with { Recording = false },
                _ => State
            };
            State = State with { Revision = State.Revision + 1 };
            return Task.FromResult(State);
        });
    }
    public static async Task<Fixture> CreateAsync()
    {
        var fixture = new Fixture();
        try { await fixture.Server.StartAsync(); fixture.Anonymous = fixture.NewClient(); return fixture; }
        catch { await fixture.DisposeAsync(); throw; }
    }
    public Client NewClient() { var client = new Client(Server.Address); clients.Add(client); return client; }
    public async ValueTask DisposeAsync() { foreach (var client in clients) client.Dispose(); await Server.DisposeAsync(); }
}

sealed class Client : IDisposable
{
    public HttpClient Http { get; }
    public string Csrf { get; private set; } = "";
    private readonly string origin;
    public Client(string address)
    {
        origin = address;
        Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
    }
    public HttpRequestMessage Request(HttpMethod method, string path, string? csrf = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Post) request.Headers.Add("Origin", origin);
        if (!string.IsNullOrEmpty(csrf ?? Csrf)) request.Headers.Add("X-Remote-Token", csrf ?? Csrf);
        return request;
    }
    public async Task<HttpResponseMessage> PairAsync(string code)
    {
        using var request = Request(HttpMethod.Post, "/pair"); request.Content = JsonContent.Create(new { code });
        var response = await Http.SendAsync(request);
        if (response.IsSuccessStatusCode) { using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); Csrf = json.RootElement.GetProperty("csrf").GetString()!; }
        return response;
    }
    public async Task<HttpResponseMessage> StateAsync() { using var request = Request(HttpMethod.Get, "/api/state"); return await Http.SendAsync(request); }
    public async Task<HttpResponseMessage> CommandAsync(Guid id, long revision, string action, object? value = null, bool includeValue = false, string? csrf = null)
    {
        var payload = new Dictionary<string, object?> { ["id"] = id, ["expectedRevision"] = revision, ["action"] = action };
        if (includeValue) payload["value"] = value;
        using var request = Request(HttpMethod.Post, "/api/command", csrf); request.Content = JsonContent.Create(payload);
        return await Http.SendAsync(request);
    }
    public void Dispose() => Http.Dispose();
}
