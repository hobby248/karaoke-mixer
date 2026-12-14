namespace KaraokeMixer.App;

public static class AccompanimentAddress
{
    public static string Resolve(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "https://www.youtube.com/";
        if (Uri.TryCreate("https://" + text, UriKind.Absolute, out var candidate) && IsYouTube(candidate.Host))
            text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            if ((uri.Scheme != "https" && uri.Scheme != "http") ||
                uri.UserInfo.Length != 0 || string.IsNullOrWhiteSpace(uri.Host))
                throw new ArgumentException("請貼上 HTTPS 網址，或輸入歌名搜尋。網址不可包含帳號密碼。");
            return new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri.AbsoluteUri;
        }
        return "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(text);
    }
    private static bool IsYouTube(string host) => host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) || host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase);
}
