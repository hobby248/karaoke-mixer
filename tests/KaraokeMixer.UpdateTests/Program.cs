using System.Net;
using System.Text;
using System.Text.Json;
using KaraokeMixer.App;

var tests = new (string Name, Func<Task> Run)[]
{
    ("Legacy stable overload remains available", () => { Assert(typeof(UpdateService).GetMethod("CheckAsync", [typeof(CancellationToken)]) != null, "Stable overload removed"); return Task.CompletedTask; }),
    ("Stable receives a newer stable numeric release", async () => { var (update, requests) = await Check("stable", Release("v1.2.0")); Assert(update?.Version == "1.2.0" && requests.Single().EndsWith("/releases/latest"), "Stable selection/path invalid"); }),
    ("Stable excludes prereleases and drafts", async () => { Assert((await Check("stable", Release("v2.0.0", prerelease:true))).Update == null, "Prerelease selected"); Assert((await Check("stable", Release("v2.0.0", draft:true))).Update == null, "Draft selected"); }),
    ("Channels never downgrade or reinstall the same version", async () => { Assert((await Check("stable", Release("v1.0.0"))).Update == null, "Equal version selected"); Assert((await Check("preview", new[] { Release("v0.9.9"), Release("v1.0.0", prerelease:true) })).Update == null, "Older preview selected"); Assert(UpdateService.CurrentVersion == "1.0.0.1" && (await Check("preview", new[] { Release("v1.0.0.1", prerelease:true) }, UpdateService.CurrentVersion)).Update == null, "Installed numeric preview revision was discarded"); }),
    ("Preview chooses highest numeric stable or prerelease rather than list order", async () => { var (update, requests) = await Check("preview", new[] { Release("v1.4.0"), Release("v1.6.0", prerelease:true), Release("v1.5.0"), Release("v99.0.0", draft:true), Release("v9.0.0-beta.1", prerelease:true) }); Assert(update?.Version == "1.6.0" && requests.Single().Contains("per_page=100&page=1"), "Wrong preview selected"); }),
    ("Unknown stored channel safely uses stable", async () => { var (update, requests) = await Check("unexpected", Release("v1.1.0")); Assert(update?.Version == "1.1.0" && requests.Single().EndsWith("/latest"), "Unknown channel opted into preview"); }),
    ("Numeric tags support existing System.Version package format", async () => { Assert((await Check("stable", Release("v1.1.0.2"))).Update?.Version == "1.1.0.2", "Four-part version rejected"); Assert((await Check("stable", Release("1.2.0"))).Update?.Version == "1.2.0", "Numeric tag rejected"); Assert((await Check("stable", Release("vv1.2.0"))).Update == null, "Malformed tag accepted"); }),
    ("Missing checksum on highest preview fails rather than falling back", async () => { await Reject(() => Check("preview", new[] { Release("v1.2.0"), Release("v1.3.0", prerelease:true, checksum:false) })); }),
    ("Package and checksum require exact release asset paths", async () =>
    {
        foreach (string changed in new[] { "https://github.com/attacker/repo/releases/download/v1.2.0/{name}", "https://github.com/hobby248/karaoke-mixer/releases/download/v1.2.0/sub/{name}", "https://github.com/hobby248/karaoke-mixer/releases/download/v1.2.0/{name}?x=1", "https://github.com/hobby248/karaoke-mixer/releases/download/v1.2.0/{name}#other" })
            await Reject(() => Check("stable", Release("v1.2.0", assetUrl:changed)));
    }),
    ("Asset URLs reject plaintext, credentials, custom ports, and lookalike hosts", async () =>
    {
        foreach (string authority in new[] { "http://github.com", "https://user@github.com", "https://github.com:444", "https://github.com.attacker.invalid" })
            await Reject(() => Check("stable", Release("v1.2.0", assetUrl:authority + "/hobby248/karaoke-mixer/releases/download/v1.2.0/{name}")));
    }),
    ("Duplicate package metadata is rejected", async () => { var release = Release("v1.2.0"); var assets = (List<object>)release["assets"]!; assets.Add(assets[0]); await Reject(() => Check("stable", release)); }),
    ("Preview pagination considers later numeric releases", async () =>
    {
        using var handler = new FixtureHandler();
        handler.Add("/repos/hobby248/karaoke-mixer/releases?per_page=100&page=1", Enumerable.Range(0, 100).Select(_ => Release("v1.1.0")).ToArray());
        handler.Add("/repos/hobby248/karaoke-mixer/releases?per_page=100&page=2", new[] { Release("v1.7.0", prerelease:true) });
        using var client = new HttpClient(handler); var update = await UpdateService.CheckAsync("preview", new Version(1,0,0), client, default);
        Assert(update?.Version == "1.7.0" && handler.Requests.Count == 2, "Pagination lost higher release");
    }),
    ("Untrusted redirects are blocked before any external request", async () =>
    {
        using var handler = new FixtureHandler(); handler.Respond = _ => { var reply = new HttpResponseMessage(HttpStatusCode.Found); reply.Headers.Location = new Uri("https://attacker.invalid/releases"); return reply; };
        using var client = new HttpClient(handler); await Reject(async () => await UpdateService.CheckAsync("stable", new Version(1,0,0), client, default)); Assert(handler.Requests.Count == 1, "Followed untrusted redirect");
    }),
    ("Metadata is bounded and empty repositories return no update", async () =>
    {
        using var handler = new FixtureHandler(); handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string(' ', 2_000_001)) }; using var client = new HttpClient(handler);
        await Reject(async () => await UpdateService.CheckAsync("stable", new Version(1,0,0), client, default)); handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert(await UpdateService.CheckAsync("stable", new Version(1,0,0), client, default) == null, "Empty repository was not handled");
    })
};
int passed = 0;
foreach (var (name, run) in tests) { try { await run(); passed++; Console.WriteLine("PASS " + name); } catch (Exception error) { Console.Error.WriteLine("FAIL " + name + ": " + error); } }
Console.WriteLine($"Update channel fixtures: {passed}/{tests.Length} passed; no live HTTP requests or settings writes."); return passed == tests.Length ? 0 : 1;

