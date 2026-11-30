using static Whit.AddressPolicy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Whit;

sealed partial class Browser : Window
{
    readonly Dictionary<TabViewItem, TabWebRuntime> documents = [];
    readonly App app;
    Store store => app.Store;
    ContentDialog? dialog;
    TabWebRuntime? inspecting;
    TabWebRuntime? closingBackdrop;
    bool closed, retired;
    int hostedWebViews;

    TabWebRuntime? ActiveTab => tabs.SelectedItem is TabViewItem item ? documents.GetValueOrDefault(item) : null;

    public Browser(App app, IEnumerable<Store.SessionTab>? session, bool forTearOut)
    {
        this.app = app;
        Title = "whit.";
        Closed += (_, _) => CloseContents();
        ConfigureChrome();
        TabWebRuntime? selected = null;
        if (session is not null)
            foreach (var entry in session)
            {
                var tab = AddTab(select: false);
                tab.Url = SavedUrl(DocumentUrl(entry.Url));
                SetTabTitle(tab, entry.Title);
                if (entry.Icon is { } png) tab.RestoreIcon(png);
                if (entry.Selected) selected = tab;
            }
        if (tabs.TabItems.Count > 0) tabs.SelectedItem = selected?.Item ?? tabs.TabItems[0];
        else if (!forTearOut) AddTab();
        Refresh(true);
    }

    TabWebRuntime AddTab(bool isPrivate = false, bool focus = false, bool select = true)
    {
        var tab = new TabWebRuntime(this, isPrivate);
        if (isPrivate) AutomationProperties.SetHelpText(tab.Item, "隐私标签");
        documents.Add(tab.Item, tab);
        TabInserted(tab.Item);
        tabs.TabItems.Add(tab.Item);
        if (select) tabs.SelectedItem = tab.Item;
        if (focus) FocusNewTab();
        return tab;
    }

    void FillMoveMenu(Submenu move)
    {
        move.Choices.Items.Clear();
        if (ActiveTab is not { } tab) return;
        if (documents.Count > 1) AddDestination("移至新窗口", null);
        foreach (var window in app.Windows)
            if (window != this && window.ActiveTab is { } active)
                AddDestination("窗口 · " + active.Item.Header, window);
        move.IsEnabled = move.Choices.Items.Count > 0;

        void AddDestination(string name, Browser? destination)
        {
            var command = new MenuFlyoutItem { Text = name };
            command.Click += (_, _) =>
            {
                if (tab.Closed || tab.Owner != this || destination?.closed == true) return;
                move.ParentMenu.Hide();
                var target = destination ?? app.OpenWindow(forTearOut: true);
                MoveTab(tab.Item, target, target.tabs.TabItems.Count);
                target.Activate();
                if (documents.Count == 0) CloseBrowser();
            };
            move.Choices.Items.Add(command);
        }
    }

    void CloseTab(TabWebRuntime tab, bool fromStrip = false)
    {
        if (tab.Closed || tab.Owner != this) return;
        tab.Closed = true;
        if (documents.Count == 1)
        {
            if (app.Windows.Count > 1 || app.SaveSession(this)) CloseBrowser();
            else tab.Closed = false;
            return;
        }
        bool selected = ActiveTab == tab;
        documents.Remove(tab.Item);
        if (selected)
        {
            int index = tabs.SelectedIndex;
            var next = tabs.TabItems.Skip(index + 1).OfType<TabViewItem>().FirstOrDefault(documents.ContainsKey)
                ?? tabs.TabItems.Take(index).OfType<TabViewItem>().Last(documents.ContainsKey);
            if (tab.Web is { } outgoing && documents[next] is { Web: not null, Url: not null })
            {
                // A previously hidden WebView can need a compositor frame before its surface is visible.
                ReleaseBackdrop();
                closingBackdrop = tab;
                outgoing.IsHitTestVisible = outgoing.IsTabStop = false;
                Canvas.SetZIndex(outgoing, -1);
            }
            bool sameStart = startPage.Visibility == Visibility.Visible && documents[next] is { Url: null, Loading: false } landing
                && tab.Private == landing.Private;
            tabs.SelectedItem = next;
            if (!sameStart) RevealPage();
        }
        if (tab != closingBackdrop) ReleaseView(tab);
        CloseHeader(tab.Item, fromStrip);
    }

    async Task ReleaseAfterCommit(TabWebRuntime tab)
    {
        try { await ElementCompositionPreview.GetElementVisual(webHost).Compositor.RequestCommitAsync(); }
        catch (Exception) { /* A closing window can lose its compositor before the commit. */ }
        finally { if (tab == closingBackdrop) ReleaseBackdrop(); }
    }

