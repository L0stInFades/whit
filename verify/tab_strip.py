"""Run against a disposable test whit.exe, with the standard Windows animation setting and FFmpeg gfxcapture."""
import ctypes as ct
from ctypes import wintypes
from pathlib import Path
import sys
import time

import numpy as np
import win32api
import win32gui

from chrome_smoke import browser as ui, user
from interaction_motion import capture, item
from tab_input import inject, input_service, move


def tabs():
    return ui.win.descendants(control_type="TabItem")


def title(tab):
    return tab.descendants(title="新标签", control_type="Text")[0]


def mouse(control, clicks):
    def position():
        pt = control.rectangle().mid_point()
        move((pt.x, pt.y))
        time.sleep(.025)
        return all(abs(a-b) <= 1 for a, b in zip(win32api.GetCursorPos(), (pt.x, pt.y)))
    ui.until(position, "pointer over test control", 3)
    if clicks:
        inject("LeftDown")
        time.sleep(.03)
        inject("LeftUp")


def add(physical=True):
    button = ui.until(lambda: ui.element(auto_id="AddButton"), "add button")
    count = len(tabs())
    if physical:
        mouse(button, 1)
    else:
        button.iface_invoke.Invoke()
    ui.until(lambda: len(tabs()) == count + 1, "new tab")


def close(tab):
    count = len(tabs())
    mouse(tab, 0)
    mouse(tab.children(control_type="Button")[0], 1)
    ui.until(lambda: len(tabs()) == count - 1, "closing tab removed")


def geometry(label, overflow=False):
    time.sleep(.5)
    current = sorted(tabs(), key=lambda t: t.rectangle().left)
    bounds = [tab.rectangle() for tab in current]
    widths = [r.width() for r in bounds]
    plus = ui.element(auto_id="AddButton").rectangle()
    left = win32gui.GetWindowRect(ui.hwnd)[0]
    print(f"{label}: UIA widths={widths}, add x={plus.left-left}", flush=True)
    if overflow:
        return plus.width() > 0 and not ui.element(auto_id="AddButton").element_info.element.CurrentIsOffscreen
    # The selected tab's two decorative corners extend its UIA bounds. Titles share a fixed content inset.
    titles = [title(tab).rectangle() for tab in current]
    if any(text.width() == 0 for text in titles):
        return False
    insets = [text.left - r.left for text, r in zip(titles, bounds)]
    normalized = [w - 2*(inset-min(insets)) for w, inset in zip(widths, insets)]
    tolerance = max(3, round(2*user.GetDpiForWindow(ui.hwnd)/96))
    gap = plus.left - bounds[-1].right
    ok = min(widths) > 0 and max(normalized)-min(normalized) <= tolerance and -4 <= gap <= 20
    if not ok:
        print("Unequal content widths or misplaced add button:", normalized, "gap", gap, flush=True)
    return ok