static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Reject(Func<Task> operation) { try { await operation(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid release metadata was accepted"); }
static Dictionary<string,object?> Release(string tag, bool prerelease=false, bool draft=false, bool checksum=true, string? assetUrl=null)
{
    string version = tag.StartsWith('v') ? tag[1..] : tag; string name = $"KaraokeMixer-Windows-x64-v{version}.zip";
    object Asset(string asset) => new { name=asset, browser_download_url=(assetUrl ?? $"https://github.com/hobby248/karaoke-mixer/releases/download/{tag}/{{name}}").Replace("{name}", asset) };
    var assets = new List<object> { Asset(name) }; if (checksum) assets.Add(Asset(name+".sha256"));
    return new() { ["draft"]=draft, ["prerelease"]=prerelease, ["tag_name"]=tag, ["assets"]=assets };
}
static async Task<(AvailableUpdate? Update, List<string> Requests)> Check(string channel, object fixture, string currentVersion = "1.0.0")
{
    using var handler = new FixtureHandler(); handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent(fixture) };
    using var client = new HttpClient(handler); var update = await UpdateService.CheckAsync(channel, Version.Parse(currentVersion), client, default); return (update, handler.Requests);
}
static StringContent JsonContent(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

sealed class FixtureHandler : HttpMessageHandler
{
    private readonly Dictionary<string, object> fixtures = new(); public List<string> Requests { get; } = [];
    public Func<HttpRequestMessage, HttpResponseMessage>? Respond;
    public void Add(string path, object fixture) => fixtures[path] = fixture;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.Host != "api.github.com") throw new InvalidOperationException("Fixture blocked an unexpected network host");
        Requests.Add(request.RequestUri.AbsoluteUri); cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Respond?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(fixtures[request.RequestUri.PathAndQuery]), Encoding.UTF8, "application/json") });
    }
}
namespace KaraokeMixer.App { public static class SettingsStore { public static string Folder => throw new InvalidOperationException("Update fixtures must not write real settings or download files"); } }
