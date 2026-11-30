using Microsoft.Web.WebView2.Core;

namespace Whit;

sealed class ResourceLog
{
    readonly Queue<(string Url, string Type)> entries = new();
    readonly HashSet<string> urls = [];

    internal void Record(CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        var request = e.Request;
        if (request.Method != "GET") return;
        var response = e.Response;
        if (response.StatusCode is not (>= 200 and < 300 or 304)) return;
        var url = request.Uri;
        if (url.Length > 4096 || urls.Contains(url) || AddressPolicy.WebUrl(url) is null) return;
        var headers = response.Headers;
        var type = headers.Contains("Content-Type") ? headers.GetHeader("Content-Type") : "";
        var end = type.IndexOf(';');
        if (entries.Count == 128) urls.Remove(entries.Dequeue().Url);
        entries.Enqueue((url, type[..Math.Min(64, end < 0 ? type.Length : end)]));
        urls.Add(url);
    }

    internal (string Url, string Type)[] Snapshot() => entries.Reverse().ToArray();

    internal void Clear()
    {
        entries.Clear();
        urls.Clear();
    }
}
