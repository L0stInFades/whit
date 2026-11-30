"""Run with a test whit.exe and FFmpeg gfxcapture. --private also checks both profile crossings.
--reduced checks the current reduced-motion setting. The test does not change Windows settings.
"""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
import itertools
import subprocess
import sys
import time

import numpy as np
import win32api
import win32gui

from chrome_smoke import browser as ui
from tab_input import inject, input_service, move


def item(name, role):
    return ui.until(lambda: ui.element(name, role), name)


def mouse(target, clicks, state=None):
    pt = target.rectangle().mid_point()
    xy = pt.x, pt.y
    hwnd = win32gui.WindowFromPoint(xy)
    move(xy)
    ui.until(lambda: all(abs(a-b) <= 1 for a, b in zip(win32api.GetCursorPos(), xy)), "pointer position", 3)
    changes = [state.CurrentExpandCollapseState] if state else []
    for _ in range(clicks):
        assert win32gui.WindowFromPoint(xy) == hwnd
        inject("LeftDown")
        time.sleep(.025)
        inject("LeftUp")
        if state:
            changes.append(ui.until(lambda: [state.CurrentExpandCollapseState]
                                    if state.CurrentExpandCollapseState != changes[-1] else None, "click toggles", 1)[0])
    return changes


@contextmanager
def capture(hwnd, measure):
    source = (f"gfxcapture=hwnd={hwnd}:max_framerate=60:capture_cursor=0:"
              "width=640:height=420:resize_mode=scale,hwdownload,format=bgra")
    with subprocess.Popen(["ffmpeg", "-nostdin", "-hide_banner", "-loglevel", "error", "-f", "lavfi",
                           "-i", source, "-fps_mode", "passthrough", "-enc_time_base", "-1",
                           "-f", "rawvideo", "-pix_fmt", "bgra", "-"],
                          stdout=subprocess.PIPE) as proc:
        frames = []

        def read():
            while len(data := proc.stdout.read(640 * 420 * 4)) == 640 * 420 * 4:
                frames.append(measure(np.frombuffer(data, np.uint8).reshape(420, 640, 4)))

        worker = Thread(target=read, daemon=True)
        worker.start()
        try:
            yield frames
        finally:
            proc.terminate()
            worker.join(4)


def check_menus(reduced):
    ui.click("菜单")
    park = item("设为默认浏览器", "MenuItem")
    engine = next(row for row in ui.win.descendants(control_type="MenuItem") if row.element_info.name.startswith("搜索引擎"))
    engines = ("Google", "Bing", "Baidu", "DuckDuckGo")
    current = next(name for name in engines if name in engine.element_info.name)
    for row, choice in ((item("移动当前标签", "MenuItem"), "移至新窗口"), (engine, current)):
        state = row.iface_expand_collapse
        mouse(park, 0)
        ui.until(lambda: state.CurrentExpandCollapseState == 0, "collapsed before clicks")
        events = mouse(row, 2, state)
        time.sleep(.6)  # also observe the delayed native hover-open window
        assert events == [0, 1, 0] and state.CurrentExpandCollapseState == 0, events
        mouse(park, 0)
        mouse(row, 0)
        child = item(choice, "MenuItem")
        assert state.CurrentExpandCollapseState == 1
        if row == engine:
            assert [name for name in engines if item(name, "MenuItem").iface_toggle.CurrentToggleState] == [current]
            pt = child.rectangle().mid_point()
            popup = win32gui.GetAncestor(win32gui.WindowFromPoint((pt.x, pt.y)), 2)
            anchor = row.rectangle().mid_point()
            parent = win32gui.GetAncestor(win32gui.WindowFromPoint((anchor.x, anchor.y)), 2)
            assert popup not in (ui.hwnd, parent)
            if reduced:
                assert mouse(row, 1, state) == [1, 0]
                ui.until(lambda: not win32gui.IsWindow(popup) or not win32gui.IsWindowVisible(popup),
                         "submenu dismissed within a display update", .09)
            else:
                with capture(popup, lambda image: round(float(image[40:-40, 40:-40, 3].mean()), 1)) as opacity:
                    choices = itertools.cycle([item("Google", "MenuItem"), item("Bing", "MenuItem")])
                    def armed():
                        if opacity:
                            return True
                        mouse(next(choices), 0)
                    ui.until(armed, "capture open submenu")
                    mouse(row, 1)
                    time.sleep(.6)
                assert len(set(opacity)) >= 4 and opacity[-1] < .55 * max(opacity), opacity
                print("Submenu exit alpha samples", [k for k, _ in itertools.groupby(opacity)], flush=True)
        else:
            mouse(row, 1)
            time.sleep(.6)
        assert state.CurrentExpandCollapseState == 0 and not ui.element(choice, "MenuItem")
        assert park.is_visible()
    mouse(engine, 1)
    assert item(current, "MenuItem").iface_toggle.CurrentToggleState == 1
    mouse(item(current, "MenuItem"), 1)
    ui.until(lambda: not ui.element("设为默认浏览器", "MenuItem"), "choice dismisses menu")
    print("Both submenus toggle on rapid clicks and stay closed after hover dismissal.", flush=True)


