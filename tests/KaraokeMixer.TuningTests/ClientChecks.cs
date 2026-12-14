using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KaraokeMixer.App;
using KaraokeMixer.Shared;

public static class ClientChecks
{
    private const string Version = "1.3.0";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly CancellationToken None = CancellationToken.None;
    private static UsageConfiguration Config(string endpoint = "https://unit.invalid:9443/api/usage?discard=1") => new(endpoint, "Synthetic", "Test", 1, "https://unit.invalid/privacy", "Synthetic");
    private static ClientIdentity Identity() => new(Guid.NewGuid(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
    private static TuningState State() => new() { Revision = 7, CanMonitor = true, CanMusicMonitor = true, CanChangeKey = true };
    private static CreateTuning Create() => new(Guid.NewGuid(), State(), TuningPermissions.All, true);
    private static TuningCommand Command(string action = "micGateThresholdDb", object? value = null) => new(Guid.NewGuid(), 7, action, JsonSerializer.SerializeToElement(value ?? -50, Json));
    private static TuningInvitation Invitation(Guid id) => new(id, "0123456789", DateTimeOffset.UtcNow.AddMinutes(2), DateTimeOffset.UtcNow.AddMinutes(10));
    private static HelperTuningView Active() => new("active", State(), TuningPermissions.All);
    private static HttpResponseMessage Reply(object value) => Raw(JsonSerializer.Serialize(value, Json));
    private static HttpResponseMessage Raw(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("Tuning client rejects insecure endpoints, credentials, fragments and invalid identity", async () =>
        {
            var identity = Identity(); var fake = Handler(identity, _ => Reply(Active()));
            foreach (string endpoint in new[] { "http://unit.invalid/api/usage", "https://user:pass@unit.invalid/api/usage", "https://unit.invalid/api/usage#private", "relative", "file:///tmp/test" })
                await Fails<ArgumentException>(() => { using var client = new TuningClient(Config(endpoint), identity, Version, fake); return Task.CompletedTask; });
            foreach (var invalid in new[] { identity with { ClientId = Guid.Empty }, identity with { Secret = "short" }, identity with { Secret = new string('Z', 64) } })
                await Fails<ArgumentException>(() => { using var client = new TuningClient(Config(), invalid, Version, fake); return Task.CompletedTask; });
            await Fails<ArgumentException>(() => { using var client = new TuningClient(Config(), identity, "invalid", fake); return Task.CompletedTask; });
            Require(fake.Requests.Count == 0, "Invalid constructor performed HTTP");
        });

        await test("Every tuning request carries exact owned identity at the original HTTPS origin", async () =>
        {
            var identity = Identity(); Guid session = Guid.NewGuid();
            var fake = Handler(identity, _ => Reply(Active()));
            using var client = new TuningClient(Config(), identity, Version, fake);
            await client.ReadAsync(session, None); await client.ReadAsync(session, None);
            Require(fake.Requests.Count == 3 && fake.Requests.Count(x => x.Path == "/api/client/register") == 1, "Registration was not cached");
            foreach (var request in fake.Requests)
            {
                Require(request.Uri.Scheme == "https" && request.Uri.Host == "unit.invalid" && request.Uri.Port == 9443 && request.Uri.UserInfo == "" && request.Uri.Query == "" && request.Uri.Fragment == "", "Request escaped configured origin");
                Require(request.ClientId == identity.ClientId.ToString("D") && request.Authorization == "Bearer " + identity.Secret && request.Version == Version, "Identity headers changed");
            }
            using var body = JsonDocument.Parse(fake.Requests[0].Body!);
            Require(body.RootElement.GetProperty("clientId").GetGuid() == identity.ClientId && body.RootElement.GetProperty("secret").GetString() == identity.Secret && body.RootElement.GetProperty("version").GetString() == Version, "Registration payload mismatch");
        });

        await test("Registration must belong to this client and explicitly banned clients cannot continue", async () =>
        {
            foreach (bool banned in new[] { false, true })
            {
                var identity = Identity();
                var fake = new Fake(_ => Task.FromResult(Reply(new ClientStatus(banned ? identity.ClientId : Guid.NewGuid(), banned, 0))));
                using var client = new TuningClient(Config(), identity, Version, fake);
                var error = await Fails<TuningServiceException>(() => client.ReadAsync(Guid.NewGuid(), None));
                Require(error.Status == 403 && fake.Requests.Count == 1, "Unowned or banned registration reached tuning API");
            }
        });

        await test("Manual consent, command limits and owner snapshot bounds fail before HTTP", async () =>
        {
            var identity = Identity(); var fake = Handler(identity, _ => Reply(Active()));
            using var client = new TuningClient(Config(), identity, Version, fake);
            var create = Create();
            foreach (var invalid in new[]
            {
                create with { Consent = false }, create with { Id = Guid.Empty }, create with { Permissions = TuningPermissions.None }, create with { Permissions = (TuningPermissions)8 },
                create with { State = State() with { MicGain = 151 } }, create with { State = State() with { MicBoostDb = -1 } },
                create with { State = State() with { MicGateThresholdDb = -81 } }, create with { State = State() with { MicInputDb = double.NaN } },
                create with { State = State() with { Revision = -1 } }
            }) await Fails<ArgumentException>(() => client.CreateAsync(invalid, None));
            foreach (string code in new[] { "", "012345678", "01234567890", "012345678x", "１２３４５６７８９０" })
                await Fails<ArgumentException>(() => client.JoinAsync(code, true, None));
            await Fails<ArgumentException>(() => client.JoinAsync("0123456789", false, None));
            foreach (var invalid in new[] { Command() with { Id = Guid.Empty }, Command() with { ExpectedRevision = -1 }, Command("unknown", 1), Command("micGain", 151), Command("micGateEnabled", 1), Command("key", .5) })
                await Fails<ArgumentException>(() => client.CommandAsync(Guid.NewGuid(), invalid, None));
            await Fails<ArgumentException>(() => client.PollAsync(Guid.NewGuid(), new OwnerTuningPoll(State() with { MasterGain = 101 }), None));
            await Fails<ArgumentException>(() => client.PollAsync(Guid.NewGuid(), new OwnerTuningPoll(State(), Guid.Empty), None));
            await Fails<ArgumentException>(() => client.EndAsync(Guid.Empty, None));
            Require(fake.Requests.Count == 0, "Rejected input registered or sent data");
        });

        await test("HTTP failures, redirects and network errors never retry or expose service details", async () =>
        {
            foreach (int failure in new[] { 503, 302, 0, -1 })
            {
                var identity = Identity();
                var fake = Handler(identity, _ =>
                {
                    if (failure == 0) throw new HttpRequestException("Cannot connect https://unit.invalid:9443/private " + identity.Secret);
                    if (failure == -1) return Raw("{invalid json at unit.invalid}");
                    var response = new HttpResponseMessage((HttpStatusCode)failure) { Content = new StringContent("unit.invalid " + identity.Secret) };
                    if (failure == 302) response.Headers.Location = new Uri("https://other.invalid/steal");
                    return response;
                });
                using var client = new TuningClient(Config(), identity, Version, fake);
                var error = await Fails<TuningServiceException>(() => client.CommandAsync(Guid.NewGuid(), Command(), None));
                Require(fake.Requests.Count == 2, "Failed mutation was retried or followed a redirect");
                Require(!error.ToString().Contains("unit.invalid", StringComparison.OrdinalIgnoreCase) && !error.ToString().Contains(identity.Secret, StringComparison.Ordinal), "Exception exposed endpoint or secret");
                if (failure > 0) Require(error.Status == failure, "HTTP failure status changed");
            }
        });

        await test("Invitation session ownership and code format are validated before showing a code", async () =>
        {
            var input = Create(); var valid = Invitation(input.Id);
            foreach (var invalid in new[]
            {
                valid with { SessionId = Guid.NewGuid() }, valid with { Code = "012345678" }, valid with { Code = "01234567890" },
                valid with { Code = "012345678x" }, valid with { Code = "１２３４５６７８９０" }, valid with { CodeExpires = valid.Expires.AddSeconds(1) }
            })
            {
                var identity = Identity(); var fake = Handler(identity, _ => Reply(invalid));
                using var client = new TuningClient(Config(), identity, Version, fake);
                await Fails<InvalidDataException>(() => client.CreateAsync(input, None));
                Require(fake.Requests.Count == 2, "Invalid invitation retried");
            }
            var joinIdentity = Identity(); var joinFake = Handler(joinIdentity, _ => Reply(new { SessionId = Guid.Empty }));
            using var joinClient = new TuningClient(Config(), joinIdentity, Version, joinFake);
            await Fails<InvalidDataException>(() => joinClient.JoinAsync("0123456789", true, None));
        });

        await test("Pending helper responses reveal neither owner state nor adjustment permissions", async () =>
        {
            foreach (var invalid in new[] { new HelperTuningView("pending", State(), TuningPermissions.None), new HelperTuningView("pending", null, TuningPermissions.Microphone) })
            {
                var identity = Identity(); var fake = Handler(identity, _ => Reply(invalid));
                using var client = new TuningClient(Config(), identity, Version, fake);
                await Fails<InvalidDataException>(() => client.ReadAsync(Guid.NewGuid(), None));
            }
            var allowedIdentity = Identity(); var allowed = Handler(allowedIdentity, _ => Reply(new HelperTuningView("pending", null, TuningPermissions.None)));
            using var pendingClient = new TuningClient(Config(), allowedIdentity, Version, allowed);
            var pending = await pendingClient.ReadAsync(Guid.NewGuid(), None);
            Require(pending.State is null && pending.Permissions == TuningPermissions.None, "Pending response gained access");
        });

        await test("Active helper responses reject unknown status, permissions and unsafe numeric state", async () =>
        {
            foreach (var invalid in new[]
            {
                Active() with { State = null }, Active() with { State = State() with { MicGateThresholdDb = -9 } },
                Active() with { State = State() with { Key = 13 } }, Active() with { State = State() with { Revision = -1 } },
                Active() with { Permissions = (TuningPermissions)8 }, Active() with { Status = "closed" }, Active() with { LastCommandStatus = "untrusted" }
            })
            {
                var identity = Identity(); var fake = Handler(identity, _ => Reply(invalid));
                using var client = new TuningClient(Config(), identity, Version, fake);
                await Fails<InvalidDataException>(() => client.ReadAsync(Guid.NewGuid(), None));
            }
            string nonfinite = JsonSerializer.Serialize(Active(), Json).Replace("\"micGain\":100", "\"micGain\":1e999", StringComparison.Ordinal);
            Require(nonfinite.Contains("1e999", StringComparison.Ordinal), "Nonfinite fixture did not replace state");
            var actor = Identity(); var invalidNumber = Handler(actor, _ => Raw(nonfinite));
            using var numericClient = new TuningClient(Config(), actor, Version, invalidNumber);
            await Fails<Exception>(() => numericClient.ReadAsync(Guid.NewGuid(), None));
        });

        await test("Response bodies are bounded with and without Content-Length", async () =>
        {
            var identity = Identity(); var declared = Handler(identity, _ => Raw(new string(' ', 32769)));
            using (var client = new TuningClient(Config(), identity, Version, declared))
                Require((await Fails<TuningServiceException>(() => client.ReadAsync(Guid.NewGuid(), None))).Status == 502, "Oversize response did not fail safely");
            var unknownBody = new UnknownLengthContent(Encoding.UTF8.GetBytes(new string(' ', 100000)));
            Require(unknownBody.Headers.ContentLength is null, "Unknown-length fixture unexpectedly declares a size");
            var unknown = Handler(identity, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = unknownBody });
            using (var client = new TuningClient(Config(), identity, Version, unknown))
                Require((await Fails<TuningServiceException>(() => client.ReadAsync(Guid.NewGuid(), None))).Status == 502, "Streamed oversize response did not fail safely");
            Require(unknownBody.BytesRead > 32768 && unknownBody.BytesRead <= 36864, "Unknown-length body was not stopped at the bound");
            string valid = JsonSerializer.Serialize(Active(), Json); valid += new string(' ', 32768 - Encoding.UTF8.GetByteCount(valid));
            var exact = Handler(identity, _ => Raw(valid));
            using var exactClient = new TuningClient(Config(), identity, Version, exact);
            Require((await exactClient.ReadAsync(Guid.NewGuid(), None)).Status == "active", "Valid boundary-size response rejected");
        });

        await test("Owner polling rejects malformed frames and invalid delivered commands", async () =>
        {
            var delivery = new TuningCommandDelivery(Command(), DateTimeOffset.UtcNow.AddSeconds(3));
            foreach (var invalid in new[]
            {
                new OwnerTuningView("unknown", false, null), new OwnerTuningView("waiting", false, delivery), new OwnerTuningView("pending", true, delivery),
                new OwnerTuningView("active", false, delivery with { Command = Command("micGain", 151) }),
                new OwnerTuningView("active", false, delivery with { Command = Command() with { Id = Guid.Empty } }),
                new OwnerTuningView("active", false, delivery with { Command = Command("startRecording", true) })
            })
            {
                var identity = Identity(); var fake = Handler(identity, _ => Reply(invalid));
                using var client = new TuningClient(Config(), identity, Version, fake);
                await Fails<InvalidDataException>(() => client.PollAsync(Guid.NewGuid(), new OwnerTuningPoll(State()), None));
            }
            var actor = Identity(); var empty = Handler(actor, _ => Raw("null"));
            using var emptyClient = new TuningClient(Config(), actor, Version, empty);
            Require((await Fails<TuningServiceException>(() => emptyClient.PollAsync(Guid.NewGuid(), new OwnerTuningPoll(State()), None))).Status == 502, "Null owner frame did not fail safely");
        });

        await test("Create, join, approval, command, acknowledgment and end payloads are exact", async () =>
        {
            var identity = Identity(); var create = Create(); var command = Command();
            var fake = Handler(identity, request =>
            {
                if (request.Path == "/api/tuning/sessions") return Reply(Invitation(create.Id));
                if (request.Path == "/api/tuning/join") return Reply(new { SessionId = create.Id });
                if (request.Path.EndsWith("/poll", StringComparison.Ordinal)) return Reply(new OwnerTuningView("active", false, null));
                if (request.Path.EndsWith("/commands", StringComparison.Ordinal)) return Reply(Active());
                return Raw("{}");
            });
            using var client = new TuningClient(Config(), identity, Version, fake);
            await client.CreateAsync(create, None); Require(await client.JoinAsync("0123456789", true, None) == create.Id, "Join ID changed");
            Require(await client.ApproveAsync(create.Id, true, None), "Approval not acknowledged");
            await client.CommandAsync(create.Id, command, None);
            await client.PollAsync(create.Id, new OwnerTuningPoll(State() with { Revision = 8 }, command.Id, true), None);
            Require(await client.EndAsync(create.Id, None), "End not acknowledged");
            Require(fake.Requests.Count == 7, "Unexpected requests or retries");
            var sentCreate = JsonSerializer.Deserialize<CreateTuning>(fake.Requests[1].Body!, Json)!;
            Require(sentCreate == create, "Create consent, permission or snapshot changed");
            var joined = JsonSerializer.Deserialize<JoinTuning>(fake.Requests[2].Body!, Json)!;
            Require(joined.Code == "0123456789" && joined.Consent, "Join code or consent changed");
            Require(JsonSerializer.Deserialize<ApproveTuning>(fake.Requests[3].Body!, Json)!.Allow, "Approval payload changed");
            var sentCommand = JsonSerializer.Deserialize<TuningCommand>(fake.Requests[4].Body!, Json)!;
            Require(sentCommand.Id == command.Id && sentCommand.ExpectedRevision == 7 && sentCommand.Action == "micGateThresholdDb" && sentCommand.Value.GetInt32() == -50, "Command ID, revision, action or value changed");
            var ack = JsonSerializer.Deserialize<OwnerTuningPoll>(fake.Requests[5].Body!, Json)!;
            Require(ack.CompletedCommandId == command.Id && ack.Applied && ack.State.Revision == 8, "Acknowledgment or current state changed");
            Require(fake.Requests[6].Method == "DELETE" && fake.Requests[6].Body is null, "End not a bodyless DELETE");
            foreach (var request in fake.Requests.Skip(3)) Require(request.Path.StartsWith($"/api/tuning/sessions/{create.Id:D}", StringComparison.Ordinal), "Session path changed");
        });

        await test("Failed commands are never replayed by a later client or written to a durable queue", async () =>
        {
            var identity = Identity(); Guid session = Guid.NewGuid();
            string before = SettingsFingerprint();
            var failed = Handler(identity, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            using (var client = new TuningClient(Config(), identity, Version, failed))
                await Fails<TuningServiceException>(() => client.CommandAsync(session, Command(), None));
            var fresh = Handler(identity, _ => Reply(Active()));
            using (var client = new TuningClient(Config(), identity, Version, fresh))
                await client.ReadAsync(session, None);
            Require(failed.Requests.Count == 2 && fresh.Requests.Count == 2 && fresh.Requests.All(x => !x.Path.EndsWith("/commands", StringComparison.Ordinal)), "Failed command persisted or replayed");
            Require(SettingsFingerprint() == before, "Tuning requests changed settings or pending files");
        });
    }

    private static Fake Handler(ClientIdentity identity, Func<Seen, HttpResponseMessage> reply) => new(request => Task.FromResult(request.Path == "/api/client/register" ? Reply(new ClientStatus(identity.ClientId, false, 0)) : reply(request)));
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<T> Fails<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T error) { return error; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static string SettingsFingerprint()
    {
        // Read-only metadata/hashes; never create identities, settings or queues.
        string folder = SettingsStore.Folder;
        if (!Directory.Exists(folder)) return "absent";
        return string.Join("\n", new[] { "settings.json", "settings.json.bak", "client-identity.json", "client-identity.json.bak" }.Select(x => Path.Combine(folder, x)).Where(File.Exists)
            .Concat(new[] { "UsageQueue", "TuningQueue", "PendingTuning" }.Select(x => Path.Combine(folder, x)).Where(Directory.Exists).SelectMany(x => Directory.EnumerateFiles(x, "*", SearchOption.AllDirectories)))
            .OrderBy(x => x, StringComparer.Ordinal).Select(x => x + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x)))));
    }
    private sealed record Seen(string Method, Uri Uri, string ClientId, string Authorization, string Version, string? Body)
    { public string Path => Uri.AbsolutePath; }
    private sealed class Fake(Func<Seen, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var seen = new Seen(request.Method.Method, request.RequestUri!, request.Headers.GetValues("X-Karaoke-Client").Single(), request.Headers.Authorization!.ToString(), request.Headers.GetValues("X-Karaoke-Version").Single(), request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            Requests.Add(seen); return await reply(seen);
        }
    }
    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        private TrackingStream? stream;
        public long BytesRead => stream?.BytesRead ?? 0;
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => target.WriteAsync(bytes).AsTask();
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(stream = new TrackingStream(bytes));
    }
    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes, false)
    {
        public long BytesRead { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { int count = await base.ReadAsync(buffer, cancellationToken); BytesRead += count; return count; }
    }
}