    void ReleaseBackdrop()
    {
        if (closingBackdrop is not { } tab) return;
        closingBackdrop = null;
        ReleaseView(tab);
        if (!closed) privateLabel.Visibility = ActiveTab?.Private == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void ReleaseView(TabWebRuntime tab)
    {
        if (tab.Web is { } view) webHost.Children.Remove(view);
        tab.Dispose();
    }

    void CloseContents()
    {
        if (closed) return;
        closed = true;
        StopTabLayout();
        dialog?.Hide();
        ReleaseBackdrop();
        foreach (var tab in documents.Values) tab.Dispose();
        documents.Clear();
    }

    void CloseBrowser()
    {
        if (!KeepWebHost()) Close();
    }

    internal bool KeepWebHost()
    {
        // WinUI moves the composition visual, but WebView2 still owns a child of its original HWND.
        if (closed) return retired && hostedWebViews > 0;
        ReleaseBackdrop();
        if (hostedWebViews <= documents.Values.Count(tab => tab.WebHost == this)) return false;
        retired = true;
        AppWindow.Hide();
        CloseContents();
        webHost.Children.Clear();
        tabs.TabItems.Clear();
        root.Children.Clear();
        app.ForgetWindow(this);
        return true;
    }

    bool MoveTab(TabViewItem item, Browser target, int index)
    {
        if (target == this || !documents.Remove(item, out var tab)) return false;
        if (tab.Web is { } view) webHost.Children.Remove(view);
        tabs.TabItems.Remove(item);
        UnlockTabWidths();
        tab.Owner = target;
        target.documents.Add(item, tab);
        target.TabInserted(item);
        if (tab.Web is { } content) target.webHost.Children.Add(content);
        target.tabs.TabItems.Insert(Math.Clamp(index, 0, target.tabs.TabItems.Count), item);
        target.tabs.SelectedItem = item;
        target.Refresh(true);
        return true;
    }

    public IEnumerable<Store.SessionTab> Session(int window)
    {
        foreach (var item in tabs.TabItems.OfType<TabViewItem>())
        {
            if (!documents.TryGetValue(item, out var tab)) continue;
            var url = SavedUrl(tab.Url);
            if (tab.Closed || tab.Private || (tab.Url is not null && url is null)) continue;
            yield return new(window, url?.AbsoluteUri ?? "", url is null ? "" : (string)item.Header,
                tab == ActiveTab, url is null ? null : tab.IconData);
        }
    }

    public void Open(Uri url)
    {
        var tab = ActiveTab is { Private: false, Url: null, Starting: null } blank ? blank : AddTab();
        _ = tab.Navigate(url);
    }

    void LoadSelected()
    {
        if (root.IsLoaded && ActiveTab is { Url: { } url, Starting: null, Closed: false } tab)
            _ = tab.Navigate(url);
    }

    void Switch(int offset)
    {
        var count = tabs.TabItems.Count;
        if (documents.Count < 2) return;
        int index = tabs.SelectedIndex;
        do { index = (index + offset + count) % count; }
        while (!documents.ContainsKey((TabViewItem)tabs.TabItems[index]));
        tabs.SelectedIndex = index;
    }

    WebView2 AttachWebView(TabWebRuntime tab)
    {
        var view = new WebView2
        {
            Visibility = ActiveTab == tab ? Visibility.Visible : Visibility.Collapsed,
            DefaultBackgroundColor = Microsoft.UI.Colors.Transparent,
        };
        webHost.Children.Add(view);
        hostedWebViews++;
        return view;
    }

    void ReleaseWebHost()
    {
        if (--hostedWebViews == 0 && retired) DispatcherQueue.TryEnqueue(Close);
    }

    void FocusNavigation(TabWebRuntime tab, Uri url)
    {
        if (ActiveTab != tab) return;
        address.Text = url.AbsoluteUri;
        tab.Web?.Focus(FocusState.Programmatic);
    }

    void NavigationStarted(TabWebRuntime tab, bool newNavigation)
    {
        if (newNavigation && inspecting == tab) dialog?.Hide();
        if (ActiveTab == tab) notice.IsOpen = false;
        Refresh();
    }

    void NavigationFinished(TabWebRuntime tab, bool success)
    {
        SetTabTitle(tab);
        if (success && !app.Privacy.Clearing && !tab.Private && SavedUrl(tab.Url) is { } url)
            Save(() => store.Visit(url.AbsoluteUri, PageTitle(tab)));
        Refresh(ActiveTab == tab && !success);
    }

    bool Allowed(TabWebRuntime tab, Uri uri)
    {
        if (AddressPolicy.Allows(uri, app.Preferences.HttpsOnly)) return true;
        if (ActiveTab == tab) Note("已阻止 HTTP 导航");
        return false;
    }

    static string PageTitle(TabWebRuntime tab)
    {
        var title = tab.Core?.DocumentTitle?.Trim();
        if (!string.IsNullOrEmpty(title)) return title[..Math.Min(title.Length, 256)];
        return tab.Url is { IsFile: true } file ? Path.GetFileName(file.LocalPath) : tab.Url?.Host ?? "";
    }

    static void SetTabTitle(TabWebRuntime tab, string? title = null)
    {
        if (tab.Closed) return;
        title = string.IsNullOrEmpty(title) ? PageTitle(tab) : title;
        tab.Item.Header = title.Length == 0 ? tab.Private ? "隐私标签" : "新标签" : title;
        ToolTipService.SetToolTip(tab.Item, tab.Private ? "隐私 · " + title : title);
    }

    static FontIconSource TabIcon(bool isPrivate) => new() { Glyph = isPrivate ? Shield : "\uE774", FontSize = 14 };

    void ShowZoom(TabWebRuntime? tab)
    {
        if (tab is not { Url: not null, Zoom: > 0 }) { zoom.Visibility = Visibility.Collapsed; return; }
        var percent = $"{tab.Zoom}%";
        if (zoom.Text != percent)
        {
            zoom.Text = percent;
            AutomationProperties.SetName(zoom, "页面缩放 " + percent);
        }
        zoom.Visibility = Visibility.Visible;
    }

    void Reload()
    {
        if (ActiveTab?.Core is not { } web) return;
        if (ActiveTab.Loading) web.Stop();
        else if (ActiveTab.Url is { } uri && Allowed(ActiveTab, uri)) web.Reload();
    }

    void Note(string message)
    {
        if (closed) return;
        notice.Message = message;
        notice.IsOpen = true;
    }

    public bool Save(Action action)
    {
        if (closed) return false;
        try { action(); return true; }
        catch (IOException) { Note("无法保存浏览数据"); return false; }
    }
}