def blank_close_pixels():
    first, last = tabs()
    close_button = last.children(control_type="Button")[0]
    window = wintypes.RECT()
    assert ct.windll.dwmapi.DwmGetWindowAttribute(ui.hwnd, 9, ct.byref(window), ct.sizeof(window)) == 0
    def region(control):
        r = control.rectangle()
        x = [round((v-window.left)*640/(window.right-window.left)) for v in (r.left,r.right)]
        y = [round((v-window.top)*420/(window.bottom-window.top)) for v in (r.top,r.bottom)]
        return np.s_[max(0,y[0]-2):y[1]+2, max(0,x[0]-3):x[1]+3, :3]

    areas = [region(e) for e in (item("whit.", "Text"), title(first), title(last))]
    with capture(ui.hwnd, lambda image: [image[a].mean(axis=2) for a in areas]) as frames:
        def armed():
            if frames:
                return True
            for control in (ui.element(auto_id="AddButton"), close_button):
                mouse(control, 0)
        ui.until(armed, "window capture started")
        mouse(close_button, 0)
        time.sleep(.15)
        start = len(frames)-1
        close(last)
        time.sleep(.45)
        mouse(ui.element(kind="Edit"), 0)
        time.sleep(.15)
    assert len(frames) > start + 3, "capture missed the tab close"
    wordmark, survivor, outgoing = [np.stack(group) for group in zip(*frames[start:])]
    shared_page = np.abs(wordmark-wordmark[-1]).mean(axis=(1,2))
    ink = np.abs(np.diff(survivor, axis=2)).sum(axis=(1,2))
    exit_distance = np.abs(outgoing-outgoing[-1]).mean(axis=(1,2))
    span = exit_distance[0]
    near_end = np.flatnonzero(exit_distance < span*.15)[0]
    print(f"Blank → blank: {len(shared_page)} frames, unchanged wordmark peak pixel error {shared_page.max():.2f}, "
          f"survivor minimum ink {ink.min()/min(ink[0],ink[-1]):.2f}, "
          f"outgoing title rebound {exit_distance[near_end:].max()/span:.2f}", flush=True)
    return (shared_page.max() < 2 and ink.min() >= .55*min(ink[0],ink[-1])
            and span > 6 and exit_distance[near_end:].max() < .35*span)


if __name__ == "__main__":
    ui.exe = Path(sys.argv[1])
    assert ui.exe.parent.name.startswith("whit.browser.test."), "Use an isolated test package."
    ui.proc = None
    try:
        ui.launch()
        previous = set(ui.windows())
        ui.menu("新窗口")
        ui.attach(ui.until(lambda: next((hwnd for hwnd in ui.windows() if hwnd not in previous), None), "fresh window"))
        dpi = user.GetDpiForWindow(ui.hwnd)/96
        def resize(dips):
            width = min(round(dips*dpi), win32api.GetSystemMetrics(0)-25)
            height = min(round(550*dpi), win32api.GetSystemMetrics(1)-80)
            left = (win32api.GetSystemMetrics(0)-width)*2//3
            win32gui.SetWindowPos(ui.hwnd, -1, left, 70, width, height, 0x40)

        resize(935)
        with input_service():
            good = geometry("fresh")
            add()
            good &= geometry("two blank tabs")
            good &= blank_close_pixels()
            for count in range(2,7):
                add(physical=count < 5)
                good &= geometry(f"added {count}")
            for width in (655, 455, 1065):
                resize(width)
                fits = geometry(f"resize {width} DIP", overflow=width < 700)
                good &= fits
                if width < 700 and fits:
                    add()
                    added = next(tab for tab in tabs() if tab.iface_selection_item.CurrentIsSelected)
                    added.children(control_type="Button")[0].iface_invoke.Invoke()
                    ui.until(lambda: len(tabs()) == 6, "restore strip after checking overflow add button")
            close(tabs()[-1])
            good &= geometry("close last, pointer over strip")
            close(tabs()[-2])
            good &= geometry("close middle, pointer over strip")
            add()
            good &= geometry("physical add after close")
            add(False)
            good &= geometry("UIA add after close")
            current = tabs()
            active = next(t for t in current if t.iface_selection_item.CurrentIsSelected)
            remove = active.children(control_type="Button")[0].iface_invoke
            insert = ui.element(auto_id="AddButton").iface_invoke
            start = time.perf_counter()
            remove.Invoke()
            gap = time.perf_counter() - start
            insert.Invoke()
            assert gap < .167, "add must overlap the exit animation"
            ui.until(lambda: len(tabs()) == len(current) and all(t.is_enabled() for t in tabs()),
                     "replacement tab settled")
            good &= geometry("add during exit")
        assert good, "tab width, add position or blank-page flicker regression"
    finally:
        if ui.proc and ui.proc.poll() is None:
            ui.menu("退出")
            assert ui.proc.wait(12) == 0
