"""Run against a test whit.exe. --live visits public sites. --copy replaces and clears the clipboard."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
import re
import sys

import win32api
import win32clipboard
import win32gui

from chrome_smoke import browser, point


def item(name, role=None):
    return browser.until(lambda: browser.element(name, role), name, 30)


def key(hwnd, code):
    scan = win32api.MapVirtualKey(code, 0) << 16
    win32gui.PostMessage(hwnd, 0x100, code, scan | 1)
    win32gui.PostMessage(hwnd, 0x101, code, scan | 0xc0000001)


def find(term):
    browser.menu("页面内查找")
    field = item("在页面上查找", "Edit")
    # The Edge find bar has its own input HWND, also when the test runs in the background.
    popup = next(h for h in browser.collect() if win32gui.GetAncestor(h, 3) == browser.hwnd
                 and browser.window_class(h).startswith("Chrome_Widget") and win32gui.IsWindowVisible(h))
    target = next(h for h in browser.collect(parent=popup) if browser.window_class(h) == "Chrome_WidgetWin_0")
    mid = field.rectangle().mid_point()
    xy = point(*win32gui.ScreenToClient(target, (mid.x, mid.y)))
    win32gui.PostMessage(target, 0x201, 1, xy)
    win32gui.PostMessage(target, 0x202, 0, xy)
    field.iface_value.SetValue("")
    for letter in term:
        key(target, ord(letter.upper()))
    bar = field.parent()
    status = bar.descendants(control_type="StatusBar")[0].element_info.element

    def position():
        return [int(n) for n in re.findall(r"\d+", status.CurrentName)]

    first, total = browser.until(lambda: field.get_value() == term and (v := position()) and
                                 len(v) == 2 and 1 <= v[0] <= v[1] and v[1] >= 2 and v, "find matches")
    bar.descendants(title="下一个结果")[0].iface_invoke.Invoke()
    browser.until(lambda: position() == [first % total + 1, total], "next match")
    bar.descendants(title="上一个结果")[0].iface_invoke.Invoke()
    browser.until(lambda: position() == [first, total], "previous match")
    key(target, 0x1b)
    browser.until(lambda: not browser.element("在页面上查找", "Edit"), "Escape closes find")
    print(f"{term!r}: {total} matches, next/previous and Escape", flush=True)


def resources():
    browser.menu("资源嗅探")
    return item("资源地址", "List")


class Site(BaseHTTPRequestHandler):
    def do_GET(self):
        kind = "text/plain"
        body = b"ok"
        if self.path == "/page":
            kind = "text/html"
            body = b"""<title>Waiting</title><p>needle and needle</p><script>
                (async () => {
                    for (let i=0; i<132; ++i) await fetch('/item/'+i);
                    await fetch('/playlist?sample=blue'); await fetch('/playlist?sample=blue');
                    await fetch('/missing'); await fetch('/submit', {method:'POST'});
                    document.title='Ready';
                })()</script>"""
        elif self.path == "/second":
            kind, body = "text/html", b"<title>Second</title><link rel=icon href='data:,'>"
        elif self.path.startswith("/playlist?"):
            kind = "application/vnd.apple.mpegurl"
        self.send_response(404 if self.path == "/missing" else 200)
        self.send_header("Content-Type", kind)
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    do_POST = do_GET

    def log_message(self, *_):
        pass


def local(base):
    browser.launch(base + "/page")
    item("Ready", "TabItem")
    find("needle")
    listing = resources()
    item("资源嗅探（128）")
    rows = listing.children(control_type="ListItem")
    playlist = [r for r in rows if r.element_info.name.endswith("/playlist")]
    assert len(playlist) == 1 and playlist[0].element_info.name.startswith("application/vnd.apple.mpegurl")
    assert not any(any(s in r.element_info.name for s in ("/missing", "/submit", "sample=blue")) for r in rows)
    playlist[0].iface_selection_item.Select()
    if "--copy" in sys.argv:
        before = win32clipboard.GetClipboardSequenceNumber()
        browser.click("复制地址")
        def copied():
            if win32clipboard.GetClipboardSequenceNumber() == before:
                return False
            win32clipboard.OpenClipboard()
            try:
                if (win32clipboard.IsClipboardFormatAvailable(13)
                        and win32clipboard.GetClipboardData(13) == base + "/playlist?sample=blue"):
                    win32clipboard.EmptyClipboard()
                    return True
            finally:
                win32clipboard.CloseClipboard()
        browser.until(copied, "exact selected URL on clipboard")
        print("Copied complete query-bearing URL", flush=True)
    else:
        browser.click("关闭")
    browser.menu("隐私标签")
    browser.enter(base + "/second", "新标签搜索", submit=True)
    item("Second", "TabItem")
    assert all("/playlist" not in r.element_info.name for r in resources().children(control_type="ListItem"))
    browser.click("关闭")
    item("Ready", "TabItem").iface_selection_item.Select()
    assert any("/playlist" in r.element_info.name for r in resources().children(control_type="ListItem"))
    browser.click("关闭")
    browser.enter(base + "/second")
    item("Second", "TabItem")
    rows = resources().children(control_type="ListItem")
    assert rows and all("/item/" not in r.element_info.name and "/playlist" not in r.element_info.name for r in rows)
    browser.click("关闭")
    browser.enter("https://guest:sample@example.invalid/")
    item("地址无效或过长")
    assert browser.element("Second", "TabItem")
    print("128-entry limit, MIME, deduplication, excluded POST/404, private isolation and navigation reset", flush=True)


def live():
    browser.launch("https://www.iana.org/help/example-domains")
    item("Example Domains", "TabItem")
    find("domain")
    rows = [r.element_info.name for r in resources().children(control_type="ListItem")]
    assert any(row.startswith("text/css") and "iana.org/" in row for row in rows), rows
    print("IANA:", next(row for row in rows if row.startswith("text/css")), flush=True)
    browser.click("关闭")
    browser.enter("https://interactive-examples.mdn.mozilla.net/pages/tabbed/video.html")
    item("HTML Demo: <video>", "TabItem")
    listing = resources()
    def media():
        for row in listing.children(control_type="ListItem"):
            if row.element_info.name.startswith("video/") and "flower." in row.element_info.name:
                return row.element_info.name
        browser.click("刷新列表")
    print("MDN:", browser.until(media, "video response from the embedded demo", 30), flush=True)
    browser.click("关闭")


if __name__ == "__main__":
    browser.exe = Path(sys.argv[1])
    browser.proc = None
    server = ThreadingHTTPServer(("127.0.0.1", 0), Site)
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        if "--live" in sys.argv:
            live()
        else:
            local(f"http://127.0.0.1:{server.server_port}")
    finally:
        if browser.proc and browser.proc.poll() is None:
            browser.close()
        server.shutdown()
