# Shows the WhoAteMyRAM icon in the top bar of Ubuntu. Started by tray.js: reads the menu as JSON lines, writes the clicks.
import json
import os
import sys

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("AyatanaAppIndicator3", "0.1")
from gi.repository import AyatanaAppIndicator3 as Indicator  # noqa: E402
from gi.repository import GLib, Gtk  # noqa: E402


def say(word):
    print(word, flush=True)


icon = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "web", "icon.png")
tray = Indicator.Indicator.new("whoatemyram", os.path.realpath(icon), Indicator.IndicatorCategory.SYSTEM_SERVICES)
tray.set_title("WhoAteMyRAM")
menu = Gtk.Menu()
info = [Gtk.MenuItem(label="") for _ in range(3)]
for item in info:
    item.connect("activate", lambda _: say("open"))
    menu.append(item)
menu.append(Gtk.SeparatorMenuItem())
opener, optimize, leave = (Gtk.MenuItem(label=t) for t in ("Open WhoAteMyRAM", "Optimize…", "Quit"))
for item, word in ((opener, "open"), (optimize, "optimize"), (leave, "quit")):
    item.connect("activate", lambda _, w=word: say(w))
    menu.append(item)
menu.show_all()
tray.set_menu(menu)
tray.set_status(Indicator.IndicatorStatus.ACTIVE)


def shown(*_):  # false on desktops without a place for such icons
    say("ready" if tray.get_property("connected") else "hidden")


def receive(source, condition):
    line = sys.stdin.readline()
    if not line:  # the engine has ended
        Gtk.main_quit()
        return False
    data = json.loads(line)
    for i, item in enumerate(info):
        text = data["lines"][i] if i < len(data["lines"]) else ""
        item.set_label(text)
        item.set_visible(bool(text))
    optimize.set_label(data["optimize"])
    return True


tray.connect("notify::connected", shown)
GLib.io_add_watch(sys.stdin, GLib.IO_IN | GLib.IO_HUP, receive)
Gtk.main()