class Site(BaseHTTPRequestHandler):
    def do_GET(self):
        name = self.path.strip("/").split(".")[0]
        icon, background = ("#ff00ff", "#ab3310") if name == "B" else ("#00dd33", "#124486")
        if self.path.endswith(".svg"):
            mime = "image/svg+xml"
            text = f'<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="{icon}"/></svg>'
        else:
            mime = "text/html"
            text = f"""<title>{name}-{self.server.server_port}</title><link rel=icon href="/{name}.svg">
                <style>html{{background:{background}}} b{{position:fixed;left:7%;top:40%;width:16px;height:22px;background:lime}}
                i{{display:block;width:2px;height:2px;background:white;animation:p .8s linear infinite alternate}}
                @keyframes p{{to{{transform:translateX(80px)}}}}</style><b></b><i></i>"""
        data = text.encode()
        self.send_response(200)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *_):
        pass


def tab_pixels(image):
    # Nine points across the viewport detect an exposed backdrop. A fixed lime marker measures page scale.
    samples = image[np.ix_([135, 255, 385], [22, 320, 616])][:, :, :3]
    color = tuple(map(int, samples[0, 0, ::-1])) if np.all(samples == samples[0, 0]) else None
    bar = image[:57, :, :3].astype(np.int16)
    icon = np.maximum(0, np.minimum(bar[:, :, 0], bar[:, :, 2]) - bar[:, :, 1]).sum() / 255
    blue, green, red = image[110:370, :, :3].transpose(2, 0, 1)
    xs = np.nonzero((green > 210) & (blue < 60) & (red < 60))[1]
    return color, round(float(icon), 1), round(float(xs.mean()), 2) if len(xs) else None


def check_close(background, front, survivor, reduced):
    background_name = background.element_info.name
    invoke = front.children(control_type="Button")[0].iface_invoke
    with capture(ui.hwnd, tab_pixels) as frames:
        ui.until(lambda: len(frames) >= 5 and frames[-1][0] == (171, 51, 16) and frames[-1][1] > 50, "front page and icon")
        background.children(control_type="Button")[0].iface_invoke.Invoke()
        ui.until(lambda: not ui.element(background_name, "TabItem"), "background tab removed")
        time.sleep(.3)
        assert front.iface_selection_item.CurrentIsSelected and all(f[0] == (171, 51, 16) for f in frames)
        invoke.Invoke()
        ui.until(lambda: len(frames) >= 16 and all(f[0] == (18, 68, 134) for f in frames[-16:]), "settled survivor")
    runs = [(k, len(list(group))) for k, group in itertools.groupby(f[0] for f in frames)]
    assert survivor.iface_selection_item.CurrentIsSelected
    start, end = max(f[1] for f in frames if f[0] == (171, 51, 16)), frames[-1][1]
    intermediate = {v for _, v, _ in frames if end + .08 * (start - end) < v < start - .08 * (start - end)}
    xs = [x for rgb, _, x in frames if rgb == (18, 68, 134) and x is not None]
    print("Captured colour runs", runs, "return marker", [v for v, _ in itertools.groupby(xs)], flush=True)
    assert [k for k, _ in runs] == [(171, 51, 16), (18, 68, 134)], runs
    assert start > end + 50 and xs
    if reduced:
        assert not intermediate and max(xs) - min(xs) < 1, (intermediate, xs)
    else:
        assert len(intermediate) >= 3 and len(set(xs)) >= 3 and xs[-1] - min(xs) >= 1.5, (intermediate, xs)
    print(f"Header fade: {len(intermediate)} intermediate levels. Return marker: {min(xs):.1f} to {xs[-1]:.1f}px. "
          "No blank frame in foreground or background close.", flush=True)


