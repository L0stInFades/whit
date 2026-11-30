using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using static Whit.AddressPolicy;

namespace Whit;

sealed partial class Browser
{
    sealed class TabWebRuntime(Browser owner, bool isPrivate)
    {
        public Browser Owner = owner;
        public Browser? WebHost { get; private set; }
        public readonly bool Private = isPrivate;
        public readonly TabViewItem Item = new()
        {
            Header = isPrivate ? "隐私标签" : "新标签",
            IconSource = TabIcon(isPrivate),
        };
        public WebView2? Web { get; private set; }
        public Task<CoreWebView2?>? Starting { get; private set; }
        public CoreWebView2? Core { get; private set; }
        public readonly ResourceLog Resources = new();
        WeakReference<TabWebRuntime>? AutomaticPopup;
        public Uri? Url;
        public ulong Navigation { get; private set; }
        int FaviconVersion;
        string? FaviconUri;
        public byte[]? IconData { get; private set; }
        public int Zoom { get; private set; }
        bool ReadingZoom, ZoomChanged;
        public bool Loading { get; private set; }
        public bool Secure { get; private set; }
        public bool Closed;
        bool Popup;

        public async Task<CoreWebView2?> Ready()
        {
            if (Closed) return null;
            var attempt = Starting ??= Initialize();
            var web = await attempt;
            if (web is null && Starting == attempt) Starting = null;
            return Closed ? null : web;
        }

        async Task<CoreWebView2?> Initialize()
        {
            try
            {
                var env = await Owner.app.WebEnvironment();
                if (Closed) return null;
                var options = env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = Private;
                if (Web is null)
                {
                    Web = Owner.AttachWebView(this);
                    WebHost = Owner;
                }
                await Web.EnsureCoreWebView2Async(env, options);
                if (Closed) return null;
                var web = Core = Web.CoreWebView2;
                web.Settings.AreHostObjectsAllowed = false;
                web.Settings.IsWebMessageEnabled = false;
                web.Settings.IsReputationCheckingRequired = true;
                Owner.app.Privacy.ApplyTracking(web.Profile);
                web.LaunchingExternalUriScheme += (_, e) =>
                    e.Cancel = Closed || !e.IsUserInitiated || ExternalUrl(e.Uri) is null;
                web.PermissionRequested += (_, e) => PrivacyCoordinator.HandlePermission(e, Private, Closed);
                web.NavigationStarting += (_, e) =>
                {
                    if (Closed) { e.Cancel = true; return; }
                    var uri = DocumentUrl(e.Uri);
                    if (uri is null)
                    {
                        e.Cancel = ExternalUrl(e.Uri) is null;
                        return;
                    }
                    if (!Owner.Allowed(this, uri)) { e.Cancel = true; return; }
                    bool newNavigation = Navigation != e.NavigationId;
                    if (newNavigation) Resources.Clear();
                    Web.DefaultBackgroundColor = Microsoft.UI.Colors.White;
                    Loading = true;
                    Navigation = e.NavigationId;
                    Owner.NavigationStarted(this, newNavigation);
                };
                web.WebResourceResponseReceived += (_, e) => { if (!Closed) Resources.Record(e); };
                web.SourceChanged += (_, e) =>
                {
                    if (Closed) return;
                    Url = DocumentUrl(web.Source);
                    if (e.IsNewDocument) Secure = false;
                    if (Owner.ActiveTab == this) Owner.Refresh(true);
                };
                web.HistoryChanged += (_, _) => { if (!Closed) Owner.Refresh(); };
                web.DocumentTitleChanged += (_, _) => SetTabTitle(this);
                web.FaviconChanged += async (_, _) => await SetFavicon(web);
                web.NavigationCompleted += (sender, e) =>
                {
                    if (Closed || e.NavigationId != Navigation) return;
                    Loading = false;
                    if (e.IsSuccess) Secure = Url?.Scheme == "https";
                    Owner.NavigationFinished(this, e.IsSuccess);
                    _ = SetFavicon(web);
                    _ = ReadZoom(web);
                };
                web.NewWindowRequested += async (_, e) =>
                {
                    e.Handled = true;
                    if (Closed || !e.IsUserInitiated && (Popup || Owner.ActiveTab != this ||
                        AutomaticPopup?.TryGetTarget(out var previous) == true && !previous.Closed)) return;
                    var uri = DocumentUrl(e.Uri.Length == 0 ? "about:blank" : e.Uri);
                    if (uri is null)
                    {
                        if (e.IsUserInitiated && ExternalUrl(e.Uri) is { } external)
                            Owner.DispatcherQueue.TryEnqueue(() => { if (!Closed) web.Navigate(external.AbsoluteUri); });
                        return;
                    }
                    if (!Owner.Allowed(this, uri)) return;
                    if (uri.IsFile && !AddressPolicy.IsFileOrigin(e.OriginalSourceFrameInfo?.Source)) return;
                    var deferral = e.GetDeferral();
                    TabWebRuntime? popup = null;
                    try
                    {
                        popup = Owner.AddTab(Private, select: Owner.ActiveTab == this);
                        popup.Popup = true;
                        if (!e.IsUserInitiated) AutomaticPopup = new(popup);
                        if (await popup.Ready() is not { } targetWeb)
                        {
                            if (!popup.Closed) popup.Owner.CloseTab(popup);
                            return;
                        }
                        if (uri.Scheme == "about") popup.Url = uri;
                        e.NewWindow = targetWeb;
                        popup.Owner.Refresh(popup.Owner.ActiveTab == popup);
                    }
                    catch (Exception)
                    {
                        if (popup is { Closed: false }) popup.Owner.CloseTab(popup);
                        Owner.Note("新标签无法打开");
                    }
                    finally { deferral.Complete(); }
                };
                web.WindowCloseRequested += (_, _) =>
                {
                    if (Popup && !Closed) Owner.CloseTab(this);
                };
                await TrackZoom(web);
                Owner.Refresh();
                return web;
            }
            catch (Exception)
            {
                if (!Closed) Owner.Note("WebView2 无法启动");
                return null;
            }
        }

