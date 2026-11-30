namespace Whit;

static class AddressPolicy
{
    internal static Uri? WebUrl(string input) =>
        Uri.TryCreate(input, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri : null;

    internal static Uri? DocumentUrl(string input) => WebUrl(input) ??
        (Uri.TryCreate(input, UriKind.Absolute, out var uri) &&
            (uri.Scheme is "file" or "blob" || uri.AbsoluteUri == "about:blank") ? uri : null);

    internal static Uri? SavedUrl(Uri? url) => url?.Scheme is "http" or "https" or "file" ? url : null;

    internal static Uri? ExternalUrl(string input) =>
        Uri.TryCreate(input, UriKind.Absolute, out var uri) && uri.Scheme is not
            ("http" or "https" or "file" or "blob" or "about" or "data" or "javascript" or
             "chrome" or "edge" or "chrome-extension" or "devtools" or "view-source" or "filesystem") ? uri : null;

    internal static readonly (string Name, string SearchUrl)[] SearchEngines =
    [
        ("Google", "https://www.google.com/search?q="),
        ("Bing", "https://www.bing.com/search?q="),
        ("Baidu", "https://www.baidu.com/s?wd="),
        ("DuckDuckGo", "https://duckduckgo.com/?q="),
    ];

    internal static Uri? Resolve(string input, int searchEngine)
    {
        if (input.Length is 0 or > 8192) return null;
        if (DocumentUrl(input) is { } explicitUrl) return explicitUrl;
        if (input.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ||
            input.StartsWith("http:", StringComparison.OrdinalIgnoreCase)) return null;
        if (input[0] != '[' && Uri.CheckHostName(input) == UriHostNameType.IPv6) input = $"[{input}]";
        Uri.TryCreate("http://" + input, UriKind.Absolute, out var bare);
        if (bare?.UserInfo.Contains(':') == true) return null;
        if (bare is { UserInfo.Length: 0 })
        {
            if (bare.HostNameType == UriHostNameType.IPv6 ||
                bare.HostNameType == UriHostNameType.IPv4 && input.StartsWith(bare.Host, StringComparison.Ordinal))
                return bare;
            if (bare.HostNameType == UriHostNameType.Dns && (bare.IsLoopback || bare.Host.Contains('.')))
                return bare.IsLoopback ? bare : new("https://" + input);
        }
        return Uri.TryCreate(SearchEngines[searchEngine].SearchUrl + Uri.EscapeDataString(input),
            UriKind.Absolute, out var query) ? query : null;
    }

    internal static bool Allows(Uri uri, bool httpsOnly) => !httpsOnly || uri.Scheme != "http";

    internal static bool IsFileOrigin(string? source) => Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile;
}
