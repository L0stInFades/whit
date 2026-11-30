from contextlib import contextmanager
from pathlib import Path
import subprocess

import win32api
import win32gui
import win32process

from chrome_smoke import browser, user


def owns(hwnd):
    return hwnd and win32process.GetWindowThreadProcessId(win32gui.GetAncestor(hwnd, 3))[1] == browser.proc.pid


def inject(action, *args):
    if action in ("LeftDown", "Wheel"):
        assert owns(win32gui.WindowFromPoint(win32api.GetCursorPos())), "pointer left the test window"
    if action in ("KeyDown", "Wheel"):
        assert owns(win32gui.GetForegroundWindow()), "keyboard focus left the test window"
    injector.stdin.write(" ".join(map(str, (action, *args))) + "\n")
    injector.stdin.flush()
    assert injector.stdout.readline().strip() == "ok", f"input injection failed: {action}"


def move(xy, restore=False):
    if not restore:
        assert owns(win32gui.WindowFromPoint(xy)), "pointer path left the test windows"
    left, top, width, height = (user.GetSystemMetrics(i) for i in (76, 77, 78, 79))
    inject("Move", round((xy[0]-left)*65535/(width-1)), round((xy[1]-top)*65535/(height-1)))


@contextmanager
def input_service():
    global injector
    cursor = win32api.GetCursorPos()
    with subprocess.Popen(["powershell.exe", "-NoProfile", "-NonInteractive", "-File",
                           str(Path(__file__).with_suffix(".ps1"))],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
                          creationflags=subprocess.CREATE_NO_WINDOW) as injector:
        assert injector.stdout.readline().strip() == "ready", "input service startup"
        try:
            yield
        finally:
            if injector.poll() is None:
                move(cursor, restore=True)