def rapid_close(survivor):
    buttons = []
    for _ in range(2):
        ui.click(auto_id="AddButton")
        blank = ui.until(lambda: next((tab for tab in ui.win.descendants(control_type="TabItem")
                                      if tab.iface_selection_item.CurrentIsSelected and tab.element_info.name == "新标签"), None),
                         "new selected tab")
        buttons.append(blank.children(control_type="Button")[0].iface_invoke)
    started = time.perf_counter()
    buttons[1].Invoke()
    gap = time.perf_counter() - started
    buttons[0].Invoke()
    ui.until(lambda: survivor.iface_selection_item.CurrentIsSelected, "rapid close returns to survivor")
    assert gap < .167, f"Second close came after the exit animation ({gap:.3f}s)"
    print(f"Consecutive closes requested {gap*1000:.1f} ms apart", flush=True)


if __name__ == "__main__":
    ui.exe = Path(sys.argv[1])
    assert ui.exe.parent.name.split("_")[0] != "whit.browser", "Use an isolated test package."
    reduced = "--reduced" in sys.argv
    settings = "[Windows.UI.ViewManagement.UISettings,Windows.UI.ViewManagement,ContentType=WindowsRuntime]::new().AnimationsEnabled"
    enabled = subprocess.check_output(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", settings], text=True).strip()
    assert enabled == ("False" if reduced else "True"), "Use --reduced when Windows animations are off."
    ui.proc = None
    server = ThreadingHTTPServer(("127.0.0.1", 0), Site)
    Thread(target=server.serve_forever, daemon=True).start()
    base = f"http://127.0.0.1:{server.server_port}/"
    try:
        ui.launch()
        width, height = win32api.GetSystemMetrics(0), win32api.GetSystemMetrics(1)
        profiles = [(False, False)]
        if "--private" in sys.argv:
            profiles.extend([(True, False), (False, True)])
        for front_private, survivor_private in profiles:
            print(f"Private mode on close: {front_private} → {survivor_private}", flush=True)
            previous = set(ui.windows())
            ui.menu("新窗口")
            ui.attach(ui.until(lambda: next((h for h in ui.windows() if h not in previous), None), "fresh test window"))
            win32gui.SetWindowPos(ui.hwnd, -1, max(0, (width - 880) * 2 // 3), 60, 880, min(610, height - 80), 0x40)
            if survivor_private:
                ui.menu("隐私标签")
            ui.enter(base + "A")
            survivor = item(f"A-{server.server_port}", "TabItem")
            if not (front_private or survivor_private):
                rapid_close(survivor)
            for name in ("C", "B"):
                if name == "B" and front_private:
                    ui.menu("隐私标签")
                else:
                    ui.click(auto_id="AddButton")
                ui.enter(base + name)
                item(f"{name}-{server.server_port}", "TabItem")
            assert bool(ui.element("隐私浏览")) == front_private
            if front_private or survivor_private:
                time.sleep(2)  # Allow the hidden destination's WebView surface to suspend.
            else:
                with input_service():
                    check_menus(reduced)
            check_close(item(f"C-{server.server_port}", "TabItem"), item(f"B-{server.server_port}", "TabItem"), survivor, reduced)
            assert bool(ui.element("隐私浏览")) == survivor_private
    finally:
        if ui.proc and ui.proc.poll() is None:
            for hwnd in ui.windows():
                ui.user.PostMessageW(hwnd, 0x10, 0, 0)
            assert ui.proc.wait(10) == 0
        server.shutdown()
