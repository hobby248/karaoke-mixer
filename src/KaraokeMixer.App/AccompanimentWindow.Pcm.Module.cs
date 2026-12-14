using System.IO;
using System.Reflection;
using Microsoft.Web.WebView2.Core;

namespace KaraokeMixer.App;

public partial class AccompanimentWindow
{
    private readonly string pcmModulePath = "/.karaoke-mixer-" + Guid.NewGuid().ToString("N") + "/capture.js";
    private byte[]? pcmModuleBytes;
    private int pcmModuleResponses;

    private string PcmModuleUrl(string token) => new Uri(new Uri(Browser.CoreWebView2.Source),
        pcmModulePath + "?generation=" + token).AbsoluteUri;

    private void RegisterPcmModule(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter("https://*" + pcmModulePath + "*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var request) || request.AbsolutePath != pcmModulePath) return;
            var session = pcmSession;
            bool allowed = session != null && !session.Stopped && e.Request.Method == "GET" &&
                Uri.TryCreate(core.Source, UriKind.Absolute, out var page) && request.Scheme == "https" &&
                request.GetLeftPart(UriPartial.Authority) == page.GetLeftPart(UriPartial.Authority) &&
                request.Query == "?generation=" + Volatile.Read(ref session.Token);
            byte[] content = Array.Empty<byte>();
            if (allowed)
            {
                if (pcmModuleBytes == null)
                {
                    using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("KaraokeMixer.App.BrowserPcm.Worklet.js")!;
                    using var copy = new MemoryStream(); resource.CopyTo(copy); pcmModuleBytes = copy.ToArray();
                }
                content = pcmModuleBytes;
                pcmModuleResponses++;
            }
            // Only this randomly named app asset is handled. Unauthorised/stale requests never reach the website.
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(content, false), allowed ? 200 : 403,
                allowed ? "OK" : "Forbidden", "Content-Type: application/javascript; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        };
    }
}
