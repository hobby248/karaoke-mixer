using System.Security.Cryptography;
using System.Text;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

internal static class ChoirYoutubeLink
{
    private const string Prefix = "YT1.";
    private static bool IsId(string? value) => value is { Length: 11 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static string? VideoId(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps
            || !url.IsDefaultPort || url.UserInfo.Length != 0) return null;
        string? id = null;
        if (url.Host == "youtu.be") id = url.AbsolutePath.Trim('/');
        else if (url.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com")
        {
            if (url.AbsolutePath == "/watch")
            {
                var videos = url.Query.TrimStart('?').Split('&').Where(x => x.StartsWith("v=", StringComparison.Ordinal)).ToArray();
                if (videos.Length == 1) id = videos[0][2..];
            }
            else if (url.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal) || url.AbsolutePath.StartsWith("/embed/", StringComparison.Ordinal))
                id = url.Segments.LastOrDefault()?.Trim('/');
        }
        return IsId(id) ? id : null;
    }

    internal static (string Code, string? Id)? Invitation(string text)
    {
        text = text.Trim();
        if (ChoirRules.ValidCode(text)) return (text, null);
        if (text.Length != 26 || !text.StartsWith(Prefix, StringComparison.Ordinal) || text[14] != '.') return null;
        string code = text[4..14], id = text[15..];
        return ChoirRules.ValidCode(code) && IsId(id) ? (code, id) : null;
    }

    internal static string Share(string code, string id) => $"{Prefix}{code}.{id}";
    internal static string Fingerprint(string id) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("youtube:" + id)));
}