        public async Task Navigate(Uri url)
        {
            if (!Owner.Allowed(this, url)) return;
            try
            {
                if (await Ready() is not { } web) return;
                Owner.FocusNavigation(this, url);
                web.Navigate(url.AbsoluteUri);
            }
            catch (Exception) { if (!Closed) Owner.Note("无法打开地址"); }
        }

        public void Dispose()
        {
            Closed = true;
            Resources.Clear();
            if (WebHost is not { } host) return;
            WebHost = null;
            Web?.Close();
            host.ReleaseWebHost();
        }

        public void RestoreIcon(byte[] png)
        {
            try
            {
                using var stream = new MemoryStream(png).AsRandomAccessStream();
                var image = new BitmapImage { DecodePixelWidth = 64, DecodePixelHeight = 64 };
                image.SetSource(stream);
                Item.IconSource = new ImageIconSource { ImageSource = image };
                IconData = png;
            }
            catch (Exception) { Item.IconSource = TabIcon(Private); }
        }

        async Task SetFavicon(CoreWebView2 web)
        {
            if (Closed) return;
            var uri = web.FaviconUri;
            if (uri == FaviconUri) return;
            FaviconUri = uri;
            var version = ++FaviconVersion;
            IconData = null;
            if (string.IsNullOrEmpty(uri))
            {
                Item.IconSource = TabIcon(Private);
                return;
            }
            try
            {
                using var stream = await web.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (Closed || version != FaviconVersion) return;
                byte[]? png = null;
                if (!Private && stream.Size is > 0 and <= Store.MaxIconBytes)
                {
                    png = new byte[(int)stream.Size];
                    await stream.AsStreamForRead().ReadExactlyAsync(png);
                    stream.Seek(0);
                }
                var image = new BitmapImage { DecodePixelWidth = 64, DecodePixelHeight = 64 };
                await image.SetSourceAsync(stream);
                if (!Closed && version == FaviconVersion)
                {
                    IconData = png;
                    Item.IconSource = new ImageIconSource { ImageSource = image };
                }
            }
            catch (Exception)
            {
                if (!Closed && version == FaviconVersion)
                {
                    FaviconUri = null;
                    Item.IconSource = TabIcon(Private);
                }
            }
        }

        async Task TrackZoom(CoreWebView2 web)
        {
            try
            {
                // WinUI's WebView2 exposes the page, but not its controller's ZoomFactorChanged event.
                web.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived +=
                    async (_, e) =>
                    {
                        using var signal = JsonDocument.Parse(e.ParameterObjectAsJson);
                        if (signal.RootElement.GetProperty("name").GetString() == "whitZoomChanged") await ReadZoom(web);
                    };
                await web.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
                await web.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
                await web.CallDevToolsProtocolMethodAsync("Runtime.addBinding",
                    """{"name":"whitZoomChanged","executionContextName":"whit.zoom"}""");
                await web.CallDevToolsProtocolMethodAsync("Page.addScriptToEvaluateOnNewDocument", """
                    {"worldName":"whit.zoom","runImmediately":true,
                     "source":"if (self === top) { let last; const report = () => { const scale = devicePixelRatio * visualViewport.scale; if (last !== scale) { last = scale; whitZoomChanged(''); } }; visualViewport.addEventListener('resize', report); window.addEventListener('resize', report); report(); }"}
                    """);
                await ReadZoom(web);
            }
            catch (Exception) { /* The tab can close while the page domain is starting. */ }
        }

        async Task ReadZoom(CoreWebView2 web)
        {
            if (Closed) return;
            ZoomChanged = true;
            if (ReadingZoom) return;
            ReadingZoom = true;
            try
            {
                while (ZoomChanged && !Closed)
                {
                    ZoomChanged = false;
                    using var metrics = JsonDocument.Parse(await web.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
                    var viewport = metrics.RootElement.GetProperty("cssVisualViewport");
                    Zoom = (int)Math.Round(100 * viewport.GetProperty("zoom").GetDouble() * viewport.GetProperty("scale").GetDouble());
                    if (!Closed && Owner.ActiveTab == this) Owner.ShowZoom(this);
                }
            }
            catch (Exception) { /* Navigation can replace the renderer between the event and the response. */ }
            finally { ReadingZoom = false; }
        }
    }
}
